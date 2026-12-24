using System.Collections.Generic;
using System;
using System.IO;
using YARG.Core.Extensions;
using YARG.Core.Game;
using YARG.Core.IO;

namespace YARG.Core.Replays
{
    public class ReplayData
    {
        private const    int                               PRESETS_VERSION = 0;
        private readonly Dictionary<Guid, ColorProfile>    _colorProfiles;
        private readonly Dictionary<Guid, CameraPreset>    _cameraPresets;
        private readonly Dictionary<Guid, RockMeterPreset> _rockMeterPresets;
        public readonly  bool                              NoFail;
        public readonly  ReplayFrame[]                     Frames;

        public readonly double[] FrameTimes;

        public int PlayerCount => Frames.Length;

        public ReplayData(Dictionary<Guid, ColorProfile> colors, Dictionary<Guid, CameraPreset> cameras,
            Dictionary<Guid, RockMeterPreset> rockMeterPresets, bool noFail, ReplayFrame[] frames, double[] frameTimes)
        {
            _colorProfiles = colors;
            _cameraPresets = cameras;
            _rockMeterPresets = rockMeterPresets;
            NoFail = noFail;
            Frames = frames;
            FrameTimes = frameTimes;
        }

        public ReplayData(FixedArrayStream stream, int version, ReplayReadOptions readOptions)
        {
            var limits = readOptions.Limits;
            stream.MaxStringBytes = limits?.MaxStringBytes ?? int.MaxValue;
            int maxPresets = limits?.MaxPresetsPerType ?? int.MaxValue;
            _ = stream.Read<int>(Endianness.Little);
            _colorProfiles = DeserializeDict<ColorProfile>(ref stream, maxPresets, readOptions.SkipVisualPresets);
            _cameraPresets = DeserializeDict<CameraPreset>(ref stream, maxPresets, readOptions.SkipVisualPresets);
            if (version >= 17)
            {
                _rockMeterPresets = DeserializeDict<RockMeterPreset>(ref stream, maxPresets);
                NoFail = stream.ReadBoolean();
            }
            else
            {
                _rockMeterPresets = new Dictionary<Guid, RockMeterPreset>();
                NoFail = false;
            }

            int count = stream.ReadCount(4, limits?.MaxPlayers ?? int.MaxValue); // Each frame starts with RPFM.
            int remainingInputs = limits?.MaxInputs ?? int.MaxValue;
            Frames = new ReplayFrame[count];
            for (int i = 0; i < count; i++)
            {
                Frames[i] = new ReplayFrame(ref stream, version, remainingInputs);
                remainingInputs -= Frames[i].InputCount;
            }

            int frameCount = stream.ReadCount(sizeof(double));
            if (readOptions.KeepFrameTimes)
            {
                FrameTimes = new double[frameCount];
                for (int i = 0; i < frameCount; i++)
                {
                    FrameTimes[i] = stream.Read<double>(Endianness.Little);
                }
            }
            else
            {
                stream.Position += frameCount * sizeof(double);
                FrameTimes = Array.Empty<double>();
            }
        }

        public ReadOnlySpan<byte> Serialize()
        {
            // Write all the data for the replay hash
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);

            writer.Write(PRESETS_VERSION);
            SerializeDict(writer, _colorProfiles);
            SerializeDict(writer, _cameraPresets);
            SerializeDict(writer, _rockMeterPresets);
            writer.Write(NoFail);

            writer.Write(Frames.Length);
            foreach (var frame in Frames)
            {
                frame.Serialize(writer);
            }

            writer.Write(FrameTimes.Length);
            foreach (var time in FrameTimes)
            {
                writer.Write(time);
            }

            return new ReadOnlySpan<byte>(stream.GetBuffer(), 0, (int) stream.Length);
        }

        /// <returns>
        /// The color profile if it's in this container, otherwise, <c>null</c>.
        /// </returns>
        public ColorProfile? GetColorProfile(Guid guid)
        {
            _colorProfiles.TryGetValue(guid, out var color);
            return color;
        }

        /// <returns>
        /// The camera preset if it's in this container, otherwise, <c>null</c>.
        /// </returns>
        public CameraPreset? GetCameraPreset(Guid guid)
        {
            _cameraPresets.TryGetValue(guid, out var preset);
            return preset;
        }

        public RockMeterPreset? GetRockMeterPreset(Guid guid)
        {
            _rockMeterPresets.TryGetValue(guid, out var preset);
            return preset;
        }

        private static void SerializeDict<T>(BinaryWriter writer, Dictionary<Guid, T> dict)
        {
            writer.Write(dict.Count);
            foreach (var (key, value) in dict)
            {
                // Write key
                writer.Write(key);

                // Write preset
                var json = ReplayPresetJson.Serialize(value);
                writer.Write(json);
            }
        }

        private static Dictionary<Guid, T> DeserializeDict<T>(ref FixedArrayStream stream, int maximum, bool skip = false)
        {
            var dict = new Dictionary<Guid, T>();
            int len = stream.ReadCount(17, maximum); // GUID and at least one string length byte.
            for (int i = 0; i < len; i++)
            {
                // Read key
                var guid = stream.ReadGuid();

                if (skip)
                {
                    stream.SkipString();
                    dict.Add(guid, default!); // Still reject duplicate keys.
                    continue;
                }

                // Read preset
                var json = stream.ReadString();
                var preset = ReplayPresetJson.Deserialize<T>(json);

                dict.Add(guid, preset);
            }
            if (skip) dict.Clear();
            return dict;
        }
    }
}
