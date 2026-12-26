using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using YARG.Core.Chart;
using YARG.Core.Chart.Hashing;

namespace YARG.Core.Replays
{
    /// <summary>
    /// A scoring-only projection of every supported part. It is independent of
    /// replay serialization and cannot establish the original file's song checksum.
    /// </summary>
    public static partial class ScoringChartIO
    {
        private const uint Magic = 0x43534759; // YGSC, little endian
        public const int Version = 1;
        public const int MaxBytes = 16 * 1024 * 1024;

        /// <summary>Export before applying player modifiers or changing the source chart.</summary>
        public static byte[] Serialize(SongChart chart)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write(Magic);
            writer.Write(Version);
            writer.Write(chart.Resolution);
            writer.Write(chart.GetLastTick());
            writer.Write(BTrackHasher.FirstCodaTick(chart.GlobalEvents) ?? uint.MaxValue);
            WriteSync(writer, chart.SyncTrack);
            // Preserve authored lengths. Expanding an inclusive .chart solo can extend
            // the song by one tick when that solo is the final event.
            writer.Write(chart.SoloSectionLengthIncludesTerminalTick);

            // Track order and difficulty numbers are part of the v1 format.
            foreach (var track in chart.FiveFretTracks.Concat(chart.SixFretTracks))
            {
                WriteTrack(track);
            }
            foreach (var track in chart.DrumsTracks)
            {
                WriteTrack(track);
            }
            WriteTrack(chart.ProKeys);

            foreach (var track in chart.VocalsTracks)
            {
                // Keep empty harmony slots in place. Expert reference vocals can use every part.
                writer.Write(track.Parts.Count);
                foreach (var part in track.Parts)
                {
                    WritePhrases(part.OtherPhrases);
                    writer.Write(part.NotePhrases.Count);
                    foreach (var phrase in part.NotePhrases)
                    {
                        WriteRange(writer, phrase);
                        WriteNote(writer, phrase.PhraseParentNote);
                    }
                }
            }

            if (stream.Length > MaxBytes)
            {
                throw new InvalidDataException("Scoring chart exceeds the upload limit.");
            }
            return stream.ToArray();

            void WriteTrack<T>(InstrumentTrack<T> track) where T : Note<T>
            {
                byte mask = 0;
                for (var d = Difficulty.Beginner; d <= Difficulty.ExpertPlus; d++)
                {
                    if (track.HasDifficulty(d))
                    {
                        mask |= (byte) (1 << (int) d);
                    }
                }

                writer.Write(mask);
                for (var d = Difficulty.Beginner; d <= Difficulty.ExpertPlus; d++)
                {
                    if ((mask & (1 << (int) d)) == 0)
                    {
                        continue;
                    }
                    var level = track.GetDifficulty(d);
                    WritePhrases(level.Phrases);
                    writer.Write(level.RangeShiftEvents.Count);
                    foreach (var shift in level.RangeShiftEvents)
                    {
                        WriteRange(writer, shift);
                        writer.Write(shift.Range);
                        writer.Write(shift.Size);
                    }
                    writer.Write(level.Notes.Count);
                    foreach (var note in level.Notes)
                    {
                        WriteNote(writer, note);
                    }
                }
            }

            void WritePhrases(List<Phrase> phrases)
            {
                writer.Write(phrases.Count);
                foreach (var phrase in phrases)
                {
                    WriteRange(writer, phrase);
                    writer.Write((byte) phrase.Type);
                    writer.Write(phrase.IsDrumFreestyle);
                }
            }
        }

        private static void WriteSync(BinaryWriter writer, SyncTrack sync)
        {
            writer.Write(sync.Tempos.Count);
            foreach (var tempo in sync.Tempos)
            {
                writer.Write(tempo.Tick);
                writer.Write(tempo.BeatsPerMinute);
            }
            writer.Write(sync.TimeSignatures.Count);
            foreach (var signature in sync.TimeSignatures)
            {
                writer.Write(signature.Tick);
                writer.Write(signature.Numerator);
                writer.Write(signature.Denominator);
            }
        }

        private static void WriteRange(BinaryWriter writer, ChartEvent item)
        {
            writer.Write(item.Tick);
            writer.Write(item.TickLength);
        }

        private static void WriteNote<T>(BinaryWriter writer, T note) where T : Note<T>
        {
            WriteRange(writer, note);
            writer.Write((ushort) note.Flags);
            switch (note)
            {
                case GuitarNote guitar:
                    writer.Write((byte) guitar.Fret);
                    writer.Write((byte) guitar.Type);
                    writer.Write((byte) guitar.GuitarFlags);
                    break;
                case DrumNote drum:
                    writer.Write((byte) drum.Pad);
                    writer.Write((byte) drum.Type);
                    writer.Write((byte) drum.DrumFlags);
                    writer.Write(drum.IsDoubleKick);
                    break;
                case ProKeysNote keys:
                    writer.Write((byte) keys.Key);
                    writer.Write((byte) keys.ProKeysFlags);
                    break;
                case VocalNote vocal:
                    writer.Write((byte) vocal.Type);
                    if (!vocal.IsPhrase)
                    {
                        writer.Write(vocal.Pitch);
                        writer.Write((byte) vocal.HarmonyPart);
                        writer.Write(vocal.IsCensorable);
                    }
                    break;
                default:
                    throw new NotSupportedException(typeof(T).Name);
            }
            writer.Write(note.ChildNotes.Count);
            foreach (var child in note.ChildNotes)
            {
                WriteNote(writer, child);
            }
        }
    }
}
