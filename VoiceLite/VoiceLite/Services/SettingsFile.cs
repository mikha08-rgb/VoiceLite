using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using VoiceLite.Models;

namespace VoiceLite.Services
{
    /// <summary>
    /// Loads and saves settings.json (settings, history, dictionary). The rule it enforces: a file
    /// that could not be loaded is never overwritten unless a copy of it was kept first.
    /// </summary>
    internal sealed class SettingsFile
    {
        private readonly string path;

        internal SettingsFile(string path) => this.path = path;

        /// <summary>
        /// The file on disk holds data we could neither load nor copy, so this session must not
        /// replace it. Stays set until the app is restarted: saving later, once the file can be
        /// opened again, would replace the user's real settings with defaults.
        /// </summary>
        internal bool SavesBlocked { get; private set; }

        /// <summary>A copy holds dictation history, so it is not kept for ever.</summary>
        internal static readonly TimeSpan KeepDamagedCopiesFor = TimeSpan.FromDays(30);

        /// <summary>
        /// Deletes the copies of damaged settings files made before <paramref name="madeBefore"/>.
        /// Clearing the history deletes them all: it is still in them.
        /// </summary>
        internal void DeleteDamagedCopies(DateTime madeBefore)
        {
            try
            {
                string? folder = Path.GetDirectoryName(path);
                if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
                    return;

                foreach (string copy in Directory.GetFiles(folder, Path.GetFileName(path) + ".bad*"))
                {
                    if (File.GetLastWriteTimeUtc(copy) < madeBefore)
                        File.Delete(copy);
                }
            }
            catch (Exception ex)
            {
                ErrorLogger.LogError("Could not delete copies of damaged settings", ex);
            }
        }

        /// <summary>Where the damaged file was copied to, or null if there was none.</summary>
        internal string? DamagedCopyPath { get; private set; }

        /// <summary>
        /// Returns the saved settings, or defaults when there is no file (failure is null) or it
        /// could not be loaded (failure says why, and the file on disk is protected).
        /// </summary>
        internal Settings LoadOrDefault(out Exception? failure)
        {
            failure = null;
            DeleteDamagedCopies(DateTime.UtcNow - KeepDamagedCopiesFor);
            if (!File.Exists(path))
            {
                ErrorLogger.LogMessage("No existing settings found, using defaults");
                return new Settings();
            }

            string json;
            try
            {
                json = SafeFile.ReadAllText(path);
            }
            catch (Exception ex)
            {
                // Locked or access denied: the contents are probably fine.
                SavesBlocked = true;
                failure = ex;
                return new Settings();
            }

            try
            {
                var loaded = JsonSerializer.Deserialize<Settings>(json)
                    ?? throw new InvalidDataException("settings.json holds no settings");
                return SettingsValidator.ValidateAndRepair(loaded);
            }
            catch (Exception ex)
            {
                KeepCopyOrBlockSaves();
                failure = ex;
                return new Settings();
            }
        }

        /// <summary>Replaces settings.json. Does nothing while <see cref="SavesBlocked"/>.</summary>
        internal void Save(string json)
        {
            if (SavesBlocked)
            {
                ErrorLogger.LogWarning("Settings not saved: settings.json could not be read at startup and is left as it is until the next start");
                return;
            }

            SafeFile.WriteAllText(path, json, tempPath =>
            {
                if (JsonSerializer.Deserialize<Settings>(File.ReadAllText(tempPath)) == null)
                    throw new InvalidDataException("Settings deserialized to null");
            });
        }

        /// <summary>
        /// Runs one save at a time, and reports a failure only after letting the next save go
        /// ahead: the report is a message box that can stay open for hours.
        /// </summary>
        internal static async Task SaveThenReportAsync(
            SemaphoreSlim oneAtATime, Action save, Action<Exception> report, CancellationToken cancellationToken)
        {
            Exception? failure = null;
            // ConfigureAwait(false): the Release must not queue behind a busy/blocked dispatcher,
            // or the exit-flush wait on this semaphore can never succeed against an in-flight save.
            await oneAtATime.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await Task.Run(save).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                oneAtATime.Release();
            }

            if (failure != null)
                report(failure);
        }

        private void KeepCopyOrBlockSaves()
        {
            try
            {
                // An earlier copy may be the one that holds the user's history: never replace it.
                string copyPath = path + ".bad";
                if (File.Exists(copyPath))
                    copyPath += $"-{DateTime.Now:yyyyMMdd-HHmmss}";

                SafeFile.WriteAllBytes(copyPath, SafeFile.ReadAllBytes(path));
                DamagedCopyPath = copyPath;
                ErrorLogger.LogWarning($"settings.json could not be loaded; a copy was kept at {copyPath}");
            }
            catch (Exception ex)
            {
                SavesBlocked = true;
                ErrorLogger.LogError("settings.json could not be loaded or copied; it will not be overwritten", ex);
            }
        }
    }
}
