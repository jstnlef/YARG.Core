using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using YARG.Core.Parsing;

// ReSharper disable InconsistentNaming

namespace YARG.Core.Chart.Hashing
{
    /// <summary>
    /// Writes a CHNF/20260801 BTrack and its TrackHash.
    /// Sections 1–9 are defined at https://docs.enchor.us/share/e7g7a5j1ot/p/btrack-and-trackhash-nH5r77Xho2
    /// YARG extensions use the unknown-section range.
    /// </summary>
    public static class BTrackHasher
    {
        // Constant (identifies “CHNF” file type)
        private const uint FileFormatHeader = 0x43484E46;
        private const uint FileFormatVersion = 20260801;

        private enum BTrackSectionId : ulong
        {
            Resolution = 1,
            TempoMarker = 2,
            TimeSignature = 3,
            StarPower = 4,
            SoloSection = 5,
            FlexLane = 6,
            DrumFreestyle = 7,
            RangeShift = 8,
            Note = 9,

            // CH readers ignore unknown sections. YARG hashes every section it writes.
            YargVocalStarPower = 0x59410001,
            YargVocalPhrase = 0x59410002,
            YargVocalNote = 0x59410003,
            YargFiveLaneOrangeGreen = 0x59410201,
            YargBigRockEnding = 0x59410301,
            YargCodaNote = 0x59410302,
            YargProKeysStarPower = 0x59410404,
            YargProKeysNote = 0x59410409,
        }

        private enum BTrackVocalNoteKind : uint
        {
            Pitched = 1,
            Unpitched = 2,
            Percussion = 3,
        }

        private enum BTrackNoteType : uint
        {
            Open = 1,
            Green = 2,
            Red = 3,
            Yellow = 4,
            Blue = 5,
            Orange = 6,

            Black1 = 7,
            Black2 = 8,
            Black3 = 9,
            White1 = 10,
            White2 = 11,
            White3 = 12,

            Kick = 13,
            RedDrum = 14,
            YellowDrum = 15,
            BlueDrum = 16,
            GreenDrum = 17,

            Wildcard = 18, // Only written in the YARG Beginner extension.
        }

        [Flags]
        private enum BTrackNoteFlags : uint
        {
            None = 0,
            Strum = 1,
            Hopo = 2,
            Tap = 4,
            DoubleKick = 8,
            Tom = 16,
            Cymbal = 32,
            DiscoNoFlip = 64,
            Disco = 128,
            Flam = 256,
            Ghost = 512,
            Accent = 1024,
        }

        /// <summary>
        /// Writes the standard drum track for a source chart, independent of the player's kit.
        /// The canonical projection omits YARG extensions, including the original five-lane chord.
        /// </summary>
        public static bool TryCalculateCanonicalDrumTrackHash(SongChart chart, Difficulty difficulty, out BTrackHashResult result)
        {
            result = default;
            if (chart.AuthoredDrums is not { } source || !source.Difficulties.TryGetValue(difficulty, out var hits) ||
                !chart.FourLaneDrums.TryGetDifficulty(difficulty, out var track))
            {
                return false;
            }

            var notes = NormalizeDrumNotes(source.FiveLane, hits, out _);
            result = WriteBTrack(chart, track, notes, includeExtensions: false);
            return true;
        }

        /// <summary>
        /// Writes the standard source track without YARG scoring extensions such as Big Rock Endings.
        /// All drum kits refer to the same authored track. Requires the loaded source chart,
        /// since scoring payloads do not retain the original markers.
        /// </summary>
        public static bool TryCalculateCanonicalTrackHash(SongChart chart, Instrument instrument, Difficulty difficulty,
            out BTrackHashResult result)
        {
            result = default;
            if (difficulty is < Difficulty.Easy or > Difficulty.Expert)
            {
                return false;
            }

            return TryCalculateTrackHash(chart, instrument, difficulty, includeExtensions: false, out result);
        }

        public static bool TryCalculateTrackHash(SongChart chart, Instrument instrument, Difficulty difficulty, out BTrackHashResult result)
        {
            return TryCalculateTrackHash(chart, instrument, difficulty, includeExtensions: true, out result);
        }

        private static bool TryCalculateTrackHash(SongChart chart, Instrument instrument, Difficulty difficulty,
            bool includeExtensions, out BTrackHashResult result)
        {
            result = default;

            switch (instrument)
            {
                case Instrument.FiveFretGuitar:
                case Instrument.FiveFretBass:
                case Instrument.FiveFretRhythm:
                case Instrument.FiveFretCoopGuitar:
                case Instrument.Keys:
                case Instrument.SixFretGuitar:
                case Instrument.SixFretBass:
                case Instrument.SixFretRhythm:
                case Instrument.SixFretCoopGuitar:
                case Instrument.SixLaneKeys:
                    bool sixFret = instrument.IsSixFret();
                    var fretTrack = sixFret ? chart.GetSixFretTrack(instrument) : chart.GetFiveFretTrack(instrument);
                    if (!fretTrack.TryGetDifficulty(difficulty, out var part))
                    {
                        return false;
                    }
                    // A scoring-only chart lacks the source markers needed for a canonical hash.
                    if (!includeExtensions && (part.Notes.Count == 0 || part.AuthoredFreestyles == null))
                    {
                        return false;
                    }

                    var frets = NormalizeGuitarNotes(part, sixFret ? TryMapSixFretNote : TryMapFiveFretNote,
                        useAuthoredLengths: !includeExtensions);
                    result = WriteBTrack(chart, part, frets, includeExtensions: includeExtensions);
                    break;

                case Instrument.FourLaneDrums:
                case Instrument.ProDrums:
                case Instrument.FiveLaneDrums:
                    if (!includeExtensions)
                    {
                        return TryCalculateCanonicalDrumTrackHash(chart, difficulty, out result);
                    }
                    if (!chart.GetDrumsTrack(instrument).TryGetDifficulty(difficulty, out var drumDifficulty))
                    {
                        return false;
                    }
                    var sourceDifficulty = difficulty == Difficulty.ExpertPlus ? Difficulty.Expert : difficulty;
                    var notes = chart.AuthoredDrums is { } source && source.Difficulties.TryGetValue(sourceDifficulty, out var hits)
                        ? NormalizeDrumNotes(source.FiveLane, hits, out var orangeGreenChords)
                        : NormalizeDrumNotes(instrument == Instrument.FiveLaneDrums,
                            PlayableDrumHits(instrument, drumDifficulty.Notes), out orangeGreenChords);
                    result = WriteBTrack(chart, drumDifficulty, notes, orangeGreenChords);
                    break;

                case Instrument.ProKeys when includeExtensions:
                    return TryCalculateProKeysTrackHash(chart, difficulty, out result);

                case Instrument.Vocals when includeExtensions:
                case Instrument.Harmony when includeExtensions:
                    return TryCalculateVocalTrackHash(chart, instrument, difficulty, out result);

                default:
                    return false;
            }

            return true;
        }

        private static bool TryCalculateProKeysTrackHash(SongChart chart, Difficulty difficulty, out BTrackHashResult result)
        {
            result = default;
            if (!chart.ProKeys.TryGetDifficulty(difficulty, out var track) || track.Notes.Count == 0)
            {
                return false;
            }

            // CHNF has no 25-key note type. Keep each key's actual sustain, independent
            // of which note the loader chose as the parent of the chord.
            var notes = new List<ProKeysNote>(track.Notes.Count);
            foreach (var chord in track.Notes)
            {
                foreach (var note in chord.AllNotes)
                {
                    if (note.Key is < 0 or > 24)
                    {
                        return false;
                    }
                    notes.Add(note);
                }
            }
            notes.Sort((a, b) => a.Tick == b.Tick ? a.Key.CompareTo(b.Key) : a.Tick.CompareTo(b.Tick));

            var sections = CreateTimingSections(chart.SyncTrack);
            AddBigRockEndings(sections, track);

            // Band unisons depend on the phrase boundaries even when the same notes earn Star Power.
            var starPower = track.Phrases.FindAll(phrase => phrase.Type == PhraseType.StarPower);
            AddListSection(sections, BTrackSectionId.YargProKeysStarPower, starPower,
                (writer, phrase) =>
                {
                    writer.Write((long) phrase.Tick);
                    writer.Write((long) phrase.TickLength);
                });

            // Hash the loader's effective scoring flags. Range shifts only move the visible keyboard.
            AddListSection(sections, BTrackSectionId.YargProKeysNote, notes,
                (writer, note) =>
                {
                    writer.Write((long) note.Tick);
                    writer.Write((long) note.TickLength);
                    writer.Write((uint) note.Key);
                    writer.Write(note.IsGlissando);
                    writer.Write(note.IsGlissandoStart);
                    writer.Write(note.IsGlissandoEnd);
                    writer.Write(note.IsTrill);
                    writer.Write(note.IsLaneStart);
                    writer.Write(note.IsLaneEnd);
                    writer.Write(note.IsStarPower);
                    writer.Write(note.IsStarPowerStart);
                    writer.Write(note.IsStarPowerEnd);
                    writer.Write(note.IsSolo);
                    writer.Write(note.IsSoloStart);
                    writer.Write(note.IsSoloEnd);
                });
            result = new BTrackHashResult(WriteFileBytes(sections), WriteHashInputBytes(sections));
            return true;
        }

        private static bool TryCalculateVocalTrackHash(SongChart chart, Instrument instrument, Difficulty difficulty,
            out BTrackHashResult result)
        {
            result = default;
            if (difficulty != Difficulty.Expert)
            {
                return false;
            }

            var track = chart.GetVocalsTrack(instrument);
            var notes = new List<(long Tick, long Length, BTrackVocalNoteKind Kind, uint Pitch, uint Part)>();
            var phrases = new List<(long Tick, long Length, bool IsPercussion)>();
            var starPower = new List<(long Tick, long Length)>();

            foreach (var part in track.Parts)
            {
                foreach (var phrase in part.NotePhrases)
                {
                    if (phrase.IsStarPower)
                    {
                        starPower.Add(((long) phrase.Tick, (long) phrase.TickLength));
                    }

                    phrases.Add(((long) phrase.Tick, (long) phrase.TickLength, phrase.IsPercussion));
                    foreach (var child in phrase.PhraseParentNote.ChildNotes)
                    {
                        foreach (var sung in child.AllNotes)
                        {
                            if (TryMapVocalNote(sung, out var kind, out var pitch))
                            {
                                notes.Add((sung.Tick, sung.TickLength, kind, pitch, (uint) sung.HarmonyPart));
                            }
                        }
                    }
                }
            }

            notes = NormalizeVocalNotes(notes);
            if (notes.Count == 0)
            {
                return false;
            }

            result = WriteVocalBTrack(
                chart.SyncTrack,
                ResolveOverlaps(
                    PruneEmptyVocalRanges(DedupRanges(starPower), notes),
                    phrase => phrase.Tick, phrase => phrase.Length, (_, tick, length) => (tick, length)),
                ResolveOverlaps(
                    PruneEmptyVocalPhrases(DedupVocalPhrases(phrases), notes),
                    phrase => phrase.Tick, phrase => phrase.Length,
                    (phrase, tick, length) => (tick, length, phrase.IsPercussion)),
                notes);
            return true;
        }

        private static bool TryMapVocalNote(VocalNote note, out BTrackVocalNoteKind kind, out uint pitch)
        {
            pitch = 0;
            if (note.IsPhrase)
            {
                kind = default;
                return false;
            }

            if (note.IsPercussion)
            {
                kind = BTrackVocalNoteKind.Percussion;
                return true;
            }

            if (note.IsNonPitched)
            {
                kind = BTrackVocalNoteKind.Unpitched;
                return true;
            }

            var midi = (int) Math.Round(note.Pitch);
            if (midi < 0 || midi > 127)
            {
                kind = default;
                return false;
            }

            kind = BTrackVocalNoteKind.Pitched;
            pitch = (uint) midi;
            return true;
        }

        private static List<(long Tick, long Length, BTrackVocalNoteKind Kind, uint Pitch, uint Part)> NormalizeVocalNotes(
            List<(long Tick, long Length, BTrackVocalNoteKind Kind, uint Pitch, uint Part)> notes)
        {
            var deduped = notes
                .GroupBy(note => new { note.Tick, note.Kind, note.Pitch, note.Part })
                .Select(group => (
                    Tick: group.Key.Tick,
                    Length: group.Max(note => note.Length),
                    Kind: group.Key.Kind,
                    Pitch: group.Key.Pitch,
                    Part: group.Key.Part))
                .OrderBy(note => note.Tick)
                .ThenBy(note => note.Part)
                .ThenBy(note => note.Kind)
                .ThenBy(note => note.Pitch)
                .ToList();

            return deduped
                .GroupBy(note => new { note.Part, note.Kind, note.Pitch })
                .SelectMany(group => ResolveOverlaps(group.OrderBy(note => note.Tick).ToList(),
                    note => note.Tick, note => note.Length,
                    (note, tick, length) => (tick, length, note.Kind, note.Pitch, note.Part)))
                .OrderBy(note => note.Tick)
                .ThenBy(note => note.Part)
                .ThenBy(note => note.Kind)
                .ThenBy(note => note.Pitch)
                .ToList();
        }

        private static List<(long Tick, long Length, bool IsPercussion)> DedupVocalPhrases(
            List<(long Tick, long Length, bool IsPercussion)> phrases)
        {
            return phrases
                .GroupBy(phrase => phrase.Tick)
                .Select(group => (
                    Tick: group.Key,
                    Length: group.Max(phrase => phrase.Length),
                    IsPercussion: group.Last().IsPercussion))
                .OrderBy(phrase => phrase.Tick)
                .ToList();
        }

        private static List<(long Tick, long Length, BTrackNoteType Type, BTrackNoteFlags Flags)> NormalizeGuitarNotes(
            InstrumentDifficulty<GuitarNote> track, TryMapFret tryMap, bool useAuthoredLengths)
        {
            var normalized = new List<(long Tick, long Length, BTrackNoteType Type, BTrackNoteFlags Flags)>();
            GuitarNote? anchor = null;
            foreach (var note in track.Notes)
            {
                // Measure from the last unmoved chord. Moved frets inherit its type but keep their own length.
                if (anchor == null || note.Tick - anchor.Tick >= track.BTrackChordSnapThreshold)
                {
                    anchor = note;
                }
                foreach (var child in note.AllNotes)
                {
                    if (tryMap(child, out var type))
                    {
                        var flags = MapGuitarFlags(anchor == note ? child : anchor);
                        uint length = useAuthoredLengths ? child.AuthoredTickLength : child.TickLength;
                        normalized.Add((anchor.Tick, length, type, flags));
                    }
                }
            }
            return NormalizeNotes(normalized);
        }

        private delegate bool TryMapFret(GuitarNote note, out BTrackNoteType type);

        private static bool TryMapFiveFretNote(GuitarNote note, out BTrackNoteType type)
        {
            type = note.Fret switch
            {
                (int) FiveFretGuitarFret.Open => BTrackNoteType.Open,
                (int) FiveFretGuitarFret.Green => BTrackNoteType.Green,
                (int) FiveFretGuitarFret.Red => BTrackNoteType.Red,
                (int) FiveFretGuitarFret.Yellow => BTrackNoteType.Yellow,
                (int) FiveFretGuitarFret.Blue => BTrackNoteType.Blue,
                (int) FiveFretGuitarFret.Orange => BTrackNoteType.Orange,
                (int) FiveFretGuitarFret.Wildcard => BTrackNoteType.Wildcard,
                _ => default,
            };
            return type != default;
        }

        private static bool TryMapSixFretNote(GuitarNote note, out BTrackNoteType type)
        {
            type = note.Fret switch
            {
                (int) SixFretGuitarFret.Open => BTrackNoteType.Open,
                (int) SixFretGuitarFret.Black1 => BTrackNoteType.Black1,
                (int) SixFretGuitarFret.Black2 => BTrackNoteType.Black2,
                (int) SixFretGuitarFret.Black3 => BTrackNoteType.Black3,
                (int) SixFretGuitarFret.White1 => BTrackNoteType.White1,
                (int) SixFretGuitarFret.White2 => BTrackNoteType.White2,
                (int) SixFretGuitarFret.White3 => BTrackNoteType.White3,
                (int) SixFretGuitarFret.Wildcard => BTrackNoteType.Wildcard,
                _ => default,
            };
            return type != default;
        }

        private static BTrackNoteFlags MapGuitarFlags(GuitarNote note)
        {
            return note.Type switch
            {
                GuitarNoteType.Hopo => BTrackNoteFlags.Hopo,
                GuitarNoteType.Tap => BTrackNoteFlags.Tap,
                _ => BTrackNoteFlags.Strum,
            };
        }

        // Beginner, Elite downcharts and programmatically created charts have no authored drum track.
        private static IEnumerable<DrumSource.Hit> PlayableDrumHits(Instrument instrument, List<DrumNote> notes)
        {
            foreach (var chord in notes)
            {
                foreach (var note in chord.AllNotes)
                {
                    yield return new DrumSource.Hit
                    {
                        Tick = note.Tick,
                        Length = note.TickLength,
                        Pad = instrument == Instrument.FiveLaneDrums
                            ? DrumSource.ProjectPad((FiveLaneDrumPad) note.Pad) : (FourLaneDrumPad) note.Pad,
                        Type = note.Type,
                        DoubleKick = note.IsDoubleKick,
                        Flam = note.IsFlam,
                    };
                }
            }
        }

        private static List<(long Tick, long Length, BTrackNoteType Type, BTrackNoteFlags Flags)> NormalizeDrumNotes(
            bool fiveLane, IEnumerable<DrumSource.Hit> hits,
            out List<(long Tick, BTrackNoteFlags Green, BTrackNoteFlags Blue)>? orangeGreenChords)
        {
            var notes = new List<(long Tick, long Length, BTrackNoteType Type, BTrackNoteFlags Flags)>();
            foreach (var hit in hits)
            {
                var (type, flags) = hit.Pad switch
                {
                    FourLaneDrumPad.Wildcard => (BTrackNoteType.Wildcard, BTrackNoteFlags.None),
                    FourLaneDrumPad.Kick => (BTrackNoteType.Kick, hit.DoubleKick ? BTrackNoteFlags.DoubleKick : BTrackNoteFlags.None),
                    FourLaneDrumPad.RedDrum => (BTrackNoteType.RedDrum, BTrackNoteFlags.Tom),
                    FourLaneDrumPad.YellowDrum => (BTrackNoteType.YellowDrum, BTrackNoteFlags.Tom),
                    FourLaneDrumPad.BlueDrum => (BTrackNoteType.BlueDrum, BTrackNoteFlags.Tom),
                    FourLaneDrumPad.GreenDrum => (BTrackNoteType.GreenDrum, BTrackNoteFlags.Tom),
                    FourLaneDrumPad.YellowCymbal => (BTrackNoteType.YellowDrum, BTrackNoteFlags.Cymbal),
                    FourLaneDrumPad.BlueCymbal => (BTrackNoteType.BlueDrum, BTrackNoteFlags.Cymbal),
                    FourLaneDrumPad.GreenCymbal => (BTrackNoteType.GreenDrum, BTrackNoteFlags.Cymbal),
                    _ => throw new ArgumentOutOfRangeException(nameof(hit.Pad)),
                };
                if (hit.Flam)
                {
                    flags |= BTrackNoteFlags.Flam;
                }
                if (type != BTrackNoteType.Kick)
                {
                    flags |= hit.Type switch
                    {
                        DrumNoteType.Accent => BTrackNoteFlags.Accent,
                        DrumNoteType.Ghost => BTrackNoteFlags.Ghost,
                        _ => BTrackNoteFlags.None,
                    };
                }
                if (type is BTrackNoteType.RedDrum or BTrackNoteType.YellowDrum)
                {
                    flags |= hit.Mix switch
                    {
                        DrumsMixSetting.DiscoFlip => BTrackNoteFlags.Disco,
                        DrumsMixSetting.DiscoNoFlip => BTrackNoteFlags.DiscoNoFlip,
                        _ => BTrackNoteFlags.None,
                    };
                }
                notes.Add((hit.Tick, hit.Length, type, flags));
            }

            orangeGreenChords = fiveLane ? ProjectFiveLaneChords(notes) : null;
            return NormalizeNotes(notes);
        }

        private static List<(long Tick, BTrackNoteFlags Green, BTrackNoteFlags Blue)>? ProjectFiveLaneChords(
            List<(long Tick, long Length, BTrackNoteType Type, BTrackNoteFlags Flags)> notes)
        {
            List<(long Tick, BTrackNoteFlags Green, BTrackNoteFlags Blue)>? chords = null;
            int i = 0;
            while (i < notes.Count)
            {
                long tick = notes[i].Tick;
                bool hasOrange = false;
                int greenIndex = -1;
                var blueFlags = BTrackNoteFlags.None;
                do
                {
                    var note = notes[i];
                    switch (note.Type)
                    {
                        case BTrackNoteType.BlueDrum:
                            blueFlags = note.Flags;
                            break;
                        case BTrackNoteType.GreenDrum when (note.Flags & BTrackNoteFlags.Cymbal) != 0:
                            hasOrange = true;
                            break;
                        case BTrackNoteType.GreenDrum:
                            greenIndex = i;
                            break;
                    }
                    i++;
                } while (i < notes.Count && notes[i].Tick == tick);

                if (hasOrange && greenIndex >= 0)
                {
                    // scan-chart projects orange + green onto green cymbal + blue tom.
                    // Preserve both original toms before same-lane hits are merged. Zero means no blue.
                    var green = notes[greenIndex];
                    (chords ??= new()).Add((tick, green.Flags, blueFlags));
                    notes[greenIndex] = (tick, green.Length, BTrackNoteType.BlueDrum, green.Flags);
                }
            }
            return chords;
        }

        private static List<(long Tick, long Length, BTrackNoteType Type, BTrackNoteFlags Flags)> NormalizeNotes(
            List<(long Tick, long Length, BTrackNoteType Type, BTrackNoteFlags Flags)> notes)
        {
            var deduped = notes
                .GroupBy(note => new { note.Tick, note.Type })
                .Select(group => (
                    Tick: group.Key.Tick,
                    Length: group.Max(note => note.Length),
                    Type: group.Key.Type,
                    Flags: NormalizeFlags(CombineFlags(group.Select(note => note.Flags)))))
                .OrderBy(note => note.Tick)
                .ThenBy(note => note.Type)
                .ToList();

            return deduped
                .GroupBy(note => note.Type)
                .SelectMany(group => ResolveOverlaps(group.OrderBy(note => note.Tick).ToList(),
                    note => note.Tick, note => note.Length,
                    (note, tick, length) => (tick, length, note.Type, note.Flags)))
                .OrderBy(note => note.Tick)
                .ThenBy(note => note.Type)
                .ToList();
        }

        private static BTrackNoteFlags CombineFlags(IEnumerable<BTrackNoteFlags> flags)
        {
            return flags.Aggregate(BTrackNoteFlags.None, (current, flag) => current | flag);
        }

        private static BTrackNoteFlags NormalizeFlags(BTrackNoteFlags flags)
        {
            flags = NormalizeFlagGroup(flags, BTrackNoteFlags.Strum, BTrackNoteFlags.Hopo, BTrackNoteFlags.Tap);
            flags = NormalizeFlagGroup(flags, BTrackNoteFlags.DoubleKick, BTrackNoteFlags.Tom, BTrackNoteFlags.Cymbal);
            flags = NormalizeFlagGroup(flags, BTrackNoteFlags.DiscoNoFlip, BTrackNoteFlags.Disco);
            flags = NormalizeFlagGroup(flags, BTrackNoteFlags.Ghost, BTrackNoteFlags.Accent);
            return flags;
        }

        private static BTrackNoteFlags NormalizeFlagGroup(BTrackNoteFlags flags, params BTrackNoteFlags[] group)
        {
            var selected = BTrackNoteFlags.None;
            foreach (var flag in group)
            {
                if ((flags & flag) != 0)
                {
                    flags &= ~flag;
                    selected = flag;
                }
            }
            return flags | selected;
        }

        private static List<(long Tick, long Length)> GetPhrases(List<Phrase> phrases, PhraseType type,
            Func<Phrase, uint> length, bool includeTerminalTick = false)
        {
            var extraTick = type == PhraseType.Solo && includeTerminalTick ? 1 : 0;
            return phrases
                .Where(phrase => phrase.Type == type)
                .GroupBy(phrase => phrase.Tick)
                .Select(group => (Tick: (long) group.Key, Length: (long) group.Max(length) + extraTick))
                .OrderBy(phrase => phrase.Tick)
                .ToList();
        }

        private static List<(long Tick, long Length, bool IsDouble)> GetFlexLanes(List<Phrase> phrases,
            Func<Phrase, uint> length)
        {
            return phrases
                .Where(phrase => phrase.Type is PhraseType.TremoloLane or PhraseType.TrillLane)
                .GroupBy(phrase => new { phrase.Tick, IsDouble = phrase.Type == PhraseType.TrillLane })
                .Select(group => (Tick: (long) group.Key.Tick, Length: (long) group.Max(length), IsDouble: group.Key.IsDouble))
                .OrderBy(lane => lane.Tick)
                .ThenBy(lane => lane.IsDouble)
                .ToList();
        }

        internal static uint? FirstCodaTick(List<TextEvent> globalEvents)
        {
            uint? codaTick = null;
            foreach (var textEvent in globalEvents)
            {
                if (!IsCodaEvent(textEvent.Text))
                {
                    continue;
                }

                if (codaTick is null || textEvent.Tick < codaTick)
                {
                    codaTick = textEvent.Tick;
                }
            }

            return codaTick;
        }

        private static List<(long Tick, long Length)> DedupRanges(List<(long Tick, long Length)> ranges)
        {
            return ranges
                .GroupBy(range => range.Tick)
                .Select(group => (Tick: group.Key, Length: group.Max(range => range.Length)))
                .OrderBy(range => range.Tick)
                .ToList();
        }

        private static bool IsCodaEvent(string text)
        {
            var trimmed = text.Trim();
            return trimmed.Equals("coda", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("[coda]", StringComparison.OrdinalIgnoreCase);
        }

        private static List<(long Tick, long Position, long Size)> GetRangeShifts(List<RangeShift> rangeShifts)
        {
            return GetLastPerTick(rangeShifts, rangeShift => rangeShift.Tick)
                .Select(rangeShift => (Tick: (long) rangeShift.Tick, Position: (long) rangeShift.Range, Size: (long) rangeShift.Size))
                .ToList();
        }

        private static List<(long Tick, long Length)> PruneEmptyPhrases(
            List<(long Tick, long Length)> phrases,
            List<(long Tick, long Length, BTrackNoteType Type, BTrackNoteFlags Flags)> notes)
        {
            return phrases
                .Where(phrase => notes.Any(note => note.Tick >= phrase.Tick && note.Tick < phrase.Tick + Math.Max(phrase.Length, 1)))
                .ToList();
        }

        private static List<(long Tick, long Length, bool IsDouble)> PruneEmptyFlexLanes(
            List<(long Tick, long Length, bool IsDouble)> lanes,
            List<(long Tick, long Length, BTrackNoteType Type, BTrackNoteFlags Flags)> notes)
        {
            return lanes
                .Where(lane => notes.Any(note => note.Tick >= lane.Tick && note.Tick <= lane.Tick + lane.Length))
                .ToList();
        }

        private static List<(long Tick, long Length)> PruneEmptyVocalRanges(
            List<(long Tick, long Length)> ranges,
            List<(long Tick, long Length, BTrackVocalNoteKind Kind, uint Pitch, uint Part)> notes)
        {
            return ranges
                .Where(range => notes.Any(note => NoteInExclusiveRange(note.Tick, range.Tick, range.Length)))
                .ToList();
        }

        private static List<(long Tick, long Length, bool IsPercussion)> PruneEmptyVocalPhrases(
            List<(long Tick, long Length, bool IsPercussion)> phrases,
            List<(long Tick, long Length, BTrackVocalNoteKind Kind, uint Pitch, uint Part)> notes)
        {
            return phrases
                .Where(phrase => notes.Any(note => NoteInExclusiveRange(note.Tick, phrase.Tick, phrase.Length)))
                .ToList();
        }

        private static bool NoteInExclusiveRange(long noteTick, long rangeTick, long rangeLength)
        {
            return noteTick >= rangeTick && noteTick < rangeTick + Math.Max(rangeLength, 1);
        }

        private static List<T> ResolveOverlaps<T>(
            List<T> items,
            Func<T, long> tick,
            Func<T, long> length,
            Func<T, long, long, T> withRange)
        {
            var resolved = items.ToList();
            for (var i = 0; i < resolved.Count - 1; i++)
            {
                var currentTick = tick(resolved[i]);
                var nextTick = tick(resolved[i + 1]);
                if (currentTick >= nextTick)
                {
                    continue;
                }

                var currentEnd = currentTick + length(resolved[i]);
                if (currentEnd <= nextTick)
                {
                    continue;
                }

                var nextEnd = Math.Max(currentEnd, nextTick + length(resolved[i + 1]));
                resolved[i] = withRange(resolved[i], currentTick, nextTick - currentTick);
                resolved[i + 1] = withRange(resolved[i + 1], nextTick, nextEnd - nextTick);
            }
            return resolved;
        }

        private static BTrackHashResult WriteBTrack<TNote>(SongChart chart, InstrumentDifficulty<TNote> track,
            List<(long Tick, long Length, BTrackNoteType Type, BTrackNoteFlags Flags)> notes,
            List<(long Tick, BTrackNoteFlags Green, BTrackNoteFlags Blue)>? orangeGreenChords = null,
            bool includeExtensions = true)
            where TNote : Note<TNote>
        {
            var sections = CreateTimingSections(chart.SyncTrack);
            Func<Phrase, uint> phraseLength = includeExtensions
                ? static phrase => phrase.TickLength
                : static phrase => phrase.AuthoredTickLength;
            var starPower = ResolveOverlaps(PruneEmptyPhrases(GetPhrases(track.Phrases, PhraseType.StarPower, phraseLength), notes),
                phrase => phrase.Tick, phrase => phrase.Length, (_, tick, length) => (tick, length));
            var solos = GetPhrases(track.Phrases, PhraseType.Solo, phraseLength, chart.SoloSectionLengthIncludesTerminalTick);
            var soloSections = ResolveOverlaps(PruneEmptyPhrases(solos, notes),
                phrase => phrase.Tick, phrase => phrase.Length, (_, tick, length) => (tick, length));
            var flexLanes = PruneEmptyFlexLanes(GetFlexLanes(track.Phrases, phraseLength), notes);
            var rangeShifts = GetRangeShifts(track.RangeShiftEvents);

            var drumFreestyles = track.AuthoredFreestyles;
            var codaTick = track.BTrackCodaTick;
            if (drumFreestyles == null)
            {
                // Charts constructed without source markers only have gameplay phrases.
                drumFreestyles = track.Phrases.Where(p => p.IsDrumFreestyle).OrderBy(p => p.Tick)
                    .Select(p => (p.Tick, p.TickLength)).ToList();
                codaTick = FirstCodaTick(chart.GlobalEvents);
            }

            // CHNF has no wildcard note type and validates phrases against standard section 9.
            // Mirror sections 4-9 in the YARG extension range so readers can skip them together.
            const ulong beginnerSectionOffset = 0x59410100;
            ulong offset = notes.Exists(note => note.Type == BTrackNoteType.Wildcard) ? beginnerSectionOffset : 0;

            AddListSection(sections, BTrackSectionId.StarPower + offset, starPower,
                (writer, phrase) =>
                {
                    writer.Write(phrase.Tick);
                    writer.Write(phrase.Length);
                });
            AddListSection(sections, BTrackSectionId.SoloSection + offset, soloSections,
                (writer, phrase) =>
                {
                    writer.Write(phrase.Tick);
                    writer.Write(phrase.Length);
                });
            AddListSection(sections, BTrackSectionId.FlexLane + offset, flexLanes,
                (writer, lane) =>
                {
                    writer.Write(lane.Tick);
                    writer.Write(lane.Length);
                    writer.Write((byte) (lane.IsDouble ? 1 : 0));
                });
            AddListSection(sections, BTrackSectionId.DrumFreestyle + offset, drumFreestyles,
                (writer, phrase) =>
                {
                    writer.Write((long) phrase.Tick);
                    writer.Write((long) phrase.Length);
                    writer.Write(codaTick is uint start && phrase.Tick >= start);
                });
            AddListSection(sections, BTrackSectionId.RangeShift + offset, rangeShifts,
                (writer, rangeShift) =>
                {
                    writer.Write(rangeShift.Tick);
                    writer.Write(rangeShift.Position);
                    writer.Write(rangeShift.Size);
                });
            AddListSection(sections, BTrackSectionId.Note + offset, notes,
                (writer, note) =>
                {
                    writer.Write(note.Tick);
                    writer.Write(note.Length);
                    writer.Write((uint) note.Type);
                    writer.Write((uint) note.Flags);
                });
            if (orangeGreenChords != null)
            {
                AddListSection(sections, BTrackSectionId.YargFiveLaneOrangeGreen, orangeGreenChords,
                    (writer, chord) =>
                    {
                        writer.Write(chord.Tick);
                        writer.Write((uint) chord.Green);
                        writer.Write((uint) chord.Blue);
                    });
            }

            if (includeExtensions)
            {
                AddBigRockEndings(sections, track);
            }
            return new BTrackHashResult(WriteFileBytes(sections), WriteHashInputBytes(sections));
        }

        private static void AddBigRockEndings<TNote>(List<(ulong Id, byte[] Payload)> sections,
            InstrumentDifficulty<TNote> track) where TNote : Note<TNote>
        {
            // Use the fills accepted by the loader. A global coda marker alone does not
            // start a fill, and a fill can earn points even if it contains no notes.
            List<Phrase>? endings = null;
            foreach (var phrase in track.Phrases)
            {
                if (phrase.Type == PhraseType.BigRockEnding)
                {
                    (endings ??= new()).Add(phrase);
                }
            }
            if (endings == null)
            {
                return;
            }

            AddListSection(sections, BTrackSectionId.YargBigRockEnding, endings,
                (writer, phrase) =>
                {
                    writer.Write((long) phrase.Tick);
                    writer.Write((long) phrase.TickLength);
                });

            // The engine suppresses notes in the fill and settles the bonus on the marked chord.
            var markers = new List<(long Tick, bool Suppressed, bool EndsCoda)>();
            foreach (var note in track.Notes)
            {
                bool endsCoda = note.ChordHasCodaEnd();
                if (note.IsBigRockEnding || endsCoda)
                {
                    markers.Add((note.Tick, note.IsBigRockEnding, endsCoda));
                }
            }
            AddListSection(sections, BTrackSectionId.YargCodaNote, markers,
                (writer, marker) =>
                {
                    writer.Write(marker.Tick);
                    writer.Write(marker.Suppressed);
                    writer.Write(marker.EndsCoda);
                });
        }

        private static BTrackHashResult WriteVocalBTrack(
            SyncTrack syncTrack,
            List<(long Tick, long Length)> starPower,
            List<(long Tick, long Length, bool IsPercussion)> phrases,
            List<(long Tick, long Length, BTrackVocalNoteKind Kind, uint Pitch, uint Part)> notes)
        {
            var sections = CreateTimingSections(syncTrack);
            AddListSection(sections, BTrackSectionId.YargVocalStarPower, starPower,
                (writer, phrase) =>
                {
                    writer.Write(phrase.Tick);
                    writer.Write(phrase.Length);
                });
            AddListSection(sections, BTrackSectionId.YargVocalPhrase, phrases,
                (writer, phrase) =>
                {
                    writer.Write(phrase.Tick);
                    writer.Write(phrase.Length);
                    writer.Write((byte) (phrase.IsPercussion ? 1 : 0));
                });
            AddListSection(sections, BTrackSectionId.YargVocalNote, notes,
                (writer, note) =>
                {
                    writer.Write(note.Tick);
                    writer.Write(note.Length);
                    writer.Write((uint) note.Kind);
                    writer.Write(note.Pitch);
                    writer.Write(note.Part);
                });

            return new BTrackHashResult(WriteFileBytes(sections), WriteHashInputBytes(sections));
        }

        private static List<(ulong Id, byte[] Payload)> CreateTimingSections(SyncTrack syncTrack)
        {
            var resolution = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(resolution, syncTrack.Resolution);
            var sections = new List<(ulong Id, byte[] Payload)>
            {
                ((ulong) BTrackSectionId.Resolution, resolution),
            };

            AddListSection(sections, BTrackSectionId.TempoMarker, GetLastPerTick(syncTrack.Tempos, tempo => tempo.Tick),
                (writer, tempo) =>
                {
                    writer.Write((long) tempo.Tick);
                    writer.Write(tempo.BeatsPerMinute);
                });
            AddListSection(sections, BTrackSectionId.TimeSignature,
                GetLastPerTick(syncTrack.TimeSignatures.Where(ts => !ts.IsGenerated), ts => ts.Tick),
                (writer, timeSignature) =>
                {
                    writer.Write((long) timeSignature.Tick);
                    writer.Write(timeSignature.Numerator);
                    writer.Write(timeSignature.Denominator);
                });
            return sections;
        }

        private static void AddListSection<T>(List<(ulong Id, byte[] Payload)> sections, BTrackSectionId id, IReadOnlyList<T> items,
            Action<BinaryWriter, T> writeItem)
        {
            if (items.Count == 0)
            {
                return;
            }

            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write((uint) items.Count);
            for (int i = 0; i < items.Count; i++)
            {
                writeItem(writer, items[i]);
            }

            sections.Add(((ulong) id, stream.ToArray()));
        }

        private static byte[] WriteFileBytes(List<(ulong Id, byte[] Payload)> sections)
        {
            const int headerSize = 8;
            var mapSize = 4 + sections.Count * 20;
            var offset = (ulong) (headerSize + mapSize);

            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            var formatHeader = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(formatHeader, FileFormatHeader);
            writer.Write(formatHeader);
            writer.Write(FileFormatVersion);
            writer.Write((uint) sections.Count);
            foreach (var section in sections)
            {
                writer.Write(section.Id);
                writer.Write(offset);
                writer.Write((uint) section.Payload.Length);
                offset += (ulong) section.Payload.Length;
            }

            foreach (var section in sections)
            {
                writer.Write(section.Payload);
            }

            return stream.ToArray();
        }

        internal static byte[] WriteHashInputBytes(List<(ulong Id, byte[] Payload)> sections)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write((uint) sections.Count);
            foreach (var section in sections)
            {
                writer.Write(section.Id);
            }

            foreach (var section in sections)
            {
                if (section.Id != (ulong) BTrackSectionId.TempoMarker)
                {
                    writer.Write(section.Payload);
                    continue;
                }

                // TrackHash rounds BPM half up to three decimals. The physical BTrack keeps the exact doubles.
                using var reader = new BinaryReader(new MemoryStream(section.Payload, writable: false));
                uint count = reader.ReadUInt32();
                writer.Write(count);
                for (uint i = 0; i < count; i++)
                {
                    writer.Write(reader.ReadInt64());
                    double bpm = reader.ReadDouble();
                    writer.Write(Math.Floor(bpm * 1000d + 0.5d) / 1000d);
                }
            }

            return stream.ToArray();
        }

        private static List<T> GetLastPerTick<T>(IEnumerable<T> events, Func<T, uint> getTick)
        {
            return events
                .GroupBy(getTick)
                .Select(group => group.Last())
                .OrderBy(getTick)
                .ToList();
        }
    }
}
