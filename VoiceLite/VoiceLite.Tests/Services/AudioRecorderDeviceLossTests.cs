using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using NAudio.Wave;
using VoiceLite.Models;
using VoiceLite.Services;
using Xunit;

namespace VoiceLite.Tests.Services
{
    /// <summary>
    /// AudioRecorder when the microphone dies mid-recording. Runs on a fake wave source and its own
    /// temp folder: no real microphone is opened, so these also run on the build machines.
    /// </summary>
    public sealed class AudioRecorderDeviceLossTests : IDisposable
    {
        private sealed class FakeWaveIn : IWaveIn
        {
            public WaveFormat WaveFormat { get; set; } = new(16000, 16, 1);
            public event EventHandler<WaveInEventArgs>? DataAvailable;
            public event EventHandler<StoppedEventArgs>? RecordingStopped;
            public bool Disposed;

            public void StartRecording() { }
            public void StopRecording() { }
            public void Dispose() => Disposed = true;

            /// <summary>Capture buffers of 480 samples (30 ms), like the real device.</summary>
            public void Speak(int buffers)
            {
                for (int b = 0; b < buffers; b++)
                {
                    var pcm = new byte[960];
                    for (int i = 0; i < 480; i++)
                        BitConverter.TryWriteBytes(pcm.AsSpan(i * 2), (short)(8000 * Math.Sin(i * 0.2)));
                    DataAvailable?.Invoke(this, new WaveInEventArgs(pcm, pcm.Length));
                }
            }

            /// <summary>What NAudio does when the device goes away: one RecordingStopped with the error.</summary>
            public void Die() => QueueDeath()();

            /// <summary>NAudio posts the event with the handlers it had at that moment; it can arrive after they were detached.</summary>
            public Action QueueDeath()
            {
                var handler = RecordingStopped;
                return () => handler?.Invoke(this, new StoppedEventArgs(new InvalidOperationException("NoDriver calling waveInAddBuffer")));
            }
        }

        private readonly string dir = Path.Combine(Path.GetTempPath(), $"voicelite-recorder-test-{Guid.NewGuid():N}");
        private readonly List<FakeWaveIn> devices = new();
        private readonly List<string> files = new();
        private readonly List<byte[]> data = new();
        private readonly List<Exception> errors = new();
        private readonly AudioRecorder recorder;

        public AudioRecorderDeviceLossTests()
        {
            recorder = new AudioRecorder(dir)
            {
                ListDevices = () => new List<AudioDevice> { new() { Index = 0, Name = "Fake Mic" } },
                CreateWaveIn = _ => { devices.Add(new FakeWaveIn()); return devices[^1]; },
            };
            recorder.AudioFileReady += (_, path) => files.Add(path);
            recorder.AudioDataReady += (_, wav) => data.Add(wav);
            recorder.RecordingError += (_, ex) => errors.Add(ex);
        }

        public void Dispose()
        {
            recorder.Dispose();
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }

        private static long PcmBytes(byte[] wav)
        {
            using var reader = new WaveFileReader(new MemoryStream(wav));
            return reader.Length;
        }

        [Fact]
        public void DeviceDies_TheCapturedAudioIsSavedByTheStop_AsACompleteWav()
        {
            recorder.StartRecording();
            devices[0].Speak(100);
            devices[0].Die();
            recorder.DeviceStopped.Should().BeTrue();
            recorder.StopRecording();

            errors.Should().BeEmpty();
            PcmBytes(data.Should().ContainSingle().Which).Should().Be(100 * 960, "the WAV header must cover all of the audio");
            using (var saved = new WaveFileReader(files.Should().ContainSingle().Which))
                saved.Length.Should().BeGreaterThan(0);
            devices[0].Disposed.Should().BeTrue();
            recorder.IsRecording.Should().BeFalse();
            recorder.DeviceStopped.Should().BeFalse();
        }

        [Fact]
        public void DeviceDies_IsReportedAtOnce_OutsideTheCaptureLock()
        {
            var lockObject = typeof(AudioRecorder).GetField("lockObject", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(recorder)!;
            int lost = 0;
            bool underLock = false;
            recorder.DeviceLost += (_, _) => { lost++; underLock |= Monitor.IsEntered(lockObject); };

            recorder.StartRecording();
            devices[0].Speak(10);
            devices[0].Die();

            lost.Should().Be(1);
            underLock.Should().BeFalse("the handler takes the controller's lock, which is always taken before this one");
        }

        [Fact]
        public void DeviceDies_StoppingTwice_SavesOnce()
        {
            recorder.StartRecording();
            devices[0].Speak(10);
            var late = devices[0].QueueDeath();
            devices[0].Die();
            recorder.StopRecording();
            recorder.StopRecording();
            late();

            files.Should().ContainSingle();
            errors.Should().BeEmpty();
        }

        [Fact]
        public void LateStoppedEvent_OfAnEarlierSession_DoesNotTouchTheNextRecording()
        {
            int lost = 0;
            recorder.DeviceLost += (_, _) => lost++;
            recorder.StartRecording();
            devices[0].Speak(10);
            var late = devices[0].QueueDeath();
            recorder.StopRecording();

            recorder.StartRecording();
            devices[1].Speak(20);
            late();
            devices[1].Speak(20);

            lost.Should().Be(0);
            recorder.IsRecording.Should().BeTrue();
            recorder.DeviceStopped.Should().BeFalse();
            devices[1].Disposed.Should().BeFalse();
            recorder.StopRecording();
            PcmBytes(data[^1]).Should().Be(40 * 960);
        }

        [Fact]
        public void DeviceDies_TheNextRecordingWorksNormally()
        {
            recorder.StartRecording();
            devices[0].Speak(10);
            devices[0].Die();
            recorder.StopRecording();

            recorder.StartRecording();
            recorder.DeviceStopped.Should().BeFalse();
            devices[1].Speak(5);
            recorder.StopRecording();

            PcmBytes(data[^1]).Should().Be(5 * 960, "nothing from the first recording may leak in");
            files.Should().HaveCount(2);
        }

        [Fact]
        public void DeviceDies_BeforeAnyAudio_IsReportedAsAnError()
        {
            recorder.StartRecording();
            devices[0].Die();
            recorder.StopRecording();

            files.Should().BeEmpty();
            errors.Should().ContainSingle();
        }

        [Fact]
        public void NoMicrophone_StillRefusesToStart()
        {
            recorder.ListDevices = () => new List<AudioDevice>();
            var start = () => recorder.StartRecording();
            start.Should().Throw<InvalidOperationException>().WithMessage("No microphone detected*");
            devices.Should().BeEmpty();
        }

        [Fact]
        public void HeardSpeech_IsFalseOnlyWhenTheDetectorRanAndFoundNobody()
        {
            using var vad = new VoiceLite.Services.Audio.SileroVadService(
                Path.Combine(AppContext.BaseDirectory, "whisper", "silero_vad_v5.onnx"));
            recorder.SetVadService(vad, new Settings { EnableVAD = true });
            recorder.StartRecording();
            devices[0].Speak(100); // a steady tone: loud, but no voice
            recorder.StopRecording();
            recorder.HeardSpeech.Should().BeFalse();

            recorder.SetVadService(vad, new Settings { EnableVAD = false });
            recorder.StartRecording();
            devices[1].Speak(100);
            recorder.StopRecording();
            recorder.HeardSpeech.Should().BeTrue("without the detector nobody knows");
        }

        [Fact]
        public void HearsSoftSpeech_FindsAVoiceTheDetectorMissesAtItsOwnLevel()
        {
            using var vad = new VoiceLite.Services.Audio.SileroVadService(
                Path.Combine(AppContext.BaseDirectory, "whisper", "silero_vad_v5.onnx"));
            var speech = vad.ExtractSamples(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "hello_world.wav")));
            var peak = speech.Max(Math.Abs);
            var soft = vad.EncodeWav(speech.Select(s => s * 0.0005f / peak).ToArray());

            vad.ProcessAudio(soft, 0.35f).Should().BeSameAs(soft, "this voice must be too soft for the detector, or the test proves nothing");
            vad.HearsSoftSpeech(soft).Should().BeTrue();
            vad.HearsSoftSpeech(vad.EncodeWav(new float[16000])).Should().BeFalse("silence is nobody");
        }

        private sealed class FakeTranscriber : IDictationTranscriber
        {
            public long AudioBytes;
            public bool EffectiveTranslateToEnglish => false;
            public long ModelLoadingUntilTick => 0;
            public long BeginDictationSession() => 1;
            public void ExpireDictationSessions() { }
            public bool IsDictationSessionCurrent(long sessionId) => true;
            public Task<string> TranscribeAsync(string audioFilePath, bool heardSpeech)
            {
                using var reader = new WaveFileReader(audioFilePath);
                AudioBytes = reader.Length;
                return Task.FromResult("what was said");
            }
        }

        [Fact]
        public async Task DeviceDies_OnTheCaptureThread_TheControllerTranscribesWithoutAStopPress()
        {
            // The real recorder and the real controller, with the event on another thread.
            var transcriber = new FakeTranscriber();
            var events = new List<DictationEvent>();
            using var controller = new DictationController(recorder, transcriber, () => new Settings { Mode = RecordMode.Toggle });
            controller.Notice += (_, e) => { lock (events) events.Add(e); };

            controller.HotkeyPressed();
            devices[0].Speak(100);
            await Task.Run(devices[0].Die).WaitAsync(TimeSpan.FromSeconds(20)); // a deadlock fails here

            lock (events)
            {
                events.Select(e => e.Kind).Should().Equal(
                    DictationEventKind.RecordingStarted,
                    DictationEventKind.RecordingStopped,
                    DictationEventKind.TranscriptionCompleted,
                    DictationEventKind.MicrophoneLost);
                events[2].Text.Should().Be("what was said");
            }
            transcriber.AudioBytes.Should().BeGreaterThan(0);
            controller.State.Should().Be(DictationState.Idle);
        }
    }
}
