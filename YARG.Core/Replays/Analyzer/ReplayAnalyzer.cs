using System;
using System.Collections.Generic;
using System.Text;
using YARG.Core.Chart;
using YARG.Core.Engine;
using YARG.Core.Engine.Drums;
using YARG.Core.Engine.Drums.Engines;
using YARG.Core.Engine.Guitar;
using YARG.Core.Engine.Guitar.Engines;
using YARG.Core.Engine.Keys.Engines;
using YARG.Core.Engine.Keys;
using YARG.Core.Engine.Vocals;
using YARG.Core.Game;
using YARG.Core.Logging;
using Cysharp.Text;

namespace YARG.Core.Replays.Analyzer
{
    public class ReplayAnalyzer
    {
        public SongChart Chart { get; }
        public ReplayInfo Info { get; }
        public IReadOnlyList<ReplaySlot> Slots { get; }

        private readonly bool _noFail;
        private double _fps;
        private readonly bool   _doFrameUpdates;

        private readonly int _frameNum;

        private readonly Random _random = new();

        private readonly double _replayLength;

        public ReplayAnalyzer(SongChart chart, ReplayInfo replayInfo, ReplayData replayData, double fps = 0, int frameNum = -1)
        {
            Chart = chart;
            Info = replayInfo;
            _noFail = replayData.NoFail;
            Slots = Array.AsReadOnly(Array.ConvertAll(replayData.Frames,
                frame => ReplaySlot.Resolve(chart, replayInfo, replayData, frame)));

            _frameNum = frameNum;

            _fps = fps;
            _doFrameUpdates = _fps > 0 || (replayData.FrameTimes.Length > 0 && _frameNum >= 0);

            // Ignore frame number when generating frame times
            if (_fps > 0)
            {
                _frameNum = -1;
            }

            _replayLength = replayInfo.ReplayLength;
        }

        public static AnalysisResult[] AnalyzeReplay(SongChart chart, ReplayInfo info, ReplayData data, double fps = 0, int frameNum = -1)
        {
            var analyzer = new ReplayAnalyzer(chart, info, data, fps, frameNum);
            return analyzer.Analyze();
        }

        internal static AnalysisResult[] AnalyzeReplay(SongChart chart, ReplayInfo info, ReplayData data,
            IReadOnlyList<double> updateTimes)
        {
            return new ReplayAnalyzer(chart, info, data, 0, -1).Analyze(updateTimes);
        }

        public static string PrintStatDifferences(BaseStats originalStats, BaseStats resultStats)
        {
            var sb = new StringBuilder();

            void AppendStatDifference<T>(string name, T frameStat, T resultStat)
                where T : IEquatable<T>
            {
                if (frameStat.Equals(resultStat))
                    sb.AppendLine($"- {name + ":",-31} {frameStat,-12} (identical)");
                else
                    sb.AppendLine($"- {name + ":",-31} {frameStat,-10} -> {resultStat}");
            }

            sb.AppendLine("Base stats:");
            AppendStatDifference("CommittedScore", originalStats.CommittedScore, resultStats.CommittedScore);
            AppendStatDifference("PendingScore", originalStats.PendingScore, resultStats.PendingScore);
            AppendStatDifference("TotalScore", originalStats.TotalScore, resultStats.TotalScore);
            AppendStatDifference("Combo", originalStats.Combo, resultStats.Combo);
            AppendStatDifference("MaxCombo", originalStats.MaxCombo, resultStats.MaxCombo);
            AppendStatDifference("ScoreMultiplier", originalStats.ScoreMultiplier, resultStats.ScoreMultiplier);
            AppendStatDifference("NotesHit", originalStats.NotesHit, resultStats.NotesHit);
            AppendStatDifference("TotalNotes", originalStats.TotalNotes, resultStats.TotalNotes);
            AppendStatDifference("NotesMissed", originalStats.NotesMissed, resultStats.NotesMissed);
            AppendStatDifference("Percent", originalStats.Percent, resultStats.Percent);
            AppendStatDifference("StarPowerTickAmount", originalStats.StarPowerTickAmount,
                resultStats.StarPowerTickAmount);
            AppendStatDifference("TotalStarPowerTicks", originalStats.TotalStarPowerTicks,
                resultStats.TotalStarPowerTicks);
            AppendStatDifference("TimeInStarPower", originalStats.TimeInStarPower, resultStats.TimeInStarPower);
            AppendStatDifference("IsStarPowerActive", originalStats.IsStarPowerActive, resultStats.IsStarPowerActive);
            AppendStatDifference("StarPowerPhrasesHit", originalStats.StarPowerPhrasesHit,
                resultStats.StarPowerPhrasesHit);
            AppendStatDifference("TotalStarPowerPhrases", originalStats.TotalStarPowerPhrases,
                resultStats.TotalStarPowerPhrases);
            AppendStatDifference("StarPowerPhrasesMissed", originalStats.StarPowerPhrasesMissed,
                resultStats.StarPowerPhrasesMissed);
            AppendStatDifference("SoloBonuses", originalStats.SoloBonuses, resultStats.SoloBonuses);
            AppendStatDifference("StarPowerScore", originalStats.StarPowerScore, resultStats.StarPowerScore);
            // PrintStatDifference("Stars",                  originalStats.Stars,                  resultStats.Stars);

            sb.AppendLine();
            switch (originalStats, resultStats)
            {
                case (GuitarStats originalGuitar, GuitarStats resultGuitar):
                {
                    sb.AppendLine("Guitar stats:");
                    AppendStatDifference("Overstrums", originalGuitar.Overstrums, resultGuitar.Overstrums);
                    AppendStatDifference("HoposStrummed", originalGuitar.HoposStrummed, resultGuitar.HoposStrummed);
                    AppendStatDifference("GhostInputs", originalGuitar.GhostInputs, resultGuitar.GhostInputs);
                    AppendStatDifference("StarPowerWhammyTicks", originalGuitar.StarPowerWhammyTicks,
                        resultGuitar.StarPowerWhammyTicks);
                    AppendStatDifference("SustainScore", originalGuitar.SustainScore, resultGuitar.SustainScore);
                    break;
                }
                case (DrumsStats originalDrums, DrumsStats resultDrums):
                {
                    sb.AppendLine("Drums stats:");
                    AppendStatDifference("Overhits", originalDrums.Overhits, resultDrums.Overhits);
                    break;
                }
                case (VocalsStats originalVocals, VocalsStats resultVocals):
                {
                    sb.AppendLine("Vocals stats:");
                    AppendStatDifference("TicksHit", originalVocals.TicksHit, resultVocals.TicksHit);
                    AppendStatDifference("TicksMissed", originalVocals.TicksMissed, resultVocals.TicksMissed);
                    AppendStatDifference("TotalTicks", originalVocals.TotalTicks, resultVocals.TotalTicks);
                    break;
                }
                case (KeysStats originalKeys, KeysStats resultKeys):
                {
                    sb.AppendLine("Pro Keys stats:");
                    AppendStatDifference("Overhits", originalKeys.Overhits, resultKeys.Overhits);
                    break;
                }
                default:
                {
                    if (originalStats.GetType() != resultStats.GetType())
                        sb.AppendLine(
                            $"Stats types do not match! Original: {originalStats.GetType()}, result: {resultStats.GetType()}");
                    else
                        sb.AppendLine($"Unhandled stats type {originalStats.GetType()}!");
                    break;
                }
            }

            return sb.ToString();
        }

        public AnalysisResult[] Analyze() => Analyze(null);

        private AnalysisResult[] Analyze(IReadOnlyList<double>? updateTimes)
        {
            return RunFrames(updateTimes).ToArray();
        }

        private sealed class PlayerPlayback
        {
            public ReplayFrame                  Frame     { get; }
            public EngineManager.EngineContainer Container { get; }

            public BaseEngine Engine => Container.BaseEngine;

            public double EndInputTime => Container.ToInputTime(_endEngineTime);

            private readonly double _endEngineTime;
            private          int    _nextInputIndex;

            public PlayerPlayback(ReplayFrame frame, EngineManager.EngineContainer container, double endEngineTime)
            {
                Frame = frame;
                Container = container;
                _endEngineTime = endEngineTime;
            }

            public void PlayUntilInputTime(double inputTime)
            {
                double requestedEngineTime = Container.ToEngineTime(inputTime);
                double engineTime = Math.Min(requestedEngineTime, _endEngineTime);
                QueueInputsUntil(engineTime);

                if (engineTime > Engine.CurrentTime)
                {
                    Engine.Update(engineTime);
                }
            }

            private void QueueInputsUntil(double engineTime)
            {
                var inputs = Frame.Inputs;
                for (; _nextInputIndex < inputs.Length; _nextInputIndex++)
                {
                    var input = inputs[_nextInputIndex];
                    if (input.Time > engineTime)
                    {
                        break;
                    }
                    // TODO: Consider running this through EngineManager as well
                    Engine.QueueInput(ref input);
                }
            }
        }

        private sealed class PlayerPlaybackSet
        {
            private readonly List<PlayerPlayback> _playbacks = new();
            private readonly Dictionary<EngineManager.EngineContainer, PlayerPlayback> _playbacksByContainer = new();

            public IReadOnlyList<PlayerPlayback> Playbacks => _playbacks;

            public double LastEndInputTime
            {
                get
                {
                    double lastEndInputTime = 0;
                    foreach (var playback in _playbacks)
                    {
                        lastEndInputTime = Math.Max(lastEndInputTime, playback.EndInputTime);
                    }

                    return lastEndInputTime;
                }
            }

            public void Add(PlayerPlayback playback)
            {
                _playbacks.Add(playback);
                _playbacksByContainer.Add(playback.Container, playback);
            }

            public void PlayUntil(double inputTime)
            {
                foreach (var playback in _playbacks)
                {
                    playback.PlayUntilInputTime(inputTime);
                }
            }

            public void PlayParticipantUntil(EngineManager.EngineContainer container, double inputTime)
            {
                _playbacksByContainer[container].PlayUntilInputTime(inputTime);
            }
        }

        private List<AnalysisResult> RunFrames(IReadOnlyList<double>? updateTimes)
        {
            var manager = new EngineManager();
            bool stopAtReplayEnd = updateTimes == null;

            var playbacks = new PlayerPlaybackSet();
            foreach (var slot in Slots)
            {
                playbacks.Add(StartPlayback(slot, manager, stopAtReplayEnd));
            }

            manager.InitializeHappiness(_noFail);

            // Seems like a sensible default?
            _fps = _fps > 0 ? _fps : 60;

            var frameTimes = updateTimes ?? GenerateFrameTimes(-2, playbacks.LastEndInputTime);
            foreach (var time in frameTimes)
            {
                manager.AwardUnisonBonuses(time, playbacks.PlayParticipantUntil);
                playbacks.PlayUntil(time);
            }

            var results = new List<AnalysisResult>();
            foreach (var playback in playbacks.Playbacks)
            {
                var originalStats = playback.Frame.Stats;
                var resultStats = playback.Engine.BaseStats;
                bool passed = IsPassResult(originalStats, resultStats, out string log);
                results.Add(new AnalysisResult
                {
                    Passed = passed,
                    Frame = playback.Frame,
                    OriginalStats = originalStats,
                    ResultStats = resultStats,
                    StatLog = log,
                });
            }
            return results;
        }

        private PlayerPlayback StartPlayback(ReplaySlot slot, EngineManager manager, bool stopAtReplayEnd)
        {
            var frame = slot.Frame;
            var container = CreateAndRegisterEngine(slot, manager);
            var engine = container.BaseEngine;
            engine.SetSpeed(slot.Parameters.SongSpeed);
            engine.Reset();

            double endEngineTime = double.PositiveInfinity;
            if (stopAtReplayEnd)
            {
                endEngineTime = GetEndEngineTime(frame, container);
            }

            return new PlayerPlayback(frame, container, endEngineTime);
        }

        private double GetEndEngineTime(ReplayFrame frame, EngineManager.EngineContainer container)
        {
            if (_replayLength > 0)
            {
                return container.ToEngineTime(_replayLength);
            }

            if (frame.Inputs.Length > 0)
            {
                return frame.Inputs[^1].Time;
            }

            return 0;
        }

        private EngineManager.EngineContainer CreateAndRegisterEngine(ReplaySlot slot, EngineManager manager)
        {
            var profile = slot.Profile;
            var parameters = slot.Parameters;
            var preset = slot.CustomRockMeter ?? RockMeterPreset.Normal;
            double offset = -profile.InputCalibrationSeconds;

            // Keep the registration track independent of engine mutations and drum activation flags.
            InstrumentDifficulty<T> Prepare<T>(InstrumentReplaySlot<T> part, bool forEngine) where T : Note<T>
            {
                var notes = part.PlayedPart.Clone();
                if (forEngine && notes is InstrumentDifficulty<DrumNote> drums)
                {
                    drums.SetDrumActivationFlags(profile.StarPowerActivationType);
                }

                profile.ApplyModifiers(notes, Chart.SyncTrack);
                if (forEngine)
                {
                    foreach (var note in notes.Notes)
                    {
                        foreach (var subNote in note.AllNotes)
                        {
                            subNote.ResetNoteState();
                        }
                    }
                }

                return notes;
            }

            switch (slot)
            {
                case VocalReplaySlot vocals:
                {
                    var vocal = VocalEngineFactory.CreateFromParts(Chart.SyncTrack, profile, vocals.Session,
                        (VocalsEngineParameters) parameters, vocals.Parts, VocalEngineConsumer.Analyzer);
                    return manager.Register(vocal.Engine, vocal.RegistrationTrack, vocal.RegistrationIndex, Chart, preset, offset);
                }
                case InstrumentReplaySlot<DrumNote> drums:
                {
                    var engine = new YargDrumsEngine(Prepare(drums, forEngine: true), Chart.SyncTrack,
                        (DrumsEngineParameters) parameters, profile.IsBot, slot.Mode == GameMode.EliteDrums);
                    return manager.Register(engine, Prepare(drums, forEngine: false), Chart, preset, offset);
                }
                case InstrumentReplaySlot<ProKeysNote> keys:
                {
                    var engine = new YargProKeysEngine(Prepare(keys, forEngine: true), Chart.SyncTrack,
                        (KeysEngineParameters) parameters, profile.IsBot);
                    return manager.Register(engine, Prepare(keys, forEngine: false), Chart, preset, offset);
                }
                case InstrumentReplaySlot<GuitarNote> keys when slot.Mode == GameMode.ProKeys:
                {
                    var engine = new YargFiveLaneKeysEngine(Prepare(keys, forEngine: true), Chart.SyncTrack,
                        (KeysEngineParameters) parameters, profile.IsBot);
                    return manager.Register(engine, Prepare(keys, forEngine: false), Chart, preset, offset);
                }
                case InstrumentReplaySlot<GuitarNote> guitar:
                {
                    var notes = Prepare(guitar, forEngine: true);
                    var settings = (GuitarEngineParameters) parameters;
                    GuitarEngine engine = slot.Mode == GameMode.SixFretGuitar
                        ? new YargSixFretGuitarEngine(notes, Chart.SyncTrack, settings, profile.IsBot)
                        : new YargFiveFretGuitarEngine(notes, Chart.SyncTrack, settings, profile.IsBot);
                    return manager.Register(engine, Prepare(guitar, forEngine: false), Chart, preset, offset);
                }
                default:
                    throw new InvalidOperationException("Unknown replay slot.");
            }
        }

        private List<double> GenerateFrameTimes(double from, double to)
        {
            YargLogger.Assert(to > from, "Invalid time range");

            double frameTime = 1.0 / _fps;

            var times = new List<double>();
            for (double time = from; time < to; time += frameTime)
            {
                // Add up to 10% random adjustment to the frame time
                var randomAdjustment = _random.NextDouble() * 0.1;

                // Randomly make the adjustment negative
                if (_random.Next(2) == 0 && time > from)
                {
                    randomAdjustment = -randomAdjustment;
                }

                double adjustedTime = time + frameTime * randomAdjustment;

                if (adjustedTime > to)
                {
                    adjustedTime = to;
                }

                times.Add(adjustedTime);
            }

            // Add the end time just in case
            times.Add(to);

            return times;
        }

        // ReSharper disable CompareOfFloatsByEqualityOperator

        private static bool IsPassResult(BaseStats original, BaseStats result, out string log)
        {
            // For easier maintenance/reading, manually check log level and
            // use a string builder instead of LogFormat methods

            var builder = new Utf16ValueStringBuilder(true);

            // This helper is copied to the instrument-specific methods
            // because passing a `using` variable by reference is disallowed,
            // and working around that is annoying
            void FormatStat<T>(string stat, T originalValue, T resultValue)
                where T : IEquatable<T>
            {
                string format = originalValue.Equals(resultValue)
                    ? "- {0}: {1} == {2}\n"
                    : "- {0}: {1} != {2}\n";
                builder.AppendFormat(format, stat, originalValue, resultValue);
            }

            // Commented stats aren't serialized

            builder.AppendLine("Scoring:");
            FormatStat("Committed score", original.CommittedScore, result.CommittedScore);
            FormatStat("Pending score", original.PendingScore, result.PendingScore);
            FormatStat("Score from notes", original.NoteScore, result.NoteScore);
            FormatStat("Score from sustains", original.SustainScore, result.SustainScore);
            FormatStat("Score from multipliers", original.MultiplierScore, result.MultiplierScore);
            FormatStat("Score from solos", original.SoloBonuses, result.SoloBonuses);
            FormatStat("Score from SP", original.StarPowerScore, result.StarPowerScore);
            // FormatStat("Stars", original.Stars, result.Stars);

            builder.AppendLine();

            builder.AppendLine("Performance:");
            FormatStat("Notes hit", original.NotesHit, result.NotesHit);
            FormatStat("Notes missed", original.NotesMissed, result.NotesMissed);
            FormatStat("Combo", original.Combo, result.Combo);
            FormatStat("Max combo", original.MaxCombo, result.MaxCombo);
            FormatStat("Multiplier", original.ScoreMultiplier, result.ScoreMultiplier);
            FormatStat("Hit percent", original.Percent, result.Percent);

            builder.AppendLine();

            builder.AppendLine("Star Power:");
            FormatStat("Phrases hit", original.StarPowerPhrasesHit, result.StarPowerPhrasesHit);
            FormatStat("Phrases missed", original.StarPowerPhrasesMissed, result.StarPowerPhrasesMissed);
            FormatStat("Total ticks earned", original.TotalStarPowerTicks, result.TotalStarPowerTicks);
            FormatStat("Remaining ticks", original.StarPowerTickAmount, result.StarPowerTickAmount);
            FormatStat("Ticks from whammy", original.StarPowerWhammyTicks, result.StarPowerWhammyTicks);
            FormatStat("Time in SP", original.TimeInStarPower, result.TimeInStarPower);
            FormatStat("Activation count", original.StarPowerActivationCount, result.StarPowerActivationCount);
            // FormatStat("Total bars filled", original.TotalStarPowerBarsFilled, result.TotalStarPowerBarsFilled);
            FormatStat("Ended with SP active", original.IsStarPowerActive, result.IsStarPowerActive);
            FormatStat("Times SP used to revive", original.StarPowerRevives, result.StarPowerRevives);

            builder.AppendLine();

            bool scoringPass =
                original.CommittedScore == result.CommittedScore &&
                original.PendingScore == result.PendingScore &&
                original.NoteScore == result.NoteScore &&
                original.SustainScore == result.SustainScore &&
                original.MultiplierScore == result.MultiplierScore &&
                original.SoloBonuses == result.SoloBonuses &&
                original.StarPowerScore == result.StarPowerScore; // &&
                // original.Stars == result.Stars;

            bool performancePass =
                original.NotesHit == result.NotesHit &&
                original.SustainScore == result.SustainScore &&
                original.NotesMissed == result.NotesMissed &&
                original.Combo == result.Combo &&
                original.MaxCombo == result.MaxCombo &&
                original.ScoreMultiplier == result.ScoreMultiplier &&
                original.Percent == result.Percent;

            bool spPass =
                original.StarPowerPhrasesHit == result.StarPowerPhrasesHit &&
                original.StarPowerPhrasesMissed == result.StarPowerPhrasesMissed &&
                original.IsStarPowerActive == result.IsStarPowerActive &&
                original.StarPowerTickAmount == result.StarPowerTickAmount &&
                original.TotalStarPowerTicks == result.TotalStarPowerTicks &&
                original.StarPowerWhammyTicks == result.StarPowerWhammyTicks &&
                original.TimeInStarPower == result.TimeInStarPower &&
                original.StarPowerActivationCount == result.StarPowerActivationCount &&
                //original.TotalStarPowerBarsFilled == result.TotalStarPowerBarsFilled &&
                original.IsStarPowerActive == result.IsStarPowerActive;

            bool generalPass = scoringPass && performancePass && spPass;

            bool instrumentPass;
            switch (original, result)
            {
                case (GuitarStats guitar1, GuitarStats guitar2):
                    instrumentPass = IsInstrumentPassResult(guitar1, guitar2, ref builder);
                    break;

                case (DrumsStats drums1, DrumsStats drums2):
                    instrumentPass = IsInstrumentPassResult(drums1, drums2, ref builder);
                    break;

                case (VocalsStats vox1, VocalsStats vox2):
                    instrumentPass = IsInstrumentPassResult(vox1, vox2, ref builder);
                    break;

                // case (ProGuitarStats pg1, ProGuitarStats pg2):
                //     instrumentPass = IsInstrumentPassResult(pg1, pg2, ref builder);
                //     break;

                case (KeysStats pk1, KeysStats pk2):
                    instrumentPass = IsInstrumentPassResult(pk1, pk2, ref builder);
                    break;

                default:
                    YargLogger.Assert(original.GetType() == result.GetType(), "Tried to compare mismatching stats types!");
                    YargLogger.LogFormatDebug("Instrument-specific validation not yet implemented for {0}",
                        original.GetType());
                    instrumentPass = true;
                    break;
            }

            log = builder.ToString();
            builder.Dispose();

            return generalPass && instrumentPass;
        }

        private static bool IsInstrumentPassResult(GuitarStats original, GuitarStats result,
            ref Utf16ValueStringBuilder builder)
        {
            void FormatStat<T>(string stat, T originalValue, T resultValue, ref Utf16ValueStringBuilder builder)
                where T : IEquatable<T>
            {
                string format = originalValue.Equals(resultValue)
                    ? "- {0}: {1} == {2}\n"
                    : "- {0}: {1} != {2}\n";
                builder.AppendFormat(format, stat, originalValue, resultValue);
            }

            builder.AppendLine("Guitar:");
            FormatStat("Overstrums", original.Overstrums, result.Overstrums, ref builder);
            FormatStat("Ghost inputs", original.GhostInputs, result.GhostInputs, ref builder);
            FormatStat("HOPOs strummed", original.HoposStrummed, result.HoposStrummed, ref builder);

            return original.Overstrums == result.Overstrums &&
                original.GhostInputs == result.GhostInputs &&
                original.HoposStrummed == result.HoposStrummed;
        }

        private static bool IsInstrumentPassResult(DrumsStats original, DrumsStats result, ref Utf16ValueStringBuilder builder)
        {
            void FormatStat<T>(string stat, T originalValue, T resultValue, ref Utf16ValueStringBuilder builder)
                where T : IEquatable<T>
            {
                string format = originalValue.Equals(resultValue)
                    ? "- {0}: {1} == {2}\n"
                    : "- {0}: {1} != {2}\n";
                builder.AppendFormat(format, stat, originalValue, resultValue);
            }

            builder.AppendLine("Drums:");
            FormatStat("Overhits", original.Overhits, result.Overhits, ref builder);
            FormatStat("Ghosts hit correctly", original.GhostsHit, result.GhostsHit, ref builder);
            FormatStat("Ghosts hit incorrectly",
                original.TotalGhosts - original.GhostsHit,
                result.TotalGhosts - result.GhostsHit, ref builder);
            FormatStat("Accents hit correctly", original.AccentsHit, result.AccentsHit, ref builder);
            FormatStat("Accents hit incorrectly",
                original.TotalAccents - original.AccentsHit,
                result.TotalAccents - result.AccentsHit, ref builder);
            FormatStat("Score from dynamics", original.DynamicsBonus, result.DynamicsBonus, ref builder);

            return original.Overhits == result.Overhits &&
                original.GhostsHit == result.GhostsHit &&
                original.TotalGhosts == result.TotalGhosts &&
                original.AccentsHit == result.AccentsHit &&
                original.TotalAccents == result.TotalAccents &&
                original.DynamicsBonus == result.DynamicsBonus;
        }

        private static bool IsInstrumentPassResult(VocalsStats original, VocalsStats result, ref Utf16ValueStringBuilder builder)
        {
            void FormatStat<T>(string stat, T originalValue, T resultValue, ref Utf16ValueStringBuilder builder)
                where T : IEquatable<T>
            {
                string format = originalValue.Equals(resultValue)
                    ? "- {0}: {1} == {2}\n"
                    : "- {0}: {1} != {2}\n";
                builder.AppendFormat(format, stat, originalValue, resultValue);
            }

            builder.AppendLine("Vocals:");
            FormatStat("Note ticks hit", original.TicksHit, result.TicksHit, ref builder);
            FormatStat("Note ticks missed", original.TicksMissed, result.TicksMissed, ref builder);

            return original.TicksHit == result.TicksHit &&
                original.TicksMissed == result.TicksMissed;
        }

        // private static bool IsInstrumentPassResult(ProGuitarStats original, ProGuitarStats result)
        // {
        //     using var builder = new Utf16ValueStringBuilder(true);

        //     void FormatStat<T>(string stat, T originalValue, T resultValue)
        //         where T : IEquatable<T>
        //     {
        //         string format = originalValue.Equals(resultValue)
        //             ? "- {0}: {1} == {2}\n"
        //             : "- {0}: {1} != {2}\n";
        //         builder.AppendFormat(format, stat, originalValue, resultValue);
        //     }

        //     builder.AppendLine("Pro Guitar:");
        //     FormatStat("Stat", original.Stat, result.Stat);

        //     return original.Stat == result.Stat;
        // }

        private static bool IsInstrumentPassResult(KeysStats original, KeysStats result, ref Utf16ValueStringBuilder builder)
        {
            void FormatStat<T>(string stat, T originalValue, T resultValue, ref Utf16ValueStringBuilder builder)
                where T : IEquatable<T>
            {
                string format = originalValue.Equals(resultValue)
                    ? "- {0}: {1} == {2}\n"
                    : "- {0}: {1} != {2}\n";
                builder.AppendFormat(format, stat, originalValue, resultValue);
            }

            builder.AppendLine("Guitar:");
            FormatStat("Overhits", original.Overhits, result.Overhits, ref builder);
            FormatStat("Fat fingers ignored", original.FatFingersIgnored, result.FatFingersIgnored, ref builder);

            return original.Overhits == result.Overhits &&
                original.FatFingersIgnored == result.FatFingersIgnored;
        }

        // ReSharper restore CompareOfFloatsByEqualityOperator
    }
}