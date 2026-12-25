using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kiln.Settings;

/// <summary>Reads and writes an enum as a camelCase word. Another word is refused with a message listing the ones there are.</summary>
internal abstract class WordConverter<T> : JsonConverter<T> where T : struct, Enum
{
    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var word = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
        // By name: parsing alone would take "1" for the second one.
        if (Enum.GetNames<T>().FirstOrDefault(n => string.Equals(n, word, StringComparison.OrdinalIgnoreCase)) is { } name) return Enum.Parse<T>(name);
        var words = Enum.GetNames<T>().Select(n => $"\"{JsonNamingPolicy.CamelCase.ConvertName(n)}\"").ToList();
        throw new JsonException(string.Join(", ", words.SkipLast(1)) + " or " + words[^1]);
    }

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
        writer.WriteStringValue(JsonNamingPolicy.CamelCase.ConvertName(value.ToString()));
}
