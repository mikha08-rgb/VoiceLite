using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;

namespace VoiceLite.Services.Audio
{
    /// <summary>
    /// Cuts long recordings into short pieces for the Canary translation model, which
    /// silently drops sentences from about 30 s of audio and throws a native error at
    /// about 90 s. Cuts land in the quietest spot in reach: normally the pause between
    /// two sentences, or the weakest moment when the speaker never pauses. Pieces are
    /// back to back, so no audio is lost or decoded twice.
    /// </summary>
    internal static class SpeechSplitter
    {
        private const int SampleRate = 16000;
        internal const int MaxPieceSamples = 20 * SampleRate;
        private const int EarliestCut = 10 * SampleRate;
        private const int PreferredCut = 15 * SampleRate;
        // Kept back for the last piece: a scrap of a word on its own translates badly.
        internal const int MinPieceSamples = 5 * SampleRate;

        // Silence added around each piece, in the order tried. The model often returns nothing
        // at all, or gets stuck, on perfectly clear speech, and a slightly different start gets
        // it going again. Without silence it returned nothing for 40 of 122 short Spanish clips,
        // with 0.6 s for 1. It returned nothing for noise either way, so retrying invents no text.
        internal static readonly int[] PaddingsTried = { SampleRate * 6 / 10, SampleRate * 3 / 10, 0 };

        private const int FrameSamples = SampleRate / 50; // 20 ms
        private const int QuietFrames = 20;               // 400 ms: favours sentence pauses over commas

        // The model sometimes gets stuck and repeats one fragment ("In In In In...") until it
        // runs out of room, losing the rest of the piece.
        private static readonly Regex StuckRepeat = new(@"(\S.{0,15}?)\1{7,}", RegexOptions.Compiled);

        internal static List<(int Start, int Length)> Split(float[] samples)
        {
            var pieces = new List<(int Start, int Length)>();
            int start = 0;
            while (samples.Length - start > MaxPieceSamples)
            {
                int latestCut = Math.Min(MaxPieceSamples, samples.Length - start - MinPieceSamples);
                int length = FindQuietestCut(samples, start, EarliestCut, latestCut, PreferredCut);
                pieces.Add((start, length));
                start += length;
            }
            pieces.Add((start, samples.Length - start));
            return pieces;
        }

        /// <summary>
        /// Decodes the pieces in order and joins their text. A native decode cannot be
        /// interrupted, so cancellation and the timeout take effect between pieces.
        /// </summary>
        internal static string DecodeInPieces(
            float[] samples, Func<float[], string> decode, CancellationToken cancellationToken)
        {
            var texts = new List<string>();
            foreach (var (start, length) in Split(samples))
            {
                DecodePiece(samples.AsSpan(start, length).ToArray(), decode, texts, cancellationToken);
            }
            return string.Join(" ", texts);
        }

        private static void DecodePiece(
            float[] piece, Func<float[], string> decode, List<string> texts, CancellationToken cancellationToken)
        {
            var text = string.Empty;
            foreach (int padding in PaddingsTried)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var padded = new float[piece.Length + 2 * padding];
                piece.CopyTo(padded, padding);
                var attempt = decode(padded).Trim();
                if (attempt.Length == 0)
                    continue;
                text = attempt;
                if (!StuckRepeat.IsMatch(text))
                    break;
            }

            bool stuck = StuckRepeat.IsMatch(text);
            // Nothing at all may also mean nobody spoke, so that is worth fewer extra decodes.
            if (piece.Length >= (stuck ? MinPieceSamples : 2 * MinPieceSamples) && (stuck || text.Length == 0))
            {
                // Different audio boundaries get it going: decode the two halves instead.
                int cut = FindQuietestCut(piece, 0, piece.Length / 3, piece.Length * 2 / 3, piece.Length / 2);
                DecodePiece(piece[..cut], decode, texts, cancellationToken);
                DecodePiece(piece[cut..], decode, texts, cancellationToken);
                return;
            }

            if (stuck)
                text = StuckRepeat.Replace(text, "$1").Trim();

            if (text.Length > 0)
                texts.Add(text);
        }

        /// <summary>Middle of the quietest 400 ms, as an offset from <paramref name="start"/>.</summary>
        private static int FindQuietestCut(
            float[] samples, int start, int earliestCut, int latestCut, int preferredCut)
        {
            const int half = QuietFrames / 2 * FrameSamples;
            int bestCut = latestCut;
            double bestEnergy = double.MaxValue;
            for (int cut = earliestCut; cut <= latestCut; cut += FrameSamples)
            {
                double energy = 0;
                for (int i = start + cut - half; i < start + cut + half; i++)
                    energy += samples[i] * samples[i];

                // Equally quiet (digital silence): the cut nearest the preferred one wins.
                if (energy < bestEnergy ||
                    (energy == bestEnergy && Math.Abs(cut - preferredCut) < Math.Abs(bestCut - preferredCut)))
                {
                    bestEnergy = energy;
                    bestCut = cut;
                }
            }
            return bestCut;
        }
    }
}
