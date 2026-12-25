using System;
using System.IO;

namespace VoiceLite.Services
{
    /// <summary>
    /// Cheap check (a few small reads) that a model file is there and was not cut short. No size
    /// limits: upstream has shipped several valid builds of the same model with different sizes.
    /// </summary>
    internal static class ModelFileCheck
    {
        internal static bool IsUsable(string path)
        {
            var info = new FileInfo(path);
            return info.Exists && info.Length > 0 &&
                !(path.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase) && IsCutShort(path));
        }

        /// <summary>
        /// An .onnx file is a protobuf message: a list of fields, each with its length in front. The
        /// network is one field that is nearly the whole file, so in a file that was only partly
        /// written that length runs past the end, and no ONNX reader can load it. True only when
        /// that is certain; a file that cannot be opened or looks unfamiliar is given the benefit
        /// of the doubt.
        /// </summary>
        internal static bool IsCutShort(string path)
        {
            try
            {
                using var stream = new FileStream(
                    path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 256);
                int first = stream.ReadByte();
                if (first == 0)
                    return true; // never valid; what a power cut leaves of an unflushed file
                if (first != 0x08)
                    return false; // every ONNX model starts with field 1, its format version

                stream.Position = 0;
                while (stream.Position < stream.Length)
                {
                    if (!TryReadVarint(stream, out ulong tag))
                        return true;

                    ulong skip;
                    switch (tag & 7)
                    {
                        case 0:
                            if (!TryReadVarint(stream, out _))
                                return true;
                            skip = 0;
                            break;
                        case 1:
                            skip = 8;
                            break;
                        case 2:
                            if (!TryReadVarint(stream, out skip))
                                return true;
                            break;
                        case 5:
                            skip = 4;
                            break;
                        default:
                            return false;
                    }

                    if (skip > (ulong)(stream.Length - stream.Position))
                        return true;
                    stream.Position += (long)skip;
                }
                return false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ErrorLogger.LogWarning($"Model file check skipped for {path}: {ex.Message}");
                return false;
            }
        }

        // False when the file ends inside the number.
        private static bool TryReadVarint(Stream stream, out ulong value)
        {
            value = 0;
            for (int shift = 0; shift < 64; shift += 7)
            {
                int next = stream.ReadByte();
                if (next < 0)
                    return false;
                value |= (ulong)(next & 0x7F) << shift;
                if (next < 0x80)
                    return true;
            }
            return true;
        }
    }
}
