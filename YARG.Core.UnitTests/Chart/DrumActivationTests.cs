using NUnit.Framework;
using YARG.Core.Chart;
using YARG.Core.Parsing;
using YARG.Core.UnitTests.Parsing;

namespace YARG.Core.UnitTests.Chart;

public class DrumActivationTests
{
    // The opening tempo puts the Star Power end at a fractional time where subtracting
    // timestamps rounds an exact two-second gap down or an exact ten-second gap up.
    [TestCase(86, 1, 480000, 4)] // Exactly 2 seconds
    [TestCase(86, 1, 480001, 8)] // Just under 2 seconds
    [TestCase(83, 3,  96000, 4)] // Exactly 10 seconds
    [TestCase(83, 3,  95999, 2)] // Just over 10 seconds
    public void FirstGeneratedFillRespectsSpacingLimits(int openingBpm, int openingMeasures,
        int milliBpm, int expectedMeasures)
    {
        const int beat = 192;
        const int measure = 4 * beat;
        int starPowerEnd = openingMeasures * measure;
        var drums = new List<string> { $"0 = S 2 {starPowerEnd}" };
        for (int tick = 0; tick <= starPowerEnd + 12 * measure; tick += beat)
        {
            drums.Add($"{tick} = N 1 0");
        }

        var text = ChartText.Chart(
            ChartText.SongSection(beat),
            ChartText.Section("SyncTrack", "0 = TS 4", $"0 = B {openingBpm * 1000}", $"{starPowerEnd} = B {milliBpm}"),
            ChartText.Section("Events"),
            ChartText.Section("ExpertDrums", drums.ToArray()));

        var chart = SongChart.FromDotChart(ParseSettings.Default_Chart, text.AsSpan());
        var track = chart.FourLaneDrums.GetDifficulty(Difficulty.Expert);
        var fill = track.Phrases.First(p => p.Type == PhraseType.DrumFill);
        Assert.That(fill.TickEnd, Is.EqualTo(starPowerEnd + expectedMeasures * measure));
    }
}
