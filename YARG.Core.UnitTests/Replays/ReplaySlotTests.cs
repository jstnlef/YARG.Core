using NUnit.Framework;
using YARG.Core.Chart;
using YARG.Core.Engine.Guitar;
using YARG.Core.Game;
using YARG.Core.Input;
using YARG.Core.Replays;
using YARG.Core.Replays.Analyzer;
using YARG.Core.UnitTests.Engine;

namespace YARG.Core.UnitTests.Replays;

public class ReplaySlotTests
{
    [TestCase(Instrument.FiveFretGuitar)]
    [TestCase(Instrument.SixFretGuitar)]
    public void LeftHandedPlaybackKeepsRecordedOrientationAndSource(Instrument instrument)
    {
        var chart = new SongChart(480);
        chart.SyncTrack.Tempos.Add(new TempoChange(120, 0, 0));
        chart.SyncTrack.TimeSignatures.Add(new TimeSignatureChange(4, 4, 0, 0, 0, 0, 0, 0));
        var source = instrument.IsSixFret() ? chart.SixFretGuitar : chart.FiveFretGuitar;
        var part = new InstrumentDifficulty<GuitarNote>(instrument, Difficulty.Hard);
        part.Notes.Add(new GuitarNote(1, GuitarNoteType.Strum, 0, 0, 1, 0, 960, 0));
        source.AddDifficulty(Difficulty.Hard, part);

        var profile = new YargProfile
        {
            GameMode = GameMode.SixFretGuitar, CurrentInstrument = instrument,
            CurrentDifficulty = Difficulty.Hard, LeftyFlip = true
        };
        var parameters = EnginePreset.Default.SixFretGuitar.Create(EngineTester.StarMultiplierThresholds,
            EngineTester.SoloBonusStarMultiplierThresholds, false);
        parameters.SongSpeed = 1;
        var frame = new ReplayFrame(profile, parameters, new GuitarStats(),
        [
            GameInput.Create(.95, GuitarAction.Fret4, true),
            GameInput.Create(1, GuitarAction.StrumDown, true),
            GameInput.Create(1.05, GuitarAction.StrumDown, false)
        ]);
        var info = new ReplayInfo("", "", ReplayIO.REPLAY_VERSIONS.CURRENT, ReplayIO.ENGINE_VERSION,
            default, "", "", "", default, default, 1, 3, 0, default, [], false, []);
        var analyzer = new ReplayAnalyzer(chart, info, new ReplayData(new(), new(), new(), true, [frame], []));

        profile.LeftyFlip = false;
        profile.CurrentInstrument = Instrument.FiveFretBass;
        profile.CurrentDifficulty = Difficulty.Expert;
        var slot = (InstrumentReplaySlot<GuitarNote>) analyzer.Slots.Single();
        Assert.That(slot.Instrument, Is.EqualTo(instrument));
        Assert.That(slot.Difficulty, Is.EqualTo(Difficulty.Hard));
        Assert.That(slot.GetPart(Difficulty.Hard, leftyFlip: true), Is.SameAs(slot.PlayedPart));
        Assert.That(slot.PlayedPart.Notes.Single().Fret, Is.EqualTo((int) SixFretGuitarFret.White1));
        Assert.That(slot.GetPart(Difficulty.Hard, leftyFlip: false)!.Notes.Single().Fret,
            Is.EqualTo((int) SixFretGuitarFret.Black1));
        Assert.That(slot.GetPart(Difficulty.Expert, leftyFlip: false), Is.Null);
        Assert.That(analyzer.Analyze().Single().ResultStats.NotesHit, Is.EqualTo(1));
        Assert.That(part.Notes.Single().Fret, Is.EqualTo(1));
    }
}
