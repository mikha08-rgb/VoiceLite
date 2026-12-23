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

        [Fact]
        public void DecodeInPieces_JoinsTextInOrder_AndSkipsEmptyResults()
        {
            var results = new Queue<string>(new[] { " One.", "", "Two. ", "Three." });
            int decodedSamples = 0;
            var audio = new float[60 * Rate];

            var text = SpeechSplitter.DecodeInPieces(audio, piece =>
            {
                decodedSamples += piece.Length - 2 * SpeechSplitter.PaddingSamples;
                return results.TryDequeue(out var next) ? next : "";
            }, CancellationToken.None);

            text.Should().Be("One. Two. Three.");
            decodedSamples.Should().Be(audio.Length);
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

        [Fact]
        public void StuckOutput_IsDecodedAgainInHalves_CoveringTheSameAudio()
        {
            var audio = new float[15 * Rate];
            var lengths = new List<int>();

            var text = SpeechSplitter.DecodeInPieces(audio, piece =>
            {
                lengths.Add(piece.Length - 2 * SpeechSplitter.PaddingSamples);
                return lengths.Count == 1
                    ? "First " + string.Concat(Enumerable.Repeat("In ", 200))
                    : $"Part {lengths.Count - 1}.";
            }, CancellationToken.None);

            text.Should().Be("Part 1. Part 2.");
            lengths.Skip(1).Sum().Should().Be(audio.Length);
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
            calls.Should().BeLessThan(20);
        }

        [Fact]
        public void OrdinaryRepetition_IsLeftAlone()
        {
            const string spoken = "No, no, no, no. It cost 1,000,000,000 and it went on and on and on.";

            SpeechSplitter.DecodeInPieces(new float[12 * Rate], _ => spoken, CancellationToken.None)
                .Should().Be(spoken);
        }

        [Fact]
        public void EachPiece_IsDecodedWithSilenceAroundUnchangedAudio()
        {
            var audio = Tone(3);
            float[]? decoded = null;

            SpeechSplitter.DecodeInPieces(audio, piece => { decoded = piece; return "text"; }, CancellationToken.None);

            int pad = SpeechSplitter.PaddingSamples;
            decoded![..pad].Should().OnlyContain(x => x == 0f);
            decoded[^pad..].Should().OnlyContain(x => x == 0f);
            decoded[pad..^pad].Should().Equal(audio);
        }
    }
}
