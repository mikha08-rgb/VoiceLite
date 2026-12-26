using System;
using System.Linq;
using System.Text.RegularExpressions;
using VoiceLite.Models;

namespace VoiceLite.Services
{
    /// <summary>
    /// Service for processing custom text expansion shortcuts.
    /// Replaces trigger phrases with their defined replacement text (case-insensitive, whole-word matching).
    /// </summary>
    public class CustomShortcutService
    {
        private readonly Settings _settings;

        public CustomShortcutService(Settings settings)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));

            // Ensure shortcuts list is initialized
            if (_settings.CustomShortcuts == null)
            {
                _settings.CustomShortcuts = new System.Collections.Generic.List<CustomShortcut>();
            }
        }

        /// <summary>
        /// Process the input text and replace any matching shortcuts.
        /// Uses case-insensitive, whole-word matching to prevent partial word replacements.
        /// Thread-safe: locks on Settings.SyncRoot to prevent concurrent modification.
        /// </summary>
        /// <param name="text">The text to process (after transcription and post-processing)</param>
        /// <returns>Text with shortcuts replaced</returns>
        public string ProcessShortcuts(string text)
        {
            // Early exit if no text
            if (string.IsNullOrEmpty(text))
                return text ?? string.Empty;

            // Thread-safe read from settings
            lock (_settings.SyncRoot)
            {
                if (_settings.CustomShortcuts == null || !_settings.CustomShortcuts.Any())
                    return text;

                var result = text;

                // Process each enabled shortcut
                foreach (var shortcut in _settings.CustomShortcuts.Where(s => s.IsEnabled))
                {
                    // Skip invalid shortcuts
                    if (string.IsNullOrWhiteSpace(shortcut.Trigger))
                        continue;

                    // Whole words only. \b alone wants a letter right after a trigger that ends in a symbol,
                    // so "C++" or "what's up?" never matched. It stays as the second way, because it is
                    // what makes ".com" work inside "example.com".
                    // Regex.Escape prevents special regex characters in trigger from being interpreted
                    var trigger = Regex.Escape(shortcut.Trigger);
                    var pattern = $@"(?<!\w){trigger}(?!\w)|\b{trigger}\b";

                    // The replacement is user text, not a regex substitution pattern:
                    // escape "$" so e.g. "$500" doesn't inject capture-group references
                    // ("$5" would expand to capture group 5 → garbage output).
                    var replacement = (shortcut.Replacement ?? string.Empty).Replace("$", "$$");

                    try
                    {
                        // Case-insensitive whole-word replacement
                        result = Regex.Replace(
                            result,
                            pattern,
                            replacement,
                            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, // on a Turkish PC "i" would not match "I"
                            TimeSpan.FromMilliseconds(100) // Timeout to prevent catastrophic backtracking
                        );
                    }
                    catch (RegexMatchTimeoutException ex)
                    {
                        // If regex times out, skip this shortcut (safety measure)
                        ErrorLogger.LogError($"Regex timeout for shortcut: '{shortcut.Trigger}'", ex);
                        continue;
                    }
                }

                return result;
            }
        }
    }
}
