using System.Collections.Generic;
using System.IO;
using System.Linq;
using Melanchall.DryWetMidi.Common;
using Melanchall.DryWetMidi.Core;
using NUnit.Framework;
using YARG.Core.Chart;
using YARG.Core.Chart.Hashing;
using YARG.Core.Parsing;
using YARG.Core.Replays;
using YARG.Core.UnitTests.Parsing;

namespace YARG.Core.UnitTests.Chart;

public class ScanChartCompatibilityTests
{
    [Test]
    public void DotChartGuitar_OverlapNotes_ResolvesSameTypeOverlap()
    {
        var result = CalculateDotChartHash("ExpertSingle", Instrument.FiveFretGuitar,
            "0 = N 0 240",
            "120 = N 0 60");

        Assert.That(ReadNotes(result.BTrack), Is.EqualTo(new List<(long Tick, long Length, uint Type, uint Flags)>
        {
            (0, 120, 2, 1),
            (120, 120, 2, 1),
        }));
        AssertHashMatchesStrippedFile(result);
    }

    [Test]
    public void DotChartGuitar_OverlapStarPower_ResolvesPhraseOverlap()
    {
        var result = CalculateDotChartHash("ExpertSingle", Instrument.FiveFretGuitar,
            "0 = S 2 240",
            "0 = N 0 0",
            "120 = S 2 60",
            "120 = N 1 0");

        Assert.That(ReadSectionPhrases(result.BTrack, 4), Is.EqualTo(new List<(long Tick, long Length)>
        {
            (0, 120),
            (120, 120),
        }));
        AssertHashMatchesStrippedFile(result);
    }

    [Test]
    public void DotChartGuitar_SameFretAfterChord_IsNaturalHopoOnChart()
    {
        var result = CalculateDotChartHash("ExpertSingle", Instrument.FiveFretGuitar,
            "0 = N 0 0",
            "0 = N 1 0",
            "120 = N 0 0");

        Assert.That(ReadNotes(result.BTrack), Is.EqualTo(new List<(long Tick, long Length, uint Type, uint Flags)>
        {
            (0, 0, 2, 1),
            (0, 0, 3, 1),
            (120, 0, 2, 2),
        }));
        AssertHashMatchesStrippedFile(result);
    }

    [Test]
    public void DotChartGuitar_OutOfOrderAndMalformedLines_StillParsesValidNotes()
    {
        var result = CalculateDotChartHash("ExpertSingle", Instrument.FiveFretGuitar,
            "240 = N 2 0",
            "malformed chart line",
            "0 = N 0 0",
            "120 = N 1 0");

        Assert.That(ReadNotes(result.BTrack), Is.EqualTo(new List<(long Tick, long Length, uint Type, uint Flags)>
        {
            (0, 0, 2, 1),
            (120, 0, 3, 2),
            (240, 0, 4, 2),
        }));
        AssertHashMatchesStrippedFile(result);
    }

    [Test]
    public void DotChartGuitar_PhrasesForcesAndTaps_MapsModifiers()
    {
        var result = CalculateDotChartHash("ExpertSingle", Instrument.FiveFretGuitar,
            "0 = S 2 480",
            "0 = E \"solo\"",
            "0 = N 0 0",
            "120 = N 1 0",
            "120 = N 5 0",
            "240 = N 2 0",
            "240 = N 6 0",
            "480 = E \"soloend\"");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ReadSectionPhrases(result.BTrack, 4), Is.EqualTo(new List<(long Tick, long Length)>
            {
                (0, 480),
            }));
            Assert.That(ReadSectionPhrases(result.BTrack, 5), Is.EqualTo(new List<(long Tick, long Length)>
            {
                (0, 481),
            }));
            Assert.That(ReadNotes(result.BTrack), Is.EqualTo(new List<(long Tick, long Length, uint Type, uint Flags)>
            {
                (0, 0, 2, 1),
                (120, 0, 3, 1),
                (240, 0, 4, 4),
            }));
        }
        AssertHashMatchesStrippedFile(result);
    }

    [Test]
    public void DotChartDrums_KickAndCymbal_MapsDrumTypes()
    {
        var result = CalculateDotChartHash("ExpertDrums", Instrument.FourLaneDrums,
            "0 = N 0 0",
            "0 = N 4 0",
            "0 = N 66 0",
            "0 = N 34 0");

        Assert.That(ReadNotes(result.BTrack), Is.EqualTo(new List<(long Tick, long Length, uint Type, uint Flags)>
        {
            (0, 0, 13, 0),
            (0, 0, 17, 16),
        }));
        AssertHashMatchesStrippedFile(result);
    }

    [Test]
    public void DrumTrackHash_PreservesWrittenPadsLengthsAndKicksAcrossKits()
    {
        var text = ChartText.Chart(ChartText.SongSection(), ChartText.SyncSection(), ChartText.Section("Events"),
            ChartText.Section("ExpertDrums", "0 = E [mix 3 drums0d]", "0 = N 1 120", "192 = N 32 0",
                "384 = E [mix 3 drums0dnoflip]", "384 = N 2 0", "384 = N 66 0",
                "576 = N 32 240", "576 = N 0 120"));
        var chart = SongChart.FromDotChart(ParseSettings.Default_Chart, text.AsSpan());
        var playable = chart.ProDrums.GetDifficulty(Difficulty.Expert).Notes;
        Assert.That(playable[0].Pad, Is.EqualTo((int) FourLaneDrumPad.YellowCymbal));
        Assert.That(playable[0].TickLength, Is.Zero);
        Assert.That(playable.Any(n => n.Tick == 192), Is.False);

        Assert.That(BTrackHasher.TryCalculateCanonicalDrumTrackHash(chart, Difficulty.Expert, out var track), Is.True);
        Assert.That(ReadNotes(track.BTrack), Is.EqualTo(new List<(long, long, uint, uint)>
        {
            (0, 120, 14, 144), (192, 0, 13, 8), (384, 0, 15, 96), (576, 120, 13, 0),
        }));
        Assert.That(Hash(chart, Instrument.FourLaneDrums).Hash, Is.EqualTo(track.Hash));
        Assert.That(Hash(chart, Instrument.ProDrums, Difficulty.ExpertPlus).Hash, Is.EqualTo(track.Hash));
    }

    [Test]
    public void FiveLaneDrums_CanonicalTrackMatchesScanChartWhileGameKeepsOriginalChord()
    {
        var text = ChartText.Chart(ChartText.SongSection(), ChartText.SyncSection(), ChartText.Section("Events"),
            ChartText.Section("ExpertDrums", "0 = N 0 0", "0 = N 1 0", "192 = N 2 0", "384 = N 3 0",
                "576 = N 4 0", "768 = N 5 0", "960 = N 4 0", "960 = N 5 0"));
        var settings = ParseSettings.Default_Chart;
        settings.DrumsType = DrumsType.FiveLane;
        var chart = SongChart.FromDotChart(settings, text.AsSpan());
        Assert.That(BTrackHasher.TryCalculateCanonicalDrumTrackHash(chart, Difficulty.Expert, out var canonical), Is.True);
        Assert.That(canonical.Hash, Is.EqualTo("BQlX-mCO2HpXu2cwbn9dLMU0tPZPUjU5dZd4RlB-RD8"));
        var game = Hash(chart, Instrument.FiveLaneDrums);
        Assert.That(ReadNotes(game.BTrack), Is.EqualTo(ReadNotes(canonical.BTrack)));
        Assert.That(ReadSectionIds(game.BTrack), Does.Contain(0x59410201ul));
        Assert.That(game.Hash, Is.Not.EqualTo(canonical.Hash));
    }

    [TestCase(480, -1, 161)]
    [TestCase(193, -2, 65)]
    [TestCase(480, 160, 160)]
    [TestCase(480, 0, 0)]
    public void MidiSustains_RespectInclusiveCutoffOnFretsAndDrums(int resolution, int setting, int cutoff)
    {
        int[] lengths = { 1, 64, 65, 66, 160, 161, 162 };
        TrackChunk Track(string name)
        {
            var track = new TrackChunk(new SequenceTrackNameEvent(name));
            foreach (int length in lengths)
            {
                track.Events.Add(NoteOn(240, 97));
                track.Events.Add(NoteOff(length, 97));
            }
            return track;
        }

        var midi = new MidiFile(new TrackChunk(new SetTempoEvent(500000)), Track("PART GUITAR"), Track("PART DRUMS"))
        {
            TimeDivision = new TicksPerQuarterNoteTimeDivision((short) resolution),
        };
        var settings = ParseSettings.Default_Midi;
        settings.SustainCutoffThreshold = setting;
        var chart = SongChart.FromMidi(settings, midi);
        var expected = lengths.Select(length => length <= cutoff ? 0L : length).ToArray();
        var playable = chart.FiveFretGuitar.GetDifficulty(Difficulty.Expert).Notes;
        Assert.That(playable.Select(note => note.TickLength), Is.EqualTo(expected));

        foreach (var instrument in new[] { Instrument.FiveFretGuitar, Instrument.FourLaneDrums })
        {
            Assert.That(BTrackHasher.TryCalculateCanonicalTrackHash(chart, instrument, Difficulty.Expert, out var result), Is.True);
            Assert.That(ReadNotes(result.BTrack).Select(note => note.Length), Is.EqualTo(expected), instrument.ToString());
        }
    }

    [Test]
    public void DotChartSustains_OnlyCutAtTheConfiguredThreshold()
    {
        var text = ChartText.Chart(ChartText.SongSection(480), ChartText.SyncSection(),
            ChartText.Section("ExpertSingle", "0 = N 0 10", "240 = N 1 11"));
        var settings = ParseSettings.Default_Chart;
        settings.SustainCutoffThreshold = 10;
        var chart = SongChart.FromDotChart(settings, text.AsSpan());
        Assert.That(BTrackHasher.TryCalculateCanonicalTrackHash(chart, Instrument.FiveFretGuitar, Difficulty.Expert,
            out var result), Is.True);
        Assert.That(ReadNotes(result.BTrack).Select(note => note.Length), Is.EqualTo(new long[] { 0, 11 }));
    }

    [Test]
    public void MidiDrums_TomLookbackUsesRawDurationBeforeCutoff()
    {
        var midi = new MidiFile(
            new TrackChunk(new SetTempoEvent(500000)),
            new TrackChunk(new SequenceTrackNameEvent("PART DRUMS"),
                NoteOn(0, 98), NoteOn(9, 110), NoteOff(1, 98), NoteOff(1, 110),
                NoteOn(469, 98), NoteOff(9, 98), NoteOn(0, 110), NoteOff(1, 110),
                NoteOn(470, 98), NoteOn(10, 110), NoteOff(1, 98), NoteOff(1, 110)))
        {
            TimeDivision = new TicksPerQuarterNoteTimeDivision(480),
        };
        var chart = SongChart.FromMidi(ParseSettings.Default_Midi, midi);
        Assert.That(ReadNotes(Hash(chart, Instrument.ProDrums).BTrack), Is.EqualTo(new List<(long, long, uint, uint)>
        {
            (0, 0, 15, 16), (480, 0, 15, 32), (960, 0, 15, 32),
        }));
    }

    [Test]
    public void DotChartGuitar_OnlyOmittedRangeSizeUsesDifficultyDefault()
    {
        var result = CalculateDotChartHash("ExpertSingle", Instrument.FiveFretGuitar,
            "0 = E \"ld_range_shift 3 1\"",
            "10 = E \"ld_range_shift 3 1 0\"",
            "20 = E \"ld_range_shift 3 1 -1\"",
            "30 = E \"ld_range_shift 3 1 6\"",
            "40 = N 0 0");

        var expected = CalculateDotChartHash("ExpertSingle", Instrument.FiveFretGuitar,
            "0 = E \"ld_range_shift 3 1 5\"",
            "40 = N 0 0");

        Assert.That(ReadSectionIds(expected.BTrack), Does.Contain(8ul));
        Assert.That(result.BTrack, Is.EqualTo(expected.BTrack));
    }

    [TestCase(192)]
    [TestCase(768)]
    public void DotChart_OnlyWrittenSignaturesContributeToHash(int nextTick)
    {
        var text = ChartText.Chart(ChartText.SongSection(192),
            ChartText.Section("SyncTrack", "0 = B 120000", "0 = TS 3 ", $"{nextTick} = TS 5 "),
            ChartText.Section("Events"), ChartText.Section("ExpertSingle", "0 = N 0 0"));
        var chart = SongChart.FromDotChart(ParseSettings.Default_Chart, text.AsSpan());
        Assert.That(chart.SyncTrack.TimeSignatures.Any(ts => ts.IsInterrupted), Is.True);

        var ticks = ReadSection(Hash(chart, Instrument.FiveFretGuitar).BTrack, 3, reader =>
        {
            var values = new List<long>();
            var count = reader.ReadUInt32();
            for (int i = 0; i < count; i++)
            {
                values.Add(reader.ReadInt64());
                reader.ReadUInt32();
                reader.ReadUInt32();
            }
            return values;
        });
        Assert.That(ticks, Is.EqualTo(new long[] { 0, nextTick }));
    }

    [TestCase(-1, 0, 11)]
    [TestCase(-2, 0, 11)]
    [TestCase(0, 10, 11)]
    [TestCase(10, 10, 10)]
    [TestCase(11, 0, 11)]
    public void MidiGuitar_TrackHashSnapsFromFirstTickAndPreservesLength(int threshold, int secondTick, int thirdTick)
    {
        var midi = new MidiFile(
            new TrackChunk(new SetTempoEvent(500000)),
            new TrackChunk(new SequenceTrackNameEvent("PART GUITAR"),
                NoteOn(0, 96), NoteOff(1, 96), NoteOn(9, 97), NoteOn(1, 98),
                NoteOff(1, 98), NoteOff(238, 97)))
        {
            TimeDivision = new TicksPerQuarterNoteTimeDivision(480),
        };
        var settings = ParseSettings.Default_Midi;
        settings.BTrackChordSnapThreshold = threshold;
        var chart = SongChart.FromMidi(settings, midi);
        var hash = Hash(chart, Instrument.FiveFretGuitar);
        Assert.That(ReadNotes(hash.BTrack), Is.EqualTo(new List<(long, long, uint, uint)>
        {
            (0, 0, 2, 1), (secondTick, 240, 3, secondTick == 0 ? 1u : 2u), (thirdTick, 0, 4, 2),
        }));
    }

    [Test]
    public void MidiGuitar_RetriggerBeforeNoteOffSplitsTheSustain()
    {
        var midi = new MidiFile(new TrackChunk(new SetTempoEvent(500000)),
            new TrackChunk(new SequenceTrackNameEvent("PART GUITAR"),
                NoteOn(0, 96), NoteOn(480, 96), NoteOff(0, 96), NoteOff(240, 96)))
        {
            TimeDivision = new TicksPerQuarterNoteTimeDivision(480),
        };

        var chart = SongChart.FromMidi(ParseSettings.Default_Midi, midi);
        var notes = chart.FiveFretGuitar.GetDifficulty(Difficulty.Expert).Notes;
        Assert.That(notes.Select(n => (n.Tick, n.TickLength)), Is.EqualTo(new[] { (0u, 480u), (480u, 240u) }));
        Assert.That(BTrackHasher.TryCalculateCanonicalTrackHash(chart, Instrument.FiveFretGuitar,
            Difficulty.Expert, out var canonical), Is.True);
        Assert.That(ReadNotes(canonical.BTrack).Select(n => (n.Tick, n.Length)),
            Is.EqualTo(new[] { (0L, 480L), (480L, 240L) }));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void MidiBass_OverlappingOpenMarkersCloseTheLatestMatchingStart(bool closeOuter)
    {
        static NormalSysExEvent Open(long delta, byte difficulty, bool start) =>
            new(new byte[] { 0x50, 0x53, 0, 0, difficulty, 1, (byte) (start ? 1 : 0), 0xF7 }) { DeltaTime = delta };

        // The second Expert start precedes the end at the same tick. Hard has its own pair.
        var bass = new TrackChunk(new SequenceTrackNameEvent("PART BASS"),
            Open(0, 3, true), NoteOn(0, 96), NoteOff(1, 96),
            Open(239, 3, true), Open(0, 2, true), Open(0, 3, false),
            NoteOn(0, 96), NoteOff(1, 96), Open(1, 2, false));
        if (closeOuter)
        {
            bass.Events.Add(Open(238, 3, false));
        }
        bass.Events.Add(NoteOn(closeOuter ? 0 : 238, 96));
        bass.Events.Add(NoteOff(1, 96));

        var midi = new MidiFile(new TrackChunk(new SetTempoEvent(500000)), bass);
        var chart = SongChart.FromMidi(ParseSettings.Default_Midi, midi);
        var notes = chart.FiveFretBass.GetDifficulty(Difficulty.Expert).Notes;
        var first = closeOuter ? FiveFretGuitarFret.Open : FiveFretGuitarFret.Green;
        Assert.That(notes.Select(n => (FiveFretGuitarFret) n.Fret),
            Is.EqualTo(new[] { first, FiveFretGuitarFret.Open, FiveFretGuitarFret.Green }));
        Assert.That(BTrackHasher.TryCalculateCanonicalTrackHash(chart, Instrument.FiveFretBass,
            Difficulty.Expert, out var canonical), Is.True);
        Assert.That(ReadNotes(canonical.BTrack).Select(n => n.Type), Is.EqualTo(new[] { closeOuter ? 1u : 2u, 1u, 2u }));
    }

    [Test]
    public void MidiGuitar_GameplaySnapKeepsAuthoredLengthsForCanonicalHash()
    {
        var midi = new MidiFile(
            new TrackChunk(new SetTempoEvent(500000)),
            new TrackChunk(new SequenceTrackNameEvent("PART GUITAR"),
                NoteOn(0, 96), NoteOn(1, 97), NoteOff(239, 96), NoteOff(0, 97)))
        {
            TimeDivision = new TicksPerQuarterNoteTimeDivision(480),
        };
        var settings = ParseSettings.Default_Midi;
        settings.NoteSnapThreshold = 10;
        var chart = SongChart.FromMidi(settings, midi);

        // RB CON gameplay treats the pair as one sustain ending at tick 240.
        var chord = chart.FiveFretGuitar.GetDifficulty(Difficulty.Expert).Notes.Single();
        Assert.That(chord.IsDisjoint, Is.False);
        Assert.That(chord.ChildNotes.Single().TickLength, Is.EqualTo(240));
        Assert.That(ReadNotes(Hash(chart, Instrument.FiveFretGuitar).BTrack).Select(n => n.Length),
            Is.EqualTo(new long[] { 240, 240 }));

        Assert.That(BTrackHasher.TryCalculateCanonicalTrackHash(chart, Instrument.FiveFretGuitar,
            Difficulty.Expert, out var canonical), Is.True);
        Assert.That(ReadNotes(canonical.BTrack).Select(n => (n.Tick, n.Length)),
            Is.EqualTo(new[] { (0L, 240L), (0L, 239L) }));
    }

    [Test]
    public void MidiGuitar_RangeShiftsRequireBracketsAndKeepLastValidMarkerAtTick()
    {
        var midi = new MidiFile(
            new TrackChunk(new SetTempoEvent(500000)),
            new TrackChunk(new SequenceTrackNameEvent("PART GUITAR"),
                new Melanchall.DryWetMidi.Core.TextEvent("ld_range_shift 3 1 3"),
                new Melanchall.DryWetMidi.Core.TextEvent("[ld_range_shift 3 3 3]") { DeltaTime = 100 },
                new Melanchall.DryWetMidi.Core.TextEvent("[ld_range_shift 3 1 4]"),
                new Melanchall.DryWetMidi.Core.TextEvent("[ld_range_shift 3 3 5]"),
                NoteOn(380, 96), NoteOff(1, 96)));
        var chart = SongChart.FromMidi(ParseSettings.Default_Midi, midi);
        var shift = chart.FiveFretGuitar.GetDifficulty(Difficulty.Expert).RangeShiftEvents.Single();
        Assert.That((shift.Tick, shift.Range, shift.Size), Is.EqualTo((100u, 1, 4)));
    }

    // Reference TrackHashes from scan-chart v9. 307200 gives 195.3125 BPM, which rounds up.
    [TestCase(499999, "JuNMNQmSSnOcJ5loj4W1niOlY9vU7MQZK-RtMemomls")]
    [TestCase(500000, "JuNMNQmSSnOcJ5loj4W1niOlY9vU7MQZK-RtMemomls")]
    [TestCase(500001, "JuNMNQmSSnOcJ5loj4W1niOlY9vU7MQZK-RtMemomls")]
    [TestCase(307200, "D_WK8udafdK_BFYwU9SHPnowne9312rB_dt2FEjKzWc")]
    public void MidiGuitar_OnlyTrackHashRoundsTempo(int microseconds, string expectedHash)
    {
        var midi = new MidiFile(
            new TrackChunk(new SetTempoEvent(microseconds)),
            new TrackChunk(
                new SequenceTrackNameEvent("PART GUITAR"),
                NoteOn(0, 96),
                NoteOff(1, 96)))
        {
            TimeDivision = new TicksPerQuarterNoteTimeDivision(480),
        };

        var chart = SongChart.FromMidi(ParseSettings.Default_Midi, midi);
        var result = Hash(chart, Instrument.FiveFretGuitar);
        var tempo = ReadSection(result.BTrack, 2, reader =>
            (reader.ReadUInt32(), reader.ReadInt64(), reader.ReadDouble()));
        double bpm = 60_000_000d / microseconds;
        Assert.That(chart.SyncTrack.Tempos[0].BeatsPerMinute, Is.EqualTo(bpm));
        Assert.That(tempo, Is.EqualTo((1u, 0L, bpm)));
        Assert.That(result.Hash, Is.EqualTo(expectedHash));
    }

    [Test]
    public void MidiGuitar_TrackHashRoundsLaterTemposAndPreservesTheirTicks()
    {
        static BTrackHashResult WithTempoChange(long tick, int microseconds)
        {
            var midi = new MidiFile(
                new TrackChunk(new SetTempoEvent(500000), new SetTempoEvent(microseconds) { DeltaTime = tick }),
                new TrackChunk(new SequenceTrackNameEvent("PART GUITAR"), NoteOn(960, 96), NoteOff(1, 96)))
            {
                TimeDivision = new TicksPerQuarterNoteTimeDivision(480),
            };
            return Hash(SongChart.FromMidi(ParseSettings.Default_Midi, midi), Instrument.FiveFretGuitar);
        }

        var exact = WithTempoChange(480, 400000);
        var rounded = WithTempoChange(480, 400001);
        Assert.That(rounded.BTrack, Is.Not.EqualTo(exact.BTrack));
        Assert.That(rounded.Hash, Is.EqualTo(exact.Hash));
        Assert.That(WithTempoChange(481, 400001).Hash, Is.Not.EqualTo(exact.Hash));
    }

    [Test]
    public void MidiGuitar_StarPowerAndNotes_HashesStrippedSectionalFile()
    {
        var midi = new MidiFile(
            new TrackChunk(new SetTempoEvent(TempoChange.BpmToMicroSeconds(120))),
            new TrackChunk(
                new SequenceTrackNameEvent("PART GUITAR"),
                NoteOn(0, 96),
                NoteOn(0, 116),
                NoteOff(120, 96),
                NoteOn(0, 97),
                NoteOff(240, 116),
                NoteOff(0, 97)))
        {
            TimeDivision = new TicksPerQuarterNoteTimeDivision(128),
        };

        var chart = SongChart.FromMidi(ParseSettings.Default_Midi, midi);
        var result = Hash(chart, Instrument.FiveFretGuitar, Difficulty.Expert);

        Assert.That(ReadNotes(result.BTrack), Is.EqualTo(new List<(long Tick, long Length, uint Type, uint Flags)>
        {
            (0, 120, 2, 1),
            (120, 240, 3, 1),
        }));
        Assert.That(ReadSectionPhrases(result.BTrack, 4), Is.EqualTo(new List<(long Tick, long Length)>
        {
            (0, 360),
        }));
        AssertHashMatchesStrippedFile(result);
    }

    [Test]
    public void MidiGuitar_Solo_DoesNotAddTerminalTick()
    {
        var midi = new MidiFile(
            new TrackChunk(new SetTempoEvent(TempoChange.BpmToMicroSeconds(120))),
            new TrackChunk(
                new SequenceTrackNameEvent("PART GUITAR"),
                NoteOn(0, 103),
                NoteOn(0, 96),
                NoteOff(240, 96),
                NoteOff(0, 103)))
        {
            TimeDivision = new TicksPerQuarterNoteTimeDivision(480),
        };

        var chart = SongChart.FromMidi(ParseSettings.Default_Midi, midi);
        var result = Hash(chart, Instrument.FiveFretGuitar, Difficulty.Expert);

        Assert.That(ReadSectionPhrases(result.BTrack, 5), Is.EqualTo(new List<(long Tick, long Length)>
        {
            (0, 240),
        }));
        AssertHashMatchesStrippedFile(result);
    }

    [Test]
    public void DotChartDrums_GeneratedActivationsStayOutOfFreestyles()
    {
        var lines = Enumerable.Range(0, 53).Select(i => $"{i * 480} = N 1 0").Prepend("0 = S 2 1920");
        var text = ChartText.Chart(ChartText.SongSection(480), ChartText.SyncSection(),
            ChartText.Section("Events"), ChartText.Section("ExpertDrums", lines.ToArray()));
        var chart = SongChart.FromDotChart(ParseSettings.Default_Chart, text.AsSpan());

        Assert.That(chart.FourLaneDrums.GetDifficulty(Difficulty.Expert).Phrases.Any(p => p.Type == PhraseType.DrumFill), Is.True);
        Assert.That(BTrackHasher.TryCalculateCanonicalDrumTrackHash(chart, Difficulty.Expert, out var result), Is.True);
        Assert.That(ReadDrumFreestyles(result.BTrack), Is.Empty);
    }

    [TestCase(116, PhraseType.StarPower)]
    [TestCase(103, PhraseType.Solo)]
    [TestCase(126, PhraseType.TremoloLane)]
    [TestCase(127, PhraseType.TrillLane)]
    public void MidiDrums_DuplicateMarkersKeepLongestCanonicalPhrase(int marker, PhraseType type)
    {
        static SongChart Load(params MidiEvent[] markers)
        {
            var track = new TrackChunk(new SequenceTrackNameEvent("PART DRUMS"));
            track.Events.AddRange(markers);
            return SongChart.FromMidi(ParseSettings.Default_Midi,
                new MidiFile(new TrackChunk(new SetTempoEvent(500000)), track));
        }

        var duplicate = Load(NoteOn(0, marker), NoteOn(0, marker), NoteOn(0, 97), NoteOff(1, 97),
            NoteOff(119, marker), NoteOff(120, marker));
        var shorter = Load(NoteOn(0, marker), NoteOn(0, 97), NoteOff(1, 97), NoteOff(119, marker));
        var longer = Load(NoteOn(0, marker), NoteOn(0, 97), NoteOff(1, 97), NoteOff(239, marker));

        var phrases = duplicate.FourLaneDrums.GetDifficulty(Difficulty.Expert).Phrases;
        Assert.That(phrases.Single(p => p.Type == type).TickLength, Is.EqualTo(120));
        Assert.That(Hash(duplicate, Instrument.FourLaneDrums).Hash, Is.EqualTo(Hash(shorter, Instrument.FourLaneDrums).Hash));
        Assert.That(BTrackHasher.TryCalculateCanonicalDrumTrackHash(duplicate, Difficulty.Expert, out var actual), Is.True);
        Assert.That(BTrackHasher.TryCalculateCanonicalDrumTrackHash(longer, Difficulty.Expert, out var expected), Is.True);
        Assert.That(actual.Hash, Is.EqualTo(expected.Hash));
    }

    [Test]
    public void MidiDrums_OnlyNote120DefinesAnAuthoredFreestyle()
    {
        var midi = new MidiFile(
            new TrackChunk(new SetTempoEvent(500000)),
            new TrackChunk(new SequenceTrackNameEvent("PART DRUMS"),
                NoteOn(0, 96), NoteOff(1, 96),
                NoteOn(9, 121), NoteOff(10, 121),
                NoteOn(10, 120), NoteOn(0, 121), NoteOff(5, 121), NoteOff(5, 120)));
        var chart = SongChart.FromMidi(ParseSettings.Default_Midi, midi);

        Assert.That(chart.FourLaneDrums.GetDifficulty(Difficulty.Expert).Phrases.Any(p => p.Tick == 10), Is.True);
        Assert.That(BTrackHasher.TryCalculateCanonicalDrumTrackHash(chart, Difficulty.Expert, out var result), Is.True);
        Assert.That(ReadDrumFreestyles(result.BTrack), Is.EqualTo(new[] { (30L, 10L, (byte) 0) }));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void MidiGuitar_FreestylesKeepTheirWrittenRangeAndOnlyTextStartsACoda(bool lyric)
    {
        BaseTextEvent marker = lyric
            ? new Melanchall.DryWetMidi.Core.LyricEvent("[coda]")
            : new Melanchall.DryWetMidi.Core.TextEvent("[coda]");
        marker.DeltaTime = 100;
        var midi = new MidiFile(
            new TrackChunk(new SetTempoEvent(500000)),
            new TrackChunk(new SequenceTrackNameEvent("EVENTS"), marker),
            new TrackChunk(new SequenceTrackNameEvent("PART GUITAR"),
                NoteOn(0, 96), NoteOff(1, 96),
                NoteOn(9, 120), NoteOff(40, 120),
                NoteOn(50, 120), NoteOff(80, 120),
                NoteOn(20, 97), NoteOff(1, 97)));
        var chart = SongChart.FromMidi(ParseSettings.Default_Midi, midi);
        var result = Hash(chart, Instrument.FiveFretGuitar);

        Assert.That(ReadDrumFreestyles(result.BTrack), Is.EqualTo(new[]
        {
            (10L, 40L, (byte) 0), (100L, 80L, (byte) (lyric ? 0 : 1)),
        }));
        Assert.That(ReadSectionPhrases(result.BTrack, 0x59410301), Is.EqualTo(new[] { (100L, 80L) }));

        Assert.That(BTrackHasher.TryCalculateCanonicalTrackHash(chart, Instrument.FiveFretGuitar, Difficulty.Expert,
            out var canonical), Is.True);
        Assert.That(ReadDrumFreestyles(canonical.BTrack), Is.EqualTo(ReadDrumFreestyles(result.BTrack)));
        Assert.That(ReadSectionIds(canonical.BTrack), Has.All.LessThanOrEqualTo(9ul));
        Assert.That(canonical.Hash, Is.Not.EqualTo(result.Hash));
    }

    [Test]
    public void CanonicalTrackHash_RequiresAnAuthoredTrack()
    {
        var text = ChartText.Chart(ChartText.SongSection(), ChartText.SyncSection(), ChartText.Section("Events"),
            ChartText.Section("ExpertSingle", "0 = N 0 0", "100 = S 64 40"));
        var chart = SongChart.FromDotChart(ParseSettings.Default_Chart, text.AsSpan());
        var scoring = ScoringChartIO.Deserialize(ScoringChartIO.Serialize(chart));

        Assert.That(BTrackHasher.TryCalculateCanonicalTrackHash(chart, Instrument.FiveFretGuitar, Difficulty.Expert, out _), Is.True);
        Assert.That(BTrackHasher.TryCalculateCanonicalTrackHash(chart, Instrument.FiveFretGuitar, Difficulty.Hard, out _), Is.False);
        Assert.That(BTrackHasher.TryCalculateCanonicalTrackHash(scoring, Instrument.FiveFretGuitar, Difficulty.Expert, out _), Is.False);
    }

    [Test]
    public void DotChartGuitar_FreestyleDoesNotRequireAPlayableEnding()
    {
        var result = CalculateDotChartHash("ExpertSingle", Instrument.FiveFretGuitar,
            "0 = N 0 0", "100 = S 64 40");
        Assert.That(ReadDrumFreestyles(result.BTrack), Is.EqualTo(new[] { (100L, 40L, (byte) 0) }));
        Assert.That(ReadSectionIds(result.BTrack), Does.Not.Contain(0x59410301ul));
    }

    [TestCase("coda", true)]
    [TestCase("prefix [coda] suffix", true)]
    [TestCase("section [coda]", false)]
    [TestCase("lyric [coda]", false)]
    [TestCase("[CODA]", false)]
    [TestCase("[ coda ]", false)]
    public void DotChartFreestyles_UseFirstCodaEventAndStayOnTheirDifficulty(string marker, bool isCoda)
    {
        var text = ChartText.Chart(ChartText.SongSection(480), ChartText.SyncSection(),
            ChartText.Section("Events", $"100 = E \"{marker}\"", "200 = E \"coda\""),
            ChartText.Section("ExpertSingle", "0 = N 0 0", "100 = S 64 40", "200 = S 64 20"),
            ChartText.Section("HardSingle", "0 = N 0 0"));
        var chart = SongChart.FromDotChart(ParseSettings.Default_Chart, text.AsSpan());

        Assert.That(ReadDrumFreestyles(Hash(chart, Instrument.FiveFretGuitar).BTrack), Is.EqualTo(new[]
        {
            (100L, 40L, (byte) (isCoda ? 1 : 0)), (200L, 20L, (byte) 1),
        }));
        Assert.That(ReadDrumFreestyles(Hash(chart, Instrument.FiveFretGuitar, Difficulty.Hard).BTrack), Is.Empty);
    }

    [Test]
    public void MidiDrums_CodaFill_StaysFreestyleAndMarksCoda()
    {
        var midi = new MidiFile(
            new TrackChunk(new SetTempoEvent(TempoChange.BpmToMicroSeconds(120))),
            new TrackChunk(
                new SequenceTrackNameEvent("EVENTS"),
                new Melanchall.DryWetMidi.Core.TextEvent("[coda]") { DeltaTime = 100 }),
            new TrackChunk(
                new SequenceTrackNameEvent("PART DRUMS"),
                NoteOn(0, 120),
                NoteOff(80, 120),
                NoteOn(20, 120),
                NoteOff(40, 120)))
        {
            TimeDivision = new TicksPerQuarterNoteTimeDivision(480),
        };

        var chart = SongChart.FromMidi(ParseSettings.Default_Midi, midi);
        var result = Hash(chart, Instrument.FourLaneDrums, Difficulty.Expert);

        Assert.That(ReadDrumFreestyles(result.BTrack), Is.EqualTo(new List<(long Tick, long Length, byte IsCoda)>
        {
            (0, 80, 0),
            (100, 40, 1),
        }));
        AssertHashMatchesStrippedFile(result);
    }

    [Test]
    public void MidiVocals_StarPowerBeforePhrase_UsesScoringPhrase()
    {
        var midi = new MidiFile(
            new TrackChunk(new SetTempoEvent(TempoChange.BpmToMicroSeconds(120))),
            new TrackChunk(
                new SequenceTrackNameEvent("PART VOCALS"),
                NoteOn(0, 116),
                NoteOn(50, 105),
                NoteOn(0, 60),
                NoteOff(100, 60),
                NoteOff(0, 105),
                NoteOff(50, 116)))
        {
            TimeDivision = new TicksPerQuarterNoteTimeDivision(480),
        };

        var chart = SongChart.FromMidi(ParseSettings.Default_Midi, midi);
        var result = Hash(chart, Instrument.Vocals, Difficulty.Expert);

        Assert.That(ReadSectionPhrases(result.BTrack, 0x59410001), Is.EqualTo(new List<(long Tick, long Length)>
        {
            (50, 100),
        }));
        AssertHashMatchesStrippedFile(result);
    }

    [Test]
    public void MidiVocals_PhrasePitchAndStarPower_UsesYargSections()
    {
        var midi = new MidiFile(
            new TrackChunk(new SetTempoEvent(TempoChange.BpmToMicroSeconds(120))),
            new TrackChunk(
                new SequenceTrackNameEvent("PART VOCALS"),
                NoteOn(0, 105),
                NoteOn(0, 60),
                NoteOn(0, 116),
                NoteOff(60, 60),
                NoteOff(60, 116),
                NoteOff(0, 105)))
        {
            TimeDivision = new TicksPerQuarterNoteTimeDivision(480),
        };

        var chart = SongChart.FromMidi(ParseSettings.Default_Midi, midi);
        var result = Hash(chart, Instrument.Vocals, Difficulty.Expert);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ReadSectionIds(result.BTrack), Does.Not.Contain(4ul));
            Assert.That(ReadSectionIds(result.BTrack), Does.Not.Contain(9ul));
            Assert.That(ReadSectionPhrases(result.BTrack, 0x59410001), Is.EqualTo(new List<(long Tick, long Length)>
            {
                (0, 120),
            }));
            Assert.That(ReadVocalPhrases(result.BTrack), Is.EqualTo(new List<(long Tick, long Length, byte IsPercussion)>
            {
                (0, 120, 0),
            }));
            Assert.That(ReadVocalNotes(result.BTrack), Is.EqualTo(new List<(long Tick, long Length, uint Kind, uint Pitch, uint Part)>
            {
                (0, 60, 1, 60, 0),
            }));
        }
        AssertHashMatchesStrippedFile(result);
    }

    private static void AssertHashMatchesStrippedFile(BTrackHashResult result)
    {
        Assert.That(result.Hash, Is.EqualTo(BTrackHashResult.Encode(Blake3.Hash(StripForHash(result.BTrack)))));
        Assert.That(result.Hash, Does.Not.EndWith("="));
    }

    private static BTrackHashResult Hash(SongChart chart, Instrument instrument, Difficulty difficulty = Difficulty.Expert)
    {
        Assert.That(BTrackHasher.TryCalculateTrackHash(chart, instrument, difficulty, out var result), Is.True);
        return result;
    }

    private static BTrackHashResult CalculateDotChartHash(string trackName, Instrument instrument, params string[] trackLines)
    {
        var chartText = ChartText.Chart(
            ChartText.SongSection(480),
            ChartText.SyncSection(),
            ChartText.Section("Events"),
            ChartText.Section(trackName, trackLines));

        var chart = SongChart.FromDotChart(ParseSettings.Default_Chart, chartText.AsSpan());
        return Hash(chart, instrument, Difficulty.Expert);
    }

    private static byte[] StripForHash(byte[] bTrack)
    {
        using var stream = new MemoryStream(bTrack);
        using var reader = new BinaryReader(stream);
        stream.Position = 8;
        var count = reader.ReadUInt32();
        var ids = new List<ulong>();
        var payloads = new List<byte[]>();
        for (var i = 0; i < count; i++)
        {
            ids.Add(reader.ReadUInt64());
            var offset = reader.ReadUInt64();
            var length = reader.ReadUInt32();
            var restore = stream.Position;
            stream.Position = (long) offset;
            payloads.Add(reader.ReadBytes((int) length));
            stream.Position = restore;
        }

        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        writer.Write((uint) ids.Count);
        foreach (var id in ids)
        {
            writer.Write(id);
        }
        foreach (var payload in payloads)
        {
            writer.Write(payload);
        }

        return output.ToArray();
    }

    private static List<(long Tick, long Length, uint Type, uint Flags)> ReadNotes(byte[] bTrack)
    {
        return ReadSection(bTrack, 9, reader =>
        {
            var notes = new List<(long Tick, long Length, uint Type, uint Flags)>();
            var count = reader.ReadUInt32();
            for (var i = 0; i < count; i++)
            {
                notes.Add((reader.ReadInt64(), reader.ReadInt64(), reader.ReadUInt32(), reader.ReadUInt32()));
            }
            return notes;
        }) ?? new List<(long Tick, long Length, uint Type, uint Flags)>();
    }

    private static List<ulong> ReadSectionIds(byte[] bTrack)
    {
        using var stream = new MemoryStream(bTrack);
        using var reader = new BinaryReader(stream);
        stream.Position = 8;
        var count = reader.ReadUInt32();
        var ids = new List<ulong>();
        for (var i = 0; i < count; i++)
        {
            ids.Add(reader.ReadUInt64());
            reader.ReadUInt64();
            reader.ReadUInt32();
        }

        return ids;
    }

    private static List<(long Tick, long Length, byte IsPercussion)> ReadVocalPhrases(byte[] bTrack)
    {
        return ReadSection(bTrack, 0x59410002, reader =>
        {
            var phrases = new List<(long Tick, long Length, byte IsPercussion)>();
            var count = reader.ReadUInt32();
            for (var i = 0; i < count; i++)
            {
                phrases.Add((reader.ReadInt64(), reader.ReadInt64(), reader.ReadByte()));
            }
            return phrases;
        }) ?? new List<(long Tick, long Length, byte IsPercussion)>();
    }

    private static List<(long Tick, long Length, uint Kind, uint Pitch, uint Part)> ReadVocalNotes(byte[] bTrack)
    {
        return ReadSection(bTrack, 0x59410003, reader =>
        {
            var notes = new List<(long Tick, long Length, uint Kind, uint Pitch, uint Part)>();
            var count = reader.ReadUInt32();
            for (var i = 0; i < count; i++)
            {
                notes.Add((reader.ReadInt64(), reader.ReadInt64(), reader.ReadUInt32(), reader.ReadUInt32(),
                    reader.ReadUInt32()));
            }
            return notes;
        }) ?? new List<(long Tick, long Length, uint Kind, uint Pitch, uint Part)>();
    }

    private static List<(long Tick, long Length, byte IsCoda)> ReadDrumFreestyles(byte[] bTrack)
    {
        return ReadSection(bTrack, 7, reader =>
        {
            var phrases = new List<(long Tick, long Length, byte IsCoda)>();
            var count = reader.ReadUInt32();
            for (var i = 0; i < count; i++)
            {
                phrases.Add((reader.ReadInt64(), reader.ReadInt64(), reader.ReadByte()));
            }
            return phrases;
        }) ?? new List<(long Tick, long Length, byte IsCoda)>();
    }

    private static List<(long Tick, long Length)> ReadSectionPhrases(byte[] bTrack, ulong sectionId)
    {
        return ReadSection(bTrack, sectionId, reader =>
        {
            var phrases = new List<(long Tick, long Length)>();
            var count = reader.ReadUInt32();
            for (var i = 0; i < count; i++)
            {
                phrases.Add((reader.ReadInt64(), reader.ReadInt64()));
            }
            return phrases;
        }) ?? new List<(long Tick, long Length)>();
    }

    private static T? ReadSection<T>(byte[] bTrack, ulong sectionId, Func<BinaryReader, T> read)
    {
        using var stream = new MemoryStream(bTrack);
        using var reader = new BinaryReader(stream);
        stream.Position = 8;
        var count = reader.ReadUInt32();
        for (var i = 0; i < count; i++)
        {
            var id = reader.ReadUInt64();
            var offset = reader.ReadUInt64();
            reader.ReadUInt32();
            if (id != sectionId)
            {
                continue;
            }

            stream.Position = (long) offset;
            return read(reader);
        }

        return default;
    }

    private static NoteOnEvent NoteOn(long delta, int note)
    {
        return new NoteOnEvent
        {
            DeltaTime = delta,
            NoteNumber = (SevenBitNumber) note,
            Velocity = (SevenBitNumber) 100,
        };
    }

    private static NoteOffEvent NoteOff(long delta, int note)
    {
        return new NoteOffEvent
        {
            DeltaTime = delta,
            NoteNumber = (SevenBitNumber) note,
        };
    }
}
