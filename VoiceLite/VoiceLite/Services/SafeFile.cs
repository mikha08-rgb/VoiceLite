using System;
using System.IO;
using System.Text;
using System.Threading;

namespace VoiceLite.Services
{
    /// <summary>
    /// Whole-file reads and writes for the files a user cannot afford to lose (settings.json,
    /// license.dat). A write goes to a temp file, is flushed to the disk, and only then replaces
    /// the original, so a power cut leaves either the old file or the new one. A file that another
    /// program holds for a moment (virus scanner, backup) is tried again for up to 0.75 s.
    /// </summary>
    internal static class SafeFile
    {
        private static readonly int[] RetryDelaysMs = { 50, 100, 200, 400 };

        internal static byte[] ReadAllBytes(string path) => WithRetry(() => File.ReadAllBytes(path));

        internal static string ReadAllText(string path) => WithRetry(() => File.ReadAllText(path));

        internal static void WriteAllText(string path, string text, Action<string>? checkTempFile = null) =>
            WriteAllBytes(path, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text), checkTempFile);

        /// <param name="checkTempFile">Gets the temp file's path; throwing keeps the original.</param>
        internal static void WriteAllBytes(string path, byte[] bytes, Action<string>? checkTempFile = null)
        {
            string tempPath = path + ".tmp";
            try
            {
                WithRetry(() =>
                {
                    using var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None);
                    stream.Write(bytes, 0, bytes.Length);
                    // Without this the rename can reach the disk before the contents do, and a
                    // power cut leaves a file of the right length that is empty or full of zeros.
                    stream.Flush(flushToDisk: true);
                    return true;
                });
                checkTempFile?.Invoke(tempPath);
                WithRetry(() =>
                {
                    File.Move(tempPath, path, overwrite: true);
                    return true;
                });
            }
            catch
            {
                try { File.Delete(tempPath); }
                catch (Exception ex) { ErrorLogger.LogDebug($"Temp file cleanup failed: {ex.Message}"); }
                throw;
            }
        }

        private static T WithRetry<T>(Func<T> action)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    return action();
                }
                catch (Exception ex) when (attempt < RetryDelaysMs.Length && MayBeBrieflyLocked(ex))
                {
                    Thread.Sleep(RetryDelaysMs[attempt]);
                }
            }
        }

        // ERROR_SHARING_VIOLATION, ERROR_LOCK_VIOLATION, ERROR_USER_MAPPED_FILE. Replacing a file
        // that someone has open is reported as "access denied" instead.
        private static bool MayBeBrieflyLocked(Exception ex) =>
            ex is UnauthorizedAccessException ||
            ex is IOException && ex.HResult is unchecked((int)0x80070020)
                or unchecked((int)0x80070021) or unchecked((int)0x800704C8);
    }
}
