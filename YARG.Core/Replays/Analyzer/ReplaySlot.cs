using System;
using System.Collections.Generic;
using YARG.Core.Chart;
using YARG.Core.Engine;
using YARG.Core.Engine.Vocals;
using YARG.Core.Game;

namespace YARG.Core.Replays.Analyzer
{
    /// <summary>One scoring position in recording order, resolved before any engine runs.</summary>
    public abstract class ReplaySlot
    {
        internal ReplayFrame Frame { get; }
        internal YargProfile Profile { get; }
        public RockMeterPreset? CustomRockMeter { get; }
        public BaseEngineParameters Parameters => Frame.EngineParameters;
        public GameMode Mode => Profile.GameMode;
        public Instrument Instrument => Profile.CurrentInstrument;
        public Difficulty Difficulty => Profile.CurrentDifficulty;

        internal ReplaySlot(ReplayData data, ReplayFrame frame)
        {
            Frame = frame;
            Profile = frame.Profile.CloneForPlayback();
            CustomRockMeter = data.GetRockMeterPreset(Profile.RockMeterPreset);
        }

        public YargProfile CloneProfile() => Profile.CloneForPlayback();

        internal static ReplaySlot Resolve(SongChart chart, ReplayInfo info, ReplayData data, ReplayFrame frame)
        {
            var instrument = frame.Profile.CurrentInstrument;
            switch (frame.Profile.GameMode)
            {
                case GameMode.Vocals:
                case GameMode.PartyVocals:
                    return new VocalReplaySlot(chart, data, frame, VocalReplaySessionResolver.Resolve(chart, info, frame));
                case GameMode.FourLaneDrums:
                case GameMode.FiveLaneDrums:
                case GameMode.EliteDrums:
                    return new InstrumentReplaySlot<DrumNote>(data, frame, chart.GetDrumsTrack(instrument));
                case GameMode.ProKeys when instrument == Instrument.ProKeys:
                    return new InstrumentReplaySlot<ProKeysNote>(data, frame, chart.ProKeys);
                case GameMode.ProKeys: // Five-lane keys use a five-fret chart.
                case GameMode.FiveFretGuitar:
                    return new InstrumentReplaySlot<GuitarNote>(data, frame, chart.GetFiveFretTrack(instrument));
                case GameMode.SixFretGuitar:
                    return new InstrumentReplaySlot<GuitarNote>(data, frame, chart.GetSixFretSourceTrack(instrument),
                        SongChart.PrepareSixFretPart);
                default:
                    throw new InvalidOperationException("Game mode not configured!");
            }
        }
    }

    public sealed class InstrumentReplaySlot<TNote> : ReplaySlot where TNote : Note<TNote>
    {
        private readonly InstrumentTrack<TNote> _source;
        private readonly Func<Instrument, InstrumentDifficulty<TNote>, bool, InstrumentDifficulty<TNote>>? _convert;

        /// <summary>Selected difficulty before modifiers. Clone before mutating shared chart notes.</summary>
        public InstrumentDifficulty<TNote> PlayedPart { get; }

        internal InstrumentReplaySlot(ReplayData data, ReplayFrame frame, InstrumentTrack<TNote> source,
            Func<Instrument, InstrumentDifficulty<TNote>, bool, InstrumentDifficulty<TNote>>? convert = null) : base(data, frame)
        {
            _source = source;
            _convert = convert;
            PlayedPart = Prepare(source.GetDifficulty(Difficulty), Profile.LeftyFlip);
        }

        /// <summary>Get the same chart part at another difficulty or orientation. Clone before mutating.</summary>
        public InstrumentDifficulty<TNote>? GetPart(Difficulty difficulty, bool leftyFlip)
        {
            if (difficulty == Difficulty && (_convert == null || leftyFlip == Profile.LeftyFlip))
            {
                return PlayedPart;
            }

            if (!_source.TryGetDifficulty(difficulty, out var part))
            {
                return null;
            }

            return Prepare(part, leftyFlip);
        }

        private InstrumentDifficulty<TNote> Prepare(InstrumentDifficulty<TNote> part, bool leftyFlip) =>
            _convert == null ? part : _convert(Instrument, part, leftyFlip);
    }

    public sealed class VocalReplaySlot : ReplaySlot
    {
        public VocalSessionDefinition Session { get; }
        public IReadOnlyList<VocalsPart> Parts { get; }

        internal VocalReplaySlot(SongChart chart, ReplayData data, ReplayFrame frame, VocalSessionDefinition session) : base(data, frame)
        {
            Session = session;
            Parts = VocalEngineFactory.PrepareParts(chart, Profile, session);
        }
    }
}
