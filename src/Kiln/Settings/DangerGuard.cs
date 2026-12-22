using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kiln.Settings;

/// <summary>When Kiln asks before running a statement that destroys data (see <c>Kiln.Data.Scripting.DangerousStatements</c>).</summary>
internal enum DangerGuard
{
    /// <summary>Only on a connection tagged prod. The default: where it matters, and nothing to click through elsewhere.</summary>
    Prod,

    /// <summary>On every connection.</summary>
    Always,

    /// <summary>Never.</summary>
    Never,
}

/// <summary>Reads and writes <see cref="DangerGuard"/> as a camelCase word, and reads an unknown word as the default.</summary>
internal sealed class DangerGuardConverter : JsonConverter<DangerGuard>
{
    public override DangerGuard Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String && Enum.TryParse<DangerGuard>(reader.GetString(), ignoreCase: true, out var value)
            && Enum.IsDefined(value) ? value : DangerGuard.Prod;

    public override void Write(Utf8JsonWriter writer, DangerGuard value, JsonSerializerOptions options) =>
        writer.WriteStringValue(JsonNamingPolicy.CamelCase.ConvertName(value.ToString()));
}
