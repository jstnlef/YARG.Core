using System.Buffers.Binary;
using System.Security.Cryptography;
using NUnit.Framework;
using YARG.Core.Chart;
using YARG.Core.Chart.Hashing;
using YARG.Core.Engine;
using YARG.Core.Replays;

namespace YARG.Core.UnitTests.Replays;

public sealed class ScoringChartTests
{
    private static SongChart Chart() => SongChart.FromDotChart(ParseSettings.Default_Chart, """
        [Song]
        {
          Resolution = 480
        }
        [SyncTrack]
        {
          0 = TS 4
          0 = B 120000
          300 = B 150000
          720 = TS 3
        }
        [HardSingle]
        {
          480 = N 0 0
        }
        [ExpertSingle]
        {
          480 = E solo
          480 = S 2 480
          480 = N 0 0
          480 = N 1 0
          840 = N 2 240
          1080 = E soloend
        }
        [ExpertDoubleBass]
        {
          480 = S 2 480
          480 = N 0 0
          1440 = S 2 480
          1440 = N 2 0
        }
        """);

    [Test]
    public void VersionOnePreservesTheManifestDigest()
    {
        // A reader and writer can round-trip together while breaking every existing manifest.
        var digest = SHA256.HashData(ScoringChartIO.Serialize(Chart()));
        Assert.That(Convert.ToHexString(digest),
            Is.EqualTo("6CC8A1821A8F4A75234B57CCC693187E9C77E607B259A2057EDFB61C3ABE0B92"));
    }

    [Test]
    public void TerminalSoloPreservesTheOriginalChartEnd()
    {
        var chart = Chart();
        chart.FiveFretBass = new(Instrument.FiveFretBass);
        Assert.That(chart.GetLastTick(), Is.EqualTo(1080));

        var bytes = ScoringChartIO.Serialize(chart);
        var copy = ScoringChartIO.Deserialize(bytes);
        Assert.That(copy.GetLastTick(), Is.EqualTo(chart.GetLastTick()));
        Assert.That(copy.GetEndTime(), Is.EqualTo(chart.GetEndTime()).Within(1e-9));
        Assert.That(ScoringChartIO.Serialize(copy), Is.EqualTo(bytes));
    }

    [Test]
    public void PreservesScoringAndUnisonContextAcrossInstruments()
    {
        var chart = Chart();
        // The parser also creates empty lower levels. Make Expert the unison source here.
        foreach (var difficulty in Enum.GetValues<Difficulty>().Where(d => d < Difficulty.Expert))
        {
            chart.FiveFretBass.RemoveDifficulty(difficulty);
        }
        var bytes = ScoringChartIO.Serialize(chart);
        var copy = ScoringChartIO.Deserialize(bytes);
        var part = copy.FiveFretGuitar.GetDifficulty(Difficulty.Expert);
        Assert.That(part.Notes[0].ChildNotes.Count, Is.EqualTo(1));
        Assert.That(part.Notes[0].ChildNotes[0].NextNote, Is.SameAs(part.Notes[1]));
        Assert.That(part.Notes[1].PreviousNote, Is.SameAs(part.Notes[0]));
        Assert.That(copy.SyncTrack.TimeSignatures, Is.EqualTo(chart.SyncTrack.TimeSignatures));
        Assert.That(copy.SyncTrack.Tempos, Is.EqualTo(chart.SyncTrack.Tempos));
        Assert.That(copy.GetEndTime(), Is.EqualTo(chart.GetEndTime()).Within(1e-9));
        Assert.That(copy.FiveFretBass.GetDifficulty(Difficulty.Expert).Notes, Has.Count.EqualTo(2));
        Assert.That(EngineManager.GetUnisonPhrases(part, copy, false), Has.Count.EqualTo(1));
        Assert.That(BTrackHasher.TryCalculateTrackHash(chart, part.Instrument, part.Difficulty, out var original));
        Assert.That(BTrackHasher.TryCalculateTrackHash(copy, part.Instrument, part.Difficulty, out var restored));
        Assert.That(restored.Hash, Is.EqualTo(original.Hash));
        Assert.That(ScoringChartIO.Serialize(copy), Is.EqualTo(bytes));
    }

    [Test]
    public void IncludesAllDifficultiesAndOmitsDisplayText()
    {
        var chart = Chart();
        var bytes = ScoringChartIO.Serialize(chart);
        var copy = ScoringChartIO.Deserialize(bytes);
        Assert.That(copy.FiveFretGuitar.GetDifficulty(Difficulty.Hard).Notes, Has.Count.EqualTo(1));
        Assert.That(copy.FiveFretGuitar.GetDifficulty(Difficulty.Expert).Notes, Has.Count.EqualTo(2));
        chart.GlobalEvents.Add(new TextEvent("private title", 0, 0));
        Assert.That(ScoringChartIO.Serialize(chart), Is.EqualTo(bytes));
        chart.FiveFretGuitar.RemoveDifficulty(Difficulty.Hard);
        Assert.That(ScoringChartIO.Serialize(chart), Is.Not.EqualTo(bytes));
    }

    [Test]
    public void RejectsMalformedOrUnboundedInput()
    {
        var bytes = ScoringChartIO.Serialize(Chart());
        for (int length = 0; length < bytes.Length; length++)
        {
            Assert.Throws<InvalidDataException>(() => ScoringChartIO.Deserialize(bytes[..length]));
        }
        Assert.Throws<InvalidDataException>(() => ScoringChartIO.Deserialize([.. bytes, 0]));
        Assert.Throws<InvalidDataException>(() => ScoringChartIO.Deserialize(new byte[ScoringChartIO.MaxBytes + 1]));
        Reject(0, 0); // Magic
        Reject(4, ScoringChartIO.Version + 1);
        Reject(8, 0); // Resolution
        Reject(12, uint.MaxValue); // End tick
        Reject(20, int.MaxValue); // Tempo count
        Reject(32, 0x7ff80000); // NaN tempo

        void Reject(int offset, uint value)
        {
            var invalid = bytes.ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(invalid.AsSpan(offset), value);
            Assert.Throws<InvalidDataException>(() => ScoringChartIO.Deserialize(invalid));
        }
    }
}
