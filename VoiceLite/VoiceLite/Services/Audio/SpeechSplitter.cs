using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace VoiceLite.Services.Audio
{
    /// <summary>
    /// Cuts long recordings into short pieces. The Canary translation model silently drops
    /// sentences from about 30 s of audio and throws a native error at about 90 s; Parakeet
    /// can drop sentences too, and takes longer over one long pass. Cuts land in the quietest
    /// spot in reach: normally the pause between two sentences, or the weakest moment when the
    /// speaker never pauses. Pieces are back to back, so no audio is lost or decoded twice.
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
        // Parakeet returns nothing for some quiet recordings with a little hiss in them, whole
        // 30 s takes at a time, and these retries bring the words back. Out of hiss alone it does
        // invent text ("Thank you."), so there only pieces louder than the background are retried,
        // and none when the speech detector heard nobody: a fan, a street or a door is loud too.
        internal static readonly int[] PaddingsTried = { SampleRate * 6 / 10, SampleRate * 3 / 10, 0 };

        // Parakeet gets the plain piece first: with silence around it, it dropped a phrase from
        // one of fifteen clear one-minute recordings, and without it from none. No third try with 0.3 s:
        // it gained nothing on quiet speech and made Parakeet invent words from doors and chewing.
        internal static readonly int[] DictationPaddingsTried = { 0, SampleRate * 6 / 10 };

        // An empty piece costs 8 or more further decodes, and in a long quiet recording nearly every piece
        // is empty. All retries go to each empty piece that is clearly louder than the background,
        // and to this many of the loudest others (so all of them up to 90 s of audio).
        internal const int QuietPiecesRetried = 9;

        private const int FrameSamples = SampleRate / 50; // 20 ms
        private const int QuietFrames = 20;               // 400 ms: favours sentence pauses over commas

        // The model sometimes gets stuck and repeats one fragment ("In In In In...") until it
        // runs out of room, losing the rest of the piece. Only Canary does this: from Parakeet
        // nine times "test" is what the person said.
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
            float[] samples, Func<float[], string> decode, CancellationToken cancellationToken,
            bool forTranslation = true, bool heardSpeech = true)
        {
            var pieces = Split(samples);
            var texts = new List<string>[pieces.Count];
            var empty = new List<int>();
            float[] Audio(int i) => samples.AsSpan(pieces[i].Start, pieces[i].Length).ToArray();

            for (int i = 0; i < pieces.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                texts[i] = new List<string>();
                var piece = Audio(i);
                var first = decode(Pad(piece, (forTranslation ? PaddingsTried : DictationPaddingsTried)[0])).Trim();
                if (first.Length == 0) empty.Add(i);
                else DecodePiece(piece, decode, texts[i], cancellationToken, forTranslation, first);
            }

            if (!heardSpeech && !forTranslation) empty.Clear();
            foreach (int i in WorthRetrying(samples, pieces, empty, forTranslation ? QuietPiecesRetried : 0))
                DecodePiece(Audio(i), decode, texts[i], cancellationToken, forTranslation, first: string.Empty);

            return string.Join(" ", texts.SelectMany(t => t));
        }

        private static IEnumerable<int> WorthRetrying(
            float[] samples, List<(int Start, int Length)> pieces, List<int> empty, int quietPiecesRetried)
        {
            if (empty.Count <= quietPiecesRetried) return empty;

            var frames = new double[samples.Length / FrameSamples];
            if (frames.Length == 0) return Array.Empty<int>(); // under 20 ms holds no word
            for (int f = 0; f < frames.Length; f++)
                for (int i = f * FrameSamples; i < (f + 1) * FrameSamples; i++)
                    frames[f] += samples[i] * samples[i];

            double background = frames.OrderBy(e => e).ElementAt(frames.Length / 10);

            // Loudest 100 ms: enough for one short word in an otherwise quiet piece.
            const int window = 5;
            double Loudest(int p)
            {
                int from = pieces[p].Start / FrameSamples;
                int to = Math.Min(frames.Length, (pieces[p].Start + pieces[p].Length) / FrameSamples);
                double loudest = 0;
                for (int f = from; f + window <= to; f++)
                    loudest = Math.Max(loudest, frames.AsSpan(f, window).ToArray().Average());
                return loudest;
            }

            return empty
                .Select(p => (Piece: p, Level: Loudest(p)))
                .OrderByDescending(x => x.Level)
                .Where((x, rank) => rank < quietPiecesRetried || x.Level > 4 * background) // 4x energy = 6 dB
                .Select(x => x.Piece)
                .ToList();
        }

        private static float[] Pad(float[] piece, int padding)
        {
            var padded = new float[piece.Length + 2 * padding];
            piece.CopyTo(padded, padding);
            return padded;
        }

        /// <param name="first">Result for the first padding, when the caller already has it.</param>
        private static void DecodePiece(
            float[] piece, Func<float[], string> decode, List<string> texts, CancellationToken cancellationToken,
            bool forTranslation, string? first = null)
        {
            bool IsStuck(string t) => forTranslation && StuckRepeat.IsMatch(t);

            var text = string.Empty;
            foreach (int padding in forTranslation ? PaddingsTried : DictationPaddingsTried)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var attempt = first ?? decode(Pad(piece, padding)).Trim();
                first = null;
                if (attempt.Length == 0)
                    continue;
                text = attempt;
                if (!IsStuck(text))
                    break;
            }

            bool stuck = IsStuck(text);
            // Nothing at all may also mean nobody spoke, so that is worth fewer extra decodes.
            if (piece.Length >= (stuck ? MinPieceSamples : 2 * MinPieceSamples) && (stuck || text.Length == 0))
            {
                // Different audio boundaries get it going: decode the two halves instead.
                int cut = FindQuietestCut(piece, 0, piece.Length / 3, piece.Length * 2 / 3, piece.Length / 2);
                DecodePiece(piece[..cut], decode, texts, cancellationToken, forTranslation);
                DecodePiece(piece[cut..], decode, texts, cancellationToken, forTranslation);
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
