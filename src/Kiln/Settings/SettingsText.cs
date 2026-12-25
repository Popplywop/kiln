using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Kiln.Settings;

/// <summary>
/// The text of <c>settings.json</c>: what it says (<see cref="Read"/>), and the text with one setting changed
/// (<see cref="Set"/>). Pure; the disk is <see cref="SettingsWriter"/>'s.
/// </summary>
internal static partial class SettingsText
{
    // Generated, not reflection: an ahead-of-time compiled Kiln has none.
    private static readonly JsonTypeInfo<KilnSettings> Json = new SettingsJson(new JsonSerializerOptions
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    }).KilnSettings;

    [JsonSerializable(typeof(KilnSettings))]
    private sealed partial class SettingsJson : JsonSerializerContext;

    /// <summary><paramref name="settings"/> as a whole file.</summary>
    public static string Write(KilnSettings settings) => JsonSerializer.Serialize(settings, Json) + Environment.NewLine;

    /// <summary>The file Kiln makes when there is none: every setting, at its default.</summary>
    public static string Default => Write(new KilnSettings());

    /// <summary>One setting of <paramref name="settings"/> as it is written in the file.</summary>
    public static string Raw(KilnSettings settings, IReadOnlyList<string> path)
    {
        var text = Write(settings);
        return Find(JsonText.Parse(text).Root, path) is { } part ? text[part.Start..part.End] : throw new ArgumentException("No such setting: " + string.Join('.', path), nameof(path));
    }

    private static JsonPart? Find(JsonPart? part, IEnumerable<string> path)
    {
        foreach (var name in path) part = part?.Member(name)?.Value;
        return part;
    }

    // ── Reading ──────────────────────────────────────────────────────────────

    /// <summary>
    /// What <paramref name="text"/> says. A name Kiln does not know and a value it cannot take cost only themselves: they are
    /// left out, which gives that setting its default, and reported.
    /// </summary>
    public static SettingsReading Read(string text)
    {
        var (root, fault) = Parsed(text);
        if (root is null) return new SettingsReading(new KilnSettings(), fault, [], null);

        var problems = new List<SettingsProblem>();
        var good = new StringBuilder();
        Take(text, root, Json, [], good, problems);
        var settings = JsonSerializer.Deserialize(good.ToString(), Json) ?? new KilnSettings();
        problems.AddRange(ProblemsOf(settings));
        return new SettingsReading(settings, null, problems, root);
    }

    /// <summary>Whether <paramref name="text"/> can be read, whatever is in it.</summary>
    public static bool Reads(string text) => Parsed(text).Root is not null;

    /// <summary>
    /// What a text that cannot be read as a whole certainly says about the outermost setting <paramref name="name"/>, which is true or
    /// false: it is written before the mistake, and not mentioned again after. Null when that cannot be said.
    /// </summary>
    public static bool? Certain(string text, string name)
    {
        bool? found = null;
        var end = 0;
        var bytes = Encoding.UTF8.GetBytes(text);
        try
        {
            var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            while (reader.Read())
            {
                if (reader.CurrentDepth != 1 || reader.TokenType != JsonTokenType.PropertyName || !reader.ValueTextEquals(name) || !reader.Read()) continue;
                found = reader.TokenType switch { JsonTokenType.True => true, JsonTokenType.False => false, _ => null };
                end = (int)reader.BytesConsumed;
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { }
        var rest = Encoding.UTF8.GetString(bytes.AsSpan(end));
        // A name can also be spelled with escapes.
        return rest.Contains(name, StringComparison.Ordinal) || rest.Contains("\\u", StringComparison.Ordinal) ? null : found;
    }

    /// <summary>
    /// Whether the setting at <paramref name="path"/> is written in <paramref name="text"/> as it was in <paramref name="then"/>, which
    /// may be a text that does not read: the user has not touched it in between.
    /// </summary>
    public static bool IsAsIn(string text, string then, IReadOnlyList<string> path)
    {
        var part = Parsed(text).Root;
        JsonMember? member = null;
        foreach (var name in path)
        {
            member = part?.Member(name);
            part = member?.Value;
        }
        return member is null ? !then.Contains($"\"{path[^1]}\"", StringComparison.Ordinal) : then.Contains(text[member.NameStart..member.Value.End], StringComparison.Ordinal);
    }

    // The root, which must be an object; anything else is as good as not JSON.
    private static (JsonPart? Root, JsonFault? Fault) Parsed(string text)
    {
        var (root, fault) = JsonText.Parse(text);
        return root is { IsObject: false } ? (null, new JsonFault(root.Line, 1, "settings go in an object: { }")) : (root, fault);
    }

    /// <summary>Values that can be read but do not make sense. Whatever else can be said of the settings as a whole belongs here.</summary>
    private static IEnumerable<SettingsProblem> ProblemsOf(KilnSettings settings)
    {
        if (settings.QueryTimeoutSeconds < 0) yield return new(["queryTimeoutSeconds"], "\"queryTimeoutSeconds\" is 0 or more; there is no limit now.", IsWarning: true);
        if (settings.MaxRows < 0) yield return new(["maxRows"], "\"maxRows\" is 0 or more; there is no limit now.", IsWarning: true);
        if (settings.Explorer.Width < ExplorerSettings.MinWidth)
            yield return new(["explorer", "width"], $"\"width\" is {ExplorerSettings.MinWidth} or more; {ExplorerSettings.MinWidth} is used.", IsWarning: true);
        if (settings.Format.Indent is < 1 or > 8)
            yield return new(["format", "indent"], $"\"indent\" is 1 to 8; {settings.Format.ToOptions().EffectiveIndentSize} is used.", IsWarning: true);
        foreach (var problem in Keys.KeySettings.Problems(settings)) yield return problem;
    }

    // Writes to `good` the object `part` with only what can be read as `type`. Driven by the generated metadata, so a setting
    // added to the records is checked without being named here.
    private static void Take(string text, JsonPart part, JsonTypeInfo type, List<string> path, StringBuilder good, List<SettingsProblem> problems)
    {
        good.Append('{');
        var first = true;
        foreach (var name in part.Members.Select(m => m.Name).Distinct())
        {
            var value = part.Member(name)!.Value; // the names are its own
            List<string> here = [.. path, name];
            if (part.Members.Count(m => m.Name == name) > 1)
                problems.Add(new(here, $"\"{name}\" is there more than once; this one, the last, counts.", IsWarning: true));

            JsonTypeInfo valueType;
            JsonPropertyInfo? property = null;
            if (type.Kind == JsonTypeInfoKind.Dictionary)
            {
                valueType = Json.Options.GetTypeInfo(type.ElementType!); // a dictionary has one
            }
            else
            {
                property = type.Properties.FirstOrDefault(p => p.Name == name);
                if (property is null)
                {
                    // Editors use it to find completions; it says nothing to Kiln.
                    if (path.Count == 0 && name == "$schema") continue;
                    var meant = ClosestName.To(name, type.Properties.Select(p => p.Name));
                    problems.Add(new(here, $"\"{name}\" is not a setting" + (meant is null ? "; it is ignored." : $"; did you mean \"{meant}\"?")));
                    continue;
                }
                valueType = Json.Options.GetTypeInfo(property.PropertyType);
            }

            var start = good.Length;
            if (!first) good.Append(',');
            good.Append(JsonSerializer.Serialize(name, StringJson.Default.String)).Append(':');
            var isGroup = property?.CustomConverter is null && valueType.Kind is JsonTypeInfoKind.Object or JsonTypeInfoKind.Dictionary;
            string? wanted = null;
            if (isGroup && value.IsObject)
            {
                Take(text, value, valueType, here, good, problems);
            }
            else if (isGroup && !(type.Kind == JsonTypeInfoKind.Dictionary && value.Kind == JsonTokenType.Null))
            {
                // A null here would load as one, and nothing expects a whole group to be missing.
                wanted = "an object: { }";
            }
            else
            {
                var raw = text[value.Start..value.End];
                wanted = Refusal(name, raw, type, property);
                good.Append(raw);
            }

            if (wanted is null) { first = false; continue; }
            good.Length = start;
            problems.Add(new(here, $"\"{name}\" is {wanted}, not {Short(text[value.Start..value.End])}; " + Instead(here)));
        }
        good.Append('}');
    }

    [JsonSerializable(typeof(string))]
    private sealed partial class StringJson : JsonSerializerContext;

    // What `raw` should have been, or null when it can be read as the property `name` of `owner`.
    private static string? Refusal(string name, string raw, JsonTypeInfo owner, JsonPropertyInfo? property)
    {
        try
        {
            JsonSerializer.Deserialize("{" + JsonSerializer.Serialize(name, StringJson.Default.String) + ":" + raw + "}", owner);
            return null;
        }
        // An argument: half a surrogate pair, which is no text to give the serializer.
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or ArgumentException)
        {
            var type = property?.PropertyType;
            if (type == typeof(bool)) return "true or false";
            if (type == typeof(bool?)) return "true, false or null";
            if (type == typeof(int)) return "a whole number";
            if (type == typeof(string) && property?.CustomConverter is null) return "a text in quotes";
            // The converters say what they take.
            var at = e.Message.IndexOf(" Path: ", StringComparison.Ordinal);
            return (at < 0 ? e.Message : e.Message[..at]).TrimEnd('.', ' ');
        }
    }

    private static string Short(string raw)
    {
        var line = string.Join(' ', raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length > 30 ? line[..29] + "…" : line;
    }

    private static string Instead(IReadOnlyList<string> path)
    {
        var text = Default;
        return Find(JsonText.Parse(text).Root, path) is { IsObject: false, Kind: not JsonTokenType.Null } part
            ? $"the default, {text[part.Start..part.End]}, is used."
            : "it is ignored.";
    }

    // ── Changing one setting ─────────────────────────────────────────────────

    /// <summary>
    /// <paramref name="text"/> with the setting at <paramref name="path"/> set to <paramref name="raw"/> and nothing else
    /// touched: comments, order, layout and names Kiln does not know stay. A setting that is not there is added after the last
    /// one, laid out like it. Null, with <paramref name="fault"/> saying why, when the text cannot be read.
    /// </summary>
    public static string? Set(string text, IReadOnlyList<string> path, string raw, out JsonFault? fault)
    {
        // Nothing in it to lose.
        if (string.IsNullOrWhiteSpace(text)) text = "{}" + Environment.NewLine;
        (var root, fault) = Parsed(text);
        if (root is null) return null;

        var next = Changed(text, root, path, raw);
        // The edit is made on characters; that it still reads is worth a look before it goes over the user's file.
        return Parsed(next).Root is { } after && Find(after, path) is { } part && next[part.Start..part.End] == raw
            ? next
            : throw new InvalidOperationException("The setting could not be changed in the file.");
    }

    private static string Changed(string text, JsonPart root, IReadOnlyList<string> path, string raw)
    {
        var owner = root;
        for (var i = 0; ; i++)
        {
            // What is missing below this name, as a value: { "width": 42 }.
            var value = path.Skip(i + 1).Reverse().Aggregate(raw, (inner, name) => $"{{ \"{name}\": {inner} }}");
            if (owner.Member(path[i])?.Value is not { } there) return Added(text, root, owner, $"\"{path[i]}\": {value}");
            if (i == path.Count - 1 || !there.IsObject) return text[..there.Start] + value + text[there.End..];
            owner = there;
        }
    }

    private static string Added(string text, JsonPart root, JsonPart owner, string property)
    {
        var newline = text.IndexOf('\n') is var at && at > 0 && text[at - 1] == '\r' ? "\r\n" : at >= 0 ? "\n" : Environment.NewLine;
        var body = text[(owner.Start + 1)..(owner.End - 1)];
        var isRoot = ReferenceEquals(root, owner);

        if (owner.Members.Count == 0)
        {
            var indent = IndentAt(text, owner.Start);
            var inner = indent + Unit(text, root);
            if (string.IsNullOrWhiteSpace(body))
                return text[..(owner.Start + 1)] + (isRoot ? newline + inner + property + newline + indent : " " + property + " ") + text[(owner.End - 1)..];
            // Only comments: after the one on the brace's own line.
            var after = LineTrivia(text, owner.Start + 1);
            var closes = text[after..(owner.End - 1)].Contains('\n') ? "" : newline + indent;
            return text[..after] + newline + inner + property + closes + text[after..];
        }

        var last = owner.Members[^1];
        var comma = CommaAfter(text, last.Value.End);
        if (!body.Contains('\n'))
        {
            return comma is { } c
                ? text[..(c + 1)] + " " + property + "," + text[(c + 1)..]
                : text[..last.Value.End] + ", " + property + text[last.Value.End..];
        }

        var layout = OwnLine(text, last.NameStart) ? IndentAt(text, last.NameStart)
            : OwnLine(text, owner.Members[0].NameStart) ? IndentAt(text, owner.Members[0].NameStart)
            : IndentAt(text, owner.Start) + Unit(text, root);
        // A comment at the end of the last setting's line is about that setting, so the new one goes after it.
        var end = LineTrivia(text, comma + 1 ?? last.Value.End);
        return comma is null
            ? text[..last.Value.End] + "," + text[last.Value.End..end] + newline + layout + property + text[end..]
            : text[..end] + newline + layout + property + "," + text[end..];
    }

    private static string Unit(string text, JsonPart root) =>
        root.Members is [var first, ..] && OwnLine(text, first.NameStart) && IndentAt(text, first.NameStart) is { Length: > 0 } indent ? indent : "  ";

    private static int LineStart(string text, int at) => at == 0 ? 0 : text.LastIndexOf('\n', at - 1) + 1;

    private static bool OwnLine(string text, int at) => string.IsNullOrWhiteSpace(text[LineStart(text, at)..at]);

    private static string IndentAt(string text, int at) => new([.. text.Skip(LineStart(text, at)).TakeWhile(c => c is ' ' or '\t')]);

    // The comma after a value, past blanks and comments, or null when the object ends first.
    private static int? CommaAfter(string text, int at)
    {
        while (at < text.Length)
        {
            if (text[at] == ',') return at;
            if (Comment(text, at) is { } past) at = past;
            else if (char.IsWhiteSpace(text[at])) at++;
            else return null;
        }
        return null;
    }

    // Past the comments that follow on the same line: where a new line can be put in without cutting one off its value.
    private static int LineTrivia(string text, int at)
    {
        var end = at;
        while (at < text.Length)
        {
            if (Comment(text, at) is { } past) end = at = past;
            else if (text[at] is ' ' or '\t') at++;
            else break;
        }
        return end;
    }

    // The end of the comment that starts at `at` (a line comment's newline is not part of it), or null when none does.
    private static int? Comment(string text, int at)
    {
        if (string.CompareOrdinal(text, at, "//", 0, 2) == 0)
            return text.AsSpan(at).IndexOfAny('\r', '\n') is >= 0 and var length ? at + length : text.Length;
        if (string.CompareOrdinal(text, at, "/*", 0, 2) == 0)
            return text.IndexOf("*/", at + 2, StringComparison.Ordinal) is >= 0 and var close ? close + 2 : text.Length;
        return null;
    }
}
