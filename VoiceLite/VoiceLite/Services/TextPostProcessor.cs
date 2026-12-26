using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using VoiceLite.Models;

namespace VoiceLite.Services
{
    /// <summary>
    /// Post-processes transcription text to add punctuation and proper capitalization.
    /// Uses rule-based approach optimized for English speech patterns.
    ///
    /// Thread Safety: This class is thread-safe. All methods are static and operate
    /// on immutable input data. The pre-compiled Regex instances are thread-safe
    /// by design when used with instance methods like Replace() - they do not store
    /// any mutable per-call state. See: https://docs.microsoft.com/en-us/dotnet/standard/base-types/thread-safety-in-regular-expressions
    /// </summary>
    public class TextPostProcessor
    {
        // Pre-compiled regex patterns for performance (compiled once, reused many times)
        // MINOR-11 FIX: These are thread-safe for concurrent use because:
        // 1. Regex instances are immutable after construction
        // 2. Instance methods (Replace, Match, etc.) don't modify internal state
        // 3. The Compiled flag only affects performance, not thread safety
        private static readonly Regex NonWordCharRegex = new Regex(
            @"[^\w]",
            RegexOptions.Compiled);

        // Names that get a capital first letter wherever they appear. This runs on every language
        // the model speaks, so a word belongs here only if it is never an ordinary word in any of
        // them. The model writes its own capitals; a missing entry leaves its text as it was.
        // Deliberately NOT here: "i" ("and" in Polish, Czech, Croatian...), apple, windows, amazon,
        // java, react, vue, angular, python, docker, android, twitter (everyday words somewhere),
        // ios and macos (this rule turned the model's "iOS" into "Ios").
        private static readonly HashSet<string> AlwaysCapitalized = new(StringComparer.OrdinalIgnoreCase)
        {
            "github", "google", "microsoft", "facebook", "javascript", "kubernetes", "linux"
        };

        // Canonical casing for terms users frequently dictate. Applied AFTER FixCapitalization
        // to override the default "first letter only" cap with the right brand-style casing.
        // Necessary because Parakeet's transducer architecture has no equivalent of Whisper's
        // initial-prompt vocab biasing — terms like "GitHub" land as "github" without this.
        // Same rule as above: no ordinary words ("react", "python", and "api", Italian for "bees").
        private static readonly Dictionary<string, string> DevTermDictionary = new(StringComparer.OrdinalIgnoreCase)
        {
            { "github", "GitHub" },
            { "javascript", "JavaScript" },
            { "typescript", "TypeScript" },
            { "voicelite", "VoiceLite" },
            { ".net", ".NET" },
            { "node.js", "Node.js" },
            { "json", "JSON" },
            { "sql", "SQL" },
            { "c sharp", "C#" },
        };

        // Negative lookbehind/lookahead for word chars handles dotted terms like ".net"
        // and multi-word terms like "c sharp" cleanly. Sort by length descending so that
        // longer alternatives match before shorter overlapping ones.
        private static readonly Regex DevTermRegex = new Regex(
            @"(?<![A-Za-z0-9_])(" +
            string.Join("|",
                DevTermDictionary.Keys
                    .OrderByDescending(t => t.Length)
                    .Select(Regex.Escape)) +
            @")(?![A-Za-z0-9_])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        /// <summary>
        /// Processes transcription text to add punctuation and capitalization.
        /// </summary>
        /// <param name="text">Raw transcription text</param>
        /// <param name="enablePunctuation">Whether to add punctuation</param>
        /// <param name="enableCapitalization">Whether to fix capitalization</param>
        /// <param name="customDictionary">Optional Pro user dictionary (applied after the built-in dev-term dictionary)</param>
        /// <returns>Processed text with punctuation and capitalization</returns>
        public static string Process(
            string text,
            bool enablePunctuation = true,
            bool enableCapitalization = true,
            IReadOnlyList<CustomDictionaryEntry>? customDictionary = null)
        {
            if (string.IsNullOrWhiteSpace(text))
                return text;

            string result = text.Trim();

            // Step 1: Add punctuation
            if (enablePunctuation)
            {
                result = AddPunctuation(result);
            }

            // Step 2: Fix capitalization + apply dev-term + Pro custom dict
            if (enableCapitalization)
            {
                result = FixCapitalization(result);
                result = ApplyDevTermDictionary(result);
                result = ApplyCustomDictionary(result, customDictionary);
            }

            return result;
        }

        private static string ApplyDevTermDictionary(string text)
        {
            return DevTermRegex.Replace(text, match =>
                DevTermDictionary.TryGetValue(match.Value, out var canonical)
                    ? canonical
                    : match.Value);
        }

        // Per-entries-instance cache: the compiled regex + lookup map are rebuilt only when
        // the user mutates their dictionary (Settings replaces the List<T> reference on edit).
        // ConditionalWeakTable lets the cache entries get GC'd if the list is replaced and
        // the old reference is no longer held anywhere.
        //
        // FOOTGUN: cache invalidation depends on the caller assigning a NEW list reference
        // (settings.CustomDictionary = newList) when entries change. If a future feature
        // mutates the list in place (settings.CustomDictionary.Add(entry)), the cached
        // regex will be stale. Today only SettingsWindow.CommitDraft
        // touches this collection and it always reassigns; keep that invariant.
        private static readonly ConditionalWeakTable<IReadOnlyList<CustomDictionaryEntry>, CustomDictionaryCache> CustomDictCache = new();

        private sealed class CustomDictionaryCache
        {
            public Regex Regex { get; }
            public Dictionary<string, string> Lookup { get; }

            public CustomDictionaryCache(IReadOnlyList<CustomDictionaryEntry> entries)
            {
                // De-dupe by Spoken (case-insensitive); last write wins. Skip empty keys.
                Lookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in entries)
                {
                    if (string.IsNullOrWhiteSpace(entry.Spoken)) continue;
                    Lookup[entry.Spoken.Trim()] = entry.Written ?? string.Empty;
                }

                // Whole words only, longest first. \w and not A-Z: "a" must not match inside "año".
                // Not Compiled: with thousands of entries the compiled match overflows the stack,
                // which ends the app. CultureInvariant: on a Turkish PC "i" would not match "I".
                Regex = new Regex(
                    @"(?<!\w)(" +
                    string.Join("|",
                        Lookup.Keys
                            .OrderByDescending(t => t.Length)
                            .Select(Regex.Escape)) +
                    @")(?!\w)",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            }
        }

        private static string ApplyCustomDictionary(string text, IReadOnlyList<CustomDictionaryEntry>? entries)
        {
            // Hot path for Free users (no Pro dictionary) — zero regex construction cost.
            if (entries == null || entries.Count == 0)
                return text;

            // Build cache once per list-reference; subsequent calls hit the cached compiled regex.
            var cache = CustomDictCache.GetValue(entries, key => new CustomDictionaryCache(key));

            // Empty dictionary after de-dupe (e.g., all entries had blank Spoken keys) — skip.
            if (cache.Lookup.Count == 0)
                return text;

            return cache.Regex.Replace(text, match =>
                cache.Lookup.TryGetValue(match.Value, out var written)
                    ? written
                    : match.Value);
        }

        /// <summary>
        /// Ensures the text ends with terminal punctuation.
        /// Parakeet emits its own punctuation — if the model already ended the utterance
        /// with . ! ? : or ; we leave it untouched. We only append a period when there is
        /// none, and never add commas: a Whisper-era rule put one before every "and", "but" and "or",
        /// which broke Custom Dictionary and Text Shortcut phrases ("terms, and conditions") and
        /// fired on French "but" and "or". (The old behavior stripped the model's punctuation and re-guessed
        /// question marks from the first word, turning "Has he arrived?" into
        /// "has he arrived." — deliberately removed.)
        /// </summary>
        private static string AddPunctuation(string text)
        {
            // A dangling comma is never a valid utterance ending — drop it before
            // deciding whether terminal punctuation is needed.
            text = text.TrimEnd(',').TrimEnd();

            if (text.Length == 0)
                return text;

            char last = text[text.Length - 1];
            if (last is not ('.' or '!' or '?' or ':' or ';'))
            {
                text += ".";
            }

            return text;
        }

        /// <summary>
        /// Fixes capitalization: uppercases sentence-initial letters and the allowlisted
        /// terms, and otherwise leaves every word EXACTLY as the model produced it.
        /// Parakeet emits capitalization — the old behavior force-lowercased everything
        /// not in the allowlist, destroying names, acronyms ("MRI"), and brands.
        /// Deliberately removed: NEVER lowercase.
        /// </summary>
        private static string FixCapitalization(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return text;

            // Split into words while preserving punctuation
            var words = text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var result = new List<string>();

            for (int i = 0; i < words.Length; i++)
            {
                string word = words[i];
                string cleanWord = NonWordCharRegex.Replace(word, ""); // Remove punctuation for checking (pre-compiled)

                if (i == 0)
                {
                    // Always capitalize first word
                    result.Add(CapitalizeFirst(word));
                }
                else if (words[i - 1].EndsWith('.') || words[i - 1].EndsWith('!') || words[i - 1].EndsWith('?'))
                {
                    // Capitalize after sentence-ending punctuation
                    result.Add(CapitalizeFirst(word));
                }
                else if (AlwaysCapitalized.Contains(cleanWord))
                {
                    // Capitalize the allowlisted names
                    result.Add(CapitalizeWord(word, cleanWord));
                }
                else
                {
                    // Leave the word exactly as the model produced it.
                    result.Add(word);
                }
            }

            return string.Join(" ", result);
        }

        /// <summary>
        /// Capitalizes the first letter of a word, preserving punctuation and the
        /// rest of the word's casing. Words the model deliberately starts with a small letter or
        /// a digit ("iPhone", "mRNA", "3rd", "10am") are left alone.
        /// </summary>
        private static string CapitalizeFirst(string word)
        {
            if (string.IsNullOrEmpty(word))
                return word;

            // Find first letter and capitalize it; preserve the tail as-is
            for (int i = 0; i < word.Length; i++)
            {
                if (char.IsDigit(word[i]))
                    return word;

                if (char.IsLetter(word[i]))
                {
                    if (word.Skip(i + 1).TakeWhile(char.IsLetter).Any(char.IsUpper))
                        return word;

                    return word.Substring(0, i) + char.ToUpperInvariant(word[i]) + word.Substring(i + 1);
                }
            }

            return word;
        }

        /// <summary>
        /// Capitalizes a specific word based on its cleaned form, preserving punctuation.
        /// </summary>
        private static string CapitalizeWord(string word, string cleanWord)
        {
            // For tech terms and proper nouns, use proper casing
            foreach (var term in AlwaysCapitalized)
            {
                if (cleanWord.Equals(term, StringComparison.OrdinalIgnoreCase))
                {
                    // Apply proper capitalization (first letter uppercase, rest as-is)
                    string properCase = char.ToUpperInvariant(term[0]) + term.Substring(1);
                    return word.Replace(cleanWord, properCase, StringComparison.OrdinalIgnoreCase);
                }
            }

            return word;
        }
    }
}
