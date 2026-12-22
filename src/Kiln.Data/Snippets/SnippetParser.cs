namespace Kiln.Data.Snippets;

/// <summary>A piece of a parsed snippet body.</summary>
public abstract record SnippetPart;

/// <summary>Text that goes in as it is.</summary>
/// <param name="Text">The text, escapes already taken out.</param>
public sealed record LiteralPart(string Text) : SnippetPart;

/// <summary>A tab stop.</summary>
/// <param name="Index">Its number: <c>0</c> is where the cursor ends, <c>1</c> and up are visited in order.</param>
/// <param name="Default">The text written <c>${1:here}</c>, or null when there was none.</param>
public sealed record StopPart(int Index, string? Default) : SnippetPart;

/// <summary>A snippet body split into its text and its stops.</summary>
/// <param name="Parts">In body order.</param>
public sealed record ParsedSnippet(IReadOnlyList<SnippetPart> Parts);

/// <summary>
/// Reads the placeholder syntax of a snippet body. It is lenient: a <c>$</c> that does not start a placeholder
/// (<c>$IDENTITY</c>, a <c>${1:</c> that is never closed) is plain text, so a body is never refused.
/// <para>
/// Supported: <c>$n</c>, <c>${n}</c>, <c>${n:default}</c>; <c>\$</c>, <c>\\</c> and <c>\}</c> as escapes (any other
/// backslash is kept as it is, since paths and T-SQL strings have them). Not supported: a placeholder inside a
/// default (<c>${1:a ${2:b}}</c>); the first unescaped <c>}</c> ends the default, so write <c>\}</c> for one inside.
/// </para>
/// </summary>
public static class SnippetParser
{
    /// <summary>Parses <paramref name="body"/>.</summary>
    public static ParsedSnippet Parse(string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var parts = new List<SnippetPart>();
        var text = new System.Text.StringBuilder();

        void FlushText()
        {
            if (text.Length == 0) return;
            parts.Add(new LiteralPart(text.ToString()));
            text.Clear();
        }

        var i = 0;
        while (i < body.Length)
        {
            var c = body[i];
            if (c == '\\' && i + 1 < body.Length && body[i + 1] is '$' or '\\' or '}')
            {
                text.Append(body[i + 1]);
                i += 2;
            }
            else if (c == '$' && TryStop(body, i, out var stop, out var end))
            {
                FlushText();
                parts.Add(stop);
                i = end;
            }
            else
            {
                text.Append(c);
                i++;
            }
        }
        FlushText();
        return new ParsedSnippet(parts);
    }

    // At a '$': a stop, and where it ends.
    private static bool TryStop(string body, int at, out StopPart stop, out int end)
    {
        stop = null!;
        end = at;
        var i = at + 1;
        if (i >= body.Length) return false;

        if (char.IsAsciiDigit(body[i]))
        {
            if (!ReadNumber(body, ref i, out var index)) return false;
            stop = new StopPart(index, null);
            end = i;
            return true;
        }
        if (body[i] != '{') return false;

        i++;
        if (i >= body.Length || !char.IsAsciiDigit(body[i]) || !ReadNumber(body, ref i, out var number) || i >= body.Length) return false;
        if (body[i] == '}')
        {
            stop = new StopPart(number, null);
            end = i + 1;
            return true;
        }
        if (body[i] != ':') return false;

        i++;
        var value = new System.Text.StringBuilder();
        while (i < body.Length)
        {
            var c = body[i];
            if (c == '\\' && i + 1 < body.Length && body[i + 1] is '$' or '\\' or '}')
            {
                value.Append(body[i + 1]);
                i += 2;
            }
            else if (c == '}')
            {
                stop = new StopPart(number, value.ToString());
                end = i + 1;
                return true;
            }
            else
            {
                value.Append(c);
                i++;
            }
        }
        // Never closed: the whole thing is text.
        return false;
    }

    private static bool ReadNumber(string body, ref int i, out int number)
    {
        var start = i;
        while (i < body.Length && char.IsAsciiDigit(body[i])) i++;
        // A number that does not fit is not a stop.
        return int.TryParse(body.AsSpan(start, i - start), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out number);
    }
}
