using System;
using YARG.Core.Utility;
#if UNITY_5_3_OR_NEWER
using Newtonsoft.Json;
#else
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using YARG.Core.Game;
#endif

namespace YARG.Core.Replays
{
#if UNITY_5_3_OR_NEWER
    // Unity compiles this package from source and supplies its own JSON library.
    internal static class ReplayPresetJson
    {
        private static readonly JsonSerializerSettings Settings = new()
        {
            Converters = { new JsonColorConverter() }
        };

        public static string Serialize<T>(T value) => JsonConvert.SerializeObject(value, Settings);
        public static T Deserialize<T>(string json) => JsonConvert.DeserializeObject<T>(json, Settings)!;
    }
#else
    [JsonSourceGenerationOptions(IncludeFields = true, PropertyNameCaseInsensitive = true,
        Converters = new[] { typeof(JsonColorConverter) })]
    [JsonSerializable(typeof(ColorProfile))]
    [JsonSerializable(typeof(CameraPreset))]
    [JsonSerializable(typeof(RockMeterPreset))]
    internal partial class ReplayPresetJson : JsonSerializerContext
    {
        private static JsonTypeInfo<T> GetPresetType<T>() => Default.GetTypeInfo(typeof(T)) as JsonTypeInfo<T>
            ?? throw new NotSupportedException($"Unknown replay preset type {typeof(T)}.");

        public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, GetPresetType<T>());
        public static T Deserialize<T>(string json) => JsonSerializer.Deserialize(json, GetPresetType<T>())
            ?? throw new JsonException("Missing replay preset.");
    }
#endif
}
