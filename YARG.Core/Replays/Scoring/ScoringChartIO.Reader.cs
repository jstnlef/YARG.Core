using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MoonscraperChartEditor.Song;
using YARG.Core.Chart;

namespace YARG.Core.Replays
{
    public static partial class ScoringChartIO
    {
        /// <summary>
        /// Decode a bounded v1 payload for replay simulation. Providers must still check
        /// coverage, scoring identity and eligibility before crediting a performance.
        /// </summary>
        public static SongChart Deserialize(byte[] bytes)
        {
            Validate(bytes.Length <= MaxBytes);
            using var stream = new MemoryStream(bytes, writable: false);
            using var reader = new BinaryReader(stream);
            try
            {
                Validate(reader.ReadUInt32() == Magic && reader.ReadInt32() == Version);
                var resolution = reader.ReadUInt32();
                Validate(resolution is >= 4 and <= 65535);
                uint end = reader.ReadUInt32();
                uint coda = reader.ReadUInt32();
                var decoder = new Decoder(reader, resolution);
                var chart = new SongChart(decoder.Sync, end, decoder.Boolean());
                decoder.Time(end);
                if (coda != uint.MaxValue)
                {
                    chart.GlobalEvents.Add(new TextEvent("coda", decoder.Time(coda), coda));
                }

                foreach (var track in chart.FiveFretTracks.Concat(chart.SixFretTracks))
                {
                    decoder.ReadTrack(track);
                }
                foreach (var track in chart.DrumsTracks)
                {
                    decoder.ReadTrack(track);
                }
                decoder.ReadTrack(chart.ProKeys);
                foreach (var track in chart.VocalsTracks)
                {
                    decoder.ReadVocals(track);
                }

                Validate(stream.Position == stream.Length);
                return chart;
            }
            catch (EndOfStreamException ex)
            {
                throw new InvalidDataException("Truncated scoring chart.", ex);
            }
        }

        private static void Validate(bool condition)
        {
            if (!condition)
            {
                throw new InvalidDataException("Invalid or unsupported scoring chart.");
            }
        }

        private sealed class Decoder
        {
            private readonly BinaryReader _reader;
            private int _remainingEvents = 500_000;
            public SyncTrack Sync { get; }

            public Decoder(BinaryReader reader, uint resolution)
            {
                _reader = reader;
                // Reuse the loader's measure calculations, including interrupted signatures.
                // Neither absolute note times nor measure indices come from the submitter.
                var song = new MoonSong(resolution);
                Sync = song.syncTrack;
                int count = Count(65536);
                Validate(count > 0);
                var tempos = new (uint Tick, double Bpm)[count];
                for (int i = 0; i < count; i++)
                {
                    uint tick = reader.ReadUInt32();
                    double bpm = reader.ReadDouble();
                    Validate(i == 0 ? tick == 0 : tick > tempos[i - 1].Tick);
                    Validate(bpm is >= 1 and <= 10000);
                    tempos[i] = (tick, bpm);
                }

                int nextTempo = 0;
                void AddTemposThrough(uint tick)
                {
                    while (nextTempo < tempos.Length && tempos[nextTempo].Tick <= tick)
                    {
                        var tempo = tempos[nextTempo++];
                        song.AddTempo(tempo.Bpm, tempo.Tick);
                        Time(tempo.Tick);
                    }
                }

                count = Count(65536);
                Validate(count > 0);
                for (int i = 0; i < count; i++)
                {
                    uint tick = reader.ReadUInt32();
                    uint numerator = reader.ReadUInt32();
                    uint denominator = reader.ReadUInt32();
                    Validate(i == 0 ? tick == 0 : tick > Sync.TimeSignatures[^1].Tick);
                    Validate(numerator is > 0 and <= 255 && denominator > 0 && denominator <= resolution * 4);
                    AddTemposThrough(tick);
                    Time(tick);
                    song.AddTimeSignature(numerator, denominator, tick);
                    Validate(i == 0 || Sync.TimeSignatures[^1].MeasureTick > Sync.TimeSignatures[^2].MeasureTick);
                }
                AddTemposThrough(uint.MaxValue);
            }

            public double Time(uint tick)
            {
                Validate(tick <= int.MaxValue);
                double time = Sync.TickToTime(tick);
                Validate(time is >= 0 and <= 86400);
                return time;
            }

            private int Count(int max = 500_000)
            {
                int count = _reader.ReadInt32();
                Validate(count >= 0 && count <= max && count <= _remainingEvents);
                _remainingEvents -= count;
                return count;
            }

            public bool Boolean()
            {
                byte value = _reader.ReadByte();
                Validate(value <= 1);
                return value == 1;
            }

            private (uint Tick, uint Length, double Time, double Duration) Range()
            {
                uint tick = _reader.ReadUInt32();
                uint length = _reader.ReadUInt32();
                Validate(length <= uint.MaxValue - tick);
                double time = Time(tick);
                return (tick, length, time, Time(tick + length) - time);
            }

            private void ReadPhrases(List<Phrase> phrases)
            {
                int count = Count();
                for (int i = 0; i < count; i++)
                {
                    var p = Range();
                    var type = (PhraseType) _reader.ReadByte();
                    Validate(type <= PhraseType.KickLane);
                    phrases.Add(new Phrase(type, p.Time, p.Duration, p.Tick, p.Length, Boolean()));
                }
            }

            public void ReadTrack<T>(InstrumentTrack<T> track) where T : Note<T>
            {
                byte mask = _reader.ReadByte();
                Validate(mask < 64);
                for (var d = Difficulty.Beginner; d <= Difficulty.ExpertPlus; d++)
                {
                    if ((mask & (1 << (int) d)) == 0)
                    {
                        continue;
                    }
                    var level = new InstrumentDifficulty<T>(track.Instrument, d);
                    track.AddDifficulty(d, level);
                    ReadPhrases(level.Phrases);
                    int shifts = Count();
                    for (int i = 0; i < shifts; i++)
                    {
                        var r = Range();
                        level.RangeShiftEvents.Add(new RangeShift(r.Time, r.Duration, r.Tick, r.Length,
                            _reader.ReadInt32(), _reader.ReadInt32()));
                    }

                    int notes = Count();
                    T? previous = null;
                    for (int i = 0; i < notes; i++)
                    {
                        var note = ReadNote<T>(track.Instrument, 0);
                        if (previous != null)
                        {
                            Validate(note.Tick > previous.Tick);
                            foreach (var member in previous.AllNotes)
                            {
                                member.NextNote = note;
                            }
                            foreach (var member in note.AllNotes)
                            {
                                member.PreviousNote = previous;
                            }
                        }
                        level.Notes.Add(note);
                        previous = note;
                    }
                }
            }

            public void ReadVocals(VocalsTrack track)
            {
                bool harmony = track.Instrument == Instrument.Harmony;
                int parts = Count(harmony ? 3 : 1);
                for (int i = 0; i < parts; i++)
                {
                    var part = new VocalsPart(harmony, new(), new(), new(), new(), new());
                    track.Parts.Add(part);
                    ReadPhrases(part.OtherPhrases);
                    int count = Count();
                    for (int j = 0; j < count; j++)
                    {
                        var p = Range();
                        var parent = ReadNote<VocalNote>(track.Instrument, 0);
                        Validate(j == 0 || p.Tick >= part.NotePhrases[^1].Tick);
                        part.NotePhrases.Add(new VocalsPhrase(p.Time, p.Duration, p.Tick, p.Length, parent, new()));
                    }
                }
            }

            private T ReadNote<T>(Instrument instrument, int depth) where T : Note<T>
            {
                var n = Range();
                var flags = (NoteFlags) _reader.ReadUInt16();
                Validate((int) flags < 1 << 13);
                int lane = _reader.ReadByte();
                object note;
                int maxChildren;
                if (typeof(T) == typeof(GuitarNote))
                {
                    var type = (GuitarNoteType) _reader.ReadByte();
                    var guitar = (GuitarNoteFlags) _reader.ReadByte();
                    Validate(lane is >= 1 and <= 8 && (lane != 6 || instrument.IsSixFret()));
                    Validate(type <= GuitarNoteType.Tap && (int) guitar <= 3);
                    note = new GuitarNote(lane, type, guitar, flags, n.Time, n.Duration, n.Tick, n.Length);
                    maxChildren = 7;
                }
                else if (typeof(T) == typeof(DrumNote))
                {
                    var type = (DrumNoteType) _reader.ReadByte();
                    var drum = (DrumNoteFlags) _reader.ReadByte();
                    Validate(lane == 9 || lane <= (instrument == Instrument.FiveLaneDrums ? 5 : 7));
                    Validate(type <= DrumNoteType.Accent && ((int) drum & ~0x4F) == 0 && n.Length == 0);
                    note = new DrumNote(lane, type, drum, flags, n.Time, n.Tick, Boolean());
                    maxChildren = 8;
                }
                else if (typeof(T) == typeof(ProKeysNote))
                {
                    var keys = (ProKeysNoteFlags) _reader.ReadByte();
                    Validate(lane <= 24 && (int) keys <= 7);
                    note = new ProKeysNote(lane, keys, flags, n.Time, n.Duration, n.Tick, n.Length);
                    maxChildren = 24;
                }
                else if (depth == 0)
                {
                    var type = (VocalNoteType) lane;
                    Validate(type is VocalNoteType.VocalPhrase or VocalNoteType.PercussionPhrase);
                    note = new VocalNote(flags, type == VocalNoteType.PercussionPhrase,
                        n.Time, n.Duration, n.Tick, n.Length);
                    maxChildren = 512;
                }
                else
                {
                    var type = (VocalNoteType) lane;
                    Validate(type is VocalNoteType.Lyric or VocalNoteType.Percussion);
                    float pitch = _reader.ReadSingle();
                    byte part = _reader.ReadByte();
                    Validate(pitch is >= -1 and <= 127 && part <= 2 && flags == NoteFlags.None);
                    note = new VocalNote(pitch, part, type, n.Time, n.Duration, n.Tick, n.Length, Boolean());
                    maxChildren = depth == 1 ? 512 : 0;
                }

                var parent = (T) note;
                // Instrument chords are flat. Vocals have phrase -> note -> slide points.
                int count = Count(typeof(T) == typeof(VocalNote) || depth == 0 ? maxChildren : 0);
                for (int i = 0; i < count; i++)
                {
                    var child = ReadNote<T>(instrument, depth + 1);
                    Validate(typeof(T) == typeof(VocalNote) ? child.Tick >= n.Tick : child.Tick == n.Tick);
                    parent.AddChildNote(child);
                    Validate(parent.ChildNotes.Count == i + 1);
                }
                return parent;
            }
        }
    }
}
