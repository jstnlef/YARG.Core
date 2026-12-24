using System;
using System.IO;
using YARG.Core.Extensions;
using YARG.Core.Game;
using YARG.Core.IO;
using YARG.Core.Logging;
using YARG.Core.Song;

namespace YARG.Core.Replays
{
    public enum ReplayReadResult
    {
        Valid,
        MetadataOnly,
        InvalidVersion,
        DataMismatch,
        NotAReplay,
        Corrupted,
        FileNotFound,
        InvalidEngineVersion,
    }

    public struct ReplayReadOptions
    {
        public bool KeepFrameTimes;
        public bool RequireCurrentVersions;
        public ReplayReadLimits? Limits;

        /// <summary>For analysis only. Skips color and camera JSON, retaining gameplay presets.</summary>
        public bool SkipVisualPresets;
    }

    /// <summary>Optional inclusive budgets. Input count is shared across all players.</summary>
    public sealed class ReplayReadLimits
    {
        public int MaxFileBytes { get; set; } = int.MaxValue;
        public int MaxHeaderBytes { get; set; } = int.MaxValue;
        public int MaxStringBytes { get; set; } = int.MaxValue;
        public int MaxPlayers { get; set; } = int.MaxValue;
        public int MaxPauses { get; set; } = int.MaxValue;
        public int MaxPresetsPerType { get; set; } = int.MaxValue;
        public int MaxInputs { get; set; } = int.MaxValue;
    }

    public static class ReplayIO
    {
        private static readonly EightCC REPLAY_MAGIC_HEADER_OLD = new('Y', 'A', 'R', 'G', 'P', 'L', 'A', 'Y');
        private static readonly EightCC REPLAY_MAGIC_HEADER = new('Y', 'A', 'R', 'E', 'P', 'L', 'A', 'Y');
        internal const int VOCAL_SESSION_VERSION = 21;
        internal const int INPUT_CALIBRATION_VERSION = 22;

        /// <summary>
        /// OLD_MIN - The lowest version where anything "can" be read, but needs to use a different deserialization due to replay format changes. <br/>
        /// METADATA_MIN - The lowest version where metadata can be read from the replay. <br/>
        /// DATA_MIN - The lowest version where a replay can be loaded and played back. <br/>
        /// CURRENT - The current version of the replay format. Increase whenever new metadata is added to the replay format. <br/>
        /// </summary>
        /// <remarks>
        /// When increasing the replay version, update the "Menu.History.ReplayVersions" localization keys
        /// (replay-engine pairs) to accurately reflect the game versions displayed in the history menu.
        /// </remarks>
        public static readonly (int OLD_MIN, int METADATA_MIN, int DATA_MIN, int CURRENT) REPLAY_VERSIONS = (4, 6, 9, INPUT_CALIBRATION_VERSION);
        /// <remarks>
        /// Increase this whenever the engine is functionally changed in any way,
        /// to where a replay may no longer simulate accurately what was originally performed.
        /// Also update the replay-engine pairs in the "Menu.History.ReplayVersions" localization keys.
        /// </remarks>
        public const int ENGINE_VERSION = 10;

        private static FixedArray<byte> ReadHeader(FileStream stream, ReplayReadLimits? limits)
        {
            int length = stream.Read<int>(Endianness.Little);
            if (length < 2 * sizeof(int) || length > (limits?.MaxHeaderBytes ?? int.MaxValue))
            {
                throw new InvalidDataException("Invalid replay header length.");
            }
            return FixedArray.Read(stream, length);
        }

        private static (ReplayReadResult Result, ReplayInfo Info) ReadInfo(string path, FileStream stream, ReplayReadOptions options)
        {
            var limits = options.Limits;
            if (stream.Length > (limits?.MaxFileBytes ?? int.MaxValue))
            {
                return (ReplayReadResult.Corrupted, null!);
            }
            if (!REPLAY_MAGIC_HEADER.Matches(stream))
            {
                stream.Position = 0;
                if (!REPLAY_MAGIC_HEADER_OLD.Matches(stream))
                {
                    return (ReplayReadResult.NotAReplay, null!);
                }
                return options.RequireCurrentVersions
                    ? (ReplayReadResult.InvalidVersion, null!)
                    : ReadInfo_Old(path, stream, limits);
            }

            var headerHash = HashWrapper.Deserialize(stream);
            using var header = ReadHeader(stream, limits);
            if (!headerHash.Equals(HashWrapper.Hash(header.ReadOnlySpan)))
            {
                return (ReplayReadResult.Corrupted, null!);
            }

            var prefix = header.ToValueStream();
            int version = prefix.Read<int>(Endianness.Little);
            if (version < REPLAY_VERSIONS.METADATA_MIN || version > REPLAY_VERSIONS.CURRENT ||
                (options.RequireCurrentVersions && version != REPLAY_VERSIONS.CURRENT))
            {
                return (ReplayReadResult.InvalidVersion, null!);
            }
            if (options.RequireCurrentVersions && prefix.Read<int>(Endianness.Little) != ENGINE_VERSION)
            {
                return (ReplayReadResult.InvalidEngineVersion, null!);
            }

            var metadata = header.ToValueStream();
            metadata.MaxStringBytes = limits?.MaxStringBytes ?? int.MaxValue;
            var info = new ReplayInfo(path, ref metadata, limits);
            return (version < REPLAY_VERSIONS.DATA_MIN ? ReplayReadResult.MetadataOnly : ReplayReadResult.Valid, info);
        }

        public static (ReplayReadResult Result, ReplayInfo Info, ReplayData Data) TryDeserialize(string path, ReplayReadOptions replayOptions)
        {
            try
            {
                using var fstream = File.OpenRead(path);
                var (result, info) = ReadInfo(path, fstream, replayOptions);
                if (result != ReplayReadResult.Valid)
                {
                    return (result, info, null!);
                }

                using var data = FixedArray.ReadRemainder(fstream);
                if (!info.ReplayChecksum.Equals(HashWrapper.Hash(data.ReadOnlySpan)))
                {
                    return (ReplayReadResult.Corrupted, null!, null!);
                }

                var replayData = new ReplayData(data.ToValueStream(), info.ReplayVersion, replayOptions);
                return (ReplayReadResult.Valid, info, replayData);
            }
            catch (Exception ex)
            {
                YargLogger.LogException(ex, "Failed to read replay file");
                return (ReplayReadResult.Corrupted, null!, null!);
            }
        }

        public static (ReplayReadResult Result, ReplayInfo Info) TryReadMetadata(string path) =>
            TryReadMetadata(path, default);

        public static (ReplayReadResult Result, ReplayInfo Info) TryReadMetadata(string path, ReplayReadOptions options)
        {
            try
            {
                using var fstream = File.OpenRead(path);
                var (result, info) = ReadInfo(path, fstream, options);
                if (result != ReplayReadResult.Valid)
                {
                    return (result, info);
                }

                // The stream-based hashing function provides better efficiency in this instance
                // as we don't read the entire file.
                //
                // We still want to check the integrity here so that it doesn't error out when attempting to load
                // the file in its entirety later.
                using var algo = HashWrapper.Algorithm;
                var hash = algo.ComputeHash(fstream);
                if (!info.ReplayChecksum.Equals(HashWrapper.Create(hash)))
                {
                    return (ReplayReadResult.Corrupted, null!);
                }
                return (ReplayReadResult.Valid, info);
            }
            catch (Exception ex)
            {
                YargLogger.LogException(ex, "Failed to read replay file");
                return (ReplayReadResult.Corrupted, null!);
            }
        }

        public static (ReplayReadResult Result, ReplayData Data) TryLoadData(ReplayInfo info, ReplayReadOptions readOptions)
        {
            try
            {
                using var fstream = File.OpenRead(info.FilePath);
                if (fstream.Length > (readOptions.Limits?.MaxFileBytes ?? int.MaxValue))
                {
                    return (ReplayReadResult.Corrupted, null!);
                }
                if (readOptions.RequireCurrentVersions)
                {
                    if (info.ReplayVersion != REPLAY_VERSIONS.CURRENT) return (ReplayReadResult.InvalidVersion, null!);
                    if (info.EngineVersion != ENGINE_VERSION) return (ReplayReadResult.InvalidEngineVersion, null!);
                }
                if (!REPLAY_MAGIC_HEADER.Matches(fstream))
                {
                    fstream.Position = 0;
                    // Old replays don't have their actual data deserialized
                    if (REPLAY_MAGIC_HEADER_OLD.Matches(fstream))
                    {
                        // If true, someone did a no-no and swapped the file
                        if (info.ReplayVersion >= REPLAY_VERSIONS.METADATA_MIN)
                        {
                            return (ReplayReadResult.DataMismatch, null!);
                        }

                        int replayVersion_old = fstream.Read<int>(Endianness.Little);
                        int engineVersion_old = fstream.Read<int>(Endianness.Little);
                        var replayChecksum_old = HashWrapper.Deserialize(fstream);
                        // If true, someone did a no-no and swapped the file
                        if (replayVersion_old != info.ReplayVersion || info.EngineVersion != engineVersion_old || !info.ReplayChecksum.Equals(replayChecksum_old))
                        {
                            return (ReplayReadResult.DataMismatch, null!);
                        }
                    }
                    return (ReplayReadResult.InvalidVersion, null!);
                }

                // If true, someone did a no-no and swapped the file
                if (info.ReplayVersion < REPLAY_VERSIONS.METADATA_MIN)
                {
                    return (ReplayReadResult.DataMismatch, null!);
                }

                var headerHash = HashWrapper.Deserialize(fstream);
                using var headerArray = ReadHeader(fstream, readOptions.Limits);
                if (!headerHash.Equals(HashWrapper.Hash(headerArray.ReadOnlySpan)))
                {
                    return (ReplayReadResult.Corrupted, null!);
                }

                var headerStream = headerArray.ToValueStream();
                int replayVersion = headerStream.Read<int>(Endianness.Little);
                int engineVersion = headerStream.Read<int>(Endianness.Little);
                var replayChecksum = HashWrapper.Deserialize(ref headerStream);
                // If true, someone did a no-no and swapped the file
                if (replayVersion != info.ReplayVersion || info.EngineVersion != engineVersion || !info.ReplayChecksum.Equals(replayChecksum))
                {
                    return (ReplayReadResult.DataMismatch, null!);
                }

                using var data = FixedArray.ReadRemainder(fstream);
                if (!info.ReplayChecksum.Equals(HashWrapper.Hash(data.ReadOnlySpan)))
                {
                    return (ReplayReadResult.Corrupted, null!);
                }

                var replayData = new ReplayData(data.ToValueStream(), info.ReplayVersion, readOptions);
                return (ReplayReadResult.Valid, replayData);
            }
            catch (Exception ex)
            {
                YargLogger.LogException(ex, "Failed to read replay file");
                return (ReplayReadResult.Corrupted, null!);
            }
        }

        public static (bool Success, ReplayInfo Info) TrySerialize(string directory, SongEntry song, float speed, double length, int score, StarAmount stars, PauseInfo[] pauses, bool censorshipEnabled, ReplayStats[] stats, ReplayData data)
        {
            try
            {
                // Write all the data for the replay hash
                var replayData = data.Serialize();
                var replayChecksum = HashWrapper.Hash(replayData);

                var date = DateTime.Now;
                var replayName = ReplayInfo.ConstructReplayName(song.Name, song.Artist, song.Charter, in date);

                var path = Path.Combine(directory, replayName + ".replay");
                var info = new ReplayInfo(path, replayName, REPLAY_VERSIONS.CURRENT, ENGINE_VERSION, in replayChecksum, song.Name, song.Artist, song.Charter, song.Hash, in date, speed, length, score, stars, pauses, censorshipEnabled, stats);

                // Write all the data for the header hash
                using var headerStream = new MemoryStream();
                using var headerWriter = new BinaryWriter(headerStream);
                info.Serialize(headerWriter);

                var headerData = new ReadOnlySpan<byte>(headerStream.GetBuffer(), 0, (int) headerStream.Length);
                var headerChecksum = HashWrapper.Hash(headerData);

                // Write all processed data to the file
                using var fstream = File.OpenWrite(path);
                using var fileWriter = new BinaryWriter(fstream);
                REPLAY_MAGIC_HEADER.Serialize(fileWriter);
                headerChecksum.Serialize(fileWriter);
                fileWriter.Write(headerData.Length);
                fileWriter.Write(headerData);
                fileWriter.Write(replayData);
                return (true, info);
            }
            catch (Exception e)
            {
                YargLogger.LogException(e, "Failed to save replay to file");
                return (false, null!);
            }
        }

        private static (ReplayReadResult, ReplayInfo) ReadInfo_Old(string path, FileStream fstream, ReplayReadLimits? limits)
        {
            // This value can't be correctly parsed from old data due to version inconsistencies
            // + It originally only came from EngineParameters
            const float DEFAULT_SPEED = 1.0f;
            int replayVersion = fstream.Read<int>(Endianness.Little);
            if (replayVersion < REPLAY_VERSIONS.OLD_MIN || replayVersion >= REPLAY_VERSIONS.METADATA_MIN)
            {
                return (ReplayReadResult.InvalidVersion, null!);
            }

            int engineVersion = fstream.Read<int>(Endianness.Little);
            var replayChecksum = HashWrapper.Deserialize(fstream);

            using var data = FixedArray.ReadRemainder(fstream);
            if (!replayChecksum.Equals(HashWrapper.Hash(data.ReadOnlySpan)))
            {
                return (ReplayReadResult.Corrupted, null!);
            }

            var memStream = data.ToValueStream();
            memStream.MaxStringBytes = limits?.MaxStringBytes ?? int.MaxValue;
            var song = memStream.ReadString();
            var artist = memStream.ReadString();
            var charter = memStream.ReadString();
            var score = memStream.Read<int>(Endianness.Little);
            var stars = (StarAmount) memStream.ReadByte();
            var length = memStream.Read<double>(Endianness.Little);
            var date = DateTime.FromBinary(memStream.Read<long>(Endianness.Little));
            var songChecksum = HashWrapper.Deserialize(ref memStream);

            var replayName = ReplayInfo.ConstructReplayName(song, artist, charter, in date);
            var info = new ReplayInfo(path, replayName, replayVersion, engineVersion, in replayChecksum, song, artist, charter, in songChecksum, in date, DEFAULT_SPEED, length, score, stars, Array.Empty<PauseInfo>(), false, Array.Empty<ReplayStats>());
            return (ReplayReadResult.MetadataOnly, info);
        }
    }
}
