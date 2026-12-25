using YARG.Core.Audio;
using YARG.Core.Engine;
using YARG.Core.Engine.Drums;
using YARG.Core.Engine.Vocals;

namespace YARG.Core.Game
{
    public partial class EnginePreset
    {
        /// <summary>
        /// Create fresh parameters for this preset at normal speed. Returns null for unsupported parts
        /// or vocals without a resolved session. Recorded playback uses its saved parameters instead.
        /// </summary>
        public BaseEngineParameters? CreateParameters(YargProfile profile, VocalSessionDefinition? session = null,
            bool singToActivateStarPower = true)
        {
            // The mode selects the engine. The source instrument determines bass scoring even
            // when playing a five-fret bass chart on six-fret guitar or five-lane keys.
            var instrument = profile.CurrentInstrument;
            bool bass = instrument is Instrument.FiveFretBass or Instrument.SixFretBass;
            BaseEngineParameters? parameters = profile.GameMode switch
            {
                GameMode.FiveFretGuitar when profile.HasValidInstrument =>
                    FiveFretGuitar.Create(GuitarAndKeysThresholds(bass), SoloThresholds(), bass),
                GameMode.SixFretGuitar when profile.HasValidInstrument =>
                    SixFretGuitar.Create(GuitarAndKeysThresholds(bass), SoloThresholds(), bass),
                GameMode.ProKeys when profile.HasValidInstrument =>
                    ProKeys.Create(GuitarAndKeysThresholds(bass), SoloThresholds(), bass),
                GameMode.FourLaneDrums or GameMode.FiveLaneDrums or GameMode.EliteDrums when profile.HasValidInstrument =>
                    CreateDrumParameters(instrument),
                GameMode.Vocals when instrument == Instrument.PartyVocals && session != null =>
                    Vocals.Create(new[] { 0.05f, 0.11f, 0.19f, 0.46f, 0.77f, 1.06f }, SoloThresholds(),
                        profile.CurrentDifficulty, MicDevice.UPDATES_PER_SECOND, singToActivateStarPower,
                        session.MicCount, session.SourceInstrument),
                _ => null
            };

            if (parameters != null)
            {
                parameters.SongSpeed = 1;
            }
            return parameters;
        }

        private DrumsEngineParameters? CreateDrumParameters(Instrument instrument)
        {
            DrumsEngineParameters.DrumMode? mode = instrument switch
            {
                Instrument.FourLaneDrums => DrumsEngineParameters.DrumMode.NonProFourLane,
                Instrument.ProDrums => DrumsEngineParameters.DrumMode.ProFourLane,
                Instrument.FiveLaneDrums => DrumsEngineParameters.DrumMode.FiveLane,
                _ => null
            };
            return mode.HasValue
                ? Drums.Create(new[] { 0.06f, 0.12f, 0.2f, 0.45f, 0.75f, 1.09f }, SoloThresholds(), mode.Value)
                : null;
        }

        // Engine parameters own these mutable arrays.
        private static float[] SoloThresholds() => new[] { 0.05f, 0.1f, 0.2f, 0.35f, 0.65f, 0.95f };

        private static float[] GuitarAndKeysThresholds(bool bass) => bass
            ? new[] { 0.05f, 0.1f, 0.19f, 0.47f, 0.78f, 1.15f }
            : new[] { 0.06f, 0.12f, 0.2f, 0.47f, 0.78f, 1.15f };
    }
}
