using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using AwesomeAssertions;
using VoiceLite.Controls;
using VoiceLite.Models;
using VoiceLite.Utilities;
using Xunit;

namespace VoiceLite.Tests
{
    /// <summary>
    /// What a customer can read and reach in the windows. Nothing here shows a window, and
    /// SettingsWindow and MainWindow are never constructed (they touch real user data).
    /// </summary>
    public class ScreenTextTests
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        private static void RunOnSta(Action body) => FirstRunHelpTests.RunOnSta(body);

        private static void Layout(FrameworkElement element, double width, double height)
        {
            element.Measure(new Size(width, height));
            element.Arrange(new Rect(0, 0, width, height));
            element.UpdateLayout();
        }

        private static IEnumerable<DependencyObject> Tree(DependencyObject d)
        {
            yield return d;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
                foreach (var child in Tree(VisualTreeHelper.GetChild(d, i)))
                    yield return child;
        }

        // ---------------------------------------------------------------- cut-off text

        [Fact]
        public void ShortcutDialog_ShowsWholeLetters_InTheTriggerBox() => RunOnSta(() =>
        {
            var dialog = new ShortcutEditDialog(new List<CustomShortcut>()); // never shown
            var box = (TextBox)dialog.FindName("TriggerTextBox");
            box.Text = "my gym";
            Layout((FrameworkElement)dialog.Content, 584, 461);

            var viewer = Tree(box).OfType<ScrollViewer>().First();
            viewer.ViewportHeight.Should().BeGreaterThanOrEqualTo(viewer.ExtentHeight, "the tail of the y was cut off");
        });

        /// <summary>The real markup of one named Settings panel, without its event handlers.</summary>
        private static FrameworkElement SettingsPart(string startMarkup, string endMarkup)
        {
            var xaml = RepoSourceFile.ReadApp("SettingsWindow.xaml").Replace("\r\n", "\n");
            var resources = xaml[xaml.IndexOf("<Window.Resources>", StringComparison.Ordinal)..xaml.IndexOf("</Window.Resources>", StringComparison.Ordinal)]
                .Replace("<Window.Resources>", "<Grid.Resources>") + "</Grid.Resources>";
            var start = xaml.IndexOf(startMarkup, StringComparison.Ordinal);
            start.Should().BeGreaterThan(0);
            var end = xaml.IndexOf(endMarkup, start, StringComparison.Ordinal) + endMarkup.Length;
            var part = Regex.Replace(xaml[start..end], @"\s(Click|Checked|Unchecked|SelectionChanged|PreviewKeyDown|GotKeyboardFocus|LostKeyboardFocus)=""\w+""", "");
            return (FrameworkElement)XamlReader.Parse(
                "<Grid xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" TextElement.FontSize=\"13\">"
                + resources + part + "</Grid>");
        }

        [Theory]
        [InlineData("<StackPanel Name=\"TranslationPanel\">", "Style=\"{StaticResource Hint}\"/>\n                        </StackPanel>", "TranslationModelStatusText", "Model not installed")]
        [InlineData("<DockPanel>", "</DockPanel>", "HotkeyCaptureHint", null)]
        public void SettingsNotes_FitInTheSmallestWindow(string start, string end, string name, string? text) => RunOnSta(() =>
        {
            const double width = 466; // the content column at MinWidth 700
            var part = SettingsPart(start, end);
            var note = (TextBlock)part.FindName(name);
            if (text != null) note.Text = text;
            note.Visibility = Visibility.Visible;
            Layout(part, width, 400);

            var right = note.TransformToAncestor(part).Transform(new Point(note.ActualWidth, 0)).X;
            right.Should().BeLessThanOrEqualTo(width, "'{0}' ran out of the window", note.Text);
        });

        [Theory]
        [InlineData(560, 492, 492)]
        [InlineData(560, 1040, 560)]
        public void Dialogs_AreNotTallerThanTheScreen(double wanted, double available, double expected)
        {
            SettingsWindow.FitHeight(wanted, available).Should().Be(expected);
            foreach (var file in new[] { "SettingsWindow", "ShortcutEditDialog" })
            {
                RepoSourceFile.ReadApp(file + ".xaml.cs").Should().Contain("FitHeight(Height, SystemParameters.WorkArea.Height);");
                RepoSourceFile.ReadApp(file + ".xaml").Should().Contain("MinHeight=\"400\"", "a taller minimum would undo it");
            }
        }

        // ---------------------------------------------------------------- readable colours

        [Fact]
        public void SmallTextColours_AreReadableOnTheWindowBackground()
        {
            static double Light(Color c)
            {
                static double Channel(byte b) { var v = b / 255.0; return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); }
                return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
            }
            var background = Light((Color)ColorConverter.ConvertFromString("#F8F9FA"));
            var settings = RepoSourceFile.ReadApp("SettingsWindow.xaml");
            Color Brush(string key) => (Color)ColorConverter.ConvertFromString(Regex.Match(settings, key + @""" Color=""(#\w+)""").Groups[1].Value);

            foreach (var color in new[] { StatusColors.Recording, StatusColors.Processing, StatusColors.Ready, StatusColors.Inactive, Brush("MutedBrush"), Brush("OkBrush"), Brush("DangerBrush") })
                ((background + 0.05) / (Light(color) + 0.05)).Should().BeGreaterThanOrEqualTo(4.5, "{0} is used for small text", color);
            RepoSourceFile.ReadApp("MainWindow.xaml.cs").Should().NotContain("Brushes.Orange").And.NotContain("Brushes.Gray");
        }

        // ---------------------------------------------------------------- words

        [Fact]
        public void ShortcutDialog_SaysWhySaveIsOff() => RunOnSta(() =>
        {
            var dialog = new ShortcutEditDialog(new List<CustomShortcut> { new() { Trigger = "my email", Replacement = "a@example.com" } });
            var trigger = (TextBox)dialog.FindName("TriggerTextBox");
            var replacement = (TextBox)dialog.FindName("ReplacementTextBox");
            var problem = (TextBlock)dialog.FindName("ProblemText");

            trigger.Text = "My email";
            problem.Text.Should().BeEmpty("the second box is still empty: nothing is wrong yet");

            replacement.Text = "b@example.com";
            ((Button)dialog.FindName("SaveButton")).IsEnabled.Should().BeFalse();
            problem.Text.Should().Contain("already have a shortcut").And.Contain("My email");

            trigger.Text = "work email";
            problem.Text.Should().BeEmpty();
            ((SolidColorBrush)trigger.BorderBrush).Color.Should().NotBe(Colors.OrangeRed);
        });

        [Fact]
        public void TooShort_TellsAPressOnceUserToPressNotToHold()
        {
            MainWindow.DescribeTooShort(RecordMode.Toggle).Should().Contain("press again").And.NotContain("hold");
            MainWindow.DescribeTooShort(RecordMode.PushToTalk).Should().Contain("hold");
            RepoSourceFile.ReadApp("MainWindow.xaml.cs").Should().Contain("UpdateStatus(DescribeTooShort(settings.Mode)");
        }

        [Fact]
        public void TranslationDownload_IsPlain_AndShowsOneSize() => RunOnSta(() =>
        {
            var root = Path.Combine(Path.GetTempPath(), "voicelite-screentext-" + Guid.NewGuid().ToString("N"));
            var control = new ModelDownloadControl(Path.Combine(root, "p"), Path.Combine(root, "t"), sweepStaleArchives: false);
            control.ShowTranslationModelOnly();
            var model = ((ItemsControl)control.FindName("ModelList")).Items.Cast<ModelInfo>().Single();

            model.ActionButtonText.Should().Be("Download (154 MB)", "Settings and the website say 154");
            (model.DisplayName + model.Description + ((TextBlock)control.FindName("EngineDescriptionText")).Text)
                .Should().Contain("154 MB").And.NotContain("int8").And.NotContain("Canary");
        });

        // ---------------------------------------------------------------- keyboard and screen reader

        [Fact]
        public void Inputs_HaveNamesForScreenReaders() => RunOnSta(() =>
        {
            var dialog = new ShortcutEditDialog(new List<CustomShortcut>());
            AutomationProperties.GetName((TextBox)dialog.FindName("TriggerTextBox")).Should().Be("What you say");
            AutomationProperties.GetName((TextBox)dialog.FindName("ReplacementTextBox")).Should().Be("What appears");
            ((Button)dialog.FindName("CancelButton")).IsCancel.Should().BeTrue("Esc closes the dialog");

            var settings = RepoSourceFile.ReadApp("SettingsWindow.xaml");
            foreach (var input in new[] { "HotkeyBox", "MicrophoneComboBox", "TranslationSourceLanguageComboBox", "LicenseKeyInput" })
                settings.Should().MatchRegex($@"Name=""{input}""\s+AutomationProperties\.Name=""\w", "{0} needs a name", input);
        });

        private sealed class NoSource : PresentationSource
        {
            public override Visual RootVisual { get; set; } = new DrawingVisual();
            public override bool IsDisposed => false;
            protected override CompositionTarget GetCompositionTargetCore() => null!;
        }

        [Fact]
        public void Tab_LeavesTheHotkeyBox_InsteadOfBecomingTheHotkey() => RunOnSta(() =>
        {
            var draft = new Settings { RecordHotkey = Key.F9, HotkeyModifiers = ModifierKeys.None };
            var window = (SettingsWindow)RuntimeHelpers.GetUninitializedObject(typeof(SettingsWindow)); // constructor never runs
            void Set(string field, object value) => typeof(SettingsWindow).GetField(field, Private)!.SetValue(window, value);
            Set("settings", draft);
            Set("HotkeyBox", new TextBox());
            Set("HotkeyErrorText", new TextBlock());
            Set("isCapturingHotkey", true);

            bool Press(Key key)
            {
                var e = new KeyEventArgs(Keyboard.PrimaryDevice, new NoSource(), 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                typeof(SettingsWindow).GetMethod("HotkeyBox_PreviewKeyDown", Private)!.Invoke(window, new object[] { window, e });
                return e.Handled;
            }

            Press(Key.Tab).Should().BeFalse("Windows must move the focus to the next control");
            draft.RecordHotkey.Should().Be(Key.F9);

            Press(Key.F8).Should().BeTrue();
            draft.RecordHotkey.Should().Be(Key.F8, "other keys are still captured");
        });

        /// <summary>Changes what this thread believes about Shift, not the real keyboard.</summary>
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetKeyboardState(byte[] state);

        [Fact]
        public void ShiftTab_UndoesAPassingShift_ButNotAChosenOne() => RunOnSta(() =>
        {
            static void Shift(bool down) { var s = new byte[256]; if (down) { s[0x10] = 0x80; s[0xA0] = 0x80; } SetKeyboardState(s); }
            var draft = new Settings { RecordHotkey = Key.F9, HotkeyModifiers = ModifierKeys.None };
            var window = (SettingsWindow)RuntimeHelpers.GetUninitializedObject(typeof(SettingsWindow));
            foreach (var (field, value) in new (string, object)[] { ("settings", draft), ("isHotkeyRegistered", (Func<bool>)(() => true)), ("HotkeyBox", new TextBox()), ("HotkeyErrorText", new TextBlock()), ("HotkeyCaptureHint", new TextBlock()) })
                typeof(SettingsWindow).GetField(field, Private)!.SetValue(window, value);
            void Focus() => typeof(SettingsWindow).GetField("isCapturingHotkey", Private)!.SetValue(window, true);
            void Leave() => typeof(SettingsWindow).GetMethod("HotkeyBox_LostFocus", Private)!.Invoke(window, new object?[] { window, null });
            void Press(Key key) => typeof(SettingsWindow).GetMethod("HotkeyBox_PreviewKeyDown", Private)!.Invoke(window, new object[]
                { window, new KeyEventArgs(Keyboard.PrimaryDevice, new NoSource(), 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent } });

            Focus(); Shift(true); Press(Key.LeftShift); Press(Key.Tab); Shift(false); Leave();
            draft.RecordHotkey.Should().Be(Key.F9, "Shift was only on its way to Shift+Tab");

            Focus(); Shift(true); Press(Key.LeftShift); Shift(false); Press(Key.Tab); Leave();
            draft.RecordHotkey.Should().Be(Key.LeftShift);
            Focus(); Shift(true); Press(Key.Tab); Shift(false); Leave();
            draft.RecordHotkey.Should().Be(Key.LeftShift, "it was chosen before");
        });

        [Theory]
        [InlineData(Key.Tab, ModifierKeys.None, true)]
        [InlineData(Key.Tab, ModifierKeys.Shift, true)]
        [InlineData(Key.Tab, ModifierKeys.Control, false)]
        [InlineData(Key.F9, ModifierKeys.None, false)]
        public void OnlyTabAndShiftTab_MoveOn(Key key, ModifierKeys modifiers, bool moves) =>
            SettingsWindow.IsFocusMove(key, modifiers).Should().Be(moves);
    }
}
