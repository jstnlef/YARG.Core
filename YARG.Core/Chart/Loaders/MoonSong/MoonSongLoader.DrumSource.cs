using System;
using System.Collections.Generic;
using MoonscraperChartEditor.Song;
using MoonscraperChartEditor.Song.IO;
using YARG.Core.Parsing;

namespace YARG.Core.Chart
{
    // BTrack describes the written chart once per difficulty, before kit conversion, disco
    // flipping, Expert+ filtering and removal of drum sustains. Don't retain the MoonSong.
    internal sealed class DrumSource
    {
        internal struct Hit
        {
            public uint Tick;
            public uint Length;
            public FourLaneDrumPad Pad;
            public DrumNoteType Type;
            public bool DoubleKick;
            public bool Flam;
            public DrumsMixSetting Mix;
        }

        public static FourLaneDrumPad ProjectPad(FiveLaneDrumPad pad) => pad switch
        {
            FiveLaneDrumPad.Kick => FourLaneDrumPad.Kick,
            FiveLaneDrumPad.Red => FourLaneDrumPad.RedDrum,
            FiveLaneDrumPad.Yellow => FourLaneDrumPad.YellowCymbal,
            FiveLaneDrumPad.Blue => FourLaneDrumPad.BlueDrum,
            FiveLaneDrumPad.Orange => FourLaneDrumPad.GreenCymbal,
            FiveLaneDrumPad.Green => FourLaneDrumPad.GreenDrum,
            FiveLaneDrumPad.Wildcard => FourLaneDrumPad.Wildcard,
            _ => throw new ArgumentOutOfRangeException(nameof(pad)),
        };

        public bool FiveLane;
        public readonly Dictionary<Difficulty, List<Hit>> Difficulties = new();
    }

    internal partial class MoonSongLoader
    {
        internal DrumSource? LoadDrumSource()
        {
            DrumSource? source = null;
            for (var difficulty = Difficulty.Easy; difficulty <= Difficulty.Expert; difficulty++)
            {
                var chart = GetMoonChart(Instrument.FourLaneDrums, difficulty);
                if (chart.notes.Count == 0)
                {
                    continue;
                }

                source ??= new DrumSource { FiveLane = _settings.DrumsType == DrumsType.FiveLane };
                var hits = new List<DrumSource.Hit>(chart.notes.Count);
                source.Difficulties.Add(difficulty, hits);
                int eventIndex = 0;
                uint? mixTick = null;
                var mix = DrumsMixSetting.None;
                foreach (var note in chart.notes)
                {
                    while (eventIndex < chart.events.Count && chart.events[eventIndex].tick <= note.tick)
                    {
                        var text = chart.events[eventIndex++];
                        if (TryReadMix(text, difficulty, out var next) && (text.tick != mixTick || next < mix))
                        {
                            // Same-tick precedence is off, then disco, then no-flip.
                            mixTick = text.tick;
                            mix = next;
                        }
                    }

                    var midi = note as MidiDrumNote;
                    bool cymbal = midi != null ? _settings.ProDrumsForHash && !midi.Tom
                        : (note.flags & MoonNote.Flags.ProDrums_Cymbal) != 0;
                    var hit = new DrumSource.Hit
                    {
                        Tick = note.tick,
                        Length = midi?.WrittenLength ?? note.length,
                        Pad = source.FiveLane ? DrumSource.ProjectPad(MoonNoteToFiveLane(note)) : WrittenPad(note, cymbal),
                        Type = midi is { Dynamics: false } ? DrumNoteType.Neutral : GetDrumNoteType(note),
                        DoubleKick = midi?.Double ?? (note.flags & MoonNote.Flags.DoubleKick) != 0,
                        Flam = (note.flags & MoonNote.Flags.ProDrums_Flam) != 0,
                        Mix = mix,
                    };
                    // Resolve same-tick kick pairs before snapping adjacent chords together.
                    if (!hit.DoubleKick || !HasNormalKick(note))
                    {
                        AddDrumHit(hits, hit, _settings.BTrackChordSnapThreshold);
                    }
                }
            }
            return source;
        }

        private static FourLaneDrumPad WrittenPad(MoonNote note, bool cymbal) => note.drumPad switch
        {
            MoonNote.DrumPad.Kick => FourLaneDrumPad.Kick,
            MoonNote.DrumPad.Red => FourLaneDrumPad.RedDrum,
            MoonNote.DrumPad.Yellow => cymbal ? FourLaneDrumPad.YellowCymbal : FourLaneDrumPad.YellowDrum,
            MoonNote.DrumPad.Blue => cymbal ? FourLaneDrumPad.BlueCymbal : FourLaneDrumPad.BlueDrum,
            MoonNote.DrumPad.Orange => cymbal ? FourLaneDrumPad.GreenCymbal : FourLaneDrumPad.GreenDrum,
            MoonNote.DrumPad.Green => FourLaneDrumPad.GreenDrum,
            _ => throw new ArgumentOutOfRangeException(nameof(note.drumPad)),
        };

        private static bool HasNormalKick(MoonNote note)
        {
            foreach (var other in note.chord)
            {
                if (other.drumPad == MoonNote.DrumPad.Kick && (other.flags & MoonNote.Flags.DoubleKick) == 0)
                {
                    return true;
                }
            }
            return false;
        }

        private static void AddDrumHit(List<DrumSource.Hit> hits, DrumSource.Hit hit, int snap)
        {
            if (hits.Count > 0 && hit.Tick - hits[^1].Tick < snap)
            {
                hit.Tick = hits[^1].Tick;
            }

            for (int i = hits.Count - 1; i >= 0 && hits[i].Tick == hit.Tick; i--)
            {
                var previous = hits[i];
                if (previous.Pad != hit.Pad)
                {
                    continue;
                }

                // A snapped hit inherits the earlier pad's flags and keeps the longer duration.
                previous.Length = Math.Max(previous.Length, hit.Length);
                hits[i] = previous;
                return;
            }
            hits.Add(hit);
        }

        private static bool TryReadMix(MoonText text, Difficulty difficulty, out DrumsMixSetting mix)
        {
            mix = DrumsMixSetting.None;
            if (text.hasLeadingSpace || !text.text.StartsWith("mix", StringComparison.Ordinal))
            {
                return false;
            }
            // The interchange format accepts more mix spellings than the game (e.g. "mix 03 drums6d").
            var parts = text.text.Replace('_', ' ').Split(new[] { ' ' }, 3, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 3 || parts[0] != "mix" || !int.TryParse(parts[1], out int index) ||
                index != (int) difficulty - (int) Difficulty.Easy || !parts[2].StartsWith("drums", StringComparison.Ordinal) ||
                parts[2].Length < 6)
            {
                return false;
            }

            var flag = parts[2].AsSpan(6);
            if (flag.StartsWith("d".AsSpan()))
            {
                mix = flag.StartsWith("dnoflip".AsSpan()) ? DrumsMixSetting.DiscoNoFlip : DrumsMixSetting.DiscoFlip;
            }
            return true;
        }
    }
}
