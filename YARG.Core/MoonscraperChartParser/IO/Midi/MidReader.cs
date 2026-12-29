// Copyright (c) 2016-2020 Alexander Ong
// See LICENSE in project root for license information.

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using Melanchall.DryWetMidi.Core;
using YARG.Core.Chart;
using YARG.Core.Extensions;
using YARG.Core.Logging;
using YARG.Core.Parsing;

namespace MoonscraperChartEditor.Song.IO
{
    using SysExStarts = List<(PhaseShiftSysEx sysex, long tick)>;

    // Gameplay applies the sustain cutoff and kit conversions before creating DrumNotes.
    // Keep the authored MIDI data through marker processing and the BTrack projection.
    internal sealed class MidiDrumNote : MoonNote
    {
        public readonly uint RawLength;
        public uint WrittenLength;
        public bool Tom;
        public bool Double;
        public readonly bool Dynamics;

        public MidiDrumNote(uint tick, int pad, uint length, Flags flags, uint rawLength, bool dynamics)
            : base(tick, pad, length, flags)
        {
            RawLength = rawLength;
            Tom = drumPad == DrumPad.Green; // MIDI 101 (and lower difficulties) stays a tom even when moved to blue.
            WrittenLength = length;
            Double = (flags & Flags.DoubleKick) != 0;
            Dynamics = dynamics;
        }
    }

    internal static partial class MidReader
    {
        private const int SOLO_END_CORRECTION_OFFSET = -1;

        private static string GetRecognizedTrackName(TrackChunk track)
        {
            string firstTrackName = string.Empty;
            long tick = 0;

            foreach (var midiEvent in track.Events)
            {
                tick += midiEvent.DeltaTime;
                if (tick != 0)
                {
                    break;
                }

                if (midiEvent is not SequenceTrackNameEvent trackName || trackName.Text == null)
                {
                    continue;
                }

                firstTrackName = firstTrackName.Length == 0 ? trackName.Text : firstTrackName;
                if (IsRecognizedTrackName(trackName.Text))
                {
                    return trackName.Text;
                }
            }

            return firstTrackName;
        }

        private static bool IsRecognizedTrackName(string trackName)
        {
            return trackName is MidIOHelper.BEAT_TRACK
                or MidIOHelper.EVENTS_TRACK
                or MidIOHelper.VENUE_TRACK
                or MidIOHelper.PRO_KEYS_EXPERT
                or MidIOHelper.PRO_KEYS_HARD
                or MidIOHelper.PRO_KEYS_MEDIUM
                or MidIOHelper.PRO_KEYS_EASY
                or MidIOHelper.VOCALS_TRACK
                || MidIOHelper.TrackNameToInstrumentMap.ContainsKey(trackName);
        }

        private struct TimedMidiEvent
        {
            public MidiEvent midiEvent;
            public long startTick;
            public long endTick;
            public bool dynamicsAtNoteOn;

            public long length => endTick - startTick;

            // The range helpers use inclusive ticks. A zero-length marker covers its start tick.
            public uint LastCoveredTick => (uint) (endTick > startTick ? endTick - 1 : startTick);
        }

        private struct EventProcessParams
        {
            public MoonSong song;
            public MoonSong.MoonInstrument instrument;

            public MoonSong.Difficulty? trackDifficulty;

            public ParseSettings settings;
            public long sustainCutoff;
            public TimedMidiEvent timedEvent;

            public Dictionary<int, EventProcessFn>                        noteProcessMap;
            public Dictionary<int, EventProcessFn>                        phraseProcessMap;
            public Dictionary<int, EventProcessFn>                        animationProcessMap;
            public Dictionary<string, ProcessModificationProcessFn>       textProcessMap;
            // This isn't strictly necessary given that the signatures for both delegates are the same,
            // but it seems less confusing to have text events that need to be processed into other kinds
            // of events handled separately from ones that modify parsing behavior
            public Dictionary<string, EventProcessFn>                     textEventProcessMap;
            public Dictionary<PhaseShiftSysEx.PhraseCode, EventProcessFn> sysexProcessMap;

            public List<EventProcessFn> forcingProcessList;
            public int[]? guitarForcingIndices;
            public List<EventProcessFn> sysexProcessList;
            public IReadOnlyList<EventProcessFn> postProcessList;

            // Whether a drums tom marker covers a note, which makes the drums pro
            public bool tomMarker;
            public List<(uint Tick, uint Length)>? freestyles;
        }

        public static MoonSong ReadMidi(string path)
        {
            var settings = ParseSettings.Default_Midi;
            return ReadMidi(ref settings, path);
        }

        public static MoonSong ReadMidi(Stream stream)
        {
            var settings = ParseSettings.Default_Midi;
            return ReadMidi(ref settings, stream);
        }

        public static MoonSong ReadMidi(MidiFile midi)
        {
            var settings = ParseSettings.Default_Midi;
            return ReadMidi(ref settings, midi);
        }

        public static MoonSong ReadMidi(ref ParseSettings settings, string path)
        {
            return ReadMidi(ref settings, MidFileLoader.LoadMidiFile(path));
        }

        public static MoonSong ReadMidi(ref ParseSettings settings, Stream stream)
        {
            return ReadMidi(ref settings, MidFileLoader.LoadMidiFile(stream));
        }

        public static MoonSong ReadMidi(ref ParseSettings settings, MidiFile midi)
        {
            if (midi.Chunks == null || midi.Chunks.Count < 1)
            {
                throw new InvalidDataException("MIDI file has no tracks, unable to parse.");
            }

            if (midi.TimeDivision is not TicksPerQuarterNoteTimeDivision ticks)
            {
                throw new InvalidDataException("MIDI file has no beat resolution set!");
            }

            var song = new MoonSong((uint) ticks.TicksPerQuarterNote)
            {
                UsesMidiNaturalHopoSubsetException = true,
            };

            // Apply settings
            song.hopoThreshold = settings.HopoThreshold > 0
                ? (uint) settings.HopoThreshold
                : (song.resolution / 3) + 1;

            // The sync track is the very first track in the file
            var syncChunk = midi.Chunks[0];
            if (syncChunk is not TrackChunk syncTrack)
            {
                throw new InvalidDataException($"MIDI file has no sync track! Found chunk with ID {syncChunk.ChunkId} instead");
            }
            ReadSync(syncTrack, song);

            // Next, find the events track and deal with it since it can modify the meaning of events in other tracks
            for (int i = 1; i < midi.Chunks.Count; i++)
            {
                var chunk = midi.Chunks[i];

                if (chunk is not TrackChunk track)
                {
                    continue;
                }

                string trackName = GetRecognizedTrackName(track);
                if (trackName == MidIOHelper.EVENTS_TRACK)
                {
                    ReadSongGlobalEvents(track, song);
                    break;
                }
            }

            bool beatsRead = false;
            Span<bool> seen = stackalloc bool[EnumExtensions<MoonSong.MoonInstrument>.Count];
            seen.Clear();
            for (int i = 1; i < midi.Chunks.Count; i++)
            {
                var chunk = midi.Chunks[i];
                if (chunk is not TrackChunk track)
                {
                    YargLogger.LogFormatDebug("Found non-track chunk {0} in MIDI file!", chunk.ChunkId);
                    continue;
                }

                if (track.Events.Count < 1)
                {
                    YargLogger.LogFormatDebug("Track {0} in MIDI file is empty!", i);
                    continue;
                }

                string trackName = GetRecognizedTrackName(track);
                switch (trackName)
                {
                    case MidIOHelper.BEAT_TRACK:
                        // Only the first BEAT track is read
                        if (!beatsRead)
                        {
                            ReadSongBeats(track, song);
                            beatsRead = true;
                        }
                        break;

                    case MidIOHelper.EVENTS_TRACK:
                        // Already processed, so just break
                        break;

                    case MidIOHelper.VENUE_TRACK:
                        ReadVenueEvents(track, song);
                        break;

                    case MidIOHelper.PRO_KEYS_EXPERT:
                        ReadNotes(ref settings, track, song, MoonSong.MoonInstrument.ProKeys, MoonSong.Difficulty.Expert);
                        break;
                    case MidIOHelper.PRO_KEYS_HARD:
                        ReadNotes(ref settings, track, song, MoonSong.MoonInstrument.ProKeys, MoonSong.Difficulty.Hard);
                        break;
                    case MidIOHelper.PRO_KEYS_MEDIUM:
                        ReadNotes(ref settings, track, song, MoonSong.MoonInstrument.ProKeys, MoonSong.Difficulty.Medium);
                        break;
                    case MidIOHelper.PRO_KEYS_EASY:
                        ReadNotes(ref settings, track, song, MoonSong.MoonInstrument.ProKeys, MoonSong.Difficulty.Easy);
                        break;

                    case MidIOHelper.VOCALS_TRACK:
                        // Parse lyrics to global track, and then parse as an instrument
                        ReadTextEventsIntoGlobalEventsAsLyrics(track, song);
                        goto default;

                    default:
                        MoonSong.MoonInstrument instrument;
                        if (!MidIOHelper.TrackNameToInstrumentMap.TryGetValue(trackName, out instrument))
                        {
                            // Ignore unrecognized tracks
                            YargLogger.LogFormatTrace("Skipping unrecognized track {0}", trackName);
                            continue;
                        }

                        // The first standard track wins, even when empty or named by an alias.
                        // PART REAL_DRUMS_PS is a fallback for files without a standard drum track.
                        var mode = MoonSong.InstrumentToChartGameMode(instrument);
                        if (trackName != MidIOHelper.DRUMS_REAL_TRACK &&
                            mode is MoonChart.GameMode.Guitar or MoonChart.GameMode.GHLGuitar or MoonChart.GameMode.Drums)
                        {
                            if (seen[(int) instrument])
                            {
                                continue;
                            }
                            seen[(int) instrument] = true;
                        }

                        if (song.ChartExistsForInstrument(instrument))
                        {
                            if (trackName is not (MidIOHelper.DRUMS_TRACK or MidIOHelper.DRUMS_TRACK_2 or
                                MidIOHelper.HARMONY_1_TRACK or MidIOHelper.HARMONY_2_TRACK or MidIOHelper.HARMONY_3_TRACK))
                            {
                                continue;
                            }

                            foreach (var difficulty in EnumExtensions<MoonSong.Difficulty>.Values)
                            {
                                var chart = song.GetChart(instrument, difficulty);
                                chart.Clear();
                            }
                        }

                        YargLogger.LogFormatTrace("Loading MIDI track {0}", trackName);
                        ReadNotes(ref settings, track, song, instrument);
                        ReadAnimations(track, song, instrument);
                        break;
                }
            }

            return song;
        }

        private static void ReadSync(TrackChunk track, MoonSong song)
        {
            if (track.Events.Count < 1)
                return;

            YargLogger.LogTrace("Reading sync track");
            long absoluteTick = track.Events[0].DeltaTime;
            for (int i = 0; i < track.Events.Count; i++)
            {
                var trackEvent = track.Events[i];
                absoluteTick += trackEvent.DeltaTime;

                uint tick = (uint) absoluteTick;

                if (trackEvent is SetTempoEvent tempo)
                {
                    double bpm = TempoChange.MicroSecondsToBpm(tempo.MicrosecondsPerQuarterNote);
                    song.AddTempo(bpm, tick);
                }
                else if (trackEvent is TimeSignatureEvent timesig)
                {
                    song.AddTimeSignature(timesig.Numerator, timesig.Denominator, tick);
                }
            }
        }

        private static void ReadSongBeats(TrackChunk track, MoonSong song)
        {
            if (track.Events.Count < 1)
                return;

            YargLogger.LogTrace("Reading beat track");
            long absoluteTime = track.Events[0].DeltaTime;
            // First event is the track name event, which gets skipped
            for (int i = 1; i < track.Events.Count; i++)
            {
                var trackEvent = track.Events[i];
                absoluteTime += trackEvent.DeltaTime;

                if (trackEvent is NoteEvent note && note.EventType == MidiEventType.NoteOn)
                {
                    BeatlineType beatType;
                    switch ((byte)note.NoteNumber)
                    {
                        case MidIOHelper.BEAT_MEASURE:
                            beatType = BeatlineType.Measure;
                            break;
                        case MidIOHelper.BEAT_STRONG:
                            beatType = BeatlineType.Strong;
                            break;
                        case MidIOHelper.BEAT_WEAK:
                            beatType = BeatlineType.Weak;
                            break;
                        default:
                            continue;
                    }

                    song.Add(new Beatline(beatType, song.TickToTime((uint) absoluteTime), (uint)absoluteTime));
                }
            }
        }

        private static void ReadSongGlobalEvents(TrackChunk track, MoonSong song)
        {
            if (track.Events.Count < 1)
                return;

            YargLogger.LogTrace("Reading global events");
            long absoluteTime = track.Events[0].DeltaTime;
            // First event is the track name event, which gets skipped
            for (int i = 1; i < track.Events.Count; i++)
            {
                var trackEvent = track.Events[i];
                absoluteTime += trackEvent.DeltaTime;

                if (MidIOHelper.IsTextEvent(trackEvent, out var text))
                {
                    // Get event text
                    if (text is Melanchall.DryWetMidi.Core.TextEvent && TextEvents.IsBTrackCoda(text.Text, isMidi: true))
                    {
                        song.BTrackCodaTick ??= (uint) absoluteTime;
                    }
                    var eventText = TextEvents.NormalizeTextEvent(text.Text);

                    // Check for section events
                    if (TextEvents.TryParseSectionEvent(eventText, out var sectionName))
                    {
                        song.InsertSection(new MoonText(sectionName.ToString(), (uint)absoluteTime));
                    }
                    else
                    {
                        song.InsertText(new MoonText(eventText.ToString(), (uint)absoluteTime));
                    }
                }
            }
        }

        private static void ReadTextEventsIntoGlobalEventsAsLyrics(TrackChunk track, MoonSong song)
        {
            if (track.Events.Count < 1)
                return;

            YargLogger.LogTrace("Reading global lyrics");
            long absoluteTime = track.Events[0].DeltaTime;
            // First event is the track name event, which gets skipped
            for (int i = 1; i < track.Events.Count; i++)
            {
                var trackEvent = track.Events[i];
                absoluteTime += trackEvent.DeltaTime;

                if (MidIOHelper.IsTextEvent(trackEvent, out var text) && text.Text != null && !text.Text.Contains('['))
                {
                    string lyricEvent = TextEvents.LYRIC_PREFIX_WITH_SPACE + text.Text;
                    song.InsertText(new MoonText(lyricEvent, (uint)absoluteTime));
                }
                else if (trackEvent is NoteEvent note && (byte)note.NoteNumber is MidIOHelper.LYRICS_PHRASE_1 or MidIOHelper.LYRICS_PHRASE_2)
                {
                    if (note.EventType == MidiEventType.NoteOn)
                        song.InsertText(new MoonText(TextEvents.LYRIC_PHRASE_START, (uint)absoluteTime));
                    else if (note.EventType == MidiEventType.NoteOff)
                        song.InsertText(new MoonText(TextEvents.LYRIC_PHRASE_END, (uint)absoluteTime));
                }
            }
        }

        private static void ReadVenueEvents(TrackChunk track, MoonSong song)
        {
            if (track.Events.Count < 1)
                return;

            YargLogger.LogTrace("Reading venue track");

            var activeNotes = new ActiveNotes();

            long absoluteTime = track.Events[0].DeltaTime;
            // First event is the track name event, which gets skipped
            for (int i = 1; i < track.Events.Count; i++)
            {
                var trackEvent = track.Events[i];
                absoluteTime += trackEvent.DeltaTime;

                if (trackEvent is NoteEvent note)
                {
                    if (activeNotes.TryComplete(note, absoluteTime, out var noteStart, out long startTick, out _))
                    {
                        // Turn note into event data
                        if (!MidIOHelper.VENUE_NOTE_LOOKUP.TryGetValue((byte)noteStart.NoteNumber, out var eventData))
                            continue;

                        // Add the event
                        // Must be inserted due to potentially being out of ascending order
                        MoonObjectHelper.OrderedInsertFromBack(
                            new MoonVenue(eventData.type, eventData.text, (uint)startTick, (uint)(absoluteTime - startTick)),
                            song.venue
                        );
                    }
                }
                else if (MidIOHelper.IsTextEvent(trackEvent, out var text))
                {
                    string eventText = TextEvents.NormalizeTextEvent(text.Text).ToString();

                    // Get new representation of the event
                    if (VenueLookup.VENUE_TEXT_CONVERSION_LOOKUP.TryGetValue(eventText, out var eventData))
                    {
                        MoonObjectHelper.OrderedInsertFromBack(new MoonVenue(eventData.type, eventData.text, (uint)absoluteTime), song.venue);
                    }
                    else
                    {
                        // Events that need special matching
                        bool matched = false;
                        foreach (var (regex, (lookup, type, defaultValue)) in MidIOHelper.VENUE_EVENT_REGEX_TO_LOOKUP)
                        {
                            if (regex.Match(eventText) is not { Success: true } match)
                                continue;

                            // Get new representation of the event
                            if (!lookup.TryGetValue(match.Groups[1].Value, out string converted))
                            {
                                if (string.IsNullOrEmpty(defaultValue))
                                    continue;
                                converted = defaultValue;
                            }

                            matched = true;
                            MoonObjectHelper.OrderedInsertFromBack(new MoonVenue(type, converted, (uint)absoluteTime), song.venue);
                            break;
                        }

                        // Unknown events
                        if (!matched)
                            MoonObjectHelper.OrderedInsertFromBack(new MoonVenue(VenueLookup.Type.Unknown, eventText, (uint)absoluteTime), song.venue);
                    }
                }
            }
        }

        private static void ReadAnimations(TrackChunk track, MoonSong song, MoonSong.MoonInstrument instrument)
        {
            // We are only dealing with the text event form here (for now)
            if (track.Events.Count < 1)
                return;

            YargLogger.LogTrace("Reading animations track");
            var animations = new List<MoonAnimation>(5000);

            long absoluteTime = track.Events[0].DeltaTime;

            for (var i = 0; i < track.Events.Count; i++)
            {
                var trackEvent = track.Events[i];
                absoluteTime += trackEvent.DeltaTime;

                if (MidIOHelper.IsTextEvent(trackEvent, out var text))
                {
                    string eventText = TextEvents.NormalizeTextEvent(text.Text).ToString();
                    foreach (var (regex, (lookup, type, defaultValue)) in MidIOHelper.ANIMATION_EVENT_REGEX_TO_LOOKUP)
                    {
                        if (regex.Match(eventText) is not { Success: true } match) continue;

                        if (!lookup.TryGetValue(match.Groups[1].Value, out string converted))
                        {
                            if (string.IsNullOrEmpty(defaultValue)) continue;
                            converted = defaultValue;
                        }

                        MoonObjectHelper.OrderedInsertFromBack(new MoonAnimation(type, converted, (uint) absoluteTime),
                            animations);
                    }
                }
            }

            // Copy animations to all difficulties
            foreach (var difficulty in EnumExtensions<MoonSong.Difficulty>.Values)
            {
                var moonAnimations = song.GetChart(instrument, difficulty).animations;
                foreach (var animation in animations)
                {
                    MoonObjectHelper.OrderedInsertFromBack(animation, moonAnimations);
                }
            }

        }

        private static long GetSustainCutoff(MoonChart.GameMode mode, long setting, uint resolution)
        {
            if (mode is MoonChart.GameMode.Guitar or MoonChart.GameMode.GHLGuitar or MoonChart.GameMode.Drums)
            {
                return setting < 0 ? resolution / 3 + 1 : setting;
            }

            // Pro instruments and Elite Drums still keep notes exactly at their threshold.
            return (setting < 0 ? resolution / 3 : setting) - 1;
        }

        private static void ReadNotes(ref ParseSettings settings, TrackChunk track, MoonSong song,
            MoonSong.MoonInstrument instrument, MoonSong.Difficulty? trackDifficulty = null)
        {
            if (track == null || track.Events.Count < 1)
            {
                if (trackDifficulty is {} difficulty)
                    YargLogger.LogFormatTrace("Skipping empty track for {0} {1}", difficulty, instrument);
                else
                    YargLogger.LogFormatTrace("Skipping empty track for instrument {0}", instrument);
                return;
            }

            var gameMode = MoonSong.InstrumentToChartGameMode(instrument);
            bool isFretTrack = gameMode is MoonChart.GameMode.Guitar or MoonChart.GameMode.GHLGuitar;
            var activeNotes = new ActiveNotes(allowOverlaps: isFretTrack || gameMode == MoonChart.GameMode.Drums);
            var unpairedSysex = new SysExStarts();

            var processParams = new EventProcessParams()
            {
                song = song,
                instrument = instrument,
                trackDifficulty = trackDifficulty,
                settings = settings,
                sustainCutoff = GetSustainCutoff(gameMode, settings.SustainCutoffThreshold, song.resolution),
                noteProcessMap = GetNoteProcessDict(gameMode),
                phraseProcessMap = GetPhraseProcessDict(settings.StarPowerNote, gameMode),
                animationProcessMap = GetAnimationProcessDict(gameMode),
                textProcessMap = GetParsingModificationTextProcessDict(gameMode),
                textEventProcessMap = GetAnimationTextEventProcessDict(gameMode),
                sysexProcessMap = GetSysExEventProcessDict(gameMode),
                forcingProcessList = new(),
                sysexProcessList = new(),
                postProcessList = GetPostProcessList(gameMode),
            };

            // Load all the notes
            long absoluteTick = track.Events[0].DeltaTime;
            // First event is the track name event, which gets skipped
            for (int i = 1; i < track.Events.Count; i++)
            {
                var trackEvent = track.Events[i];
                absoluteTick += trackEvent.DeltaTime;

                processParams.timedEvent = new TimedMidiEvent()
                {
                    midiEvent = trackEvent,
                    startTick = absoluteTick
                };

                if (trackEvent is NoteEvent note)
                {
                    ProcessNoteEvent(ref processParams, activeNotes, note, absoluteTick);
                }
                else if (MidIOHelper.IsTextEvent(trackEvent, out var text))
                {
                    ProcessTextEvent(ref processParams, text, absoluteTick);
                }
                else if (trackEvent is SysExEvent sysex)
                {
                    ProcessSysExEvent(ref processParams, unpairedSysex, sysex, absoluteTick);
                }
            }

            YargLogger.Assert(activeNotes.IsEmpty, "Chart contains unpaired note events!");
            YargLogger.Assert(unpairedSysex.Count == 0, "Chart contains unpaired SysEx events!");

            // Apply SysEx events first
            // These are separate to prevent forcing issues on open notes marked via SysEx
            foreach (var process in processParams.sysexProcessList)
            {
                process(ref processParams);
            }

            // Apply forcing events
            foreach (var process in processParams.forcingProcessList)
            {
                process(ref processParams);
            }

            // Apply post-processing
            // Also separate, to ensure that everything is in before post-processing
            foreach (var process in processParams.postProcessList)
            {
                process(ref processParams);
            }

            // If this specific track does not have a difficulty assigned to it, clear all difficulties
            if (trackDifficulty is null)
            {
                // MIDI markers are shared across difficulties and completed in note-off order.
                processParams.freestyles?.Sort();
                foreach (var difficulty in EnumExtensions<MoonSong.Difficulty>.Values)
                {
                    var chart = song.GetChart(instrument, difficulty);
                    if (isFretTrack && activeNotes.HasOverlaps && chart.notes.Count > 1)
                    {
                        SplitOverlappingSustains(chart.notes);
                    }
                    chart.notes.TrimExcess();
                    chart.Freestyles = processParams.freestyles;
                }
            }
            else
            {
                song.GetChart(instrument, trackDifficulty.Value).notes.TrimExcess();
            }

            settings = processParams.settings;
        }

        // A retrigger can arrive before the old note-off at the same tick. After pairing
        // and applying open markers, split the held fret at each subsequent attack.
        private static void SplitOverlappingSustains(List<MoonNote> notes)
        {
            var previous = new MoonNote?[(int) MoonNote.GHLiveGuitarFret.White3 + 1];
            foreach (var note in notes)
            {
                if (previous[note.rawNote] is { } last && last.tick < note.tick && last.tick + last.length > note.tick)
                {
                    note.length = Math.Max(note.length, last.tick + last.length - note.tick);
                    last.length = note.tick - last.tick;
                }
                previous[note.rawNote] = note;
            }
        }

        private static void ProcessNoteEvent(ref EventProcessParams processParams, ActiveNotes activeNotes,
            NoteEvent note, long absoluteTick)
        {
            var map = processParams.noteProcessMap;
            if (!activeNotes.TryComplete(note, absoluteTick, out var noteStart, out long startTick,
                out bool enabledAtStart, map == DrumsNoteProcessMap_Velocity || map == GuitarNoteProcessMap_EnhancedOpens))
            {
                return;
            }

            processParams.timedEvent.midiEvent = noteStart;
            processParams.timedEvent.startTick = startTick;
            processParams.timedEvent.endTick = absoluteTick;

            // Only 120 defines a freestyle in BTrack. Gameplay accepts 121–124 as drum fills too.
            if (noteStart.NoteNumber == MidIOHelper.DRUM_FILL_NOTE_0 &&
                MoonSong.InstrumentToChartGameMode(processParams.instrument) is
                    MoonChart.GameMode.Guitar or MoonChart.GameMode.GHLGuitar or MoonChart.GameMode.Drums)
            {
                (processParams.freestyles ??= new()).Add(((uint) startTick, (uint) (absoluteTick - startTick)));
            }

            // A marker between note-on and note-off cannot turn an earlier note into an open.
            if (map == GuitarNoteProcessMap_EnhancedOpens && !enabledAtStart)
            {
                map = GuitarNoteProcessMap;
            }
            processParams.timedEvent.dynamicsAtNoteOn = enabledAtStart && map == DrumsNoteProcessMap_Velocity;
            if (map.TryGetValue(noteStart.NoteNumber, out var processFn) ||
                processParams.phraseProcessMap.TryGetValue(noteStart.NoteNumber, out processFn) ||
                processParams.animationProcessMap.TryGetValue(noteStart.NoteNumber, out processFn))
            {
                processFn(ref processParams);
            }
        }

        private static void ProcessTextEvent(ref EventProcessParams processParams, BaseTextEvent text, long absoluteTick)
        {
            uint tick = (uint)absoluteTick;

            var rawText = text.Text ?? string.Empty;
            var mode = MoonSong.InstrumentToChartGameMode(processParams.instrument);
            if (mode == MoonChart.GameMode.Guitar && text is Melanchall.DryWetMidi.Core.TextEvent &&
                MidIOHelper.IsEnhancedOpens(rawText))
            {
                processParams.noteProcessMap = GuitarNoteProcessMap_EnhancedOpens;
                return;
            }

            string eventText = TextEvents.NormalizeTextEvent(rawText, out bool strippedBrackets).ToString();
            if (mode == MoonChart.GameMode.Guitar && eventText.StartsWith("ld_range_shift ", StringComparison.Ordinal))
            {
                // MIDI markers require brackets. NormalizeTextEvent also strips arbitrary prefixes and suffixes.
                var raw = rawText.AsSpan().Trim();
                if (!strippedBrackets || raw.Length != eventText.Length + 2)
                {
                    return;
                }
            }

            if (processParams.textProcessMap.TryGetValue(eventText, out var processFn))
            {
                // This text event affects parsing of the .mid file, run its function and don't parse it into the chart
                processFn(ref processParams);
                return;
            }
            // No brackets to strip off, on vocals this is most likely a lyric event
            else if (!strippedBrackets && mode == MoonChart.GameMode.Vocals)
            {
                eventText = TextEvents.LYRIC_PREFIX_WITH_SPACE + eventText;
            }

            // Copy text event to all difficulties
            foreach (var difficulty in EnumExtensions<MoonSong.Difficulty>.Values)
            {
                var chart = processParams.song.GetChart(processParams.instrument, difficulty);
                var marker = new MoonText(eventText, tick)
                {
                    hasLeadingSpace = rawText.Length > 0 && char.IsWhiteSpace(rawText[0])
                };
                if (mode == MoonChart.GameMode.Guitar)
                {
                    // MIDI events arrive in file order. Sorting ties by text would change the last range shift.
                    chart.Add(marker);
                }
                else
                {
                    chart.Insert(marker);
                }
            }
        }

        private static void ProcessSysExEvent(ref EventProcessParams processParams, SysExStarts unpairedSysex,
            SysExEvent sysex, long absoluteTick)
        {
            if (!PhaseShiftSysEx.TryParse(sysex, out var psEvent))
            {
                // SysEx event is not a Phase Shift SysEx event
                YargLogger.LogFormatDebug("Encountered unknown SysEx event at tick {0}: {1}",
                    absoluteTick, new HexBytesFormat(sysex.Data ?? System.Array.Empty<byte>()));
                return;
            }

            if (psEvent.type != PhaseShiftSysEx.Type.Phrase)
            {
                YargLogger.LogFormatDebug("Encountered unknown Phase Shift SysEx event type {0} at tick {1}!",
                    psEvent.type, absoluteTick);
                return;
            }

            if (psEvent.phraseValue == PhaseShiftSysEx.PhraseValue.Start)
            {
                unpairedSysex.Add((psEvent, absoluteTick));
                return;
            }

            if (psEvent.phraseValue != PhaseShiftSysEx.PhraseValue.End)
            {
                return;
            }

            // A new phrase can start before the previous end at the same tick.
            // Pair each end with the latest start of its kind and difficulty.
            for (int i = unpairedSysex.Count - 1; i >= 0; i--)
            {
                var (start, startTick) = unpairedSysex[i];
                if (!start.MatchesWith(psEvent))
                {
                    continue;
                }

                unpairedSysex.RemoveAt(i);
                processParams.timedEvent.midiEvent = start;
                processParams.timedEvent.startTick = startTick;
                processParams.timedEvent.endTick = absoluteTick;

                if (processParams.sysexProcessMap.TryGetValue(psEvent.phraseCode, out var processFn))
                {
                    processFn(ref processParams);
                }
                return;
            }

            YargLogger.LogFormatDebug("Found PS SysEx end with no corresponding start at tick {0}!", absoluteTick);
        }

        private sealed class ActiveNotes
        {
            private readonly bool _allowOverlaps;
            private readonly Dictionary<int, (NoteEvent Note, long Tick, bool Modifier)> _starts = new();
            private Dictionary<int, Stack<(NoteEvent Note, long Tick, bool Modifier)>>? _overlaps;

            public bool IsEmpty => _starts.Count == 0;
            public bool HasOverlaps => _overlaps != null;

            public ActiveNotes(bool allowOverlaps = false)
            {
                _allowOverlaps = allowOverlaps;
            }

            public bool TryComplete(NoteEvent note, long tick, [NotNullWhen(true)] out NoteEvent? noteStart,
                out long startTick, out bool enabledAtStart, bool modifierEnabled = false)
            {
                int key = ((byte) note.Channel << 7) | (byte) note.NoteNumber;
                if (note.EventType == MidiEventType.NoteOn)
                {
                    // Keep the first start inline. Only overlapping notes need a stack.
                    if (!_starts.TryAdd(key, (note, tick, modifierEnabled)) && _allowOverlaps)
                    {
                        _overlaps ??= new();
                        if (!_overlaps.TryGetValue(key, out var starts))
                        {
                            starts = new();
                            _overlaps.Add(key, starts);
                        }
                        starts.Push((note, tick, modifierEnabled));
                    }
                }
                else if (note.EventType == MidiEventType.NoteOff)
                {
                    if (_overlaps != null && _overlaps.TryGetValue(key, out var starts) && starts.Count > 0)
                    {
                        (noteStart, startTick, enabledAtStart) = starts.Pop();
                        return true;
                    }
                    if (_starts.Remove(key, out var start))
                    {
                        (noteStart, startTick, enabledAtStart) = start;
                        return true;
                    }

                    YargLogger.LogFormatDebug("Found note off with no corresponding note on at tick {0}!", tick);
                }

                noteStart = null;
                startTick = -1;
                enabledAtStart = false;
                return false;
            }
        }

        private static bool ContainsTextEvent(List<MoonText> events, string text)
        {
            foreach (var textEvent in events)
            {
                if (textEvent.text == text)
                {
                    return true;
                }
            }

            return false;
        }

        private static void ProcessNoteOnEventAsNote(ref EventProcessParams eventProcessParams, MoonSong.Difficulty diff,
            int ingameFret, MoonNote.Flags defaultFlags = MoonNote.Flags.None, bool sustainCutoff = true)
        {
            var chart = eventProcessParams.song.GetChart(eventProcessParams.instrument, diff);

            var timedEvent = eventProcessParams.timedEvent;
            uint tick = (uint)timedEvent.startTick;
            uint sus = (uint)timedEvent.length;
            if (sustainCutoff && sus <= eventProcessParams.sustainCutoff)
            {
                sus = 0;
            }

            var newMoonNote = eventProcessParams.instrument == MoonSong.MoonInstrument.Drums
                ? new MidiDrumNote(tick, ingameFret, sus, defaultFlags, (uint) timedEvent.length, timedEvent.dynamicsAtNoteOn)
                : new MoonNote(tick, ingameFret, sus, defaultFlags);
            if (chart.notes.Capacity == 0)
            {
                chart.notes.Capacity = 5000;
            }

            int index = MoonObjectHelper.OrderedInsertFromBack(newMoonNote, chart.notes);
            // MIDI notes arrive in note-off order. A normal kick wins even when it ends last.
            if (newMoonNote is MidiDrumNote { Double: false } && chart.notes[index] is MidiDrumNote { Double: true } kick)
            {
                kick.Double = false;
                kick.WrittenLength = sus;
            }
        }

        private static void ProcessNoteOnEventAsAnimation(ref EventProcessParams eventProcessParams, MoonSong.Difficulty diff, int noteNumber)
        {
            var chart = eventProcessParams.song.GetChart(eventProcessParams.instrument, diff);

            var timedEvent = eventProcessParams.timedEvent;
            uint tick = (uint)timedEvent.startTick;
            uint length = (uint)timedEvent.length;

            Dictionary<int, (AnimationLookup.Type, string)> lookup = MidIOHelper.FIVEFRET_ANIMATION_NOTE_LOOKUP;
            if (eventProcessParams.instrument == MoonSong.MoonInstrument.Drums)
            {
                lookup = MidIOHelper.DRUM_ANIMATION_NOTE_LOOKUP;
            }

            if (!lookup.TryGetValue((byte) noteNumber, out var eventData))
            {
                return;
            }

            var newMoonAnim = new MoonAnimation(eventData.Item1, eventData.Item2, tick, length);
            if (chart.animations.Capacity == 0)
                chart.animations.Capacity = 5000;

            MoonObjectHelper.OrderedInsertFromBack(newMoonAnim, chart.animations);
        }

        private static void ProcessNoteOnEventAsSpecialPhrase(ref EventProcessParams eventProcessParams,
            MoonPhrase.Type type, MoonSong.Difficulty? difficulty = null)
        {
            var song = eventProcessParams.song;
            var instrument = eventProcessParams.instrument;

            var timedEvent = eventProcessParams.timedEvent;
            uint tick = (uint)timedEvent.startTick;
            uint sus = (uint)timedEvent.length;

            if (difficulty is null)
            {
                foreach (var diff in EnumExtensions<MoonSong.Difficulty>.Values)
                {
                    AddPhrase(diff);
                }
            }
            else
            {
                AddPhrase(difficulty.Value);
            }

            void AddPhrase(MoonSong.Difficulty diff)
            {
                var phrases = song.GetChart(instrument, diff).specialPhrases;
                int index = MoonObjectHelper.OrderedInsertFromBack(new MoonPhrase(tick, sus, type), phrases);
                // Note-offs arrive shortest first. Keep that playable phrase, but preserve the
                // longest same-tick marker for canonical BTrack (some rolls extend to song end).
                var phrase = phrases[index];
                if (sus > phrase.length)
                {
                    phrase.LongestDuplicateLength = Math.Max(phrase.LongestDuplicateLength, sus);
                }
            }
        }


        private static void ProcessNoteOnEventAsGuitarForcedType(ref EventProcessParams eventProcessParams, MoonNote.MoonNoteType noteType)
        {
            foreach (var diff in EnumExtensions<MoonSong.Difficulty>.Values)
            {
                ProcessNoteOnEventAsGuitarForcedType(ref eventProcessParams, diff, noteType);
            }
        }

        private static void ProcessNoteOnEventAsGuitarForcedType(ref EventProcessParams eventProcessParams, MoonSong.Difficulty difficulty, MoonNote.MoonNoteType noteType)
        {
            var timedEvent = eventProcessParams.timedEvent;
            uint startTick = (uint)timedEvent.startTick;
            uint endTick = timedEvent.LastCoveredTick;

            // Delay the actual processing once all the notes are actually in
            eventProcessParams.forcingProcessList.Add((ref EventProcessParams processParams) =>
            {
                ProcessEventAsGuitarForcedTypePostDelay(ref processParams, startTick, endTick, difficulty, noteType);
            });
        }

        private static void ProcessEventAsGuitarForcedTypePostDelay(ref EventProcessParams eventProcessParams, uint startTick, uint endTick, MoonSong.Difficulty difficulty, MoonNote.MoonNoteType noteType)
        {
            var song = eventProcessParams.song;
            var instrument = eventProcessParams.instrument;
            var chart = song.GetChart(instrument, difficulty);
            var gameMode = chart.gameMode;

            // Drums force notes are handled by ProcessNoteOnEventAsFlagToggle
            if (gameMode is MoonChart.GameMode.Drums)
                return;

            // Markers usually advance in tick order. Keep the start so overlapping markers
            // can still affect the same notes, and seek again if a marker goes backwards.
            eventProcessParams.guitarForcingIndices ??= new int[EnumExtensions<MoonSong.Difficulty>.Count];
            ref int index = ref eventProcessParams.guitarForcingIndices[(int) difficulty];
            var notes = chart.notes;
            if (index > 0 && notes[index - 1].tick >= startTick)
            {
                index = MoonObjectHelper.FirstAtOrAfter(notes, startTick);
            }
            while (index < notes.Count && notes[index].tick < startTick)
            {
                index++;
            }

            for (int i = index; i < notes.Count && notes[i].tick <= endTick; ++i)
            {
                var note = notes[i];

                // Tap marking overrides all other forcing
                if ((note.flags & MoonNote.Flags.Tap) != 0)
                    continue;

                switch (noteType)
                {
                    case MoonNote.MoonNoteType.Strum:
                        if ((note.flags & MoonNote.Flags.Forced_Hopo) != 0)
                            continue;

                        note.flags |= MoonNote.Flags.Forced_Strum;
                        note.flags &= ~MoonNote.Flags.Forced_Hopo;
                        if (!note.isChord && note.IsNaturalHopo(song.hopoThreshold, song.UsesMidiNaturalHopoSubsetException))
                            note.flags |= MoonNote.Flags.Forced;
                        else
                            note.flags &= ~MoonNote.Flags.Forced;
                        break;

                    case MoonNote.MoonNoteType.Hopo:
                        note.flags |= MoonNote.Flags.Forced_Hopo;
                        note.flags &= ~MoonNote.Flags.Forced_Strum;
                        if (note.isChord || !note.IsNaturalHopo(song.hopoThreshold, song.UsesMidiNaturalHopoSubsetException))
                            note.flags |= MoonNote.Flags.Forced;
                        else
                            note.flags &= ~MoonNote.Flags.Forced;
                        break;

                    case MoonNote.MoonNoteType.Tap:
                        note.flags |= MoonNote.Flags.Tap;
                        note.flags &= ~MoonNote.Flags.Forced;
                        break;

                    default:
                        YargLogger.FailFormat("Unhandled note type {0} in .mid forced type processing!", noteType);
                        continue;
                }

                var finalType = note.GetGuitarNoteType(song.hopoThreshold, song.UsesMidiNaturalHopoSubsetException);
                YargLogger.AssertFormat(finalType == noteType, "Note type forcing was not successful! Tried to apply {0}, got {1} instead", noteType, finalType);
            }
        }

        private static void ProcessNoteOnEventAsFlagToggle(ref EventProcessParams eventProcessParams, MoonNote.Flags flags, int individualNoteSpecifier)
        {
            var timedEvent = eventProcessParams.timedEvent;
            uint startTick = (uint)timedEvent.startTick;
            uint endTick = timedEvent.LastCoveredTick;

            // Delay the actual processing once all the notes are actually in
            eventProcessParams.forcingProcessList.Add((ref EventProcessParams processParams) =>
            {
                ProcessNoteOnEventAsFlagTogglePostDelay(ref processParams, startTick, endTick, flags, individualNoteSpecifier);
            });
        }

        private static void ProcessNoteOnEventAsFlagTogglePostDelay(ref EventProcessParams eventProcessParams, uint startTick, uint endTick, MoonNote.Flags flags, int individualNoteSpecifier)   // individualNoteSpecifier as -1 to apply to the whole chord
        {
            var song = eventProcessParams.song;
            var instrument = eventProcessParams.instrument;

            // Extend the lookup window backward to catch notes whose note-off would have overlapped
            // the marker start before note lengths were zeroed out during parsing.
            uint noteSnapThreshold = (uint)eventProcessParams.settings.NoteSnapThreshold;
            uint lookbackStart = noteSnapThreshold > 0 && startTick >= noteSnapThreshold
                ? startTick - noteSnapThreshold
                : startTick;

            // BTrack looks back up to nine ticks for held notes, independently of gameplay chord snapping.
            uint tomStart = startTick > 9 ? startTick - 9 : 0;
            uint searchStart = flags == MoonNote.Flags.ProDrums_Cymbal && tomStart < lookbackStart
                ? tomStart : lookbackStart;
            foreach (var difficulty in EnumExtensions<MoonSong.Difficulty>.Values)
            {
                var chart = song.GetChart(instrument, difficulty);

                MoonObjectHelper.GetRange(chart.notes, searchStart, endTick, out int index, out int length);

                // Any pad (even a kick) inside a tom marker makes the track pro. The last
                // matching note tells us whether the range extends past the snap lookback.
                if (flags == MoonNote.Flags.ProDrums_Cymbal && length > 0 && chart.notes[index + length - 1].tick >= startTick)
                {
                    eventProcessParams.tomMarker = true;
                    eventProcessParams.settings.ProDrumsForHash = true;
                }

                for (int i = index; i < index + length; ++i)
                {
                    var note = chart.notes[i];

                    if (individualNoteSpecifier < 0 || note.rawNote == individualNoteSpecifier)
                    {
                        if (flags == MoonNote.Flags.ProDrums_Cymbal && note is MidiDrumNote drum &&
                            (note.tick >= startTick || (note.tick >= tomStart && drum.RawLength > startTick - note.tick)))
                        {
                            drum.Tom = true;
                            eventProcessParams.settings.ProDrumsForHash = true;
                        }
                        if (note.tick >= lookbackStart)
                        {
                            // Overlapping tom markers must not turn a tom back into a cymbal.
                            if (flags == MoonNote.Flags.ProDrums_Cymbal)
                            {
                                note.flags &= ~flags;
                            }
                            else
                            {
                                note.flags ^= flags;
                            }
                        }
                    }
                }
            }
        }

        private static void ProcessSysExEventPairAsGuitarForcedType(ref EventProcessParams eventProcessParams, MoonNote.MoonNoteType noteType)
        {
            var timedEvent = eventProcessParams.timedEvent;
            if (eventProcessParams.timedEvent.midiEvent is not PhaseShiftSysEx startEvent)
            {
                YargLogger.FailFormat("Wrong note event type! Expected: {0}, Actual: {1}",
                    typeof(PhaseShiftSysEx), eventProcessParams.timedEvent.midiEvent.GetType());
                return;
            }

            uint startTick = (uint)timedEvent.startTick;
            uint endTick = timedEvent.LastCoveredTick;

            if (startEvent.difficulty == PhaseShiftSysEx.Difficulty.All)
            {
                foreach (var diff in EnumExtensions<MoonSong.Difficulty>.Values)
                {
                    eventProcessParams.sysexProcessList.Add((ref EventProcessParams processParams) =>
                    {
                        ProcessEventAsGuitarForcedTypePostDelay(ref processParams, startTick, endTick, diff, noteType);
                    });
                }
            }
            else
            {
                var diff = PhaseShiftSysEx.SysExDiffToMsDiff[startEvent.difficulty];
                eventProcessParams.sysexProcessList.Add((ref EventProcessParams processParams) =>
                {
                    ProcessEventAsGuitarForcedTypePostDelay(ref processParams, startTick, endTick, diff, noteType);
                });
            }
        }

        private static void ProcessSysExEventPairAsOpenNoteModifier(ref EventProcessParams eventProcessParams)
        {
            var timedEvent = eventProcessParams.timedEvent;
            if (eventProcessParams.timedEvent.midiEvent is not PhaseShiftSysEx startEvent)
            {
                YargLogger.FailFormat("Wrong note event type! Expected: {0}, Actual: {1}",
                    typeof(PhaseShiftSysEx), eventProcessParams.timedEvent.midiEvent.GetType());
                return;
            }

            uint startTick = (uint)timedEvent.startTick;
            uint endTick = timedEvent.LastCoveredTick;

            if (startEvent.difficulty == PhaseShiftSysEx.Difficulty.All)
            {
                foreach (var diff in EnumExtensions<MoonSong.Difficulty>.Values)
                {
                    eventProcessParams.sysexProcessList.Add((ref EventProcessParams processParams) =>
                    {
                        ProcessEventAsOpenNoteModifierPostDelay(ref processParams, startTick, endTick, diff);
                    });
                }
            }
            else
            {
                var diff = PhaseShiftSysEx.SysExDiffToMsDiff[startEvent.difficulty];
                eventProcessParams.sysexProcessList.Add((ref EventProcessParams processParams) =>
                {
                    ProcessEventAsOpenNoteModifierPostDelay(ref processParams, startTick, endTick, diff);
                });
            }
        }

        private static void ProcessEventAsOpenNoteModifierPostDelay(ref EventProcessParams processParams, uint startTick, uint endTick, MoonSong.Difficulty difficulty)
        {
            var instrument = processParams.instrument;
            var song = processParams.song;
            var chart = song.GetChart(instrument, difficulty);
            var gameMode = chart.gameMode;

            MoonObjectHelper.GetRange(chart.notes, startTick, endTick, out int index, out int length);
            for (int i = index; i < index + length; ++i)
            {
                switch (gameMode)
                {
                    case MoonChart.GameMode.Guitar:
                        chart.notes[i].guitarFret = MoonNote.GuitarFret.Open;
                        break;

                    // Usually not used, but in the case that it is it should work properly
                    case MoonChart.GameMode.GHLGuitar:
                        chart.notes[i].ghliveGuitarFret = MoonNote.GHLiveGuitarFret.Open;
                        break;

                    default:
                        YargLogger.FailFormat("Unhandled game mode {0} (instrument: {1}) for open note modifier!)",
                            gameMode, instrument);
                        break;
                }
            }
        }
    }
}
