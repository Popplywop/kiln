using ConsoleForge.Core;
using ConsoleForge.Layout;
using ConsoleForge.Styling;
using ConsoleForge.Widgets;

using Kiln.Completion;
using Kiln.Data.Completion;

namespace Kiln.Views;

/// <summary>
/// The completion list: a rounded box over everything else, hanging off the start of the word being
/// completed in the editor. A <see cref="Popup"/> takes no focus, so the keys stay with the editor and the
/// model sends the list its own (see <c>KilnModel.CompletionInput</c>).
/// </summary>
internal static class CompletionView
{
    /// <summary>Columns before a label: the marker, and a space.</summary>
    private const int MarkerColumns = 2;

    // Border, and the list's one column of padding.
    private const int Chrome = 2;

    /// <summary><paramref name="main"/> with the list over it when one is open.</summary>
    public static IWidget Over(KilnModel m, IWidget main) =>
        m.ActiveCompletion is { } open ? new ZStack([main, Render(open)]) : main;

    /// <summary>The marker for a kind of candidate: one narrow letter, coloured, so a column of them reads at a glance.</summary>
    internal static (string Marker, Style Style) MarkerFor(CompletionKind kind) => kind switch
    {
        CompletionKind.Keyword => ("k", Theming.Muted),
        CompletionKind.Schema => ("s", Theming.Accent),
        CompletionKind.Table => ("t", Theming.Accent),
        CompletionKind.View => ("v", Theming.Accent),
        CompletionKind.Column => ("c", Theming.Success),
        CompletionKind.Function => ("f", Theming.Warning),
        CompletionKind.Procedure => ("p", Theming.Warning),
        CompletionKind.Alias => ("a", Theming.Success),
        CompletionKind.Database => ("d", Theming.Accent),
        CompletionKind.LinkedServer => ("l", Theming.Accent),
        CompletionKind.Status => ("…", Theming.Muted),
        _ => ("»", Theming.Muted),
    };

    private static IWidget Render(CompletionState open)
    {
        var rows = Math.Min(open.Items.Count, CompletionState.Rows);

        var items = new List<StyledText>(open.Items.Count);
        var widest = 0;
        foreach (var item in open.Items)
        {
            var (marker, markerStyle) = MarkerFor(item.Kind);
            // A status row ("loading…") is not a candidate: all of it is dimmed.
            var spans = new List<StyledSpan> { new(marker + " ", markerStyle), new(item.Label, item.Kind == CompletionKind.Status ? Theming.Muted : Style.Default) };
            var width = MarkerColumns + item.Label.Length;
            if (item.Detail is { Length: > 0 } detail)
            {
                // The label is never cut for the detail: what is dimmed goes first.
                spans.Add(new StyledSpan("  " + detail, Theming.Muted));
                width += 2 + detail.Length;
            }
            widest = Math.Max(widest, width);
            items.Add(new StyledText(spans));
        }

        var list = new List(open.Items.Select(i => i.Label).ToList(), open.Pick.SelectedIndex)
        {
            StyledItems = items,
            ScrollOffset = open.Pick.ScrollOffset,
            Style = Style.Default,
            // With nothing to pick (only "loading…") no row is highlighted. Otherwise the theme's selected-row background.
            SelectedIndex = open.Choices == 0 ? -1 : Math.Clamp(open.Pick.SelectedIndex, 0, Math.Max(0, open.Items.Count - 1)),
        };
        return new Popup(new BorderBox("", list, Theming.Border(true)), anchorKey: Views.KilnView.EditorKey)
        {
            AnchorText = (open.Row, open.StartCol),
            // The label starts after the border, the padding and the marker: line it up with the word it replaces.
            AnchorCol = -(Chrome + MarkerColumns),
            ChildWidth = Math.Min(CompletionState.MaxWidth, Math.Max(16, widest + Chrome * 2)),
            ChildHeight = rows + 2,
            MaxWidth = CompletionState.MaxWidth,
            MaxHeight = CompletionState.Rows + 2,
        };
    }
}
