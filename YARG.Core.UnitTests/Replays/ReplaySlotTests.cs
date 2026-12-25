using NUnit.Framework;
using YARG.Core.Chart;
using YARG.Core.Engine;
using YARG.Core.Engine.Guitar;
using YARG.Core.Game;
using YARG.Core.Input;
using YARG.Core.Replays;
using YARG.Core.Replays.Analyzer;
using YARG.Core.UnitTests.Engine;

namespace YARG.Core.UnitTests.Replays;

public class ReplaySlotTests
{
    [Test]
    public void RecordedBotKeepsCalibrationAndReplacementUsesItsOwnDifficulty()
    {
        var chart = new SongChart(480);
        chart.SyncTrack.Tempos.Add(new TempoChange(120, 0, 0));
        chart.SyncTrack.TimeSignatures.Add(new TimeSignatureChange(4, 4, 0, 0, 0, 0, 0, 0));
        var profile = new YargProfile
        {
            GameMode = GameMode.FiveFretGuitar, CurrentInstrument = Instrument.FiveFretGuitar,
            CurrentDifficulty = Difficulty.Hard, IsBot = true, InputCalibrationMilliseconds = 25
        };
        var hard = new InstrumentDifficulty<GuitarNote>(profile.CurrentInstrument, Difficulty.Hard);
        hard.Notes.Add(new GuitarNote(1, GuitarNoteType.Strum, 0, 0, 1, 0, 960, 0));
        chart.FiveFretGuitar.AddDifficulty(Difficulty.Hard, hard);
        var parameters = EnginePreset.Default.FiveFretGuitar.Create(EngineTester.StarMultiplierThresholds,
            EngineTester.SoloBonusStarMultiplierThresholds, false);
        var frame = new ReplayFrame(profile, parameters, new GuitarStats(), []);
        var data = new ReplayData(new(), new(), new(), true, [frame], []);
        var slot = new InstrumentReplaySlot<GuitarNote>(data, frame, chart.FiveFretGuitar);

        var playback = ReplayEngineFactory.RegisterPlayback(new EngineManager(), chart, slot);
        Assert.That(playback.EngineTimeOffset, Is.EqualTo(-0.025));

        var manager = new EngineManager();
        var bot = slot.CloneProfile();
        bot.CurrentDifficulty = Difficulty.Expert;
        BotRegistrationResult Register() => ReplayEngineFactory.RegisterBot(manager, chart, slot, bot, parameters);

        Assert.That(Register(), Is.EqualTo(BotRegistrationResult.MissingDifficulty));
        var expert = new InstrumentDifficulty<GuitarNote>(profile.CurrentInstrument, Difficulty.Expert);
        chart.FiveFretGuitar.AddDifficulty(Difficulty.Expert, expert);
        Assert.That(Register(), Is.EqualTo(BotRegistrationResult.EmptyPart));
        Assert.That(manager.Engines, Is.Empty);

        expert.Notes.Add(new GuitarNote(2, GuitarNoteType.Strum, 0, 0, 1, 0, 960, 0));
        Assert.That(Register(), Is.EqualTo(BotRegistrationResult.Registered));
        var replacement = (EngineManager.EngineContainer<GuitarNote, GuitarEngineParameters, GuitarStats>)
            manager.Engines.Single();
        Assert.That(replacement.EngineTimeOffset, Is.Zero);
        Assert.That(replacement.InstrumentDifficulty.Difficulty, Is.EqualTo(Difficulty.Expert));
        Assert.That(replacement.InstrumentDifficulty.Notes.Single(), Is.Not.SameAs(expert.Notes.Single()));
        Assert.That(slot.PlayedPart, Is.SameAs(hard));
    }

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
