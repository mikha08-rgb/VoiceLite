using System.Windows.Media;

namespace VoiceLite.Utilities
{
    /// <summary>
    /// Centralized status colors for consistent UI theming
    /// </summary>
    public static class StatusColors
    {
        /// <summary>
        /// Red color for recording state (#C0392B)
        /// </summary>
        public static readonly Color Recording = Color.FromRgb(192, 57, 43);

        /// <summary>
        /// Orange color for processing/transcribing state (#B45309)
        /// </summary>
        public static readonly Color Processing = Color.FromRgb(180, 83, 9);

        /// <summary>
        /// Green color for ready/success state (#1B7A41)
        /// </summary>
        public static readonly Color Ready = Color.FromRgb(27, 122, 65);

        /// <summary>
        /// Gray color for inactive/cancelled state (#5F6368)
        /// </summary>
        public static readonly Color Inactive = Color.FromRgb(95, 99, 104);

        /// <summary>
        /// Red color for error state
        /// </summary>
        public static readonly Color Error = Colors.Red;

        /// <summary>
        /// Blue color for informational state
        /// </summary>
        public static readonly Color Info = Colors.Blue;
    }
}
