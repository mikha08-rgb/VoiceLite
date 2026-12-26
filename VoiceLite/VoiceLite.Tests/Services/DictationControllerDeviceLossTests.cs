using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using VoiceLite.Models;
using VoiceLite.Services;
using Xunit;

namespace VoiceLite.Tests.Services
{
    /// <summary>
    /// The microphone dies mid-recording (unplugged, driver reset). The recording ends at once, what
    /// was captured is transcribed, and the user is told - not only when they press stop.
    /// </summary>
    public partial class DictationControllerTests
    {
        [Theory]
        [InlineData(RecordMode.Toggle)]
        [InlineData(RecordMode.PushToTalk)]
        public async Task DeviceLost_EndsTheRecordingAtOnce_AndTranscribesWhatWasCaptured(RecordMode mode)
        {
            settings.Mode = mode;
            var c = Create();

            c.HotkeyPressed();
            recorder.SimulateDeviceLoss(); // no second press, no release
            await WaitForKind(DictationEventKind.TranscriptionCompleted);
            await WaitForKind(DictationEventKind.MicrophoneLost);

            recorder.StopCalls.Should().Be(1);
            Kinds.Should().ContainInOrder(DictationEventKind.RecordingStopped, DictationEventKind.MicrophoneLost);
            Kinds.Should().NotContain(DictationEventKind.RecordingFailed);
            Find(DictationEventKind.MicrophoneLost)!.Message.Should().Be("The microphone stopped working. Transcribing what was captured.");
            await WaitFor(() => c.State == DictationState.Idle);

            c.HotkeyReleased(); // the push-to-talk key was held all along
            recorder.StopCalls.Should().Be(1);
            c.State.Should().Be(DictationState.Idle);
        }

        [Fact]
        public void DeviceLost_BeforeAnyAudio_SaysTheMicrophoneStopped_NotThatTheUserWasTooShort()
        {
            recorder.EmitAudioOnStop = false;
            recorder.ErrorOnStop = new InvalidOperationException("Recording too short - no audio was captured.");
            var c = Create();

            c.HotkeyPressed();
            recorder.SimulateDeviceLoss();

            Kinds.Should().Equal(
                DictationEventKind.RecordingStarted,
                DictationEventKind.RecordingStopped,
                DictationEventKind.RecordingFailed,
                DictationEventKind.MicrophoneLost);
            Find(DictationEventKind.RecordingFailed)!.Message.Should().Be("Microphone stopped working - nothing was saved");
            Find(DictationEventKind.MicrophoneLost)!.Message.Should().Be("Microphone stopped working - nothing was saved");
            c.State.Should().Be(DictationState.Idle);
        }

        [Fact]
        public void DeviceLost_HandledAfterANewRecordingBegan_DoesNotCutItOff()
        {
            // The notice goes through the UI thread's queue, so a stop and a new start can come first.
            settings.Mode = RecordMode.Toggle;
            transcriber.Transcribe = _ => Task.FromResult("text");
            var queue = new List<Action>();
            long now = 0;
            controller = new DictationController(recorder, transcriber, () => settings, invoke: queue.Add) { Clock = () => now };
            controller.Notice += (_, e) => { lock (events) events.Add(e); };

            controller.HotkeyPressed();
            recorder.SimulateDeviceLoss();
            now += 1000;
            controller.HotkeyPressed(); // stops it by hand
            now += 1000;
            controller.HotkeyPressed(); // the next recording
            recorder.StartCalls.Should().Be(2);

            queue.ForEach(a => a());

            recorder.IsRecording.Should().BeTrue("the late notice belongs to the recording before");
            recorder.StopCalls.Should().Be(1);
            Kinds.Should().NotContain(DictationEventKind.MicrophoneLost);
        }

        [Fact]
        public void DeviceLost_WhenIdleOrDisposed_DoesNothing()
        {
            var c = Create();
            recorder.SimulateDeviceLoss();
            Kinds.Should().BeEmpty();

            c.HotkeyPressed();
            c.Dispose();
            recorder.SimulateDeviceLoss();
            recorder.StopCalls.Should().Be(0);
        }
    }
}
