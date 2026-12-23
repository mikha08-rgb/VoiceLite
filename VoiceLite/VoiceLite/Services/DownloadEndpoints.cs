namespace VoiceLite.Services
{
    /// <summary>
    /// Centralized download URLs for VoiceLite's Sherpa-ONNX model bundles.
    /// Hosting changes or integrity audits only need to touch this file.
    /// </summary>
    public static class DownloadEndpoints
    {
        private static readonly string[] ParakeetRequiredFiles =
        {
            "encoder.int8.onnx",
            "decoder.int8.onnx",
            "joiner.int8.onnx",
            "tokens.txt"
        };

        /// <summary>
        /// Our own copy of the Parakeet archive (~488MB download), tried first. It holds
        /// encoder.int8.onnx, decoder.int8.onnx, joiner.int8.onnx and tokens.txt.
        /// </summary>
        /// <remarks>
        /// The release tag is dated on purpose: never replace this asset in place, shipped
        /// apps pin its exact size and hash. A new archive gets a new tag.
        /// </remarks>
        public const string ParakeetV3Int8 =
            "https://github.com/mikha08-rgb/VoiceLite/releases/download/model-parakeet-v3-2026-12/sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8.tar.bz2";

        /// <summary>
        /// The same archive at its original k2-fsa address, used when our copy fails.
        /// Upstream replaces this file without notice (twice in late 2026), after which
        /// the size/hash check refuses it, so it is only the fallback.
        /// </summary>
        public const string ParakeetV3Int8Upstream =
            "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8.tar.bz2";

        /// <summary>
        /// Optional local speech-translation model. The int8 bundle is about 154MB
        /// and translates Spanish, French, or German speech directly to English.
        /// </summary>
        /// <remarks>
        /// TODO: mirror this bundle on VoiceLite-controlled hosting for the same
        /// reason documented on <see cref="ParakeetV3Int8Upstream"/>.
        /// </remarks>
        public const string CanaryTranslationInt8 =
            "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-nemo-canary-180m-flash-en-es-de-fr-int8.tar.bz2";

        // Exact GitHub release-asset metadata. If upstream intentionally replaces an
        // archive, review the new contents first, then update size and hash together.
        internal const long ParakeetV3Int8ArchiveSize = 488_251_891;
        internal const string ParakeetV3Int8Sha256 =
            "a2bc508667e1016024d4a335627c1f3d866a0b9e70a2279fed299b18e756e3d1";
        internal const long CanaryTranslationInt8ArchiveSize = 153_692_328;
        internal const string CanaryTranslationInt8Sha256 =
            "7a38ed8b13f014ad632b09ff8d22e0c6f1359dd046af9235d281dfae841b9ab9";

        /// <summary>
        /// Resolves a canonical model id to its download URL, or null if unsupported.
        /// </summary>
        public static string? GetUrlForFileName(string fileName) => fileName switch
        {
            ModelResolverService.ParakeetModelId => ParakeetV3Int8,
            TranslationModelResolverService.ModelId => CanaryTranslationInt8,
            _ => null,
        };

        /// <summary>
        /// Selects the complete integrity/install manifest for a supported model.
        /// Disk allowances intentionally retain the existing conservative preflight
        /// margins rather than using the smaller exact archive sizes.
        /// </summary>
        internal static ModelManifest GetManifestForFileName(
            string fileName,
            string modelDirectory) => fileName switch
        {
            ModelResolverService.ParakeetModelId => new ModelManifest(
                ModelResolverService.ParakeetModelId,
                new System.Uri(ParakeetV3Int8),
                modelDirectory,
                ParakeetRequiredFiles,
                "parakeet",
                ParakeetV3Int8ArchiveSize,
                ParakeetV3Int8Sha256,
                ArchiveDiskSpaceBytes: 700_000_000,
                ExtractedDiskSpaceBytes: 800_000_000,
                FallbackDownloadUri: new System.Uri(ParakeetV3Int8Upstream)),

            TranslationModelResolverService.ModelId => new ModelManifest(
                TranslationModelResolverService.ModelId,
                new System.Uri(CanaryTranslationInt8),
                modelDirectory,
                TranslationModelResolverService.RequiredModelFiles,
                "canary-translation",
                CanaryTranslationInt8ArchiveSize,
                CanaryTranslationInt8Sha256,
                ArchiveDiskSpaceBytes: 200_000_000,
                ExtractedDiskSpaceBytes: 250_000_000),

            _ => throw new System.ArgumentOutOfRangeException(
                nameof(fileName), fileName, "Unsupported model id")
        };
    }
}
