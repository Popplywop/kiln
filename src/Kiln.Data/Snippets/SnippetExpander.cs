using Kiln.Data.Completion;
using Kiln.Data.Scripting;

namespace Kiln.Data.Snippets;

/// <summary>Where a snippet is going and how it is to be written.</summary>
public sealed record SnippetExpansionOptions
{
    /// <summary>The leading whitespace of the line the snippet is inserted on; every later line of it starts with this.</summary>
    public string LineIndent { get; init; } = "";

    /// <summary>What a tab in the body becomes: one level of indent.</summary>
    public string IndentUnit { get; init; } = "    ";

    /// <summary>
    /// The case keywords in the body are written in, or null to leave the body as written (a user's own snippets,
    /// which are the way they want them). Only the fixed text is changed, never what is in a placeholder.
    /// </summary>
    public KeywordCase? KeywordCase { get; init; }
}

/// <summary>One tab stop of an expanded snippet.</summary>
/// <param name="Index">Its number from the body.</param>
/// <param name="Ranges">Where it is in <see cref="ExpandedSnippet.Text"/> as (start, length). The first is the one typed into; any others are mirrors that repeat it.</param>
public sealed record ExpandedStop(int Index, IReadOnlyList<(int Start, int Length)> Ranges);

/// <summary>A snippet ready to insert.</summary>
/// <param name="Text">What goes into the script, indent and case applied.</param>
/// <param name="Stops">The stops in the order they are visited: <c>1</c>, <c>2</c>, and so on, and last <c>0</c>, which is always there (at the end of the text when the body has no <c>$0</c>).</param>
public sealed record ExpandedSnippet(string Text, IReadOnlyList<ExpandedStop> Stops);

/// <summary>Turns a parsed snippet into the text to insert and the places in it the cursor visits.</summary>
public static class SnippetExpander
{
    /// <summary>Expands <paramref name="body"/> for the position and style in <paramref name="options"/>.</summary>
    public static ExpandedSnippet Expand(string body, SnippetExpansionOptions? options = null)
    {
        options ??= new SnippetExpansionOptions();
        var parsed = SnippetParser.Parse(body);

        // The first default given for a number is what every use of it shows: "$1 ... ${1:name}" is the same as "${1:name} ... $1".
        var defaults = new Dictionary<int, string>();
        foreach (var part in parsed.Parts)
        {
            if (part is StopPart { Default: { } text } stop && stop.Index != 0) defaults.TryAdd(stop.Index, text);
        }

        var output = new System.Text.StringBuilder();
        var ranges = new SortedDictionary<int, List<(int Start, int Length)>>();
        var atLineStart = false;

        // The indent goes in when the next thing is written, not after the newline: a blank line keeps no trailing spaces.
        void Write(string text)
        {
            foreach (var ch in text)
            {
                if (ch == '\n')
                {
                    output.Append('\n');
                    atLineStart = true;
                    continue;
                }
                if (atLineStart)
                {
                    output.Append(options.LineIndent);
                    atLineStart = false;
                }
                if (ch == '\t') output.Append(options.IndentUnit);
                else output.Append(ch);
            }
        }

        foreach (var part in parsed.Parts)
        {
            switch (part)
            {
                case LiteralPart literal:
                    Write(options.KeywordCase is { } keywordCase ? SnippetCasing.Apply(literal.Text, keywordCase) : literal.Text);
                    break;
                case StopPart stop:
                    {
                        // A stop that begins a line sits after the indent, so the cursor lands where the text will be.
                        if (atLineStart)
                        {
                            output.Append(options.LineIndent);
                            atLineStart = false;
                        }
                        var start = output.Length;
                        Write(stop.Index == 0 ? "" : defaults.GetValueOrDefault(stop.Index, ""));
                        if (!ranges.TryGetValue(stop.Index, out var list)) ranges[stop.Index] = list = [];
                        list.Add((start, output.Length - start));
                        break;
                    }
            }
        }
        return Finish(output.ToString(), ranges);
    }

    private static ExpandedSnippet Finish(string text, SortedDictionary<int, List<(int Start, int Length)>> ranges)
    {
        var stops = new List<ExpandedStop>();
        foreach (var (index, list) in ranges)
        {
            if (index != 0) stops.Add(new ExpandedStop(index, list));
        }
        stops.Add(new ExpandedStop(0, ranges.TryGetValue(0, out var last) ? [last[0]] : [(text.Length, 0)]));
        return new ExpandedSnippet(text, stops);
    }
}
