using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
        public void RecoverInterruptedInstall_LeftoverTempFolder_IsNeverMadeTheLiveModel()
        {
            // Killed while unpacking a first install: every file is there, the last one is cut short.
            var manifest = CreateManifest();
            var tempDirectory = manifest.ModelDirectory + ".tmp-interrupted";
            WriteRequiredModel(tempDirectory, "half of a mod");

            var result = ModelInstaller.RecoverInterruptedInstall(manifest);

            result.Should().Be(ModelRecoveryResult.NoWorkingModelFound);
            Directory.Exists(manifest.ModelDirectory).Should().BeFalse("the download must be offered again");
            Directory.Exists(tempDirectory).Should().BeFalse();
        }

        [Theory]
        [InlineData(ModelResolverService.ParakeetModelId)]
        [InlineData(TranslationModelResolverService.ModelId)]
        public void CutShortEncoder_CountsAsNotInstalled_ForBothModels(string modelId)
        {
            bool parakeet = modelId == ModelResolverService.ParakeetModelId;
            var live = Path.Combine(tempRoot, "models",
                parakeet ? ModelResolverService.ParakeetDirName : TranslationModelResolverService.ModelFolderName);
            var manifest = DownloadEndpoints.GetManifestForFileName(modelId, live);
            bool ResolverFindsIt() => parakeet
                ? new ModelResolverService(tempRoot, null, tempRoot).GetAvailableModelPaths().Any()
                : new TranslationModelResolverService(tempRoot, tempRoot).IsModelInstalled();

            var model = OnnxBytes(graphLength: 5_000);
            Directory.CreateDirectory(live);
            foreach (var file in manifest.RequiredFiles)
                File.WriteAllBytes(Path.Combine(live, file), file.EndsWith(".onnx") ? model : new byte[] { 65 });
            ModelInstaller.HasRequiredModelFiles(manifest).Should().BeTrue();
            ResolverFindsIt().Should().BeTrue();

            File.WriteAllBytes(Path.Combine(live, "encoder.int8.onnx"), model[..3_000]);
            ModelInstaller.HasRequiredModelFiles(manifest).Should().BeFalse("Settings must offer the download");
            ResolverFindsIt().Should().BeFalse("the startup download must open again");
            ModelInstaller.RecoverInterruptedInstall(manifest).Should().Be(ModelRecoveryResult.NoWorkingModelFound);
        }

        [Fact]
        public void ModelFileCheck_RejectsEveryCutInsideTheNetwork_AndOnlyWhatIsCertain()
        {
            var path = Path.Combine(tempRoot, "encoder.int8.onnx");
            var model = OnnxBytes(graphLength: 300);
            int networkEnd = model.Length - 4; // the last 4 bytes are the opset field
            for (int length = 1; length <= model.Length; length++)
            {
                File.WriteAllBytes(path, model[..length]);
                if (length < networkEnd && length is not (2 or 17 or 24)) // cuts between two fields
                    ModelFileCheck.IsCutShort(path).Should().BeTrue($"{length} of {model.Length} bytes");
            }
            ModelFileCheck.IsUsable(path).Should().BeTrue("the whole file is fine");

            File.WriteAllBytes(path, new byte[model.Length]);
            ModelFileCheck.IsUsable(path).Should().BeFalse("all zeros");
            File.WriteAllText(path, "some other format");
            ModelFileCheck.IsUsable(path).Should().BeTrue("unfamiliar is not proof");

            File.WriteAllBytes(path, model[..100]);
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
                ModelFileCheck.IsCutShort(path).Should().BeFalse("a locked file is not proof");
        }

        // The same leading fields as the real files: format version, producer name and version,
        // then the network, then the opset.
        private static byte[] OnnxBytes(int graphLength)
        {
            using var stream = new MemoryStream();
            stream.Write(new byte[] { 0x08, 0x08, 0x12, 0x0D });
            stream.Write(System.Text.Encoding.ASCII.GetBytes("onnx.quantize"));
            stream.Write(new byte[] { 0x1A, 0x05 });
            stream.Write(System.Text.Encoding.ASCII.GetBytes("0.1.0"));
            stream.Write(new byte[] { 0x3A, (byte)(graphLength & 0x7F | 0x80), (byte)(graphLength >> 7) });
            stream.Write(new byte[graphLength]);
            stream.Write(new byte[] { 0x42, 0x02, 0x10, 0x11 });
            return stream.ToArray();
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
            parakeet.DownloadUri.AbsoluteUri.Should().StartWith(
                "https://github.com/mikha08-rgb/VoiceLite/releases/download/model-parakeet-v3-2026-12/");
            parakeet.FallbackDownloadUri!.AbsoluteUri.Should().StartWith(
                "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/");
            canary.FallbackDownloadUri.Should().BeNull();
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

        [Theory]
        [InlineData("404")]
        [InlineData("wrong-length")]
        [InlineData("short-body")]
        [InlineData("wrong-hash")]
        [InlineData("network")]
        [InlineData("network-mid-download")]
        public async Task InstallAsync_FirstAddressFails_InstallsFromFallback(string failure)
        {
            var (manifest, archive) = CreateInstallableManifest();
            var handler = new TwoAddressHandler(
                () => FailingResponse(failure, archive),
                () => Ok(new ByteArrayContent(archive)));
            using var httpClient = new HttpClient(handler);

            await new ModelInstaller(httpClient).InstallAsync(
                manifest, progress: null, CancellationToken.None);

            handler.Requests.Should().Equal(manifest.DownloadUri, manifest.FallbackDownloadUri!);
            ModelInstaller.HasRequiredModelFiles(manifest).Should().BeTrue();
        }

        [Fact]
        public async Task InstallAsync_FirstAddressWorks_NeverAsksTheFallback()
        {
            var (manifest, archive) = CreateInstallableManifest();
            var handler = new TwoAddressHandler(
                () => Ok(new ByteArrayContent(archive)),
                () => throw new InvalidOperationException("fallback must not be used"));
            using var httpClient = new HttpClient(handler);

            await new ModelInstaller(httpClient).InstallAsync(
                manifest, progress: null, CancellationToken.None);

            handler.Requests.Should().Equal(manifest.DownloadUri);
        }

        [Theory]
        [InlineData("404")]
        [InlineData("wrong-hash")]
        public async Task InstallAsync_BothAddressesFail_ThrowsPlainMessageAndKeepsWorkingModel(string failure)
        {
            var (manifest, archive) = CreateInstallableManifest();
            WriteRequiredModel(manifest.ModelDirectory, "known-working-model");
            var handler = new TwoAddressHandler(
                () => FailingResponse(failure, archive),
                () => FailingResponse(failure, archive));
            using var httpClient = new HttpClient(handler);

            Func<Task> act = () => new ModelInstaller(httpClient).InstallAsync(
                manifest, progress: null, CancellationToken.None);

            var error = (await act.Should().ThrowAsync<IOException>()
                .WithMessage("*check your internet connection*")).Which;
            error.Message.Should().NotContainAny("404", "checksum", "bytes", "http");
            error.InnerException.Should().NotBeNull();
            handler.Requests.Should().HaveCount(2);
            File.ReadAllText(Path.Combine(manifest.ModelDirectory, "model.bin"))
                .Should().Be("known-working-model");
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task InstallAsync_UserCancels_DoesNotTryTheFallback(bool duringBody)
        {
            var (manifest, archive) = CreateInstallableManifest();
            using var cts = new CancellationTokenSource();
            var handler = new TwoAddressHandler(
                () =>
                {
                    if (duringBody)
                        return Ok(new StreamContent(new CallbackStream(cts.Cancel)));
                    cts.Cancel();
                    throw new OperationCanceledException(cts.Token);
                },
                () => Ok(new ByteArrayContent(archive)));
            using var httpClient = new HttpClient(handler);

            Func<Task> act = () => new ModelInstaller(httpClient).InstallAsync(
                manifest, progress: null, cts.Token);

            await act.Should().ThrowAsync<OperationCanceledException>();
            handler.Requests.Should().Equal(manifest.DownloadUri);
            Directory.Exists(manifest.ModelDirectory).Should().BeFalse();
        }

        [Fact]
        public async Task InstallAsync_DiskFull_KeepsItsOwnMessageAndDoesNotDownloadAgain()
        {
            var (manifest, archive) = CreateInstallableManifest();
            var diskFull = new IOException("There is not enough space on the disk.", unchecked((int)0x80070070));
            var handler = new TwoAddressHandler(
                () => Ok(new StreamContent(new CallbackStream(() => throw diskFull))),
                () => Ok(new ByteArrayContent(archive)));
            using var httpClient = new HttpClient(handler);

            Func<Task> act = () => new ModelInstaller(httpClient).InstallAsync(
                manifest, progress: null, CancellationToken.None);

            (await act.Should().ThrowAsync<IOException>()).Which.Should().BeSameAs(diskFull);
            handler.Requests.Should().Equal(manifest.DownloadUri);
        }

        private (ModelManifest Manifest, byte[] Archive) CreateInstallableManifest()
        {
            using var buffer = new MemoryStream();
            using (var writer = WriterFactory.OpenWriter(
                       buffer,
                       ArchiveType.Tar,
                       new WriterOptions(CompressionType.BZip2) { LeaveStreamOpen = true }))
            {
                WriteArchiveEntry(writer, new Random(1), "bundle/model.bin", 100_000);
            }

            var archive = buffer.ToArray();
            var manifest = CreateManifest(
                archive.Length,
                Convert.ToHexString(SHA256.HashData(archive))) with
            {
                FallbackDownloadUri = new Uri("https://fallback.test/model.tar.bz2")
            };
            return (manifest, archive);
        }

        private static HttpResponseMessage Ok(HttpContent content) =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = content };

        private static HttpResponseMessage FailingResponse(string failure, byte[] archive)
        {
            switch (failure)
            {
                case "404":
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                case "wrong-length": // announced in Content-Length
                    return Ok(new ByteArrayContent(new byte[archive.Length + 1]));
                case "short-body": // no Content-Length, stream just ends early
                    return Ok(new StreamContent(new CallbackStream(() => { })));
                case "wrong-hash":
                    return Ok(new ByteArrayContent(new byte[archive.Length]));
                case "network":
                    throw new HttpRequestException("No such host is known.");
                case "network-mid-download":
                    return Ok(new StreamContent(new CallbackStream(
                        () => throw new IOException("The connection was reset."))));
                default:
                    throw new ArgumentOutOfRangeException(nameof(failure));
            }
        }

        /// <summary>Serves 100 bytes, then runs the callback on the next read and ends.</summary>
        private sealed class CallbackStream : MemoryStream
        {
            private readonly Action onSecondRead;
            private int reads;

            public CallbackStream(Action onSecondRead) : base(new byte[100]) =>
                this.onSecondRead = onSecondRead;

            public override bool CanSeek => false; // no Content-Length

            public override ValueTask<int> ReadAsync(
                Memory<byte> buffer,
                CancellationToken cancellationToken = default)
            {
                if (++reads == 2)
                    onSecondRead();
                cancellationToken.ThrowIfCancellationRequested();
                return base.ReadAsync(buffer, cancellationToken);
            }
        }

        private sealed class TwoAddressHandler : HttpMessageHandler
        {
            private readonly Func<HttpResponseMessage> first;
            private readonly Func<HttpResponseMessage> fallback;

            public TwoAddressHandler(
                Func<HttpResponseMessage> first,
                Func<HttpResponseMessage> fallback)
            {
                this.first = first;
                this.fallback = fallback;
            }

            public List<Uri> Requests { get; } = new();

            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request,
                CancellationToken cancellationToken)
            {
                Requests.Add(request.RequestUri!);
                return Task.FromResult(
                    request.RequestUri!.Host == "fallback.test" ? fallback() : first());
            }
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
