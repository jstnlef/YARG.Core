using System.Drawing;
using System.Globalization;
#if UNITY_5_3_OR_NEWER
using System;
using Newtonsoft.Json;
#else
using System.Text.Json;
using System.Text.Json.Serialization;
#endif

namespace YARG.Core.Utility
{
    public class JsonColorConverter : JsonConverter<Color>
    {
#if UNITY_5_3_OR_NEWER
        public override void WriteJson(JsonWriter writer, Color value, JsonSerializer serializer)
            => writer.WriteValue(Format(value));

        public override Color ReadJson(JsonReader reader, Type objectType, Color existingValue,
            bool hasExistingValue, JsonSerializer serializer) => Parse(reader.Value?.ToString());
#else
        public override void Write(Utf8JsonWriter writer, Color value, JsonSerializerOptions options)
            => writer.WriteStringValue(Format(value));

        public override Color Read(ref Utf8JsonReader reader, System.Type type, JsonSerializerOptions options)
            => Parse(reader.GetString());
#endif

        private static string Format(Color color)
        {
            uint argb = (uint) color.ToArgb();
            return ((argb << 8) | (argb >> 24)).ToString("X8", CultureInfo.InvariantCulture);
        }

        private static Color Parse(string? value)
        {
            if (value?.Length == 6)
                value += "FF";

            if (value?.Length != 8 || !uint.TryParse(value, NumberStyles.AllowHexSpecifier,
                    CultureInfo.InvariantCulture, out var rgba))
                return Color.White;

            return Color.FromArgb((int) ((rgba >> 8) | (rgba << 24)));
        }
    }
}
