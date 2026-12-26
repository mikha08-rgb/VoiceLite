using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using VoiceLite.Models;
using VoiceLite.Services;
using Xunit;

namespace VoiceLite.Tests.Services
{
    /// <summary>
    /// The dictation state machine, driven through fakes: every transition the hotkey,
    /// Esc, the hot-mic limit and the transcription watchdog can cause.
    /// </summary>
    public partial class DictationControllerTests : IDisposable
    {
        private sealed class FakeRecorder : IDictationRecorder
        {
            public bool IsRecording { get; private set; }
            public string? ActiveDeviceName { get; set; } = "Fake Mic";
            public double LastPeakPercent { get; set; } = 50;
            public bool HeardSpeech { get; set; } = true;
            public bool FailToStart { get; set; }
            public bool EmitAudioOnStop { get; set; } = true;
            public Exception? ErrorOnStop { get; set; }
            public bool StopProducesNothing { get; set; }
            public int StartCalls;
            public int StopCalls;
            public readonly List<string> EmittedFiles = new();

            public event EventHandler<string>? AudioFileReady;
            public event EventHandler<Exception>? RecordingError;
            public bool DeviceStopped { get; private set; }
            public event EventHandler? DeviceLost;

            /// <summary>AudioRecorder when the microphone dies: still IsRecording, audio kept for StopRecording.</summary>
            public void SimulateDeviceLoss()
            {
                DeviceStopped = true;
                RaiseDeviceLost();
            }

            public void RaiseDeviceLost() => DeviceLost?.Invoke(this, EventArgs.Empty);

            public void StartRecording()
            {
                StartCalls++;
                DeviceStopped = false;
                if (FailToStart) throw new InvalidOperationException("no device");
                IsRecording = true;
            }

            /// <summary>AudioRecorder.OnDataAvailable's write-failure branch: isRecording=false, no event.</summary>
            public void SimulateSilentCaptureFailure() => IsRecording = false;

            public void StopRecording()
            {
                StopCalls++;
                if (!IsRecording) return; // same early return as AudioRecorder.StopRecording
                IsRecording = false;
                DeviceStopped = false;
                if (StopProducesNothing) return; // device died mid-recording: writer already gone, nothing raised
                if (ErrorOnStop != null)
                {
                    RecordingError?.Invoke(this, ErrorOnStop);
                    return;
                }
                if (EmitAudioOnStop)
                {
                    var path = Path.Combine(Path.GetTempPath(), $"dictation-test-{Guid.NewGuid():N}.wav");
                    File.WriteAllBytes(path, new byte[4]);
                    EmittedFiles.Add(path);
                    AudioFileReady?.Invoke(this, path); // synchronous, exactly like AudioRecorder
                }
            }
        }

        private sealed class FakeTranscriber : IDictationTranscriber
        {
            private long counter;
            public bool EffectiveTranslateToEnglish { get; set; }
            public Func<long> ModelLoadingUntil { get; set; } = () => 0;
            public long ModelLoadingUntilTick => ModelLoadingUntil();
            public Func<string, Task<string>> Transcribe { get; set; } = _ => Task.FromResult("hello world");
            public long BeginDictationSession() => Interlocked.Increment(ref counter);
            public void ExpireDictationSessions() => Interlocked.Increment(ref counter);
            public bool IsDictationSessionCurrent(long sessionId) => Interlocked.Read(ref counter) == sessionId;
            public bool? ToldHeardSpeech;
            public Task<string> TranscribeAsync(string audioFilePath, bool heardSpeech)
            {
                ToldHeardSpeech = heardSpeech;
                return Transcribe(audioFilePath);
            }
        }

        private readonly FakeRecorder recorder = new();
        private readonly FakeTranscriber transcriber = new();
        private readonly Settings settings = new() { Mode = RecordMode.PushToTalk };
        private readonly List<DictationEvent> events = new();
        private DictationController? controller;

        private DictationController Create(TimeSpan? autoStop = null, TimeSpan? stuck = null,
            TimeSpan? maxModelLoad = null, Func<IntPtr>? captureTarget = null)
        {
            controller = new DictationController(recorder, transcriber, () => settings,
                autoStopAfter: autoStop, stuckAfter: stuck,
                captureTargetWindow: captureTarget, maxModelLoad: maxModelLoad);
            controller.Notice += (_, e) => { lock (events) events.Add(e); };
            return controller;
        }

        private List<DictationEventKind> Kinds { get { lock (events) return events.Select(e => e.Kind).ToList(); } }
        private DictationEvent? Find(DictationEventKind kind) { lock (events) return events.FirstOrDefault(e => e.Kind == kind); }

        private static async Task WaitFor(Func<bool> condition, int timeoutMs = 3000)
        {
            var sw = Stopwatch.StartNew();
            while (!condition() && sw.ElapsedMilliseconds < timeoutMs) await Task.Delay(10);
        }

        private Task WaitForKind(DictationEventKind kind) => WaitFor(() => Kinds.Contains(kind));

        public void Dispose()
        {
            controller?.Dispose();
            foreach (var f in recorder.EmittedFiles) { try { File.Delete(f); } catch { } }
        }

        [Fact]
        public async Task PushToTalk_PressStartsReleaseStopsAndTranscribes()
        {
            var c = Create();

            c.HotkeyPressed();
            recorder.IsRecording.Should().BeTrue();
            c.State.Should().Be(DictationState.Recording);

            c.HotkeyReleased();
            await WaitForKind(DictationEventKind.TranscriptionCompleted);

            Kinds.Should().Equal(
                DictationEventKind.RecordingStarted,
                DictationEventKind.RecordingStopped,
                DictationEventKind.TranscriptionCompleted);
            Find(DictationEventKind.TranscriptionCompleted)!.Text.Should().Be("hello world");
            await WaitFor(() => c.State == DictationState.Idle);
            c.State.Should().Be(DictationState.Idle);
            File.Exists(recorder.EmittedFiles.Single()).Should().BeFalse("temp audio is deleted after transcription");
        }

        [Fact]
        public void Toggle_SecondPressStops_ReleaseIsIgnored()
        {
            settings.Mode = RecordMode.Toggle;
            var c = Create();

            c.HotkeyPressed();
            c.HotkeyReleased();
            recorder.IsRecording.Should().BeTrue("toggle mode ignores key release");

            Thread.Sleep(300); // past the hotkey debounce
            c.HotkeyPressed();
            recorder.IsRecording.Should().BeFalse();
            recorder.StopCalls.Should().Be(1);
            Kinds.Should().Contain(DictationEventKind.RecordingStopped);
        }

        [Fact]
        public void ModeSwitchedToPushToTalkMidRecording_ReleaseIsIgnored()
        {
            // Characterization of the isHotkeyMode guard in HotkeyReleased - it pins current
            // behaviour, it is not a product requirement. Reachable via Settings > Apply during
            // a toggle-mode recording (the controller reads Mode live).
            settings.Mode = RecordMode.Toggle;
            var c = Create();

            c.HotkeyPressed();
            settings.Mode = RecordMode.PushToTalk;
            c.HotkeyReleased();

            recorder.IsRecording.Should().BeTrue();
            recorder.StopCalls.Should().Be(0);
        }

        [Fact]
        public void Debounce_IgnoresASecondPressWithin250ms()
        {
            settings.Mode = RecordMode.Toggle;
            var c = Create();

            c.HotkeyPressed();
            c.HotkeyPressed();

            recorder.IsRecording.Should().BeTrue();
            recorder.StopCalls.Should().Be(0);
        }

        [Fact]
        public void Debounce_CountsMillisecondsOnTheControllersOwnClock()
        {
            // It used DateTime.UtcNow: when Windows set the clock back (time sync), every press was
            // ignored until the wall clock had caught up, so a toggle recording could not be stopped.
            settings.Mode = RecordMode.Toggle;
            var c = Create();
            long now = 0; // right after boot: the very first press must count
            c.Clock = () => now;

            c.HotkeyPressed();
            recorder.IsRecording.Should().BeTrue();

            now += 249;
            c.HotkeyPressed();
            recorder.StopCalls.Should().Be(0, "still inside the debounce");

            now += 1;
            c.HotkeyPressed();
            recorder.StopCalls.Should().Be(1, "250 ms after the first press");
        }

        [Fact]
        public void Debounce_DefaultClock_IsTheMonotonicOne()
        {
            var c = Create();
            long before = Environment.TickCount64;
            long read = c.Clock();
            read.Should().BeInRange(before, Environment.TickCount64);
        }

        [Fact]
        public async Task PressWhileTranscribing_IsRefusedWithBusy()
        {
            var tcs = new TaskCompletionSource<string>();
            transcriber.Transcribe = _ => tcs.Task;
            var c = Create();

            c.HotkeyPressed();
            c.HotkeyReleased();
            c.State.Should().Be(DictationState.Transcribing);

            Thread.Sleep(300);
            c.HotkeyPressed();
            Kinds.Should().Contain(DictationEventKind.Busy);
            recorder.StartCalls.Should().Be(1);

            tcs.SetResult("done");
            await WaitFor(() => c.State == DictationState.Idle);
            c.State.Should().Be(DictationState.Idle);
        }

        [Fact]
        public void Cancel_DiscardsTheAudioWithoutTranscribing()
        {
            var c = Create();

            c.HotkeyPressed();
            c.Cancel();

            Kinds.Should().Equal(DictationEventKind.RecordingStarted, DictationEventKind.RecordingCancelled);
            File.Exists(recorder.EmittedFiles.Single()).Should().BeFalse("cancelled audio is deleted, never transcribed");
            c.State.Should().Be(DictationState.Idle);
        }

        [Fact]
        public async Task EmptyTranscription_ReportsNoSpeechWithMicDiagnosis()
        {
            transcriber.Transcribe = _ => Task.FromResult("   ");
            recorder.LastPeakPercent = 0.2;
            var c = Create();

            c.HotkeyPressed();
            c.HotkeyReleased();
            await WaitForKind(DictationEventKind.NoSpeech);

            var ev = Find(DictationEventKind.NoSpeech)!;
            ev.MicName.Should().Be("Fake Mic");
            ev.MicSilent.Should().BeTrue();
            Kinds.Should().NotContain(DictationEventKind.TranscriptionCompleted);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Transcriber_IsToldWhetherAnyoneSpoke(bool heardSpeech)
        {
            recorder.HeardSpeech = heardSpeech;
            var c = Create();

            c.HotkeyPressed();
            c.HotkeyReleased();
            await WaitForKind(DictationEventKind.TranscriptionCompleted);

            transcriber.ToldHeardSpeech.Should().Be(heardSpeech);
        }

        [Fact]
        public async Task HotMicLimit_StopsAToggleRecordingByItself()
        {
            settings.Mode = RecordMode.Toggle;
            var c = Create(autoStop: TimeSpan.FromMilliseconds(50));

            c.HotkeyPressed();
            await WaitForKind(DictationEventKind.AutoStopped);

            recorder.IsRecording.Should().BeFalse();
            Kinds.Should().ContainInOrder(DictationEventKind.RecordingStopped, DictationEventKind.AutoStopped);
            await WaitForKind(DictationEventKind.TranscriptionCompleted);
            Kinds.Should().Contain(DictationEventKind.TranscriptionCompleted, "the captured audio is still transcribed");
        }

        [Fact]
        public async Task HotMicLimit_AlsoStopsPushToTalk_AndTheLaterReleaseDoesNothing()
        {
            // Past about 400 s the recognizer throws and the whole recording is lost.
            var c = Create(autoStop: TimeSpan.FromMilliseconds(50));

            c.HotkeyPressed();
            await WaitForKind(DictationEventKind.AutoStopped);
            await WaitForKind(DictationEventKind.TranscriptionCompleted);
            await WaitFor(() => c.State == DictationState.Idle);
            recorder.IsRecording.Should().BeFalse();
            var before = Kinds;

            c.HotkeyReleased(); // the key was held all along

            Kinds.Should().Equal(before, "the release belongs to a recording that is already over");
            recorder.StartCalls.Should().Be(1);
            recorder.StopCalls.Should().Be(1);
            c.State.Should().Be(DictationState.Idle);

            await Task.Delay(300); // past the hotkey debounce
            c.HotkeyPressed();
            recorder.IsRecording.Should().BeTrue("the next press starts normally");
            c.HotkeyReleased();
            recorder.IsRecording.Should().BeFalse("and its own release ends it");
            recorder.StopCalls.Should().Be(2);
        }

        [Fact]
        public async Task HotMicLimit_ReleaseWhileTheStoppedRecordingIsTranscribing_ChangesNothing()
        {
            var tcs = new TaskCompletionSource<string>();
            transcriber.Transcribe = _ => tcs.Task;
            var c = Create(autoStop: TimeSpan.FromMilliseconds(50));

            c.HotkeyPressed();
            await WaitForKind(DictationEventKind.AutoStopped);
            c.HotkeyReleased();

            c.State.Should().Be(DictationState.Transcribing);
            recorder.StopCalls.Should().Be(1);
            tcs.SetResult("five minutes of text");
            await WaitForKind(DictationEventKind.TranscriptionCompleted);
            Find(DictationEventKind.TranscriptionCompleted)!.Text.Should().Be("five minutes of text");
        }

        [Fact]
        public async Task HotMicLimit_OfAFinishedPushToTalkRecording_DoesNotStopTheNextOne()
        {
            var c = Create(autoStop: TimeSpan.FromMilliseconds(600));

            c.HotkeyPressed();
            c.HotkeyReleased();
            await WaitFor(() => c.State == DictationState.Idle);
            await Task.Delay(400);
            c.HotkeyPressed();
            await Task.Delay(350); // the first recording's limit has passed, the second one's has not

            recorder.IsRecording.Should().BeTrue();
            Kinds.Should().NotContain(DictationEventKind.AutoStopped);
        }

        [Fact]
        public async Task TargetWindow_IsTheOneInFrontWhenTheRecordingStopped()
        {
            var front = new IntPtr(1);
            var tcs = new TaskCompletionSource<string>();
            transcriber.Transcribe = _ => tcs.Task;
            var c = Create(captureTarget: () => front);

            c.HotkeyPressed();
            front = new IntPtr(2);
            c.HotkeyReleased();
            front = new IntPtr(3); // the user moves on while the text is being made
            tcs.SetResult("text");
            await WaitForKind(DictationEventKind.TranscriptionCompleted);

            Find(DictationEventKind.TranscriptionCompleted)!.TargetWindow.Should().Be(new IntPtr(2));
        }

        [Fact]
        public async Task Watchdog_SaysWhatHappened()
        {
            transcriber.Transcribe = _ => new TaskCompletionSource<string>().Task;
            var c = Create(stuck: TimeSpan.FromMilliseconds(50));

            c.HotkeyPressed();
            c.HotkeyReleased();
            await WaitForKind(DictationEventKind.StuckRecovered);

            Find(DictationEventKind.StuckRecovered)!.Message.Should().Be("Took too long, nothing was typed - please try again",
                "a hung model load ends here too, so it must not blame the length of the recording");
        }

        [Fact]
        public async Task Watchdog_WaitsForAModelLoad_ThenGivesTheDecodeItsFullTime()
        {
            var loading = true;
            long loadEnded = 0;
            transcriber.ModelLoadingUntil = () => loading ? Environment.TickCount64 : loadEnded;
            transcriber.Transcribe = _ => new TaskCompletionSource<string>().Task;
            var c = Create(stuck: TimeSpan.FromMilliseconds(400));

            c.HotkeyPressed();
            c.HotkeyReleased();
            await Task.Delay(1000);
            Kinds.Should().NotContain(DictationEventKind.StuckRecovered, "the model is still loading");
            c.State.Should().Be(DictationState.Transcribing);

            loadEnded = Environment.TickCount64;
            loading = false;
            await WaitForKind(DictationEventKind.StuckRecovered);

            Kinds.Should().Contain(DictationEventKind.StuckRecovered, "a decode that hangs after the load is still caught");
            (Environment.TickCount64 - loadEnded).Should().BeGreaterThanOrEqualTo(380);
        }

        [Fact]
        public async Task Watchdog_StillEndsAModelLoadThatHangs()
        {
            transcriber.ModelLoadingUntil = () => Environment.TickCount64;
            transcriber.Transcribe = _ => new TaskCompletionSource<string>().Task;
            var c = Create(stuck: TimeSpan.FromMilliseconds(50), maxModelLoad: TimeSpan.FromMilliseconds(200));

            c.HotkeyPressed();
            c.HotkeyReleased();
            await WaitForKind(DictationEventKind.StuckRecovered);

            c.State.Should().Be(DictationState.Idle);
        }

        [Fact]
        public async Task Watchdog_ResetsStateAndDiscardsTheLateResult()
        {
            var tcs = new TaskCompletionSource<string>();
            transcriber.Transcribe = _ => tcs.Task;
            var c = Create(stuck: TimeSpan.FromMilliseconds(50));

            c.HotkeyPressed();
            c.HotkeyReleased();
            await WaitForKind(DictationEventKind.StuckRecovered);
            c.IsTranscribing.Should().BeFalse();
            c.State.Should().Be(DictationState.Idle);

            tcs.SetResult("late text that must never be typed");
            await Task.Delay(100);
            Kinds.Should().NotContain(DictationEventKind.TranscriptionCompleted);

            Thread.Sleep(300); // past the hotkey debounce
            c.HotkeyPressed();
            recorder.StartCalls.Should().Be(2, "a new dictation can start after recovery");
        }

        [Fact]
        public void TooShortRecording_IsReportedAsTooShortNotAsFailure()
        {
            recorder.EmitAudioOnStop = false;
            recorder.ErrorOnStop = new InvalidOperationException("Recording too short (120ms)");
            var c = Create();

            c.HotkeyPressed();
            c.HotkeyReleased();

            Kinds.Should().Contain(DictationEventKind.RecordingTooShort);
            Kinds.Should().NotContain(DictationEventKind.RecordingFailed);
            c.State.Should().Be(DictationState.Idle);
        }

        [Fact]
        public void TooShortAfterCancel_IsSuppressed()
        {
            recorder.EmitAudioOnStop = false;
            recorder.ErrorOnStop = new InvalidOperationException("Recording too short (120ms)");
            var c = Create();

            c.HotkeyPressed();
            c.Cancel();

            Kinds.Should().Equal(DictationEventKind.RecordingStarted, DictationEventKind.RecordingCancelled);
        }

        [Fact]
        public void SaveFailure_IsReportedAsRecordingFailed()
        {
            recorder.EmitAudioOnStop = false;
            recorder.ErrorOnStop = new IOException("disk full");
            var c = Create();

            c.HotkeyPressed();
            c.HotkeyReleased();

            Find(DictationEventKind.RecordingFailed)!.Message.Should().Contain("not saved");
        }

        [Theory]
        [InlineData(false, "Transcription error")]
        [InlineData(true, "Translation error")]
        public async Task TranscriberException_IsReportedAsGenericError(bool translating, string expected)
        {
            transcriber.EffectiveTranslateToEnglish = translating;
            transcriber.Transcribe = _ => Task.FromException<string>(new InvalidOperationException("boom"));
            var c = Create();

            c.HotkeyPressed();
            c.HotkeyReleased();
            await WaitForKind(DictationEventKind.TranscriptionFailed);

            Find(DictationEventKind.TranscriptionFailed)!.Message.Should().Be(expected);
            await WaitFor(() => c.State == DictationState.Idle);
            c.State.Should().Be(DictationState.Idle);
        }

        public static TheoryData<Exception, bool, string> ExplainedFailures => new()
        {
            // The real text of ModelResolverService: several paragraphs with paths.
            { new FileNotFoundException("Parakeet model not found.\n\nExpected one of:\n  C:\\Users\\someone\\AppData\n\nExit VoiceLite from the tray icon"),
                false, "Speech model missing - exit VoiceLite and start it again" },
            { new FileNotFoundException("The English translation model is not installed. Open Settings"),
                true, "Translation model missing - install it in Settings" },
            { new TimeoutException("Transcription timed out after 120 seconds. Try speaking less or switching to the Speed preset."),
                false, "Took too long, nothing was typed - try a shorter recording" },
            { new FileNotFoundException("Audio file not found: C:\\temp\\x.wav"), false, "Transcription error" },
        };

        [Theory]
        [MemberData(nameof(ExplainedFailures))]
        public async Task KnownFailures_GetAShortPlainMessage_ForTheStatusLine(Exception failure, bool translating, string expected)
        {
            transcriber.EffectiveTranslateToEnglish = translating;
            transcriber.Transcribe = _ => Task.FromException<string>(failure);
            var c = Create();

            c.HotkeyPressed();
            c.HotkeyReleased();
            await WaitForKind(DictationEventKind.TranscriptionFailed);

            Find(DictationEventKind.TranscriptionFailed)!.Message.Should().Be(expected);
            expected.Length.Should().BeLessThan(65);
        }

        [Fact]
        public void RecorderFailsToStart_RollsBackAndCanRetry()
        {
            recorder.FailToStart = true;
            var c = Create();

            c.HotkeyPressed();
            Kinds.Should().Equal(DictationEventKind.RecordingStarted, DictationEventKind.RecordingFailed);
            c.State.Should().Be(DictationState.Idle);

            recorder.FailToStart = false;
            Thread.Sleep(300); // past the hotkey debounce
            c.HotkeyPressed();
            recorder.IsRecording.Should().BeTrue();
        }

        [Fact]
        public void Dispose_DetachesFromTheRecorder()
        {
            var c = Create();
            c.HotkeyPressed();
            c.Dispose();

            recorder.StopRecording(); // raises AudioFileReady into a disposed controller
            Kinds.Should().NotContain(DictationEventKind.RecordingStopped);
            Kinds.Should().NotContain(DictationEventKind.TranscriptionCompleted);
        }
    }
}
