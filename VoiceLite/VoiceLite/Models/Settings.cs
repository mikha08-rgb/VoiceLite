using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using System.Windows.Input;

namespace VoiceLite.Models
{
    public enum RecordMode
    {
        PushToTalk,
        Toggle
    }

    public enum TranscriptionPreset
    {
        Speed,          // Ultra-fast transcription (beam_size=1, all speed optimizations)
        Balanced,       // Good balance of speed and accuracy (beam_size=3) - Recommended
        Accuracy        // Best transcription quality (beam_size=5)
    }

    public class TranscriptionPresetConfig
    {
        public string DecodingMethod { get; set; } = "greedy_search";
        public int MaxActivePaths { get; set; } = 4;
        public string Description { get; set; } = string.Empty;

        // Settings.BeamSize and other legacy callers still read this name.
        public int BeamSize => MaxActivePaths;

        public static TranscriptionPresetConfig GetPresetConfig(TranscriptionPreset preset)
        {
            return preset switch
            {
                TranscriptionPreset.Speed => new TranscriptionPresetConfig
                {
                    DecodingMethod = "greedy_search",
                    MaxActivePaths = 1,
                    Description = "Fastest transcription — greedy decoding, good for quick notes and commands"
                },
                TranscriptionPreset.Balanced => new TranscriptionPresetConfig
                {
                    DecodingMethod = "modified_beam_search",
                    MaxActivePaths = 2,
                    Description = "Balanced speed and accuracy — recommended for most users"
                },
                TranscriptionPreset.Accuracy => new TranscriptionPresetConfig
                {
                    DecodingMethod = "modified_beam_search",
                    MaxActivePaths = 4,
                    Description = "Best quality — wider beam search for professional dictation"
                },
                _ => GetPresetConfig(TranscriptionPreset.Balanced)
            };
        }
    }

    public class Settings
    {
        // Lock object for synchronizing access from multiple threads.
        public readonly object SyncRoot = new object();

        private RecordMode _mode = RecordMode.Toggle;
        // Default hotkey: Ctrl+Alt+Space. The old default (Shift+Z) swallowed every
        // capital Z typed anywhere on the system while in Toggle mode. New installs
        // only — existing settings.json values are untouched by design.
        private Key _recordHotkey = Key.Space;
        private ModifierKeys _hotkeyModifiers = ModifierKeys.Control | ModifierKeys.Alt;
        private string _transcriptionModel = "parakeet-tdt-0.6b-v3-int8";
        private TranscriptionPreset _transcriptionPreset = TranscriptionPreset.Balanced;
        private bool _enableVAD = true;

        public RecordMode Mode
        {
            get => _mode;
            set => _mode = Enum.IsDefined(typeof(RecordMode), value) ? value : RecordMode.PushToTalk;
        }

        public Key RecordHotkey
        {
            get => _recordHotkey;
            set => _recordHotkey = Enum.IsDefined(typeof(Key), value) ? value : Key.Space;
        }

        public ModifierKeys HotkeyModifiers
        {
            get => _hotkeyModifiers;
            set => _hotkeyModifiers = value;
        }

        // COMPAT: existing users' settings.json on disk uses the legacy key "WhisperModel"
        // (pre-rename). JsonPropertyName keeps serialization byte-compatible both directions —
        // do NOT remove this attribute or change the key.
        [JsonPropertyName("WhisperModel")]
        public string TranscriptionModel
        {
            get => _transcriptionModel;
            set => _transcriptionModel = string.IsNullOrWhiteSpace(value) ? "parakeet-tdt-0.6b-v3-int8" : value;
        }

        public TranscriptionPreset TranscriptionPreset
        {
            get => _transcriptionPreset;
            set => _transcriptionPreset = Enum.IsDefined(typeof(TranscriptionPreset), value) ? value : TranscriptionPreset.Balanced;
        }

        // BeamSize is driven by TranscriptionPreset (Speed/Balanced/Accuracy)
        public int BeamSize => TranscriptionPresetConfig.GetPresetConfig(_transcriptionPreset).BeamSize;

        public bool EnableVAD
        {
            get => _enableVAD;
            set => _enableVAD = value;
        }

        public bool MinimizeToTray { get; set; } = true;
        // Legacy: kept for settings.json compat; UI removed 2026-07-17, Parakeet auto-detects language.
        public string Language { get; set; } = "en";
        // Optional local speech translation. Off by default so upgrades preserve the
        // existing multilingual transcription behavior. Canary requires an explicit
        // source language; the first supported set is Spanish, French, and German.
        public bool TranslateToEnglish { get; set; } = false;
        public string TranslationSourceLanguage { get; set; } = "es";
        public int SelectedMicrophoneIndex { get; set; } = -1; // -1 = default device
        public string? SelectedMicrophoneName { get; set; }
        public bool AutoPaste { get; set; } = true;

        // The small pill at the bottom-centre of the screen while recording/transcribing.
        // A settings.json written before this existed has no key and loads as true.
        public bool ShowRecordingIndicator { get; set; } = true;

        // Clinical pilot opt-out: when false, transcriptions are never written to TranscriptionHistory
        // (and therefore never persisted to settings.json). Defaults true to match current behavior;
        // a site that previously set this false in settings.json keeps that preference on upgrade.
        public bool EnableHistory { get; set; } = true;

        public List<TranscriptionHistoryItem> TranscriptionHistory { get; set; } = new List<TranscriptionHistoryItem>();
        public List<CustomShortcut> CustomShortcuts { get; set; } = new List<CustomShortcut>();
        public List<CustomDictionaryEntry> CustomDictionary { get; set; } = new List<CustomDictionaryEntry>();

        public string? LicenseKey { get; set; } = null;
        public bool IsProLicense { get; set; } = false;

        // On startup, check GitHub Releases for a newer VoiceLite version and surface a
        // non-blocking tray balloon. Default-on for consumer installs; IT admins on
        // Intune-managed fleets can turn it off centrally via this settings.json field.
        public bool CheckForUpdates { get; set; } = true;

        // When the user clicks "Skip this version" on an update balloon, the version is
        // recorded here so we don't keep nagging until a newer release lands.
        public string? SkippedUpdateVersion { get; set; } = null;
    }

    public static class SettingsValidator
    {
        public static Settings ValidateAndRepair(Settings? settings)
        {
            if (settings == null)
                return new Settings();

            // A null list or entry in a hand-edited file would make every dictation fail.
            settings.TranscriptionHistory = settings.TranscriptionHistory?.Where(x => x != null).ToList() ?? new();
            settings.CustomShortcuts = settings.CustomShortcuts?.Where(x => x != null).ToList() ?? new();
            settings.CustomDictionary = settings.CustomDictionary?.Where(x => x != null).ToList() ?? new();

            // Validate language code (top 30 language codes retained from the v1 engine + auto-detect)
            var validLanguages = new HashSet<string>
            {
                "auto", "en", "zh", "de", "es", "ru", "ko", "fr", "ja", "pt", "tr",
                "pl", "ca", "nl", "ar", "sv", "it", "id", "hi", "fi", "vi",
                "he", "uk", "el", "ms", "cs", "ro", "da", "hu", "ta", "no"
            };
            if (!validLanguages.Contains(settings.Language))
            {
                settings.Language = "en";
            }

            var validTranslationLanguages = new HashSet<string>
            {
                "es", "fr", "de"
            };
            if (!validTranslationLanguages.Contains(settings.TranslationSourceLanguage))
            {
                settings.TranslationSourceLanguage = "es";
            }

            // Validate microphone index
            if (settings.SelectedMicrophoneIndex < -1)
            {
                settings.SelectedMicrophoneIndex = -1;
            }

            // -1 = default device, which never carries a name. v2.4.1 saved the combo text
            // "Default Microphone" with it; the recorder resolves by name first, so that made
            // it log "saved microphone not found" on every single recording.
            if (settings.SelectedMicrophoneIndex == -1)
            {
                settings.SelectedMicrophoneName = null;
            }

            return settings;
        }
    }
}
