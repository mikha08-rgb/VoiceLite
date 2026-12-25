using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using VoiceLite.Models;
using VoiceLite.Services;
using Xunit;

namespace VoiceLite.Tests.Services
{
    public sealed class SettingsFileTests : IDisposable
    {
        private const string Damaged = "{ \"TranscriptionHistory\": [ { \"Text\": \"my old dictation";

        private readonly string dir = Path.Combine(
            Path.GetTempPath(), "VoiceLiteTests", "settings-" + Guid.NewGuid().ToString("N"));

        public SettingsFileTests() => Directory.CreateDirectory(dir);

        public void Dispose()
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
        }

        private string SettingsPath => Path.Combine(dir, "settings.json");

        private static string Json(string language) =>
            JsonSerializer.Serialize(new Settings { Language = language });

        private FileStream LockSettings() =>
            new FileStream(SettingsPath, FileMode.Open, FileAccess.Read, FileShare.None);

        [Fact]
        public void NoFile_IsAFirstStart_NotAFailure()
        {
            var file = new SettingsFile(SettingsPath);

            file.LoadOrDefault(out var failure).Should().NotBeNull();

            failure.Should().BeNull();
            file.Save(Json("de"));
            new SettingsFile(SettingsPath).LoadOrDefault(out _).Language.Should().Be("de");
        }

        [Theory]
        [InlineData(Damaged)]
        [InlineData("")]
        [InlineData("\0\0\0\0")]
        [InlineData("null")]
        public void DamagedFile_IsCopied_BeforeASaveReplacesIt(string contents)
        {
            File.WriteAllText(SettingsPath, contents);
            var file = new SettingsFile(SettingsPath);

            file.LoadOrDefault(out var failure);
            failure.Should().NotBeNull();
            file.Save(Json("de"));

            file.DamagedCopyPath.Should().Be(SettingsPath + ".bad");
            File.ReadAllText(SettingsPath + ".bad").Should().Be(contents);
            new SettingsFile(SettingsPath).LoadOrDefault(out _).Language.Should().Be("de");
        }

        [Fact]
        public void SecondDamagedFile_DoesNotReplaceTheFirstCopy()
        {
            File.WriteAllText(SettingsPath + ".bad", "first");
            File.WriteAllText(SettingsPath, Damaged);
            var file = new SettingsFile(SettingsPath);

            file.LoadOrDefault(out _);

            File.ReadAllText(SettingsPath + ".bad").Should().Be("first");
            file.DamagedCopyPath.Should().NotBe(SettingsPath + ".bad");
            File.ReadAllText(file.DamagedCopyPath!).Should().Be(Damaged);
        }

        [Fact]
        public void DamagedFile_ThatCannotBeCopied_IsNeverOverwritten()
        {
            File.WriteAllText(SettingsPath, Damaged);
            Directory.CreateDirectory(SettingsPath + ".bad.tmp"); // the copy's temp file cannot be created
            var file = new SettingsFile(SettingsPath);

            file.LoadOrDefault(out _);
            file.Save(Json("de"));

            file.SavesBlocked.Should().BeTrue();
            File.ReadAllText(SettingsPath).Should().Be(Damaged);
        }

        [Fact]
        public void LockedFile_IsNeverOverwritten_EvenAfterTheLockIsGone()
        {
            File.WriteAllText(SettingsPath, Json("fr"));
            var file = new SettingsFile(SettingsPath);
            using (LockSettings())
            {
                file.LoadOrDefault(out var failure);
                failure.Should().BeOfType<IOException>();
            }

            file.Save(Json("de"));

            new SettingsFile(SettingsPath).LoadOrDefault(out var nextFailure).Language.Should().Be("fr");
            nextFailure.Should().BeNull();
        }

        [Fact]
        public async Task BrieflyLockedFile_IsStillLoadedAndSaved()
        {
            File.WriteAllText(SettingsPath, Json("fr"));
            var file = new SettingsFile(SettingsPath);

            var readLock = LockSettings();
            var release = Task.Run(async () => { await Task.Delay(120); readLock.Dispose(); });
            file.LoadOrDefault(out var failure).Language.Should().Be("fr");
            failure.Should().BeNull();
            await release;

            var writeLock = LockSettings();
            release = Task.Run(async () => { await Task.Delay(120); writeLock.Dispose(); });
            file.Save(Json("de"));
            await release;

            new SettingsFile(SettingsPath).LoadOrDefault(out _).Language.Should().Be("de");
        }

        [Fact]
        public void Save_ReplacesTheFile_AndKeepsItWhenTheNewContentsAreNotSettings()
        {
            File.WriteAllText(SettingsPath, Json("fr"));
            var oldFile = HardLink.Create(SettingsPath);
            var file = new SettingsFile(SettingsPath);

            file.Save(Json("de"));
            File.ReadAllText(oldFile).Should().Be(Json("fr"));

            file.Invoking(f => f.Save("{ half")).Should().Throw<JsonException>();
            File.ReadAllText(SettingsPath).Should().Be(Json("de"));
            Directory.GetFiles(dir, "*.tmp").Should().BeEmpty();
        }

        [Fact]
        public async Task FailedSave_LetsTheNextSaveRun_WhileItsMessageIsOpen()
        {
            using var oneAtATime = new SemaphoreSlim(1, 1);
            using var messageClosed = new ManualResetEventSlim();
            var messageOpen = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);

            var failing = SettingsFile.SaveThenReportAsync(
                oneAtATime,
                () => throw new IOException("locked"),
                ex => { messageOpen.SetResult(ex); messageClosed.Wait(); },
                CancellationToken.None);
            (await messageOpen.Task).Message.Should().Be("locked");

            // What the exit save does (FlushSettingsOnExit).
            bool exitSaveCanRun = oneAtATime.Wait(0);
            messageClosed.Set();
            await failing;

            exitSaveCanRun.Should().BeTrue("the message box can stay open for hours");
        }

        // TRIPWIRE: MainWindow cannot be constructed in a unit test.
        [Fact]
        public void DamagedCopies_GoAfterThirtyDays_AndAllAtOnceWhenTheHistoryIsCleared()
        {
            string old = SettingsPath + ".bad", recent = SettingsPath + ".bad-20261225-120000";
            File.WriteAllText(old, "old");
            File.WriteAllText(recent, "recent");
            File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-31));

            var file = new SettingsFile(SettingsPath);
            file.LoadOrDefault(out _);
            File.Exists(old).Should().BeFalse();
            File.Exists(recent).Should().BeTrue();

            file.Save("{}");
            file.DeleteDamagedCopies(DateTime.MaxValue);
            File.Exists(recent).Should().BeFalse();
            File.Exists(SettingsPath).Should().BeTrue("only the copies go");
        }

        [Fact]
        public void Wiring_MainWindow_LoadsAndSavesOnlyThroughSettingsFile()
        {
            var source = RepoSourceFile.ReadApp("MainWindow.xaml.cs");

            source.Should().Contain("settings = settingsFile.LoadOrDefault(out var loadFailure);");
            source.Should().Contain("RestoreProAfterFailedLoad(settings, licenseService);");
            source.Should().Contain("saveSettingsSemaphore, WriteSettingsFile, ShowSaveError,");
            source.Split("WriteSettingsFile();").Should().HaveCount(2, "the exit flush uses the same writer");
            source.Replace("SafeFile.", "").Should().NotContain("File.WriteAllText(settingsPath");
        }
    }
}
