using System;
using YARG.Core.Chart;
using YARG.Core.Engine;
using YARG.Core.Engine.Drums;
using YARG.Core.Engine.Drums.Engines;
using YARG.Core.Engine.Guitar;
using YARG.Core.Engine.Guitar.Engines;
using YARG.Core.Engine.Keys;
using YARG.Core.Engine.Keys.Engines;
using YARG.Core.Engine.Vocals;
using YARG.Core.Game;

namespace YARG.Core.Replays.Analyzer
{
    public enum BotRegistrationResult
    {
        Registered,
        MissingDifficulty,
        EmptyPart,
        UnsupportedMode
    }

    public static class ReplayEngineFactory
    {
        internal static EngineManager.EngineContainer RegisterPlayback(EngineManager manager, SongChart chart, ReplaySlot slot)
        {
            return Register(manager, chart, slot, slot.Parameters, bot: null, session: null, out _)
                ?? throw new InvalidOperationException("Incompatible replay slot and engine parameters.");
        }

        /// <summary>
        /// Register an uncalibrated bot on the same instrument at the requested difficulty and orientation.
        /// Supply a vocal session for vocals. The caller owns engine speed and simulation timing.
        /// </summary>
        public static BotRegistrationResult RegisterBot(EngineManager manager, SongChart chart, ReplaySlot slot,
            YargProfile bot, BaseEngineParameters parameters, VocalSessionDefinition? session = null)
        {
            if (!bot.IsBot || bot.GameMode != slot.Mode || bot.CurrentInstrument != slot.Instrument)
            {
                throw new ArgumentException("Expected a bot for the recorded instrument and mode.", nameof(bot));
            }

            var container = Register(manager, chart, slot, parameters, bot, session, out var failure);
            return container != null ? BotRegistrationResult.Registered : failure;
        }

        private static EngineManager.EngineContainer? Register(EngineManager manager, SongChart chart, ReplaySlot slot,
            BaseEngineParameters parameters, YargProfile? bot, VocalSessionDefinition? session, out BotRegistrationResult failure)
        {
            // A recording can itself contain a bot. Only a replacement bot discards the recorded settings.
            var profile = bot ?? slot.Profile;
            var preset = (bot == null ? slot.CustomRockMeter : null) ?? RockMeterPreset.Normal;
            double offset = bot == null ? -profile.InputCalibrationSeconds : 0;

            failure = BotRegistrationResult.UnsupportedMode;
            switch (slot, parameters)
            {
                case (VocalReplaySlot vocals, VocalsEngineParameters settings):
                {
                    var vocal = bot == null
                        ? VocalEngineFactory.CreateFromParts(chart.SyncTrack, profile, vocals.Session, settings,
                            vocals.Parts, VocalEngineConsumer.Analyzer)
                        : VocalEngineFactory.Create(chart, bot, session ?? throw new ArgumentNullException(nameof(session)),
                            settings, VocalEngineConsumer.Analyzer);
                    return manager.Register(vocal.Engine, vocal.RegistrationTrack, vocal.RegistrationIndex, chart, preset, offset);
                }
                case (InstrumentReplaySlot<DrumNote> drums, DrumsEngineParameters settings)
                    when Prepare(drums, out failure) is { } tracks:
                {
                    var engine = new YargDrumsEngine(tracks.Engine, chart.SyncTrack, settings, profile.IsBot,
                        slot.Mode == GameMode.EliteDrums);
                    return manager.Register(engine, tracks.Registration, chart, preset, offset);
                }
                case (InstrumentReplaySlot<ProKeysNote> keys, KeysEngineParameters settings)
                    when Prepare(keys, out failure) is { } tracks:
                {
                    var engine = new YargProKeysEngine(tracks.Engine, chart.SyncTrack, settings, profile.IsBot);
                    return manager.Register(engine, tracks.Registration, chart, preset, offset);
                }
                case (InstrumentReplaySlot<GuitarNote> keys, KeysEngineParameters settings)
                    when slot.Mode == GameMode.ProKeys && Prepare(keys, out failure) is { } tracks:
                {
                    var engine = new YargFiveLaneKeysEngine(tracks.Engine, chart.SyncTrack, settings, profile.IsBot);
                    return manager.Register(engine, tracks.Registration, chart, preset, offset);
                }
                case (InstrumentReplaySlot<GuitarNote> guitar, GuitarEngineParameters settings)
                    when slot.Mode != GameMode.ProKeys && Prepare(guitar, out failure) is { } tracks:
                {
                    GuitarEngine engine = slot.Mode == GameMode.SixFretGuitar
                        ? new YargSixFretGuitarEngine(tracks.Engine, chart.SyncTrack, settings, profile.IsBot)
                        : new YargFiveFretGuitarEngine(tracks.Engine, chart.SyncTrack, settings, profile.IsBot);
                    return manager.Register(engine, tracks.Registration, chart, preset, offset);
                }
                default:
                    return null;
            }

            (InstrumentDifficulty<T> Engine, InstrumentDifficulty<T> Registration)? Prepare<T>(
                InstrumentReplaySlot<T> part, out BotRegistrationResult result) where T : Note<T>
            {
                var source = bot == null ? part.PlayedPart : part.GetPart(bot.CurrentDifficulty, bot.LeftyFlip);
                if (source == null)
                {
                    result = BotRegistrationResult.MissingDifficulty;
                    return null;
                }
                if (bot != null && source.Notes.Count == 0)
                {
                    result = BotRegistrationResult.EmptyPart;
                    return null;
                }

                result = BotRegistrationResult.Registered;
                var notes = source.Clone();
                if (notes is InstrumentDifficulty<DrumNote> drums)
                {
                    drums.SetDrumActivationFlags(profile.StarPowerActivationType);
                }

                if (bot != null)
                {
                    return (notes, notes);
                }

                // Recorded registration must stay independent of engine mutations and drum activation flags.
                var registration = source.Clone();
                profile.ApplyModifiers(registration, chart.SyncTrack);
                profile.ApplyModifiers(notes, chart.SyncTrack);
                foreach (var note in notes.Notes)
                {
                    foreach (var subNote in note.AllNotes)
                    {
                        subNote.ResetNoteState();
                    }
                }
                return (notes, registration);
            }
        }
    }
}
