using System.Text;
using System.Text.Json;

namespace Kiln.Settings;

/// <summary>Why a text is not JSON, and where (1-based line and column).</summary>
internal sealed record JsonFault(int Line, int Column, string Message);

/// <summary>A value in a JSON text and the characters it is written with.</summary>
/// <param name="Kind">The token it starts with; an object is <see cref="JsonTokenType.StartObject"/>.</param>
/// <param name="Start">Offset of its first character.</param>
/// <param name="End">Offset after its last character.</param>
/// <param name="Line">1-based line it starts on.</param>
/// <param name="Members">An object's properties in the order they are written, repeated names included.</param>
internal sealed record JsonPart(JsonTokenType Kind, int Start, int End, int Line, IReadOnlyList<JsonMember> Members)
{
    /// <summary>Whether it is an object.</summary>
    public bool IsObject => Kind == JsonTokenType.StartObject;

    /// <summary>The property called <paramref name="name"/>. The last one, when there are several, since that is the one a JSON reader ends up with.</summary>
    public JsonMember? Member(string name) => Members.LastOrDefault(m => m.Name == name);
}

/// <summary>A property of an object, and where its name is written.</summary>
internal sealed record JsonMember(string Name, int NameStart, int Line, JsonPart Value);

/// <summary>
/// Reads JSON for where things are written, which the serializer does not tell: what an edit of the text and a message
/// about a line need. Comments and trailing commas are allowed, as they are everywhere Kiln reads settings.
/// </summary>
internal static class JsonText
{
    /// <summary>The value <paramref name="text"/> holds, or why it holds none.</summary>
    public static (JsonPart? Root, JsonFault? Fault) Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (string.IsNullOrWhiteSpace(text)) return (null, new JsonFault(1, 1, "the file is empty"));
        var bytes = Encoding.UTF8.GetBytes(text);
        try
        {
            var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            var at = new Position(text, bytes);
            reader.Read();
            var root = Part(ref reader, ref at);
            // Anything after the value is an error, which the reader reports when asked for more.
            while (reader.Read()) { }
            return (root, null);
        }
        catch (JsonException e)
        {
            return (null, FaultOf(e, text));
        }
    }

    private static JsonPart Part(ref Utf8JsonReader reader, ref Position at)
    {
        var kind = reader.TokenType;
        var (start, line) = at.To(reader.TokenStartIndex);
        List<JsonMember>? members = null;
        if (kind == JsonTokenType.StartObject)
        {
            members = [];
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                var (nameStart, nameLine) = at.To(reader.TokenStartIndex);
                var name = NameOf(ref reader);
                reader.Read();
                members.Add(new JsonMember(name, nameStart, nameLine, Part(ref reader, ref at)));
            }
        }
        else if (kind == JsonTokenType.StartArray)
        {
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray) Part(ref reader, ref at);
        }
        return new JsonPart(kind, start, at.To(reader.BytesConsumed).Offset, line, members ?? (IReadOnlyList<JsonMember>)[]);
    }

    private static string NameOf(ref Utf8JsonReader reader)
    {
        try { return reader.GetString() ?? ""; }
        // Half a surrogate pair written as an escape is JSON but not text; the name as written will do for saying it is unknown.
        catch (InvalidOperationException) { return Encoding.UTF8.GetString(reader.ValueSpan); }
    }

    private static JsonFault FaultOf(JsonException e, string text)
    {
        var line = (int)(e.LineNumber ?? 0);
        var message = e.Message;
        // The reader adds its own position, counted from 0 and in bytes.
        if (message.IndexOf(" LineNumber:", StringComparison.Ordinal) is > 0 and var cut) message = message[..cut];
        // The mistake everyone makes, in words that fit the status bar.
        if (message.Contains("is invalid after a value", StringComparison.Ordinal)) message = "a comma or a closing brace is missing before this";
        var lines = text.Split('\n');
        // Never past the end of the text, wherever the reader was when it gave up.
        line = Math.Min(line, lines.Length - 1);
        var column = Math.Min(Columns(lines[line], e.BytePositionInLine ?? 0), lines[line].TrimEnd('\r').Length);
        return new JsonFault(line + 1, column + 1, message.TrimEnd('.', ' '));
    }

    private static int Columns(string line, long bytes)
    {
        var utf8 = Encoding.UTF8.GetBytes(line);
        return Encoding.UTF8.GetCharCount(utf8, 0, (int)Math.Min(bytes, utf8.Length));
    }

    // The reader counts bytes; the tokens come in order, so each is counted on from the one before.
    private struct Position(string text, byte[] bytes)
    {
        private int _byte;
        private int _char;
        private int _line = 1;

        public (int Offset, int Line) To(long target)
        {
            var next = _char + Encoding.UTF8.GetCharCount(bytes, _byte, (int)target - _byte);
            _line += text.AsSpan(_char, next - _char).Count('\n');
            (_byte, _char) = ((int)target, next);
            return (_char, _line);
        }
    }
}
