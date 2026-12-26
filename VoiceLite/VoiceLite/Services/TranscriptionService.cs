using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using SherpaOnnx;
using VoiceLite.Models;
using VoiceLite.Services.Audio;

namespace VoiceLite.Services
{
    /// <summary>
    /// In-process ASR service backed by Sherpa-ONNX + Parakeet TDT v3.
    /// (Named PersistentWhisperService until the 2026-07-17 vocabulary rename.)
    /// </summary>
    public class TranscriptionService : IDisposable, IDictationTranscriber
    {
        private readonly Settings settings;
        private readonly string baseDir;
        private readonly ModelResolverService modelResolver;
        private readonly TranslationModelResolverService translationModelResolver;
        private readonly ProFeatureService proFeatureService;
        private readonly SemaphoreSlim transcriptionSemaphore = new(1, 1);
        private CancellationTokenSource transcriptionCts = new();
        private readonly object ctsLock = new();

        private OfflineRecognizer? recognizer;
        private string? currentModelDir;
        // Preset (Speed/Balanced/Accuracy) is baked into OfflineRecognizer at load time,
        // so it is part of the reload key — otherwise preset changes are silent no-ops
        // until restart (single model means modelDir alone never changes).
        private TranscriptionPreset? currentPreset;
        private bool? currentTranslationMode;
        private string? currentTranslationSourceLanguage;
        private readonly object recognizerLock = new();

        private static readonly HashSet<string> SupportedTranslationLanguages =
            new(StringComparer.OrdinalIgnoreCase) { "es", "fr", "de" };

        // Test observability: how many times a recognizer has been built.
        internal int RecognizerLoadCount { get; private set; }

        // Custom Dictionary is the first real Pro feature: the Settings tab is Pro-gated,
        // and application at transcription time must match — Free tier gets NO dictionary.
        // (Before 2026-07-18 the gate was cosmetic: the tab was hidden but entries were
        // applied for everyone — HEALTH.md "Custom Dictionary 'Pro feature' isn't gated".)
        // Internal for test observability; the tier check itself lives in ProFeatureService.
        internal IReadOnlyList<CustomDictionaryEntry>? EffectiveCustomDictionary =>
            proFeatureService.IsProUser ? settings.CustomDictionary : null;

        // Translate-to-English is Pro-gated the same way: the Settings toggle is hidden
        // for Free tier, and this runtime check makes a hand-edited settings.json fall
        // back to normal Parakeet transcription instead of unlocking translation.
        public bool EffectiveTranslateToEnglish =>
            proFeatureService.IsProUser && settings.TranslateToEnglish;

        private volatile bool isDisposed = false;
        private volatile bool isProcessing = false;

        // LIFECYCLE FIX: OfflineRecognizer.Decode is blocking native code and cannot be
        // interrupted once it starts — a cancellation token only prevents work that hasn't
        // begun. A dictation the UI already gave up on (stuck-state timeout, shutdown, a
        // newer dictation) can therefore still complete minutes later. Each dictation is
        // stamped with a session id; expiring the sessions makes every outstanding id
        // stale so the caller can discard the late result instead of injecting it.
        private long dictationSessionCounter;

        // Coordinates Dispose() with an in-flight decode that outlives the bounded wait:
        // when set, the semaphore holder — not Dispose — frees the native resources after
        // its decode completes. Both the deferral decision and the semaphore release
        // happen under this lock so the handoff cannot be missed.
        private readonly object disposalCoordinationLock = new();
        private bool recognizerDisposalDeferred; // guarded by disposalCoordinationLock

        // Test seams: the 5s production wait would make the deferred-disposal tests crawl,
        // and tests must be able to drain the warm-up task (it contends for the
        // transcription slot) before manipulating the slot themselves.
        internal TimeSpan DisposeWaitTimeout { get; set; } = TimeSpan.FromSeconds(5);
        internal Task WarmupTask { get; }
        internal bool IsRecognizerDisposalDeferred
        {
            get { lock (disposalCoordinationLock) { return recognizerDisposalDeferred; } }
        }

        // The slow native load only (warm-up included); lets the dictation watchdog tell a slow
        // first load from a decode that is really stuck.
        private volatile bool isLoadingModel = false;
        private long modelLoadEndedTick;
        public long ModelLoadingUntilTick =>
            isLoadingModel ? Environment.TickCount64 : Interlocked.Read(ref modelLoadEndedTick);

        public bool IsProcessing => isProcessing;
        public event EventHandler<Exception>? TranscriptionError;

        /// <summary>
        /// Starts a new dictation session and returns its id. Implicitly expires every
        /// earlier session: only the newest dictation's result may be consumed.
        /// </summary>
        public long BeginDictationSession() => Interlocked.Increment(ref dictationSessionCounter);

        /// <summary>
        /// Expires all outstanding dictation sessions (stuck-state timeout, shutdown).
        /// Results carrying an expired id must be discarded by the caller.
        /// </summary>
        public void ExpireDictationSessions() => Interlocked.Increment(ref dictationSessionCounter);

        public bool IsDictationSessionCurrent(long sessionId) =>
            Interlocked.Read(ref dictationSessionCounter) == sessionId;

        public TranscriptionService(
            Settings settings,
            ModelResolverService? modelResolver = null,
            ProFeatureService? proFeatureService = null,
            TranslationModelResolverService? translationModelResolver = null)
        {
            this.settings = settings ?? throw new ArgumentNullException(nameof(settings));
            baseDir = AppDomain.CurrentDomain.BaseDirectory;
            this.modelResolver = modelResolver ?? new ModelResolverService(baseDir, proFeatureService);
            this.translationModelResolver = translationModelResolver ??
                new TranslationModelResolverService(baseDir);
            // Same tier check the Settings UI uses to show/hide the Custom Dictionary tab
            // (ProFeatureService.IsProUser reads settings.IsProLicense).
            this.proFeatureService = proFeatureService ?? new ProFeatureService(settings);

            // Background-load the model so the first transcription is fast.
            // Errors here are logged but non-fatal — the first transcribe call will retry.
            // Runs under transcriptionSemaphore: a late-scheduled warm-up must not observe a
            // changed preset and dispose/rebuild the recognizer while a Decode is in flight.
            WarmupTask = Task.Run(async () =>
            {
                bool semaphoreAcquired = false;
                try
                {
                    try
                    {
                        await transcriptionSemaphore.WaitAsync();
                        semaphoreAcquired = true;
                    }
                    catch (ObjectDisposedException)
                    {
                        return; // Disposed during startup — nothing to warm up.
                    }

                    if (isDisposed)
                        return;

                    var translateToEnglish = EffectiveTranslateToEnglish;
                    var modelDir = translateToEnglish
                        ? this.translationModelResolver.ResolveModelPath()
                        : this.modelResolver.ResolveModelPath();
                    EnsureRecognizerLoaded(
                        modelDir,
                        translateToEnglish,
                        settings.TranslationSourceLanguage);
                }
                catch (Exception ex)
                {
                    ErrorLogger.LogError("TranscriptionService.Warmup", ex);
                }
                finally
                {
                    if (semaphoreAcquired)
                    {
                        ReleaseTranscriptionSlot();
                    }
                }
            });
        }

        /// <summary>
        /// Releases the transcription semaphore — or, when Dispose() timed out waiting for
        /// this holder and deferred disposal, frees the native resources instead. The
        /// decision and the release are atomic under disposalCoordinationLock so the
        /// handoff with Dispose() cannot fall through the gap (which would leak the
        /// native recognizer for the process lifetime).
        /// </summary>
        private void ReleaseTranscriptionSlot()
        {
            bool completeDeferredDisposal = false;
            lock (disposalCoordinationLock)
            {
                if (recognizerDisposalDeferred)
                {
                    recognizerDisposalDeferred = false;
                    completeDeferredDisposal = true;
                }
                else
                {
                    try
                    {
                        transcriptionSemaphore.Release();
                    }
                    catch (ObjectDisposedException) { }
                    catch (SemaphoreFullException)
                    {
                        ErrorLogger.LogWarning("Attempted to release semaphore that wasn't acquired");
                    }
                }
            }

            if (completeDeferredDisposal)
            {
                ErrorLogger.LogWarning("Deferred disposal: in-flight decode finished after Dispose - freeing native resources now");
                DisposeNativeResources();
            }
        }

        // Test seams for the deferred-disposal handoff: simulate an in-flight decode
        // holding the semaphore without needing the native model loaded.
        internal void AcquireTranscriptionSlotForTest() => transcriptionSemaphore.Wait();
        internal void ReleaseTranscriptionSlotForTest() => ReleaseTranscriptionSlot();

        private void EnsureRecognizerLoaded(
            string modelDir,
            bool translateToEnglish,
            string translationSourceLanguage)
        {
            lock (recognizerLock)
            {
                // Re-check under the lock: the background warm-up task can race Dispose().
                // Without this, warm-up could assign a fresh recognizer AFTER Dispose ran,
                // leaking the native OfflineRecognizer for the process lifetime.
                if (isDisposed)
                    return;

                TranscriptionPreset? preset = translateToEnglish
                    ? null
                    : settings.TranscriptionPreset;

                if (currentModelDir == modelDir &&
                    currentPreset == preset &&
                    currentTranslationMode == translateToEnglish &&
                    string.Equals(
                        currentTranslationSourceLanguage,
                        translateToEnglish ? translationSourceLanguage : null,
                        StringComparison.OrdinalIgnoreCase) &&
                    recognizer != null)
                    return;

                if (recognizer != null)
                {
                    ErrorLogger.LogMessage(
                        $"Reloading speech recognizer: dir {currentModelDir} -> {modelDir}, " +
                        $"translation {currentTranslationMode} -> {translateToEnglish}, " +
                        $"source {currentTranslationSourceLanguage} -> {translationSourceLanguage}, " +
                        $"preset {currentPreset} -> {preset}");
                    try { recognizer.Dispose(); }
                    catch (Exception ex) { ErrorLogger.LogWarning($"OfflineRecognizer disposal failed during switch: {ex.Message}"); }
                    recognizer = null;
                }

                OfflineRecognizerConfig config;
                if (translateToEnglish)
                {
                    config = CreateCanaryRecognizerConfig(modelDir, translationSourceLanguage);
                    ErrorLogger.LogMessage(
                        $"Loading Canary translation model: dir={modelDir}, " +
                        $"source={translationSourceLanguage}, target=en");
                }
                else
                {
                    var encoder = Path.Combine(modelDir, "encoder.int8.onnx");
                    var decoder = Path.Combine(modelDir, "decoder.int8.onnx");
                    var joiner = Path.Combine(modelDir, "joiner.int8.onnx");
                    var tokens = Path.Combine(modelDir, "tokens.txt");

                    foreach (var f in new[] { encoder, decoder, joiner, tokens })
                    {
                        if (!File.Exists(f))
                            throw new FileNotFoundException($"Parakeet model file missing: {f}");
                    }

                    var presetConfig = TranscriptionPresetConfig.GetPresetConfig(preset!.Value);

                    config = new OfflineRecognizerConfig();
                    config.FeatConfig.SampleRate = 16000;
                    config.FeatConfig.FeatureDim = 80;
                    config.ModelConfig.Tokens = tokens;
                    config.ModelConfig.Transducer.Encoder = encoder;
                    config.ModelConfig.Transducer.Decoder = decoder;
                    config.ModelConfig.Transducer.Joiner = joiner;
                    config.ModelConfig.NumThreads = 4;
                    config.ModelConfig.Provider = "cpu";
                    config.ModelConfig.Debug = 0;
                    config.DecodingMethod = presetConfig.DecodingMethod;
                    config.MaxActivePaths = presetConfig.MaxActivePaths;

                    ErrorLogger.LogMessage($"Loading Parakeet model: dir={modelDir}, decoding={config.DecodingMethod}, beam={config.MaxActivePaths}");
                }

                isLoadingModel = true;
                try
                {
                    recognizer = new OfflineRecognizer(config);
                }
                finally
                {
                    Interlocked.Exchange(ref modelLoadEndedTick, Environment.TickCount64);
                    isLoadingModel = false;
                }
                currentModelDir = modelDir;
                currentPreset = preset;
                currentTranslationMode = translateToEnglish;
                currentTranslationSourceLanguage = translateToEnglish
                    ? translationSourceLanguage
                    : null;
                RecognizerLoadCount++;
                ErrorLogger.LogMessage(translateToEnglish
                    ? "Canary translation model loaded successfully"
                    : "Parakeet model loaded successfully");
            }
        }

        internal static OfflineRecognizerConfig CreateCanaryRecognizerConfig(
            string modelDir,
            string sourceLanguage)
        {
            if (!SupportedTranslationLanguages.Contains(sourceLanguage))
            {
                throw new ArgumentException(
                    $"Unsupported translation source language: {sourceLanguage}. " +
                    "Supported languages are Spanish (es), French (fr), and German (de).",
                    nameof(sourceLanguage));
            }

            // Canary task tokens are lowercase even though validation is intentionally
            // case-insensitive for settings loaded from hand-edited JSON.
            sourceLanguage = sourceLanguage.ToLowerInvariant();

            var encoder = Path.Combine(modelDir, "encoder.int8.onnx");
            var decoder = Path.Combine(modelDir, "decoder.int8.onnx");
            var tokens = Path.Combine(modelDir, "tokens.txt");

            foreach (var file in new[] { encoder, decoder, tokens })
            {
                if (!File.Exists(file))
                    throw new FileNotFoundException($"Canary translation model file missing: {file}");
            }

            var config = new OfflineRecognizerConfig();
            config.FeatConfig.SampleRate = 16000;
            config.FeatConfig.FeatureDim = 80;
            config.ModelConfig.Tokens = tokens;
            config.ModelConfig.Canary.Encoder = encoder;
            config.ModelConfig.Canary.Decoder = decoder;
            config.ModelConfig.Canary.SrcLang = sourceLanguage;
            config.ModelConfig.Canary.TgtLang = "en";
            config.ModelConfig.Canary.UsePnc = 1;
            config.ModelConfig.NumThreads = 4;
            config.ModelConfig.Provider = "cpu";
            config.ModelConfig.Debug = 0;
            config.DecodingMethod = "greedy_search";
            config.MaxActivePaths = 1;
            return config;
        }

        public async Task<string> TranscribeFromMemoryAsync(byte[] audioData)
        {
            ErrorLogger.LogMessage($"TranscriptionService.TranscribeFromMemoryAsync called with {audioData.Length} bytes");

            if (audioData.Length < 100)
            {
                ErrorLogger.LogMessage("TranscribeFromMemoryAsync: Skipping empty audio data");
                return string.Empty;
            }

            using var stream = new MemoryStream(audioData);
            return await TranscribeFromStreamAsync(
                stream,
                translateToEnglish: EffectiveTranslateToEnglish,
                translationSourceLanguage: settings.TranslationSourceLanguage);
        }

        // Backward compatibility overload.
        public async Task<string> TranscribeAsync(string audioFilePath, bool heardSpeech = true)
        {
            if (!ValidateAudioFile(audioFilePath))
                return string.Empty;

            var translateToEnglish = EffectiveTranslateToEnglish;
            var modelDir = translateToEnglish
                ? translationModelResolver.ResolveModelPath()
                : modelResolver.ResolveModelPath();

            using var fileStream = File.OpenRead(audioFilePath);
            return await TranscribeFromStreamAsync(
                fileStream,
                modelDir,
                translateToEnglish,
                settings.TranslationSourceLanguage,
                heardSpeech);
        }

        public async Task<string> TranscribeAsync(string audioFilePath, string modelDir)
        {
            if (!ValidateAudioFile(audioFilePath))
                return string.Empty;

            using var fileStream = File.OpenRead(audioFilePath);
            return await TranscribeFromStreamAsync(
                fileStream,
                modelDir,
                translateToEnglish: false,
                translationSourceLanguage: settings.TranslationSourceLanguage);
        }

        private async Task<string> TranscribeFromStreamAsync(
            Stream audioStream,
            string? modelDir = null,
            bool translateToEnglish = false,
            string translationSourceLanguage = "es",
            bool heardSpeech = true)
        {
            if (isDisposed)
                throw new ObjectDisposedException(nameof(TranscriptionService));

            bool semaphoreAcquired = false;
            CancellationToken cancellationToken;
            lock (ctsLock)
            {
                cancellationToken = transcriptionCts.Token;
            }

            try
            {
                // ConfigureAwait(false) on every await in this method: the finally block's
                // semaphore Release must NOT be a dispatcher continuation, or Dispose()
                // blocking the dispatcher in Wait() deadlocks against it. This method
                // touches no UI state — MainWindow re-marshals results itself.
                await transcriptionSemaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
                semaphoreAcquired = true;
                isProcessing = true;
                var startTime = DateTime.Now;

                var effectiveModelDir = modelDir ?? (translateToEnglish
                    ? translationModelResolver.ResolveModelPath()
                    : modelResolver.ResolveModelPath());
                // Model load/rebuild is seconds of blocking native work (esp. after a preset
                // change forces a rebuild) — keep it off the caller's thread, which is the UI
                // thread via OnAudioFileReady. Still under transcriptionSemaphore, so ordering
                // relative to Decode/Dispose is unchanged.
                await Task.Run(() => EnsureRecognizerLoaded(
                    effectiveModelDir,
                    translateToEnglish,
                    translationSourceLanguage), cancellationToken).ConfigureAwait(false);

                ErrorLogger.LogWarning(translateToEnglish
                    ? $"Canary translation: source={translationSourceLanguage}, target=en, dir={Path.GetFileName(effectiveModelDir)}"
                    : $"Parakeet: dir={Path.GetFileName(effectiveModelDir)}");

                // 120s timeout — generous for long-form on slow CPUs.
                using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
                using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken, timeoutCts.Token);

                // Decode WAV → float[] PCM @ 16kHz. AudioRecorder writes 16kHz/16-bit/mono;
                // ToSampleProvider() handles bit-depth conversion to float.
                // Runs in Task.Run — decoding a long recording is CPU work that would
                // otherwise block the UI thread.
                float[] samples = await Task.Run(() =>
                {
                    using var wavReader = new WaveFileReader(audioStream);
                    if (wavReader.WaveFormat.SampleRate != 16000)
                    {
                        ErrorLogger.LogWarning($"Unexpected sample rate {wavReader.WaveFormat.SampleRate}, speech model expects 16000");
                    }
                    ISampleProvider provider = wavReader.ToSampleProvider();
                    if (wavReader.WaveFormat.Channels > 1)
                    {
                        // AudioRecorder records mono — this branch is defensive for
                        // any external WAVs fed through the legacy TranscribeAsync(filePath) API.
                        provider = new StereoToMonoSampleProvider(provider);
                    }
                    return ReadAllSamples(provider);
                }, linkedCts.Token).ConfigureAwait(false);

                linkedCts.Token.ThrowIfCancellationRequested();

                OfflineRecognizer rec;
                lock (recognizerLock)
                {
                    rec = recognizer ?? throw new InvalidOperationException(
                        translateToEnglish
                            ? "Translation recognizer not loaded"
                            : "Parakeet recognizer not loaded");
                }

                // OfflineRecognizer.Decode is blocking native code — wrap in Task.Run
                // so the UI thread (which calls us via async void OnAudioFileReady) doesn't freeze.
                // NON-CANCELLABLE: the token only prevents the decode from STARTING after the
                // timeout; once Decode is running nothing can interrupt it, so this await holds
                // the semaphore until the native call actually returns (never abandon the task —
                // the recognizer must not be disposed under a live Decode). A result that arrives
                // after the UI gave up is discarded via the dictation session id in MainWindow.
                // Neither model handles long audio well, and both sometimes return nothing for clear
                // speech, so the audio is decoded in short pieces and an empty piece is tried again;
                // cancellation and the timeout also take effect between those.
                string rawResult = await Task.Run(() =>
                {
                    string Decode(float[] audio)
                    {
                        using var sherpaStream = rec.CreateStream();
                        sherpaStream.AcceptWaveform(16000, audio);
                        rec.Decode(sherpaStream);
                        return sherpaStream.Result.Text ?? string.Empty;
                    }

                    return SpeechSplitter.DecodeInPieces(
                        samples, Decode, linkedCts.Token, forTranslation: translateToEnglish, heardSpeech);
                }, linkedCts.Token).ConfigureAwait(false);

                rawResult = rawResult.Trim();

                var finalResult = rawResult;
                if (!string.IsNullOrWhiteSpace(rawResult))
                {
                    try
                    {
                        finalResult = TextPostProcessor.Process(rawResult,
                            enablePunctuation: true,
                            enableCapitalization: true,
                            customDictionary: EffectiveCustomDictionary);

                        if (finalResult != rawResult)
                        {
                            ErrorLogger.LogDebug("Text post-processing applied");
                        }
                    }
                    catch (Exception postProcessEx)
                    {
                        ErrorLogger.LogError("Text post-processing failed, using raw output", postProcessEx);
                        finalResult = rawResult;
                    }
                }

                var totalTime = DateTime.Now - startTime;
                ErrorLogger.LogWarning(
                    $"{(translateToEnglish ? "Translation" : "Transcription")} completed in " +
                    $"{totalTime.TotalMilliseconds:F0}ms, result length: {finalResult.Length} chars");

                isProcessing = false;
                return finalResult;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                isProcessing = false;
                throw new TimeoutException(
                    translateToEnglish
                        ? "Translation timed out after 120 seconds. Try a shorter recording."
                        : "Transcription timed out after 120 seconds. Try speaking less or switching to the Speed preset.");
            }
            catch (OperationCanceledException)
            {
                isProcessing = false;
                throw;
            }
            catch (Exception ex)
            {
                isProcessing = false;
                ErrorLogger.LogError("TranscriptionService.TranscribeAsync", ex);
                throw;
            }
            finally
            {
                if (semaphoreAcquired)
                {
                    ReleaseTranscriptionSlot();
                }
            }
        }

        private static float[] ReadAllSamples(ISampleProvider provider)
        {
            const int chunkSize = 4096;
            var buffer = new float[chunkSize];
            var collected = new List<float>(16000 * 30); // pre-size for ~30s of speech
            int read;
            while ((read = provider.Read(buffer, 0, chunkSize)) > 0)
            {
                for (int i = 0; i < read; i++)
                {
                    collected.Add(buffer[i]);
                }
            }
            return collected.ToArray();
        }

        private bool ValidateAudioFile(string audioFilePath)
        {
            if (isDisposed)
                throw new ObjectDisposedException(nameof(TranscriptionService));

            if (!File.Exists(audioFilePath))
                throw new FileNotFoundException($"Audio file not found: {audioFilePath}");

            var fileInfo = new FileInfo(audioFilePath);
            if (fileInfo.Length < 100)
            {
                ErrorLogger.LogMessage($"TranscribeAsync: Skipping empty audio file - {audioFilePath} ({fileInfo.Length} bytes)");
                return false;
            }

            return true;
        }

        public void CancelTranscription()
        {
            lock (ctsLock)
            {
                transcriptionCts.Cancel();
                transcriptionCts.Dispose();
                transcriptionCts = new CancellationTokenSource();
            }
        }

        public bool ValidateTranscriptionSetup()
        {
            try
            {
                var modelDir = EffectiveTranslateToEnglish
                    ? translationModelResolver.ResolveModelPath()
                    : modelResolver.ResolveModelPath();
                if (string.IsNullOrEmpty(modelDir) || !Directory.Exists(modelDir))
                {
                    TranscriptionError?.Invoke(this, new DirectoryNotFoundException(
                        EffectiveTranslateToEnglish
                            ? "Translation model directory not found"
                            : "Parakeet model directory not found"));
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                TranscriptionError?.Invoke(this, ex);
                return false;
            }
        }

        public string GetEngineVersion()
        {
            try
            {
                var engine = EffectiveTranslateToEnglish
                    ? "Canary 180M Flash Translation"
                    : "Parakeet TDT v3";
                return $"Sherpa-ONNX {typeof(OfflineRecognizer).Assembly.GetName().Version} ({engine})";
            }
            catch
            {
                return "Sherpa-ONNX (version unknown)";
            }
        }

        public void Dispose()
        {
            if (isDisposed)
                return;

            isDisposed = true;

            // Any dictation whose result has not been consumed yet is now stale — a decode
            // finishing during/after shutdown must never be injected.
            ExpireDictationSessions();

            lock (ctsLock)
            {
                try { transcriptionCts.Cancel(); }
                catch (Exception ex) { ErrorLogger.LogDebug($"CancellationTokenSource.Cancel failed: {ex.Message}"); }
            }

            // In-flight transcriptions hold transcriptionSemaphore across the native Decode
            // call (on a captured ref that holds no lock). Wait (bounded) for them to finish
            // so we don't free the recognizer mid-Decode (native use-after-free). Cancel above
            // already ran, so pending waiters exit instead of starting new work. No Release —
            // the semaphore is disposed in DisposeNativeResources.
            bool decodeSlotAcquired = false;
            try
            {
                decodeSlotAcquired = transcriptionSemaphore.Wait(DisposeWaitTimeout);
            }
            catch (Exception ex)
            {
                ErrorLogger.LogDebug($"Dispose: semaphore wait failed: {ex.Message}");
            }

            if (!decodeSlotAcquired)
            {
                lock (disposalCoordinationLock)
                {
                    // Retry under the lock: ReleaseTranscriptionSlot releases under this same
                    // lock, so a decode that finished between the timed wait above and here
                    // cannot slip past — either we acquire now, or the deferral flag is
                    // guaranteed to be seen by the holder's release.
                    try { decodeSlotAcquired = transcriptionSemaphore.Wait(TimeSpan.Zero); }
                    catch (Exception ex) { ErrorLogger.LogDebug($"Dispose: semaphore retry failed: {ex.Message}"); }

                    if (!decodeSlotAcquired)
                    {
                        recognizerDisposalDeferred = true;
                    }
                }
            }

            if (!decodeSlotAcquired)
            {
                // NATIVE SAFETY: never dispose OfflineRecognizer while Decode may still be
                // running on it — that is a native use-after-free (hard crash, no managed
                // exception). The in-flight holder frees everything in ReleaseTranscriptionSlot
                // when its decode completes; isDisposed already blocks new transcriptions.
                ErrorLogger.LogWarning("Dispose: decode still in flight after bounded wait - deferring native disposal until it completes");
                return;
            }

            DisposeNativeResources();
        }

        private void DisposeNativeResources()
        {
            lock (recognizerLock)
            {
                try { recognizer?.Dispose(); }
                catch (Exception ex) { ErrorLogger.LogWarning($"OfflineRecognizer dispose failed: {ex.Message}"); }
                recognizer = null;
                currentModelDir = null;
                currentPreset = null;
                currentTranslationMode = null;
                currentTranslationSourceLanguage = null;
            }

            try { transcriptionSemaphore?.Dispose(); }
            catch (Exception ex) { ErrorLogger.LogDebug($"transcriptionSemaphore dispose failed: {ex.Message}"); }
            try { transcriptionCts?.Dispose(); }
            catch (Exception ex) { ErrorLogger.LogDebug($"transcriptionCts dispose failed: {ex.Message}"); }
        }
    }
}
