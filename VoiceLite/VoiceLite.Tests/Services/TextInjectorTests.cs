using System;
using System.Threading.Tasks;
using AwesomeAssertions;
using VoiceLite.Models;
using VoiceLite.Services;
using Xunit;

namespace VoiceLite.Tests.Services
{
    public class TextInjectorTests
    {
        private readonly Settings _settings;

        public TextInjectorTests()
        {
            _settings = new Settings();
        }

        [Fact]
        public void Constructor_WithNullSettings_ThrowsArgumentNullException()
        {
            Action act = () => new TextInjector(null!);
            act.Should().Throw<ArgumentNullException>().WithParameterName("settings");
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("\t\n")]
        public void InjectText_WithNullOrWhitespace_DoesNotThrow(string? text)
        {
            using var injector = new TextInjector(_settings);
            Action act = () => injector.InjectText(text!);
            act.Should().NotThrow();
        }

        [Theory]
        // A window to protect: only that one.
        [InlineData(1, true, 1, false, false, 1)]   // still in it
        [InlineData(1, true, 2, true, false, 1)]    // looked at VoiceLite: go back
        [InlineData(1, true, 2, false, false, 0)]   // moved on to another app
        [InlineData(1, true, 2, false, true, 0)]    // clicked the taskbar
        [InlineData(1, true, 0, false, false, 0)]   // switching right now
        [InlineData(1, false, 2, false, false, 0)]  // it was closed
        [InlineData(1, false, 2, true, false, 0)]
        // Nothing to protect (VoiceLite, taskbar, Start or nothing was in front): whatever is in front now.
        [InlineData(0, false, 2, false, false, 2)]
        [InlineData(0, false, 2, true, false, 0)]   // never into VoiceLite itself
        [InlineData(0, false, 2, false, true, 0)]   // the text would vanish in the taskbar
        [InlineData(0, false, 0, false, false, 0)]
        public void ChoosePasteWindow_NeverAWindowTheUserMovedTo(
            int target, bool targetExists, int foreground, bool foregroundIsOurs, bool cannotTakeText, int expected)
        {
            TextInjector.ChoosePasteWindow(new IntPtr(target), targetExists, new IntPtr(foreground), foregroundIsOurs, cannotTakeText)
                .Should().Be(new IntPtr(expected));
        }

        [Theory]
        [InlineData("Shell_TrayWnd", true, true)]
        [InlineData("Progman", true, true)]
        [InlineData("XamlExplorerHostIslandWindow", true, true)]
        [InlineData("Windows.UI.Core.CoreWindow", true, false)] // Start / Search: Search takes text
        [InlineData("CabinetWClass", false, false)]             // an Explorer window is an ordinary window
        [InlineData("ApplicationFrameWindow", false, false)]    // store apps
        [InlineData("Notepad", false, false)]
        [InlineData("", false, false)]
        public void ShellWindows_AreRecognised(string windowClass, bool shell, bool cannotTakeText)
        {
            TextInjector.IsShellClass(windowClass).Should().Be(shell);
            TextInjector.CannotTakeText(windowClass).Should().Be(cannotTakeText);
        }

        [Theory]
        [InlineData(0x10, true)]  // Shift
        [InlineData(0x11, true)]  // Ctrl
        [InlineData(0x12, true)]  // Alt
        [InlineData(0x5B, true)]  // left Win
        [InlineData(0x5C, true)]  // right Win
        [InlineData(0x78, true)]  // F9, the hotkey
        [InlineData(0x41, false)] // some other key
        [InlineData(0, false)]
        public void AnyKeyHeld_CoversModifiersAndTheHotkey(int down, bool expected)
        {
            TextInjector.AnyKeyHeld(0x78, key => key == down && down != 0).Should().Be(expected);
        }

        [Fact]
        public async Task WaitUntil_GoesOnAsSoonAsTheKeysAreUp_AndGivesUpWhenTheyStayDown()
        {
            int polls = 0;
            (await TextInjector.WaitUntilAsync(() => ++polls > 3, 5000)).Should().BeTrue();
            polls.Should().Be(4);

            (await TextInjector.WaitUntilAsync(() => false, 60)).Should().BeFalse();

            var alreadyUp = TextInjector.WaitUntilAsync(() => true, 0);
            alreadyUp.IsCompletedSuccessfully.Should().BeTrue("the normal case must paste without any delay");
            (await alreadyUp).Should().BeTrue();
        }

        [Fact]
        public void WaitUntil_DoesNotBlockTheCaller()
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var waiting = TextInjector.WaitUntilAsync(() => false, 1000);
            clock.ElapsedMilliseconds.Should().BeLessThan(500);
            waiting.IsCompleted.Should().BeFalse();
        }

        [Fact]
        public void CanInject_InTestEnvironment_ReturnsTrue()
        {
            // The test runner has a foreground window — GetForegroundWindow() should return non-zero.
            using var injector = new TextInjector(_settings);
            injector.CanInject().Should().BeTrue();
        }

        [Fact]
        public void GetFocusedApplicationName_ReturnsNonEmptyString()
        {
            using var injector = new TextInjector(_settings);
            var appName = injector.GetFocusedApplicationName();
            appName.Should().NotBeNullOrEmpty();
        }

        [Fact]
        public void Dispose_DoesNotThrow()
        {
            var injector = new TextInjector(_settings);
            Action act = () => injector.Dispose();
            act.Should().NotThrow();
        }

        [Fact]
        public void Dispose_CalledTwice_IsIdempotent()
        {
            var injector = new TextInjector(_settings);
            Action act = () =>
            {
                injector.Dispose();
                injector.Dispose();
            };
            act.Should().NotThrow();
        }

        [Fact]
        public void TextInjector_ImplementsIDisposable()
        {
            typeof(TextInjector).Should().Implement<IDisposable>();
        }

        // Match-before-clear: the privacy guarantee documented in PILOT.md.
        // If the clipboard still has the transcribed text, clear it. If the user
        // copied something else in between, leave their content alone.

        [Fact]
        public void ShouldClearClipboard_WhenClipboardStillHasTranscription_ReturnsTrue()
        {
            TextInjector.ShouldClearClipboard("hello world", "hello world").Should().BeTrue();
        }

        [Fact]
        public void ShouldClearClipboard_WhenUserCopiedSomethingElse_ReturnsFalse()
        {
            TextInjector.ShouldClearClipboard("user's new content", "hello world").Should().BeFalse();
        }

        [Fact]
        public void ShouldClearClipboard_WhenClipboardIsEmpty_ReturnsFalse()
        {
            TextInjector.ShouldClearClipboard(null, "hello world").Should().BeFalse();
        }

        [Fact]
        public void ShouldClearClipboard_WhenClipboardHasEmptyString_ReturnsFalse()
        {
            TextInjector.ShouldClearClipboard("", "hello world").Should().BeFalse();
        }
    }
}
