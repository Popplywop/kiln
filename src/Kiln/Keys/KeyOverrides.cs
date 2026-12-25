using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

using Kiln.Settings;

namespace Kiln.Keys;

/// <summary>
/// The <c>keys</c> object of <c>settings.json</c>, kept as it was written, so that saving a setting writes it back with whatever is
/// wrong in it. A mistake in it is not an error of the file: what can be used is, and <see cref="Problems"/> says what is not.
/// </summary>
[JsonConverter(typeof(KeyOverridesConverter))]
internal sealed class KeyOverrides : IEquatable<KeyOverrides>
{
    /// <summary>Nothing changed.</summary>
    public static KeyOverrides None { get; } = new(null);

    private readonly string? _json;
    private readonly Lazy<(KeyTable Table, IReadOnlyList<SettingsProblem> Problems)> _read;
    private readonly Lazy<IReadOnlyList<SettingsProblem>> _problems;
    private readonly Lazy<IReadOnlyList<SettingsProblem>> _problemsWithVim;

    private KeyOverrides(string? json)
    {
        _json = json;
        // Worked out once for as long as the settings hold this object, however often they are copied with another value changed.
        _read = new(() => KeySettings.Read(_json));
        _problems = new(() => [.. _read.Value.Problems, .. KeySettings.Clashes(Table, vim: false)]);
        _problemsWithVim = new(() => [.. _read.Value.Problems, .. KeySettings.Clashes(Table, vim: true)]);
    }

    /// <summary>The keys in use with these settings.</summary>
    public KeyTable Table => _read.Value.Table;

    /// <summary>What is wrong or doubtful in them, with Vim's keys on or off.</summary>
    public IReadOnlyList<SettingsProblem> Problems(bool vim) => (vim ? _problemsWithVim : _problems).Value;

    /// <summary>The JSON, or null when the file has no <c>keys</c>.</summary>
    internal string? Json => _json;

    /// <summary>The object from its JSON; null and an empty object are <see cref="None"/>.</summary>
    public static KeyOverrides Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return Of(document.RootElement);
    }

    internal static KeyOverrides Of(JsonElement value) =>
        value.ValueKind == JsonValueKind.Null || (value.ValueKind == JsonValueKind.Object && !value.EnumerateObject().Any()) ? None : new(Plain(value));

    // Written anew rather than taken as it stands: a file may be read with comments and trailing commas allowed, which the text would still have.
    private static string Plain(JsonElement value)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream)) value.WriteTo(writer);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <inheritdoc/>
    public bool Equals(KeyOverrides? other) => other is not null && _json == other._json;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as KeyOverrides);

    /// <inheritdoc/>
    public override int GetHashCode() => _json?.GetHashCode(StringComparison.Ordinal) ?? 0;
}

/// <summary>Reads any JSON value as <see cref="KeyOverrides"/> and writes it back as it was.</summary>
internal sealed class KeyOverridesConverter : JsonConverter<KeyOverrides>
{
    /// <inheritdoc/>
    public override bool HandleNull => true;

    public override KeyOverrides Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => KeyOverrides.Of(JsonElement.ParseValue(ref reader));

    public override void Write(Utf8JsonWriter writer, KeyOverrides value, JsonSerializerOptions options)
    {
        if (value.Json is null)
        {
            writer.WriteStartObject();
            writer.WriteEndObject();
            return;
        }
        // Through the writer, not as raw text, so that it is indented like the rest.
        using var document = JsonDocument.Parse(value.Json);
        document.RootElement.WriteTo(writer);
    }
}
