using NUnit.Framework;
using YARG.Core.Chart;
using YARG.Core.Engine.Drums;
using YARG.Core.Engine.Guitar;
using YARG.Core.Engine.Keys;
using YARG.Core.Engine.Vocals;
using YARG.Core.Game;

namespace YARG.Core.UnitTests.Game;

public class EnginePresetTests
{
    [Test]
    public void DuplicatingAPresetKeepsEveryInstrumentSetting()
    {
        var preset = new EnginePreset("Original", false);
        preset.FiveFretGuitar.SustainDropLeniency = 0.04;
        preset.ProKeys.SustainDropLeniency = 0.045;
        preset.Vocals.PercussionHitWindow = 0.2;

        var copy = (EnginePreset) preset.CopyWithNewName("Copy");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(copy.FiveFretGuitar.SustainDropLeniency, Is.EqualTo(0.04));
            Assert.That(copy.ProKeys.SustainDropLeniency, Is.EqualTo(0.045));
            Assert.That(copy.Vocals.PercussionHitWindow, Is.EqualTo(0.2));
        }
    }

    [TestCase(GameMode.FiveFretGuitar, Instrument.FiveFretBass)]
    [TestCase(GameMode.SixFretGuitar, Instrument.FiveFretBass)]
    [TestCase(GameMode.SixFretGuitar, Instrument.SixFretBass)]
    [TestCase(GameMode.ProKeys, Instrument.FiveFretBass)]
    public void BassScoringFollowsTheSourcePart(GameMode mode, Instrument instrument)
    {
        var profile = new YargProfile { GameMode = mode, CurrentInstrument = instrument };
        var parameters = EnginePreset.Default.CreateParameters(profile)!;

        Assert.That(parameters, Is.TypeOf(mode == GameMode.ProKeys ? typeof(KeysEngineParameters) : typeof(GuitarEngineParameters)));
        Assert.That(parameters.MaxMultiplier, Is.EqualTo(6));
        Assert.That(parameters.StarMultiplierThresholds, Is.EqualTo(new[] { 0.05f, 0.1f, 0.19f, 0.47f, 0.78f, 1.15f }));
    }

    [Test]
    public void ParametersUseTheSelectedPresetAndOwnTheirMutableState()
    {
        var preset = new EnginePreset("Custom");
        preset.SixFretGuitar.HopoLeniency = 0.123;
        var profile = new YargProfile { GameMode = GameMode.SixFretGuitar, CurrentInstrument = Instrument.FiveFretGuitar };
        var first = preset.CreateParameters(profile)!;
        first.SongSpeed = first.HitWindow.Scale = 2;
        first.StarMultiplierThresholds[0] = first.SoloBonusStarMultiplierThresholds[0] = 2;

        var next = (GuitarEngineParameters) preset.CreateParameters(profile)!;
        Assert.That(next.HopoLeniency, Is.EqualTo(0.123));
        Assert.That(next.SongSpeed, Is.EqualTo(1));
        Assert.That(next.HitWindow.Scale, Is.EqualTo(1));
        Assert.That(next.StarMultiplierThresholds[0], Is.EqualTo(0.06f));
        Assert.That(next.SoloBonusStarMultiplierThresholds[0], Is.EqualTo(0.05f));
    }

    [TestCase(Instrument.FourLaneDrums, DrumsEngineParameters.DrumMode.NonProFourLane)]
    [TestCase(Instrument.ProDrums, DrumsEngineParameters.DrumMode.ProFourLane)]
    [TestCase(Instrument.FiveLaneDrums, DrumsEngineParameters.DrumMode.FiveLane)]
    public void EliteControllerUsesTheChartDrumMode(Instrument instrument, DrumsEngineParameters.DrumMode expected)
    {
        var profile = new YargProfile { GameMode = GameMode.EliteDrums, CurrentInstrument = instrument };
        var parameters = (DrumsEngineParameters) EnginePreset.Default.CreateParameters(profile)!;
        Assert.That(parameters.Mode, Is.EqualTo(expected));
    }

    [Test]
    public void VocalParametersRequireTheSessionAndUseItsMicrophonesAndSource()
    {
        var profile = new YargProfile
        {
            GameMode = GameMode.Vocals, CurrentInstrument = Instrument.PartyVocals, CurrentDifficulty = Difficulty.Medium
        };
        Assert.That(EnginePreset.Default.CreateParameters(profile), Is.Null);

        var session = new VocalSessionDefinition(VocalChartSelection.Harmonies, VocalChartSelection.Harmonies, 2);
        var vocals = (VocalsEngineParameters) EnginePreset.Default.CreateParameters(profile, session, singToActivateStarPower: false)!;
        Assert.That(vocals.PartyVocalsMicCount, Is.EqualTo(2));
        Assert.That(vocals.PartyVocalsChartSource, Is.EqualTo(Instrument.Harmony));
        Assert.That(vocals.PointsPerPhrase, Is.EqualTo(800));
        Assert.That(vocals.SingToActivateStarPower, Is.False);
    }

    [TestCase(GameMode.EliteDrums, Instrument.EliteDrums)]
    [TestCase(GameMode.FiveLaneDrums, Instrument.ProDrums)]
    [TestCase(GameMode.ProKeys, Instrument.SixLaneKeys)]
    [TestCase(GameMode.ProGuitar, Instrument.ProGuitar_17Fret)]
    [TestCase(GameMode.Menu, Instrument.FiveFretGuitar)]
    public void UnsupportedPartsHaveNoParameters(GameMode mode, Instrument instrument)
    {
        var profile = new YargProfile { GameMode = mode, CurrentInstrument = instrument };
        Assert.That(EnginePreset.Default.CreateParameters(profile), Is.Null);
    }
}
