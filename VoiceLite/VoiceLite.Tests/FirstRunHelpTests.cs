using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Threading;
using AwesomeAssertions;
using VoiceLite.Controls;
using VoiceLite.Models;
using VoiceLite.Presentation.ViewModels;
using VoiceLite.Services;
using Xunit;

namespace VoiceLite.Tests
{
    /// <summary>
    /// What a new user sees: the empty history area must say what to press.
    /// MainWindow cannot be constructed here (real settings, tray, hotkey, microphone), so its real
    /// methods run on an uninitialized instance wired to the real history markup. No window is shown.
    /// </summary>
    public class FirstRunHelpTests
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        internal static void RunOnSta(Action body)
        {
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try { body(); }
                catch (Exception ex) { failure = ex; }
                finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            thread.Join(TimeSpan.FromSeconds(30)).Should().BeTrue("the STA body must finish");
            if (failure != null) throw new Xunit.Sdk.XunitException(failure.ToString());
        }

        internal static void Pump(int ms)
        {
            var frame = new DispatcherFrame();
            var end = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            end.Tick += (_, _) => { end.Stop(); frame.Continue = false; };
            end.Start();
            Dispatcher.PushFrame(frame);
        }

        internal static void SetField(MainWindow window, string name, object value) =>
            typeof(MainWindow).GetField(name, Private)!.SetValue(window, value);

        /// <summary>A MainWindow whose constructor never ran: no services, no files, no window handle.</summary>
        internal static MainWindow BareMainWindow(Settings settings)
        {
            var window = (MainWindow)RuntimeHelpers.GetUninitializedObject(typeof(MainWindow));
            typeof(DispatcherObject).GetField("_dispatcher", Private)!.SetValue(window, Dispatcher.CurrentDispatcher);
            SetField(window, "settings", settings);
            return window;
        }

        private static (MainWindow Window, FrameworkElement Panel) WithHistoryPanel(Settings settings)
        {
            var xaml = RepoSourceFile.ReadApp("MainWindow.xaml");
            var start = xaml.IndexOf("<Border Grid.Row=\"1\"", StringComparison.Ordinal);
            var end = xaml.IndexOf("<!-- Settings Button -->", start, StringComparison.Ordinal);
            var markup = Regex.Replace(xaml[start..end], @"\sClick=""\w+""", "");
            markup = "<Border xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\""
                + markup["<Border".Length..];
            var panel = (FrameworkElement)XamlReader.Parse(markup);

            var window = BareMainWindow(settings);
            foreach (Match name in Regex.Matches(markup, @"x:Name=""(\w+)"""))
                SetField(window, name.Groups[1].Value, panel.FindName(name.Groups[1].Value));
            return (window, panel);
        }

        private static void Call(MainWindow window, string method, params object[] args)
        {
            var task = (Task)typeof(MainWindow).GetMethod(method, Private)!.Invoke(window, args)!;
            // Until it is done, not for a fixed time: on a busy PC 50 ms was too short.
            for (int waited = 0; !task.IsCompleted && waited < 10_000; waited += 50) Pump(50);
            task.IsCompletedSuccessfully.Should().BeTrue();
        }

        /// <summary>The text a user can really see: visible, attached to the panel, with a size.</summary>
        private static string VisibleText(FrameworkElement panel)
        {
            panel.Measure(new Size(472, 300));
            panel.Arrange(new Rect(0, 0, 472, 300));
            panel.UpdateLayout();
            static IEnumerable<DependencyObject> Tree(DependencyObject d)
            {
                if (d is UIElement { Visibility: not Visibility.Visible }) yield break; // hides its children too
                yield return d;
                for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(d); i++)
                    foreach (var child in Tree(System.Windows.Media.VisualTreeHelper.GetChild(d, i)))
                        yield return child;
            }
            return string.Join("|", Tree(panel).OfType<TextBlock>()
                .Where(t => t.ActualHeight > 0 && t.ActualWidth > 0)
                .Select(t => t.Text)).Replace('\u00A0', ' ');
        }

        [Fact]
        public void EmptyHistory_IsNotABlankWindow() => RunOnSta(() =>
        {
            var (window, panel) = WithHistoryPanel(new Settings());

            Call(window, "UpdateHistoryUI");

            VisibleText(panel).Should().NotBeEmpty("a new user's first window must not be blank");
        });

        [Theory]
        [InlineData(RecordMode.Toggle, "Click where you want to type, in any app. Press Ctrl + Alt + Space, talk, then press it again. Your words appear there.")]
        [InlineData(RecordMode.PushToTalk, "Click where you want to type, in any app. Hold Ctrl + Alt + Space while you talk, then let go. Your words appear there.")]
        public void HowToDictate_SaysWhatToPress(RecordMode mode, string expected) =>
            MainWindow.DescribeHowToDictate("Ctrl + Alt + Space", mode).Should().Be(expected);

        [Fact]
        public void HowToDictate_WithAutomaticPasteOff_SaysToPaste() =>
            MainWindow.DescribeHowToDictate("F9", RecordMode.Toggle, autoPaste: false)
                .Should().EndWith("Then press Ctrl+V to put your words there.");

        [Fact]
        public void EmptyHistory_ShowsTheRealHotkeyAndMode_AndFollowsAChange() => RunOnSta(() =>
        {
            var settings = new Settings { Mode = RecordMode.Toggle, RecordHotkey = Key.Space, HotkeyModifiers = ModifierKeys.Control | ModifierKeys.Alt };
            var (window, panel) = WithHistoryPanel(settings);
            Call(window, "UpdateHistoryUI");
            VisibleText(panel).Should().Be(MainWindow.DescribeHowToDictate("Ctrl + Alt + Space", RecordMode.Toggle));

            // What SettingsButton_Click runs after Save.
            settings.Mode = RecordMode.PushToTalk;
            settings.RecordHotkey = Key.F9;
            settings.HotkeyModifiers = ModifierKeys.None;
            typeof(MainWindow).GetMethod("UpdateConfigDisplay", Private)!.Invoke(window, null);

            VisibleText(panel).Should().Be(MainWindow.DescribeHowToDictate("F9", RecordMode.PushToTalk));
        });

        [Fact]
        public void ASearchWithoutResults_SaysSo_AndTheHintComesBackAfterwards() => RunOnSta(() =>
        {
            var settings = new Settings();
            settings.TranscriptionHistory.Add(new TranscriptionHistoryItem { Text = "hello", Timestamp = DateTime.Now });
            var (window, panel) = WithHistoryPanel(settings);

            Call(window, "FilterHistoryBySearch", "zebra");
            VisibleText(panel).Should().Be("No results for \"zebra\"");

            Call(window, "UpdateHistoryUI");
            VisibleText(panel).Should().Contain("hello").And.NotContain("No results").And.NotContain("Click where");

            settings.TranscriptionHistory.Clear();
            Call(window, "UpdateHistoryUI");
            VisibleText(panel).Should().StartWith("Click where you want to type");
        });

        [Fact]
        public void NoMicrophone_StaysOnTheStatusLine_UntilOneIsPluggedIn() => RunOnSta(() =>
        {
            var status = new StatusViewModel();
            var window = BareMainWindow(new Settings());
            bool pluggedIn = false;
            SetField(window, "statusViewModel", status);
            SetField(window, "hasMicrophone", (Func<bool>)(() => pluggedIn));

            typeof(MainWindow).GetMethod("ShowIdleStatus", Private)!.Invoke(window, null);
            Pump(2500); // past one re-check
            status.StatusText.Should().Be("No microphone found");

            pluggedIn = true;
            Pump(2500);
            status.StatusText.Should().Be("Ready");
        });

        [Fact]
        public void Wiring_StartupAndAFailedStart_UseTheIdleStatus()
        {
            var source = RepoSourceFile.ReadApp("MainWindow.xaml.cs");

            source.Should().MatchRegex(@"ShowIdleStatus\(\);\s+// Update check:",
                "the end of startup used to paint a green Ready over the missing microphone");
            source.Should().Contain("ev.Message == DictationController.StartFailedMessage && !hasMicrophone()");
            source.Should().NotContain("restart the application", "a microphone plugged in later works without a restart");
        }

        [Fact]
        public void UpdateBanner_IsReachableByKeyboard_OnlyWhileItIsShown() => RunOnSta(() =>
        {
            var xaml = RepoSourceFile.ReadApp("MainWindow.xaml");
            var start = xaml.IndexOf("<Button Grid.Row=\"1\"", StringComparison.Ordinal);
            var end = xaml.IndexOf("</Button>", start, StringComparison.Ordinal) + "</Button>".Length;
            var button = "<Grid xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">"
                + xaml[start..end].Replace("Click=\"UpdateBanner_Click\"", "") + "</Grid>";
            var grid = (Grid)XamlReader.Parse(button);
            var link = (Button)grid.Children[0];
            var text = (TextBlock)grid.FindName("UpdateBanner");
            grid.Measure(new Size(400, 100));
            Pump(50);

            link.Visibility.Should().Be(Visibility.Collapsed, "a hidden banner must not be an invisible tab stop");

            text.Text = "Update 9.9.9 available";
            text.Visibility = Visibility.Visible;
            Pump(50);

            link.Visibility.Should().Be(Visibility.Visible);
            (link.Focusable && link.IsTabStop).Should().BeTrue();
            AutomationProperties.GetName(link).Should().Be("Update 9.9.9 available");
        });

        // ---------------------------------------------------------------- the first-run model window

        [Fact]
        public void FirstRunModelWindow_IsPlain_AndHasNoRadioButton() => RunOnSta(() =>
        {
            var root = Path.Combine(Path.GetTempPath(), "voicelite-firstrun-" + Guid.NewGuid().ToString("N"));
            try
            {
                var control = new ModelDownloadControl(Path.Combine(root, "p"), Path.Combine(root, "t"), sweepStaleArchives: false);
                control.Initialize(null, null); // what App.ShowFirstLaunchModelDownload does

                var text = VisibleText(control);
                text.Should().Contain("One download and you're ready")
                    .And.Contain("VoiceLite needs its speech model, about 490 MB. You download it once. After that, your voice is turned into text on this PC.")
                    .And.Contain("Speech model")
                    .And.Contain("Understands English and 24 other European languages.")
                    .And.NotContain("Parakeet");
                var model = ((ItemsControl)control.FindName("ModelList")).Items.Cast<ModelInfo>().Single();
                model.ActionButtonText.Should().Be("Download (490 MB)");
                model.SelectionVisibility.Should().Be(Visibility.Collapsed);
                ModelDownloadControl.DescribeInstalled(model).Should().Be("The speech model is installed. Click OK to open VoiceLite.");

                // The add-on window opened from Settings shares the control and keeps its own text.
                control.ShowTranslationModelOnly();
                VisibleText(control).Should().Contain("English Translation Add-on").And.NotContain("One download");
                var addOn = ((ItemsControl)control.FindName("ModelList")).Items.Cast<ModelInfo>().Single();
                ModelDownloadControl.DescribeInstalled(addOn).Should().NotContain("open VoiceLite");
            }
            finally
            {
                try { Directory.Delete(root, recursive: true); } catch { /* temp; best effort */ }
            }
        });

        // ---------------------------------------------------------------- license activation

        [Theory]
        [InlineData(HttpStatusCode.Forbidden, "This key is already on 3 PCs. To move it, write to basementhustlellc@gmail.com.")]
        [InlineData(HttpStatusCode.BadRequest, "That key didn't work. Copy it again from your email, with no missing characters. Still stuck? Write to basementhustlellc@gmail.com.")]
        [InlineData(HttpStatusCode.InternalServerError, "We couldn't check your key just now. Please try again in a few minutes.")]
        [InlineData(HttpStatusCode.ServiceUnavailable, "We couldn't check your key just now. Please try again in a few minutes.")]
        public void ActivationFailure_SaysWhatToDo(HttpStatusCode status, string expected) =>
            LicenseService.DescribeFailedResponse(status).Should().Be(expected);

        [Fact]
        public void ActivationFailure_NeverPutsTheKeyInTheLog() =>
            LicenseService.WithoutKey("key vl-abc is bad", " VL-ABC ").Should().Be("key [key] is bad");

        [Fact]
        public void ActivatingPro_ReachesTheServicesThatAreAlreadyRunning()
        {
            // The message after activation asks for no restart: this is why that is true.
            var live = new Settings();
            live.CustomDictionary.Add(new CustomDictionaryEntry { Spoken = "egfr", Written = "eGFR" });
            live.TranslateToEnglish = true;
            var pro = new ProFeatureService(live);
            pro.CustomDictionaryTabVisibility.Should().Be(Visibility.Collapsed);

            live.IsProLicense = true; // what ActivateLicenseButton_Click does

            pro.IsProUser.Should().BeTrue();
            pro.CustomDictionaryTabVisibility.Should().Be(Visibility.Visible);
            pro.SpeechTranslationVisibility.Should().Be(Visibility.Visible);
            SettingsValidator.ValidateAndRepair(live).Should().BeSameAs(live, "saving Settings must not swap the object the services hold");

            var service = RepoSourceFile.ReadApp("Services/TranscriptionService.cs");
            service.Should().Contain("proFeatureService.IsProUser ? settings.CustomDictionary : null;", "read on each use, not cached");
            service.Should().Contain("proFeatureService.IsProUser && settings.TranslateToEnglish;");
        }

        // ---------------------------------------------------------------- text shortcuts

        [Theory]
        [InlineData("John", "John Smith", true)]
        [InlineData("usb", "USB", true)]
        [InlineData("John", "John", false)]
        [InlineData("John", " ", false)]
        public void ShortcutDialog_AllowsAReplacementThatContainsItsTrigger(string trigger, string replacement, bool canSave) => RunOnSta(() =>
        {
            var dialog = new ShortcutEditDialog(new List<CustomShortcut>()); // never shown
            ((TextBox)dialog.FindName("TriggerTextBox")).Text = trigger;
            ((TextBox)dialog.FindName("ReplacementTextBox")).Text = replacement;

            ((Button)dialog.FindName("SaveButton")).IsEnabled.Should().Be(canSave);
        });

        [Fact]
        public void Shortcuts_ThatContainTheirOwnOrEachOthersTriggers_RunOnceEach()
        {
            var settings = new Settings();
            settings.CustomShortcuts.Clear();
            settings.CustomShortcuts.Add(new CustomShortcut { Trigger = "John", Replacement = "John Smith", IsEnabled = true });
            settings.CustomShortcuts.Add(new CustomShortcut { Trigger = "Smith", Replacement = "Smith and John", IsEnabled = true });

            new CustomShortcutService(settings).ProcessShortcuts("call John").Should().Be("call John Smith and John");
        }
    }
}
