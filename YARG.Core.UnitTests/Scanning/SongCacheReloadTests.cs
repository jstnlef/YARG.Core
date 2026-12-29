using System.Collections.Generic;
using System.IO;
using System.Linq;
using Melanchall.DryWetMidi.Common;
using Melanchall.DryWetMidi.Core;
using NUnit.Framework;
using YARG.Core.Extensions;
using YARG.Core.Song;
using YARG.Core.Song.Cache;
using YARG.Core.UnitTests.Audio;
using YARG.Core.UnitTests.Song;

namespace YARG.Core.UnitTests.Scanning;

/// <summary>
/// Checks that reopening the song cache gives the same library as the scan that wrote it.
/// </summary>
[TestFixture]
[NonParallelizable]
public class SongCacheReloadTests
{
    private string _root = null!;

    private string CachePath => Path.Combine(_root, "songcache.bin");

    [SetUp]
    public void CreateRoot()
    {
        _root = Path.Combine(Path.GetTempPath(), $"yarg-cache-reload-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
    }

    [TearDown]
    public void DeleteRoot() => Directory.Delete(_root, true);

    [TestCase(1150, 2f)]
    [TestCase(2300, null)]
    public void VocalScrollSpeed_SurvivesReopeningCache(int scrollSpeed, float? expected)
    {
        CreateSongs("first", scrollSpeed, "song");

        Assert.That(Scan(quick: false).Single().VocalScrollSpeedScalingFactor, Is.EqualTo(expected));
        Assert.That(Scan(quick: true).Single().VocalScrollSpeedScalingFactor, Is.EqualTo(expected));
        Assert.That(CacheHandler.Progress.Stage, Is.EqualTo(ScanStage.LoadingCache));
        Assert.That(Scan(quick: false).Single().VocalScrollSpeedScalingFactor, Is.EqualTo(expected));
    }

    [TestCase("", 0)]
    [TestCase("sustain_cutoff_threshold = 160", 161)]
    [TestCase("sustain_cutoff_threshold = 0", 161)]
    [TestCase("sustain_cutoff_threshold = 1e3", 0)]
    public void MidiSustainCutoff_PreservesDefaultAndExplicitValuesAcrossScans(string setting, int expected)
    {
        var song = Directory.CreateDirectory(Path.Combine(_root, "library", "guitar")).FullName;
        File.WriteAllText(Path.Combine(song, "song.ini"), $"[song]\nname = Guitar\nartist = Test\nsong_length = 2000\n{setting}\n");
        File.WriteAllBytes(Path.Combine(song, "song.wav"), TestAudioFiles.Wav(2));
        var midi = new MidiFile(
            new TrackChunk(new SetTempoEvent(500000)),
            new TrackChunk(new SequenceTrackNameEvent("PART GUITAR"),
                new NoteOnEvent((SevenBitNumber) 96, (SevenBitNumber) 100),
                new NoteOffEvent { NoteNumber = (SevenBitNumber) 96, DeltaTime = 161 }))
        {
            TimeDivision = new TicksPerQuarterNoteTimeDivision(480),
        };
        midi.Write(Path.Combine(song, "notes.mid"));

        foreach (bool quick in new[] { false, true })
        {
            var chart = Scan(quick).Single().LoadChart()!;
            Assert.That(chart.FiveFretGuitar.GetDifficulty(Difficulty.Expert).Notes.Single().TickLength, Is.EqualTo(expected));
        }
        Assert.That(CacheHandler.Progress.Stage, Is.EqualTo(ScanStage.LoadingCache));
    }

    [TestCase("", 161)]
    [TestCase("hopo_frequency = 160", 160)]
    [TestCase("hopo_frequency = 90", 90)]
    [TestCase("hopo_frequency = 170.5", 161)]
    [TestCase("eighthnote_hopo = true", 241)]
    [TestCase("eighthnote_hopo = 2", 241)]
    [TestCase("eighthnote_hopo = -1", 241)]
    [TestCase("eighthnote_hopo = 1oops", 161)]
    public void MidiHopoThreshold_IsInclusiveAcrossScans(string setting, int threshold)
    {
        var song = Directory.CreateDirectory(Path.Combine(_root, "library", "guitar")).FullName;
        File.WriteAllText(Path.Combine(song, "song.ini"), $"[song]\nname = Guitar\nartist = Test\nsong_length = 2000\n{setting}\n");
        File.WriteAllBytes(Path.Combine(song, "song.wav"), TestAudioFiles.Wav(2));
        var midi = new MidiFile(
            new TrackChunk(new SetTempoEvent(500000)),
            new TrackChunk(new SequenceTrackNameEvent("PART GUITAR"),
                new NoteOnEvent((SevenBitNumber) 96, (SevenBitNumber) 100),
                new NoteOffEvent { NoteNumber = (SevenBitNumber) 96, DeltaTime = 1 },
                new NoteOnEvent((SevenBitNumber) 97, (SevenBitNumber) 100) { DeltaTime = threshold - 1 },
                new NoteOffEvent { NoteNumber = (SevenBitNumber) 97, DeltaTime = 1 },
                new NoteOnEvent((SevenBitNumber) 98, (SevenBitNumber) 100) { DeltaTime = threshold },
                new NoteOffEvent { NoteNumber = (SevenBitNumber) 98, DeltaTime = 1 }))
        {
            TimeDivision = new TicksPerQuarterNoteTimeDivision(480),
        };
        midi.Write(Path.Combine(song, "notes.mid"));

        foreach (bool quick in new[] { false, true })
        {
            var chart = Scan(quick).Single().LoadChart()!;
            var notes = chart.FiveFretGuitar.GetDifficulty(Difficulty.Expert).Notes;
            Assert.That(notes.Select(n => n.IsHopo), Is.EqualTo(new[] { false, true, false }));
        }
    }

    [Test]
    public void DrumHashSettings_SurviveReopeningCache()
    {
        var song = Directory.CreateDirectory(Path.Combine(_root, "library", "drums")).FullName;
        File.WriteAllText(Path.Combine(song, "song.ini"),
            "[song]\nname = Drums\nartist = Test\nsong_length = 2000\nchord_snap_threshold = 2\ndiff_drums_real = 3\n");
        File.WriteAllBytes(Path.Combine(song, "song.wav"), TestAudioFiles.Wav(2));
        var midi = new MidiFile(
            new TrackChunk(new SetTempoEvent(500000)),
            new TrackChunk(new SequenceTrackNameEvent("PART DRUMS"),
                new NoteOnEvent((SevenBitNumber) 97, (SevenBitNumber) 100),
                new NoteOnEvent((SevenBitNumber) 98, (SevenBitNumber) 100) { DeltaTime = 1 },
                new NoteOffEvent { NoteNumber = (SevenBitNumber) 97, DeltaTime = 1 },
                new NoteOffEvent { NoteNumber = (SevenBitNumber) 98 }));
        midi.Write(Path.Combine(song, "notes.mid"));

        string ReadHash(bool quick)
        {
            var entry = Scan(quick).Single();
            Assert.That(entry.TryGetBTrackHash(Instrument.ProDrums, Difficulty.Expert, out var result), Is.True);
            return result.Hash;
        }

        var original = ReadHash(false);
        Assert.That(ReadHash(true), Is.EqualTo(original));
        Assert.That(CacheHandler.Progress.Stage, Is.EqualTo(ScanStage.LoadingCache));
    }

    [Test]
    public void DamagedCache_NeverHidesSongs()
    {
        CreateSongs("first", 2300, "one", "two");
        CreateSongs("second", 2300, "three", "four");
        Assert.That(Scan(quick: false), Has.Length.EqualTo(4));
        byte[] cache = File.ReadAllBytes(CachePath);

        var incomplete = new List<string>();
        for (int length = 0; length < cache.Length; length += 7)
        {
            File.WriteAllBytes(CachePath, cache[..length]);
            var names = Scan(quick: true).Select(entry => entry.Name.ToString()).OrderBy(name => name).ToArray();
            if (!names.SequenceEqual(new[] { "four", "one", "three", "two" }))
            {
                incomplete.Add($"{length}: {string.Join(",", names)}");
            }
        }

        Assert.That(incomplete, Is.Empty, $"Full cache length: {cache.Length}");
    }

    private SongEntry[] Scan(bool quick)
    {
        return CacheHandler.RunScan(quick, CachePath, Path.Combine(_root, "badsongs.txt"), false,
                new() { Path.Combine(_root, "library") })
            .Entries.Values.SelectMany(entries => entries).ToArray();
    }

    private void CreateSongs(string folder, int scrollSpeed, params string[] names)
    {
        string songs = Path.Combine(_root, "library", folder, "songs");
        Directory.CreateDirectory(songs);
        File.WriteAllText(Path.Combine(songs, "songs.dta"), string.Concat(names.Select(name => $$"""
            ({{name}}
              (name "{{name}}")
              (song_length 60000)
              (song_scroll_speed {{scrollSpeed}})
              (song (name "songs/{{name}}/{{name}}") (pans (0.0)) (vols (0.0)) (cores (0.0)))
            )

            """)));
        for (int i = 0; i < names.Length; i++)
        {
            string song = Path.Combine(songs, names[i]);
            Directory.CreateDirectory(song);
            byte[] midi = SongEntryScanningTests.SparseHarmonyMidi("interior");
            File.WriteAllBytes(Path.Combine(song, names[i] + ".mid"), midi);
            using var mogg = File.Create(Path.Combine(song, names[i] + ".mogg"));
            mogg.Write(RBCONEntry.UNENCRYPTED_MOGG, Endianness.Little);
        }
    }
}
