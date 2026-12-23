using ConsoleForge.Core;
using ConsoleForge.Layout;
using ConsoleForge.Styling;
using ConsoleForge.Widgets;

using Kiln.Assist;
using Kiln.Data.Completion;

namespace Kiln.Views;

/// <summary>
/// The boxes of the editor assists: the hover box and the signature help, drawn as popups over the editor like the completion list
/// (they take no focus, the keys stay with the editor), and the peek dialog.
/// </summary>
internal static class AssistView
{
    // Border, and a column of padding each side.
    private const int Chrome = 4;

    /// <summary>Most columns a hover or signature box is wide, border included.</summary>
    private const int MaxWidth = 90;

    /// <summary>Most parameter rows a vertical signature box shows.</summary>
    private const int MaxParameterRows = 8;

    /// <summary><paramref name="main"/> with the hover box or the signature help over it, when one is showing.</summary>
    public static IWidget Over(KilnModel m, IWidget main)
    {
        var width = Math.Min(MaxWidth, Math.Max(20, m.Width - 4));
        if (m.ActiveHover is { } hover && m.HoverText is { } info) return new ZStack([main, Hover(hover, info, width)]);
        if (m.ActiveSignature is { } sig) return new ZStack([main, Signature(sig, width)]);
        return main;
    }

    private static IWidget Hover(HoverState hover, HoverInfo info, int maxWidth)
    {
        var lines = new List<StyledText> { new StyledText([new StyledSpan(info.Title, Theming.Accent), new StyledSpan("  " + info.Kind, Theming.Muted)]) };
        var inner = maxWidth - Chrome;
        lines.AddRange(info.Lines.SelectMany(l => Wrapped(l.Replace("\t", " "), inner)).Select(l => StyledText.Of(l)));
        var widest = lines.Max(l => l.ToString().Length);
        var width = Math.Min(maxWidth, widest + Chrome);
        var rows = lines.Count;
        var body = new Container(Axis.Vertical, [.. lines.Select(l => (IWidget)new TextBlock(l) { Wrap = false })]);
        return Placed(body, hover.Row, hover.Col, Math.Max(12, width), rows + 2, maxWidth, above: false, inner);
    }

    /// <summary>Most rows one fact takes; a hover is a glance, and a table can have hundreds of columns.</summary>
    private const int MaxFactRows = 6;

    // A fact broken between words into rows no wider than the box, the last one ending in … when there was more.
    internal static List<string> Wrapped(string fact, int width)
    {
        var rows = new List<string>();
        var rest = fact.AsSpan();
        while (rest.Length > width && rows.Count < MaxFactRows - 1)
        {
            var at = rest[..(width + 1)].LastIndexOf(' ');
            var cut = at > 0 ? at : width;
            rows.Add(rest[..cut].TrimEnd().ToString());
            rest = rest[cut..].TrimStart();
        }
        if (rest.Length > width)
        {
            var at = rest[..(width - 1)].LastIndexOf(' ');
            rows.Add(rest[..(at > 0 ? at : width - 2)].TrimEnd().ToString() + " …");
        }
        else rows.Add(rest.ToString());
        return rows;
    }

    private static IWidget Signature(SignatureState sig, int maxWidth)
    {
        var help = sig.Help!;
        var parameters = help.Parameters;
        var active = Style.Default.Bold().Underline(true);
        var open = help.Parenthesized ? help.Callee + "(" : help.Callee + " ";
        var close = help.Parenthesized ? ")" : "";
        var tail = help.Returns is { Length: > 0 } returns ? " → " + returns : "";

        var oneLine = open.Length + parameters.Sum(p => p.Length) + Math.Max(0, parameters.Count - 1) * 2 + close.Length + tail.Length;
        IWidget body;
        int rows;
        int width;
        if (parameters.Count == 0)
        {
            body = new TextBlock(open + "(no parameters)" + tail, Theming.Muted) { Wrap = false };
            (rows, width) = (1, open.Length + 16 + tail.Length);
        }
        else if (oneLine <= maxWidth - Chrome)
        {
            var spans = new List<StyledSpan> { new(open, Style.Default) };
            for (var i = 0; i < parameters.Count; i++)
            {
                if (i > 0) spans.Add(new StyledSpan(", ", Theming.Muted));
                spans.Add(new StyledSpan(parameters[i], i == help.Active ? active : Style.Default));
            }
            spans.Add(new StyledSpan(close, Style.Default));
            if (tail.Length > 0) spans.Add(new StyledSpan(tail, Theming.Muted));
            body = new TextBlock(new StyledText(spans)) { Wrap = false };
            (rows, width) = (1, oneLine);
        }
        else
        {
            // Too wide for one line: the name, then a parameter to a row with the current one marked, scrolled to keep it in view.
            var first = Math.Clamp(help.Active - MaxParameterRows / 2, 0, Math.Max(0, parameters.Count - MaxParameterRows));
            var shown = parameters.Skip(first).Take(MaxParameterRows).ToList();
            var items = new List<IWidget> { new TextBlock(help.Callee + (help.Parenthesized ? "(" : "") + tail, Theming.Muted) { Wrap = false } };
            for (var i = 0; i < shown.Count; i++)
            {
                var isActive = first + i == help.Active;
                items.Add(new TextBlock((isActive ? "▸ " : "  ") + shown[i], isActive ? active : Style.Default) { Wrap = false });
            }
            body = new Container(Axis.Vertical, [.. items]);
            (rows, width) = (items.Count, Math.Max(help.Callee.Length + tail.Length + 1, shown.Max(p => p.Length) + 2));
        }
        // It hangs above the line being typed, off the start of the callee when that is on the same line.
        var col = sig.Row0 == sig.Row ? sig.CalleeCol : 0;
        return Placed(body, sig.Row, col, Math.Min(maxWidth, Math.Max(12, width + Chrome)), rows + 2, maxWidth, above: true, maxWidth - Chrome);
    }

    private static IWidget Placed(IWidget body, int row, int col, int width, int height, int maxWidth, bool above, int inner) =>
        new Popup(new BorderBox("", Padded(body), Theming.Border(false)), anchorKey: KilnView.EditorKey)
        {
            AnchorText = (row, col),
            // Lines the text up with the word: the border and the padding come first.
            AnchorCol = -2,
            Prefer = above ? PopupSide.Above : PopupSide.Below,
            ChildWidth = width,
            ChildHeight = height,
            MaxWidth = maxWidth,
            MaxHeight = height,
        };

    // The column of padding each side that Chrome counts.
    private static IWidget Padded(IWidget body)
    {
        static IWidget Blank() => new TextBlock("") { Width = SizeConstraint.Fixed(1) };
        return new Container(Axis.Horizontal, [Blank(), body, Blank()]);
    }

    /// <summary>The peek dialog: the definition, scrolled with the arrow keys.</summary>
    public static IWidget Peek(KilnModel m, PeekOverlay peek)
    {
        var width = Math.Min(m.Width - 4, 120);
        var rows = Math.Max(3, Math.Min(PeekOverlay.Rows, m.Height - 8));
        var hint = new TextBlock(" ↑/↓ PgUp/PgDn scroll · enter opens in a new buffer · esc closes", Theming.Muted) { Wrap = false };
        IWidget body;
        if (peek.Error is { } error)
            body = new TextBlock(" " + error, Theming.Error) { Wrap = true, Height = SizeConstraint.Fixed(rows) };
        else if (peek.Definition is null || peek.Lines is null || peek.Scroll is not { } scroll)
            body = new TextBlock(" reading…", Theming.Muted) { Wrap = false, Height = SizeConstraint.Fixed(rows) };
        else
        {
            var view = scroll.WithViewport(rows);
            // The arrow keys move a row that is not marked: this is reading, not choosing. So the list is drawn with no row,
            // and only the scroll offset keeps the place.
            var list = new List(peek.Lines.Select(l => l.ToString()).ToList(), selectedIndex: -1, scrollOffset: view.ScrollOffset)
            {
                StyledItems = peek.Lines,
                Style = Style.Default,
                Height = SizeConstraint.Fixed(rows),
            };
            body = list;
        }
        var title = peek.Definition is { } d ? $"{d.Description} {d.Schema}.{d.Name} · {d.Database}" : peek.Title;
        return OverlayView.Dialog(m, title, new Container(Axis.Vertical, [body, hint]), width, rows + 3);
    }
}
