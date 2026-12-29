using System.Text.Json;
using NUnit.Framework;
using YARG.Core.Audio;
using YARG.Core.Chart.Hashing;
using YARG.Core.Song;
using YARG.Core.Song.Cache;
using YARG.Core.UnitTests.Song;

namespace YARG.Core.UnitTests.Chart;

// Point SCAN_CHART_ROOT at a checkout of Geomitron/scan-chart v9, or keep it next to YARG.Core.
[Explicit("Requires the scan-chart v8 golden vectors shipped with scan-chart v9.")]
public class ScanChartGoldenVectorTests
{
    private string _suiteRoot = null!;
    private JsonDocument _manifest = null!;
    private JsonElement.ArrayEnumerator Vectors => _manifest.RootElement.GetProperty("vectors").EnumerateArray();

    [OneTimeSetUp]
    public void LoadManifest()
    {
        var relativePath = Path.Combine("test", "golden-vectors", "suites", "v8");
        var root = Environment.GetEnvironmentVariable("SCAN_CHART_ROOT");
        if (string.IsNullOrEmpty(root))
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, "scan-chart");
                if (File.Exists(Path.Combine(candidate, relativePath, "manifest.json")))
                {
                    root = candidate;
                    break;
                }
            }
        }

        if (string.IsNullOrEmpty(root))
        {
            Assert.Ignore("Set SCAN_CHART_ROOT to a scan-chart v9 checkout containing the v8 golden vectors.");
        }

        _suiteRoot = Path.Combine(root, relativePath);
        _manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(_suiteRoot, "manifest.json")));
        Assert.That(_manifest.RootElement.GetProperty("schemaVersion").GetInt32(), Is.EqualTo(2));
        Assert.That(_manifest.RootElement.GetProperty("contract").GetProperty("physical").GetString(),
            Is.EqualTo("CHNF/20260801"));
    }

    [OneTimeTearDown]
    public void DisposeManifest()
    {
        _manifest?.Dispose();
    }

    [Test]
    public void CanonicalSections_MatchProjectionDigestAndTrackHash()
    {
        int count = 0;
        foreach (var vector in Vectors)
        {
            string id = vector.GetProperty("id").GetString()!;
            switch (vector.GetProperty("kind").GetString())
            {
                case "source-accepted":
                case "btrack-accepted":
                    CheckProjection(id, vector);
                    count++;
                    break;
                case "song-accepted":
                    foreach (var member in vector.GetProperty("expected").GetProperty("members").EnumerateArray())
                    {
                        CheckProjection($"{id} {member.GetProperty("instrument")}/{member.GetProperty("difficulty")}",
                            member);
                        count++;
                    }
                    break;
            }
        }

        Assert.That(count, Is.EqualTo(111 + 8 + 68), "source tracks + physical tracks + song members");
    }

    private void CheckProjection(string id, JsonElement vector)
    {
        var expected = vector.TryGetProperty("expected", out var track) ? track : vector;
        var physical = vector.TryGetProperty("physicalBTrack", out _) ? vector : expected;
        // Project only the canonical sections. YARG also hashes its own extensions when writing game tracks.
        var sections = ReadSections(File.ReadAllBytes(Artifact(physical, "physicalBTrack")));
        sections.RemoveAll(section => section.Id is < 1 or > 9);
        var projection = BTrackHasher.WriteHashInputBytes(sections);
        Assert.That(projection, Is.EqualTo(File.ReadAllBytes(Artifact(expected, "projection"))), id);
        var digest = Blake3.Hash(projection);
        Assert.That(digest, Is.EqualTo(File.ReadAllBytes(Artifact(expected, "rawDigest"))), id);
        Assert.That(BTrackHashResult.Encode(digest), Is.EqualTo(expected.GetProperty("trackHash").GetString()), id);
    }

    private static List<(ulong Id, byte[] Payload)> ReadSections(byte[] btrack)
    {
        using var reader = new BinaryReader(new MemoryStream(btrack));
        reader.BaseStream.Position = 8;
        uint count = reader.ReadUInt32();
        var sections = new List<(ulong Id, byte[] Payload)>();
        for (int i = 0; i < count; i++)
        {
            ulong sectionId = reader.ReadUInt64();
            long offset = (long) reader.ReadUInt64();
            int length = (int) reader.ReadUInt32();
            sections.Add((sectionId, btrack.AsSpan((int) offset, length).ToArray()));
        }

        return sections;
    }

    [Test]
    [NonParallelizable]
    public void SongFolders_MatchCanonicalTrackSetsBytesAndHashes()
    {
        var songs = Vectors.Where(v => v.GetProperty("kind").GetString() == "song-accepted")
            .ToDictionary(v => v.GetProperty("id").GetString()!);
        Assert.That(songs, Has.Count.EqualTo(58));
        Assert.That(songs.Values.Sum(v => v.GetProperty("expected").GetProperty("members").GetArrayLength()),
            Is.EqualTo(68));
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var library = Path.Combine(temp.FullName, "songs");
            foreach (var (id, song) in songs)
            {
                var folder = Directory.CreateDirectory(Path.Combine(library, id)).FullName;
                foreach (var file in song.GetProperty("files").EnumerateArray())
                {
                    File.Copy(Artifact(file, "file"), Path.Combine(folder, file.GetProperty("name").GetString()!));
                }

                // Supply only the library prerequisites missing from the reference folders.
                File.WriteAllBytes(Path.Combine(folder, "song.ogg"), []);
                var ini = Path.Combine(folder, "song.ini");
                if (!File.Exists(ini))
                {
                    File.WriteAllText(ini, "[song]\nname = Fixture\nartist = Test\n");
                }
            }

            GlobalAudioHandler.Initialize<NullAudioManager>();
            var cache = CacheHandler.RunScan(false, Path.Combine(temp.FullName, "cache.bin"),
                Path.Combine(temp.FullName, "badsongs.txt"), false, new() { library });
            var entries = cache.Entries.Values.SelectMany(group => group).ToDictionary(entry => entry.ActualLocation);
            using (Assert.EnterMultipleScope())
            {
                foreach (var (id, song) in songs)
                {
                    if (!entries.TryGetValue(Path.Combine(library, id), out var entry))
                    {
                        Assert.Fail($"{id}: missing song");
                        continue;
                    }

                    CheckSongTracks(id, song, entry);
                }
            }
        }
        finally
        {
            temp.Delete(true);
        }
    }

    private void CheckSongTracks(string id, JsonElement song, SongEntry entry)
    {
        var chart = entry.LoadChart() ?? throw new InvalidDataException($"{id}: chart failed to load");
        var expected = song.GetProperty("expected").GetProperty("members").EnumerateArray()
            .ToDictionary(m => (MapInstrument(entry, m.GetProperty("instrument").GetString()!),
                Enum.Parse<Difficulty>(m.GetProperty("difficulty").GetString()!, true)));
        string[] parts = ["guitar", "bass", "rhythm", "guitarcoop", "keys",
            "guitarghl", "bassghl", "rhythmghl", "guitarcoopghl", "keysghl", "drums"];
        Difficulty[] difficulties = [Difficulty.Easy, Difficulty.Medium, Difficulty.Hard, Difficulty.Expert];
        foreach (var part in parts)
        {
            var instrument = MapInstrument(entry, part);
            foreach (var difficulty in difficulties)
            {
                var label = $"{id} {part}/{difficulty}";
                Assert.That(entry[instrument][difficulty], Is.EqualTo(expected.ContainsKey((instrument, difficulty))),
                    $"{label}: scanned availability");
                if (!BTrackHasher.TryCalculateCanonicalTrackHash(chart, instrument, difficulty, out var result))
                {
                    continue;
                }

                if (!expected.Remove((instrument, difficulty), out var member))
                {
                    Assert.Fail($"{label}: unexpected track");
                    continue;
                }

                Assert.That(result.BTrack, Is.EqualTo(File.ReadAllBytes(Artifact(member, "physicalBTrack"))), label);
                Assert.That(result.Hash, Is.EqualTo(member.GetProperty("trackHash").GetString()), label);
            }
        }

        Assert.That(expected.Keys, Is.Empty, $"{id}: missing tracks");
    }

    [TestCase("song-tempo-rounding-mid")]
    [TestCase("song-tempo-rounding-chart")]
    public void TempoRounding_MatchesPhysicalTrackAndHash(string id)
    {
        var vector = Vectors.Single(v => v.GetProperty("id").GetString() == id);
        var input = Path.GetDirectoryName(Artifact(vector.GetProperty("files")[0], "file"))!;
        var entry = SongEntry.LoadChartOnly(input);
        var expected = vector.GetProperty("expected").GetProperty("members").EnumerateArray().Single();
        Assert.That(entry.TryGetBTrackHash(Instrument.FiveFretGuitar, Difficulty.Expert, out var result), Is.True);
        Assert.That(result.BTrack, Is.EqualTo(File.ReadAllBytes(Artifact(expected, "physicalBTrack"))));
        Assert.That(result.Hash, Is.EqualTo(expected.GetProperty("trackHash").GetString()));
    }

    [Test]
    public void DrumSourceVectors_MatchCanonicalPhysicalTracksAndHashes()
    {
        CheckSources(drums: true, expectedCount: 75);
    }

    [Test]
    public void OtherSourceVectors_MatchPhysicalTracksAndHashes()
    {
        CheckSources(drums: false, expectedCount: 36);
    }

    private void CheckSources(bool drums, int expectedCount)
    {
        var mismatches = new List<string>();
        int count = 0;
        foreach (var vector in Vectors)
        {
            if (vector.GetProperty("kind").GetString() != "source-accepted")
            {
                continue;
            }

            var target = vector.GetProperty("target");
            string part = target.GetProperty("instrument").GetString()!;
            if ((part == "drums") != drums)
            {
                continue;
            }

            count++;
            string id = vector.GetProperty("id").GetString()!;
            var directory = Directory.CreateTempSubdirectory();
            try
            {
                var format = vector.GetProperty("sourceFormat").GetString();
                File.Copy(Artifact(vector, "source"), Path.Combine(directory.FullName, $"notes.{format}"));
                WriteSongIni(directory.FullName, vector.GetProperty("modifiers"));
                var entry = SongEntry.LoadChartOnly(directory.FullName);
                var instrument = MapInstrument(entry, part);
                var difficulty = Enum.Parse<Difficulty>(target.GetProperty("difficulty").GetString()!, true);
                var chart = entry.LoadChart()!;
                if (!BTrackHasher.TryCalculateCanonicalTrackHash(chart, instrument, difficulty, out var result))
                {
                    mismatches.Add($"{id}: no {instrument}/{difficulty} track");
                    continue;
                }

                var expected = vector.GetProperty("expected");
                var physical = File.ReadAllBytes(Artifact(expected, "physicalBTrack"));
                if (drums)
                {
                    Assert.That(entry.TryGetBTrackHash(chart, instrument, difficulty, out var gameTrack), Is.True, id);
                    if (instrument != Instrument.FiveLaneDrums)
                    {
                        Assert.That(gameTrack.Hash, Is.EqualTo(result.Hash), id);
                    }
                }
                bool sameBytes = result.BTrack.AsSpan().SequenceEqual(physical);
                bool sameHash = result.Hash == expected.GetProperty("trackHash").GetString();
                if (!sameBytes || !sameHash)
                {
                    var actual = ReadSections(result.BTrack).ToDictionary(s => s.Id, s => s.Payload);
                    var reference = ReadSections(physical).ToDictionary(s => s.Id, s => s.Payload);
                    var differences = actual.Keys.Union(reference.Keys).Where(key =>
                        !actual.TryGetValue(key, out var a) || !reference.TryGetValue(key, out var b) ||
                        !a.AsSpan().SequenceEqual(b));
                    mismatches.Add($"{id} ({instrument}/{difficulty}): BTrack match={sameBytes}, " +
                        $"TrackHash match={sameHash}, differing sections=[{string.Join(", ", differences)}]");
                }
            }
            catch (InvalidDataException ex)
            {
                mismatches.Add($"{id}: {ex.Message}");
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        Assert.That(count, Is.EqualTo(expectedCount));
        Assert.That(mismatches, Is.Empty, $"{mismatches.Count}/{count} source mismatches\n{string.Join("\n", mismatches)}");
    }

    private string Artifact(JsonElement parent, string name)
    {
        return Path.Combine(_suiteRoot, parent.GetProperty(name).GetProperty("path").GetString()!);
    }

    private static void WriteSongIni(string directory, JsonElement modifiers)
    {
        using var ini = File.CreateText(Path.Combine(directory, "song.ini"));
        ini.WriteLine("[song]");
        ini.WriteLine("name = Fixture");
        ini.WriteLine("artist = Test");
        bool proDrums = modifiers.GetProperty("pro_drums").GetBoolean();
        if (proDrums || modifiers.GetProperty("pro_drums_set").GetBoolean())
        {
            ini.WriteLine($"pro_drums = {proDrums}");
        }

        if (modifiers.GetProperty("eighthnote_hopo").GetBoolean())
        {
            ini.WriteLine("eighthnote_hopo = true");
        }
        int hopo = modifiers.GetProperty("hopo_frequency").GetInt32();
        if (hopo > 0)
        {
            ini.WriteLine($"hopo_frequency = {hopo}");
        }

        foreach (string key in new[] { "diff_drums_real", "chord_snap_threshold", "sustain_cutoff_threshold" })
        {
            int value = modifiers.GetProperty(key).GetInt32();
            if (value != -1)
            {
                ini.WriteLine($"{key} = {value}");
            }
        }
    }

    private static Instrument MapInstrument(SongEntry entry, string name)
    {
        return name switch
        {
            "guitar" => Instrument.FiveFretGuitar,
            "bass" => Instrument.FiveFretBass,
            "rhythm" => Instrument.FiveFretRhythm,
            "guitarcoop" => Instrument.FiveFretCoopGuitar,
            "keys" => Instrument.Keys,
            "guitarghl" => Instrument.SixFretGuitar,
            "bassghl" => Instrument.SixFretBass,
            "rhythmghl" => Instrument.SixFretRhythm,
            "guitarcoopghl" => Instrument.SixFretCoopGuitar,
            "keysghl" => Instrument.SixLaneKeys,
            "drums" when entry.HasInstrument(Instrument.FiveLaneDrums) => Instrument.FiveLaneDrums,
            "drums" when entry.HasInstrument(Instrument.ProDrums) => Instrument.ProDrums,
            "drums" => Instrument.FourLaneDrums,
            _ => throw new ArgumentException($"Unknown golden-vector instrument '{name}'."),
        };
    }
}
