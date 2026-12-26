using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using AwesomeAssertions;
using VoiceLite.Services.Audio;
using Xunit;

namespace VoiceLite.Tests.Services
{
    /// <summary>
    /// Translation of long recordings: the audio is decoded in short pieces because the
    /// Canary model drops sentences, then fails, on long input.
    /// </summary>
    public class SpeechSplitterTests
    {
        private const int Rate = 16000;

        private static float[] Tone(double seconds, float level = 0.3f) =>
            Enumerable.Range(0, (int)(seconds * Rate))
                .Select(i => level * MathF.Sin(i * 0.17f))
                .ToArray();

        private static void Scale(float[] audio, double from, double to, float factor)
        {
            for (int i = (int)(from * Rate); i < (int)(to * Rate); i++)
                audio[i] *= factor;
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(15)]
        public void ShortAudio_StaysInOnePiece(double seconds)
        {
            var audio = Tone(seconds);

            SpeechSplitter.Split(audio).Should().Equal((0, audio.Length));
        }

        [Theory]
        [InlineData(20.001)]
        [InlineData(24)]
        [InlineData(95)]
        [InlineData(300)]
        public void LongAudio_IsCoveredExactlyOnce_InPiecesOfAllowedLength(double seconds)
        {
            var audio = Tone(seconds);
            var random = new Random(7);
            for (int i = 0; i < audio.Length; i++)
                audio[i] *= (float)random.NextDouble();

            var pieces = SpeechSplitter.Split(audio);

            int next = 0;
            foreach (var (start, length) in pieces)
            {
                start.Should().Be(next, "a gap loses words and an overlap repeats them");
                length.Should().BeInRange(SpeechSplitter.MinPieceSamples, SpeechSplitter.MaxPieceSamples);
                next = start + length;
            }
            next.Should().Be(audio.Length);
        }

        [Fact]
        public void Cut_LandsInTheMiddleOfThePause()
        {
            var audio = Tone(25);
            Scale(audio, 12.0, 12.6, 0f);

            var cut = SpeechSplitter.Split(audio)[1].Start / (double)Rate;

            cut.Should().BeInRange(12.15, 12.45);
        }

        [Fact]
        public void Cut_PrefersASentencePauseOverAShortCommaPause()
        {
            var audio = Tone(25);
            Scale(audio, 11.0, 11.15, 0f);
            Scale(audio, 13.0, 13.45, 0f);

            var cut = SpeechSplitter.Split(audio)[1].Start / (double)Rate;

            cut.Should().BeInRange(13.0, 13.45);
        }

        [Fact]
        public void SpeechWithoutAnyPause_IsCutAtItsQuietestPoint()
        {
            var audio = Tone(25);
            Scale(audio, 14.0, 14.4, 0.5f);

            var cut = SpeechSplitter.Split(audio)[1].Start / (double)Rate;

            cut.Should().BeInRange(14.0, 14.4);
        }

        private static int WithoutPadding(float[] piece, int attempt) =>
            piece.Length - 2 * SpeechSplitter.PaddingsTried[attempt];

        [Fact]
        public void DecodeInPieces_JoinsTextInOrder()
        {
            int decodedSamples = 0, calls = 0;
            var audio = new float[60 * Rate];

            var text = SpeechSplitter.DecodeInPieces(audio, piece =>
            {
                decodedSamples += WithoutPadding(piece, 0);
                return $" Part {++calls}. ";
            }, CancellationToken.None);

            text.Should().Be(string.Join(" ", Enumerable.Range(1, calls).Select(i => $"Part {i}.")));
            decodedSamples.Should().Be(audio.Length);
        }

        private static float[] Hiss(double seconds, float level)
        {
            var random = new Random(3);
            return Enumerable.Range(0, (int)(seconds * Rate))
                .Select(_ => level * (2 * (float)random.NextDouble() - 1))
                .ToArray();
        }

        [Fact]
        public void Dictation_ClearSpeechThatCameBackEmpty_IsTriedAgain()
        {
            var audio = Hiss(12, 0.002f);
            Tone(3, 0.05f).CopyTo(audio, 4 * Rate);
            var lengths = new List<int>();

            var text = SpeechSplitter.DecodeInPieces(audio, piece =>
            {
                lengths.Add(piece.Length);
                return piece.Length == audio.Length ? "" : "Hello.";
            }, CancellationToken.None, forTranslation: false);

            text.Should().Be("Hello.");
            lengths[0].Should().Be(audio.Length, "silence around clear speech can cost words, so it comes second");
        }

        [Theory]
        [InlineData(0f)]
        [InlineData(0.002f)]
        [InlineData(0.02f)]
        public void Dictation_HissAlone_IsNotTriedAgain(float level)
        {
            int calls = 0;

            var text = SpeechSplitter.DecodeInPieces(
                Hiss(12, level), _ => ++calls == 1 ? "" : "Thank you.", CancellationToken.None, forTranslation: false);

            text.Should().BeEmpty("the model invents words when it is asked about hiss again and again");
            calls.Should().Be(1);
        }

        [Fact]
        public void Dictation_ShortPieceThatStaysEmpty_IsTriedOnlyOnceMore()
        {
            var audio = Hiss(8, 0.002f);
            Tone(1, 0.05f).CopyTo(audio, 4 * Rate);
            int calls = 0;

            SpeechSplitter.DecodeInPieces(
                audio, _ => { calls++; return ""; }, CancellationToken.None, forTranslation: false);

            calls.Should().Be(2, "a third try made the model invent words from doors and chewing");
        }

        [Fact]
        public void Dictation_LoudNoiseWithNobodySpeaking_IsNotTriedAgain()
        {
            var audio = Hiss(12, 0.002f);
            Tone(3, 0.05f).CopyTo(audio, 4 * Rate); // a door or a passing car: loud, but no voice
            int calls = 0;

            var text = SpeechSplitter.DecodeInPieces(
                audio, _ => ++calls == 1 ? "" : "Thank you.", CancellationToken.None,
                forTranslation: false, heardSpeech: false);

            text.Should().BeEmpty("words nobody said must not be typed");
            calls.Should().Be(1);
        }

        [Fact]
        public void Dictation_WordsHeardAtOnce_AreKeptEvenWhenTheDetectorHeardNobody()
        {
            SpeechSplitter.DecodeInPieces(Tone(12), _ => "Hello.", CancellationToken.None,
                forTranslation: false, heardSpeech: false).Should().Be("Hello.");
        }

        [Fact]
        public void Dictation_KeepsWordsThePersonRepeated()
        {
            const string said = "test test test test test test test test test test";

            SpeechSplitter.DecodeInPieces(Tone(12), _ => said, CancellationToken.None, forTranslation: false)
                .Should().Be(said);
        }

        [Fact]
        public void Dictation_AlmostNoAudio_GivesNoTextAndDoesNotThrow()
        {
            SpeechSplitter.DecodeInPieces(new float[100], _ => "", CancellationToken.None, forTranslation: false)
                .Should().BeEmpty();
        }

        [Fact]
        public void DecodeInPieces_StopsBetweenPieces_WhenCancelled()
        {
            using var cts = new CancellationTokenSource();
            int decoded = 0;

            var act = () => SpeechSplitter.DecodeInPieces(new float[120 * Rate], _ =>
            {
                decoded++;
                cts.Cancel();
                return "text";
            }, cts.Token);

            act.Should().Throw<OperationCanceledException>();
            decoded.Should().Be(1);
        }

        [Theory]
        [InlineData("")]
        [InlineData("In In In In In In In In In In")]
        public void EmptyOrStuckOutput_IsTriedAgainWithOtherSilence_OnTheSameAudio(string bad)
        {
            var audio = Tone(5);
            var tried = new List<float[]>();

            var text = SpeechSplitter.DecodeInPieces(audio, piece =>
            {
                tried.Add(piece);
                return tried.Count < 3 ? bad : "Good text.";
            }, CancellationToken.None);

            text.Should().Be("Good text.");
            tried.Should().HaveCount(3);
            for (int i = 0; i < 3; i++)
            {
                int pad = SpeechSplitter.PaddingsTried[i];
                tried[i][..pad].Should().OnlyContain(x => x == 0f);
                tried[i][^pad..].Should().OnlyContain(x => x == 0f);
                tried[i][pad..^pad].Should().Equal(audio);
            }
        }

        [Fact]
        public void GoodFirstResult_IsNotDecodedAgain()
        {
            int calls = 0;

            SpeechSplitter.DecodeInPieces(Tone(5), _ => { calls++; return "text"; }, CancellationToken.None);

            calls.Should().Be(1);
        }

        [Fact]
        public void NoSpeech_GivesNoText_AfterAFewTries()
        {
            int calls = 0;

            SpeechSplitter.DecodeInPieces(new float[15 * Rate], _ => { calls++; return ""; }, CancellationToken.None)
                .Should().BeEmpty();

            calls.Should().Be(3 * SpeechSplitter.PaddingsTried.Length, "the whole piece, then each half once");
        }

        /// <summary>What v2.5.4 spent on this audio: every retry for every piece (a lone piece still gets them all).</summary>
        private static int DecodesWithFullEffort(float[] audio, Func<float[], string> decode)
        {
            int calls = 0;
            foreach (var (start, length) in SpeechSplitter.Split(audio))
                SpeechSplitter.DecodeInPieces(audio.AsSpan(start, length).ToArray(),
                    piece => { calls++; return decode(piece); }, CancellationToken.None);
            return calls;
        }

        private static float[] Noise(double seconds)
        {
            var random = new Random(3);
            return Enumerable.Range(0, (int)(seconds * Rate)).Select(_ => (float)(random.NextDouble() - 0.5) * 0.004f).ToArray();
        }

        /// <summary>Decoder that hears text only in audio containing <paramref name="mark"/>, and only without the first padding.</summary>
        private static Func<float[], string> HearsOnlyOnARetry(float mark, Action? onCall = null) => padded =>
        {
            onCall?.Invoke();
            bool firstPadding = padded[SpeechSplitter.PaddingsTried[0] - 1] == 0f;
            return !firstPadding && Array.IndexOf(padded, mark) >= 0 ? "Heard." : "";
        };

        [Fact]
        public void FiveMinutesOfFaintNoise_StayEmpty_WithFewDecodes()
        {
            int calls = 0;
            var audio = Noise(300);

            SpeechSplitter.DecodeInPieces(audio, _ => { calls++; return ""; }, CancellationToken.None)
                .Should().BeEmpty();

            calls.Should().BeLessThan(DecodesWithFullEffort(audio, _ => "") * 6 / 10);
        }

        [Fact]
        public void ACoughAtTheEndOfALongQuietRecording_DoesNotMakeEveryPieceBeRetried()
        {
            int calls = 0;
            var audio = Noise(300);
            Array.Fill(audio, 0.3f, audio.Length - 3 * Rate, Rate / 4);

            SpeechSplitter.DecodeInPieces(audio, padded =>
            {
                calls++;
                return padded.Contains(0.3f) ? "Uh." : "";
            }, CancellationToken.None).Should().Be("Uh.");

            calls.Should().BeLessThan(
                DecodesWithFullEffort(audio, p => p.Contains(0.3f) ? "Uh." : "") * 6 / 10);
        }

        [Fact]
        public void NinetySeconds_WithSpeechOnlyInTheLastPiece_ThatNeedsTheSecondPadding_IsKept()
        {
            // Not even louder than the rest: short recordings get every retry.
            var audio = Noise(90);
            audio[^(2 * Rate)] = 0.0015f;

            SpeechSplitter.DecodeInPieces(audio, HearsOnlyOnARetry(0.0015f), CancellationToken.None)
                .Should().Be("Heard.");
        }

        [Fact]
        public void SpeechAnywhereInALongQuietRecording_GetsEveryRetry()
        {
            // Ten short words, 6+ dB over the background, more than QuietPiecesRetried alone would cover.
            var audio = Noise(300);
            var pieces = SpeechSplitter.Split(audio);
            for (int i = 0; i < 10; i++)
                Array.Fill(audio, 0.01f, pieces[2 * i].Start + 4 * Rate, Rate / 5);

            var text = SpeechSplitter.DecodeInPieces(audio, HearsOnlyOnARetry(0.01f), CancellationToken.None);

            text.Split("Heard.").Length.Should().BeGreaterThan(10);
        }

        [Fact]
        public void RetriedPieces_KeepTheirPlaceInTheText()
        {
            var audio = Noise(60);
            var pieces = SpeechSplitter.Split(audio);
            pieces.Count.Should().BeGreaterThan(2);
            for (int i = 0; i < pieces.Count; i++)
                audio[pieces[i].Start + Rate] = i + 1;

            var text = SpeechSplitter.DecodeInPieces(audio, padded =>
            {
                int which = (int)padded.Max();
                bool firstPadding = padded[SpeechSplitter.PaddingsTried[0] - 1] == 0f;
                return which == 2 && firstPadding ? "" : $"P{which}.";
            }, CancellationToken.None);

            text.Should().Be(string.Join(" ", Enumerable.Range(1, pieces.Count).Select(i => $"P{i}.")));
        }

        [Theory]
        [InlineData("")]
        [InlineData("First In In In In In In In In In In In In")]
        public void BadOutputOnEveryTry_IsDecodedAgainInHalves_CoveringTheSameAudio(string bad)
        {
            var audio = new float[15 * Rate];
            var halves = new List<int>();
            int calls = 0;

            var text = SpeechSplitter.DecodeInPieces(audio, piece =>
            {
                if (++calls <= SpeechSplitter.PaddingsTried.Length)
                    return bad;
                halves.Add(WithoutPadding(piece, 0));
                return $"Part {halves.Count}.";
            }, CancellationToken.None);

            text.Should().Be("Part 1. Part 2.");
            halves.Sum().Should().Be(audio.Length);
        }

        [Fact]
        public void OutputThatStaysStuck_IsNeverTypedOut_AndDecodingEnds()
        {
            int calls = 0;

            var text = SpeechSplitter.DecodeInPieces(new float[20 * Rate], _ =>
            {
                calls++;
                return "We a" + string.Concat(Enumerable.Repeat("te", 300));
            }, CancellationToken.None);

            text.Length.Should().BeLessThan(60);
            calls.Should().BeLessThan(50);
        }

        [Fact]
        public void OrdinaryRepetition_IsLeftAlone()
        {
            const string spoken = "No, no, no, no. It cost 1,000,000,000 and it went on and on and on.";

            SpeechSplitter.DecodeInPieces(new float[12 * Rate], _ => spoken, CancellationToken.None)
                .Should().Be(spoken);
        }
    }
}
