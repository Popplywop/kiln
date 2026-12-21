using ConsoleForge.Styling;

using Kiln.Data.Scripting;

namespace Kiln.Editor;

/// <summary>
/// Turns the tokenizer's output into styles. Each colour is a light/dark pair
/// (<see cref="Color.Adaptive"/>), which the renderer settles from the terminal's background, so
/// the palette follows the theme without the model knowing which one is active.
/// </summary>
internal static class SyntaxPalette
{
    private static IColor Pair(string light, string dark) => Color.Adaptive(Color.FromHex(light), Color.FromHex(dark));

    private static readonly Style Keyword = Style.Default.Foreground(Pair("#0000CC", "#569CD6")).Bold();
    private static readonly Style String = Style.Default.Foreground(Pair("#A31515", "#CE9178"));
    private static readonly Style Comment = Style.Default.Foreground(Pair("#008000", "#6A9955")).Italic();
    private static readonly Style Number = Style.Default.Foreground(Pair("#098658", "#B5CEA8"));
    private static readonly Style Variable = Style.Default.Foreground(Pair("#001080", "#9CDCFE"));
    private static readonly Style Function = Style.Default.Foreground(Pair("#795E26", "#DCDCAA"));
    private static readonly Style Operator = Style.Default.Foreground(Pair("#666666", "#9B9B9B"));
    private static readonly Style Quoted = Style.Default.Foreground(Pair("#267F99", "#4EC9B0"));

    /// <summary>The style for a token kind, or null to leave the text in the theme's own.</summary>
    public static Style? For(SqlTokenKind kind) => kind switch
    {
        SqlTokenKind.Keyword => Keyword,
        SqlTokenKind.String => String,
        SqlTokenKind.Comment => Comment,
        SqlTokenKind.Number => Number,
        SqlTokenKind.Variable => Variable,
        SqlTokenKind.Function => Function,
        SqlTokenKind.Operator => Operator,
        SqlTokenKind.QuotedIdentifier => Quoted,
        _ => null,
    };

    /// <summary>The spans to style for <paramref name="tokens"/>; plain kinds produce none.</summary>
    public static List<(int Start, int Length, Style Style)> Spans(IEnumerable<SqlToken> tokens)
    {
        var spans = new List<(int, int, Style)>();
        foreach (var t in tokens)
        {
            if (For(t.Kind) is { } style) spans.Add((t.Start, t.Length, style));
        }
        return spans;
    }
}
