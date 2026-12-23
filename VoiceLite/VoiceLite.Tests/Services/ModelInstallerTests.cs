using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using SharpCompress.Common;
using SharpCompress.Writers;
using VoiceLite.Services;
using Xunit;

namespace VoiceLite.Tests.Services
{
    public sealed class ModelInstallerTests : IDisposable
    {
        private readonly string tempRoot = Path.Combine(
            Path.GetTempPath(),
            $"VoiceLite-ModelInstaller-{Guid.NewGuid():N}");

        public ModelInstallerTests()
        {
            Directory.CreateDirectory(tempRoot);
        }

        [Fact]
        public async Task VerifyArchiveAsync_RejectsSizeMismatch()
        {
            var archivePath = Path.Combine(tempRoot, "wrong-size.tar.bz2");
            await File.WriteAllBytesAsync(archivePath, new byte[] { 1, 2, 3 });
            var manifest = CreateManifest(
                archiveSizeBytes: 4,
                archiveSha256: new string('0', 64));

            Func<Task> act = () => ModelInstaller.VerifyArchiveAsync(
                archivePath,
                manifest);

            await act.Should().ThrowAsync<InvalidDataException>()
                .WithMessage("*size mismatch*");
        }

        [Fact]
        public async Task VerifyArchiveAsync_RejectsChecksumMismatch()
        {
            var archivePath = Path.Combine(tempRoot, "wrong-checksum.tar.bz2");
            await File.WriteAllBytesAsync(archivePath, new byte[] { 1, 2, 3, 4 });
            var manifest = CreateManifest(
                archiveSizeBytes: 4,
                archiveSha256: new string('0', 64));

            Func<Task> act = () => ModelInstaller.VerifyArchiveAsync(
                archivePath,
                manifest);

            await act.Should().ThrowAsync<InvalidDataException>()
                .WithMessage("*checksum mismatch*");
        }

        [Fact]
        public void RecoverInterruptedInstall_CrashBetweenRenames_RestoresWorkingBackup()
        {
            var manifest = CreateManifest();
            var backupDirectory = manifest.ModelDirectory + ".backup";
            var tempDirectory = manifest.ModelDirectory + ".tmp-interrupted";

            WriteRequiredModel(backupDirectory, "known-working-model");
            WriteRequiredModel(tempDirectory, "new-model-awaiting-second-rename");

            var result = ModelInstaller.RecoverInterruptedInstall(manifest);

            result.Should().Be(ModelRecoveryResult.RestoredBackup);
            ModelInstaller.HasRequiredModelFiles(manifest).Should().BeTrue();
            File.ReadAllText(Path.Combine(manifest.ModelDirectory, "model.bin"))
                .Should().Be("known-working-model");
            Directory.Exists(backupDirectory).Should().BeFalse();
            Directory.Exists(tempDirectory).Should().BeFalse();
        }

        [Fact]
        public void DownloadManifests_PinExactArchiveIntegrityMetadata()
        {
            var parakeet = DownloadEndpoints.GetManifestForFileName(
                ModelResolverService.ParakeetModelId,
                Path.Combine(tempRoot, "parakeet"));
            var canary = DownloadEndpoints.GetManifestForFileName(
                TranslationModelResolverService.ModelId,
                Path.Combine(tempRoot, "canary"));

            parakeet.ArchiveSizeBytes.Should().Be(488_251_891);
            parakeet.ArchiveSha256.Should().Be(
                "a2bc508667e1016024d4a335627c1f3d866a0b9e70a2279fed299b18e756e3d1");
            canary.ArchiveSizeBytes.Should().Be(153_692_328);
            canary.ArchiveSha256.Should().Be(
                "7a38ed8b13f014ad632b09ff8d22e0c6f1359dd046af9235d281dfae841b9ab9");
        }

        [Fact]
        public async Task InstallAsync_ExtractsRequiredFiles_WhenArchiveHasOtherEntriesBetweenThem()
        {
            // Same shape as the upstream Parakeet bundle (2026-12-14 upload): a README
            // between the model files, test clips after them.
            var random = new Random(20261214);
            var archivePath = Path.Combine(tempRoot, "bundle.tar.bz2");
            using (var archiveStream = File.Create(archivePath))
            using (var writer = WriterFactory.OpenWriter(
                       archiveStream,
                       ArchiveType.Tar,
                       new WriterOptions(CompressionType.BZip2)))
            {
                WriteArchiveEntry(writer, random, "bundle/tokens.txt", 93_939);
                WriteArchiveEntry(writer, random, "bundle/README.md", 4_905);
                WriteArchiveEntry(writer, random, "bundle/model.bin", 300_000);
                WriteArchiveEntry(writer, random, "bundle/test_wavs/en.wav", 184_608);
            }

            var archiveBytes = await File.ReadAllBytesAsync(archivePath);
            var manifest = new ModelManifest(
                "test-model",
                new Uri("https://example.test/model.tar.bz2"),
                Path.Combine(tempRoot, "model"),
                new[] { "tokens.txt", "model.bin" },
                "voicelite-test-model",
                archiveBytes.Length,
                Convert.ToHexString(SHA256.HashData(archiveBytes)),
                ArchiveDiskSpaceBytes: archiveBytes.Length,
                ExtractedDiskSpaceBytes: 1);
            using var httpClient = new HttpClient(new FixedContentHandler(archiveBytes));

            await new ModelInstaller(httpClient).InstallAsync(
                manifest,
                progress: null,
                CancellationToken.None);

            new FileInfo(Path.Combine(manifest.ModelDirectory, "tokens.txt")).Length
                .Should().Be(93_939);
            new FileInfo(Path.Combine(manifest.ModelDirectory, "model.bin")).Length
                .Should().Be(300_000);
            Directory.GetFiles(manifest.ModelDirectory).Should().HaveCount(2);
        }

        private static void WriteArchiveEntry(
            IWriter writer,
            Random random,
            string entryPath,
            int length)
        {
            var contents = new byte[length];
            random.NextBytes(contents);
            using var source = new MemoryStream(contents);
            writer.Write(entryPath, source, DateTime.UtcNow);
        }

        private sealed class FixedContentHandler : HttpMessageHandler
        {
            private readonly byte[] content;

            public FixedContentHandler(byte[] content) => this.content = content;

            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request,
                CancellationToken cancellationToken) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(content)
                });
        }

        private ModelManifest CreateManifest(
            long archiveSizeBytes = 4,
            string? archiveSha256 = null) => new ModelManifest(
                "test-model",
                new Uri("https://example.test/model.tar.bz2"),
                Path.Combine(tempRoot, "model"),
                new[] { "model.bin" },
                "test-model",
                archiveSizeBytes,
                archiveSha256 ?? new string('0', 64),
                ArchiveDiskSpaceBytes: archiveSizeBytes,
                ExtractedDiskSpaceBytes: 1);

        private static void WriteRequiredModel(string directory, string contents)
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "model.bin"), contents);
        }

        public void Dispose()
        {
            try { Directory.Delete(tempRoot, recursive: true); }
            catch { }
        }
    }
}
