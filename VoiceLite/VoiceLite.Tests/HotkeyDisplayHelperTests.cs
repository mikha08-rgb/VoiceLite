using System.Windows.Input;
using AwesomeAssertions;
using VoiceLite.Utilities;
using Xunit;

namespace VoiceLite.Tests
{
    public class HotkeyDisplayHelperTests
    {
        [Theory]
        [InlineData(Key.Space, ModifierKeys.Control | ModifierKeys.Alt, "Ctrl + Alt + Space")]
        [InlineData(Key.Z, ModifierKeys.Shift, "Shift + Z")]
        [InlineData(Key.F9, ModifierKeys.None, "F9")]
        public void Format_SeparatesEveryKey(Key key, ModifierKeys modifiers, string expected)
        {
            HotkeyDisplayHelper.Format(key, modifiers).Should().Be(expected);
        }
    }
}
