using ConsoleForge.Core;
using ConsoleForge.Layout;
using ConsoleForge.Styling;
using ConsoleForge.Widgets;

using Kiln.History;
using Kiln.Keys;

namespace Kiln.Views;

/// <summary>The query history picker's dialog: filter line, list of runs, the full text of the highlighted one.</summary>
internal static class HistoryView
{
    /// <summary>Width and height the dialog asks for; a smaller window shrinks it.</summary>
    public const int DialogWidth = 110, DialogHeight = 30;

    /// <summary>The dialog for <paramref name="h"/>.</summary>
    public static IWidget Render(KilnModel m, HistoryOverlay h)
    {
        var matches = h.Matches;
        var total = h.Entries?.Count ?? 0;
        var items = matches.Select(HistoryFilter.Row).ToList();
        var children = new List<IWidget>
        {
            new TextInput(h.Query, "filter by text, database or server") { HasFocus = true },
            new List(items, h.Selection ?? new ListState()) { Height = SizeConstraint.Fixed(HistoryOverlay.Rows) },
            new TextBlock(Rule(h, matches.Count, total), Theming.Muted) { Wrap = false },
            Preview(h),
            new TextBlock(m.KeyLine(KeySurface.History, (null, "enter new buffer"), (KeyCommands.HistoryInsert, "insert at cursor"), (null, "esc cancels")), Theming.Muted) { Wrap = false },
        };
        return OverlayView.Dialog(m, "Query history", new Container(Axis.Vertical, [.. children]), DialogWidth, DialogHeight);
    }

    private static string Rule(HistoryOverlay h, int matches, int total)
    {
        if (h.Error is { } error) return " could not read the history: " + error;
        if (h.Entries is null) return " reading…";
        var count = matches == total ? $"{total}" : $"{matches} of {total}";
        return $" {count} {(total == 1 ? "run" : "runs")}{(h.Skipped > 0 ? $" · {h.Skipped} damaged lines skipped" : "")}";
    }

    private static IWidget Preview(HistoryOverlay h)
    {
        if (h.Highlighted is not { } e)
            return new TextBlock(h.Entries is null ? "" : h.Entries.Count == 0 ? " nothing run yet" : " no match", Theming.Muted) { Wrap = false, Height = SizeConstraint.Flex(1) };

        var header = $" {e.Database} on {e.Server} · {e.Rows:N0} {(e.Rows == 1 ? "row" : "rows")} · {HistoryFilter.Duration(e.DurationMs)} · {HistoryFilter.Stamp(e)} · {Outcome(e.Status)}\n";
        var spans = new List<StyledSpan>
        {
            new(header, e.Status == HistoryStatus.Error ? Theming.Error : Theming.Muted),
            // A tab would be a control character to the renderer.
            new(e.Text.Replace("\t", "    ").ReplaceLineEndings("\n"), Style.Default),
        };
        return new TextBlock(new StyledText(spans)) { Wrap = false, Height = SizeConstraint.Flex(1) };
    }

    private static string Outcome(HistoryStatus status) => status switch
    {
        HistoryStatus.Error => "error",
        HistoryStatus.Cancelled => "cancelled",
        _ => "ok",
    };
}
