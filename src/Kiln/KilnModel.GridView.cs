using System.Globalization;

using ConsoleForge.Core;

using Kiln.Keys;
using Kiln.Results;

namespace Kiln;

// Sorting and filtering the result grid, client side: the rows are the server's, the grid looks at them through
// a GridView. Copy and export read the same view ("what is on screen is what is copied").
internal sealed partial record KilnModel
{
    /// <summary>
    /// Most rows a set can have for the filter to be applied as it is typed. Past it the filter is applied at Enter: each
    /// keystroke would look at every cell of a set that size.
    /// </summary>
    public const int LiveFilterRows = 20_000;

    private bool GridFilterEditing => Focus == Pane.Results && Results is { Tab: ResultsTab.Results, CurrentSet.FilterInput: not null };

    private Step SortGrid()
    {
        if (Results.Tab != ResultsTab.Results || Results.CurrentSet is not { Rows.Count: > 0 } set) return Say("Nothing in the grid to sort.");
        if (set.Grid.SelectedColumn < 1) return Say("Move to a data column to sort by it.");
        var column = set.Grid.SelectedColumn - 1;
        var name = set.Columns[column].DisplayName;

        // Ascending, then descending, then off; another column starts over at ascending.
        var view = set.View;
        if (view.SortColumn != column) return Sorted(set, column, false, $"Sorted by {name}, ascending");
        if (!view.Descending) return Sorted(set, column, true, $"Sorted by {name}, descending");
        return Sorted(set, -1, false, "Sort off");
    }

    private Step ClearSort()
    {
        if (Results.Tab != ResultsTab.Results || Results.CurrentSet is not { View.SortColumn: >= 0 } set) return this;
        return Sorted(set, -1, false, "Sort off");
    }

    private Step Sorted(ResultSetState set, int column, bool descending, string notice) =>
        (this with { Results = Results.WithCurrent(set.WithView(column, descending, set.View.FilterText)) }).Say(notice);

    private Step OpenGridFilter(string? text)
    {
        if (Results.Tab != ResultsTab.Results || Results.CurrentSet is not { } set || set.Columns.Count == 0) return Say("Nothing in the grid to filter.");
        if (text is not null) return Filtered(set with { FilterInput = null }, text.Trim());
        return this with { Results = Results.WithCurrent(set with { FilterInput = new TextInputState(set.View.FilterText) }) };
    }

    private Step ClearGridFilter()
    {
        if (Results.Tab != ResultsTab.Results || Results.CurrentSet is not { } set) return this;
        if (set.FilterInput is null && set.View.FilterText.Length == 0) return this;
        return Filtered(set with { FilterInput = null }, "");
    }

    private Step Filtered(ResultSetState set, string text)
    {
        var next = set.WithView(set.View.SortColumn, set.View.Descending, text);
        var model = this with { Results = Results.WithCurrent(next) };
        if (text.Length == 0) return model.Say("Filter cleared");
        return next.View.Filter is null
            ? model.Say("Nothing to filter by yet: give some text, or column:text, column=value.")
            : model.Say($"{next.ViewCount.ToString("N0", CultureInfo.InvariantCulture)} of {next.Rows.Count.ToString("N0", CultureInfo.InvariantCulture)} rows");
    }

    /// <summary>The filter line has the keyboard: what it takes, or null to let the key through to Kiln's own keys.</summary>
    private Step? GridFilterInput(IMsg msg)
    {
        var set = Results.CurrentSet!;
        var input = set.FilterInput!;
        switch (msg)
        {
            case PasteMsg paste:
                return FilterEdited(set, input.Insert(paste.Text.ReplaceLineEndings("")));
            // Esc ends the filtering altogether, as it does everywhere else a bar is open.
            case KeyMsg { Key: ConsoleKey.Escape }:
                return ClearGridFilter();
            case KeyMsg { Key: ConsoleKey.Enter }:
                return Filtered(set with { FilterInput = null }, input.Value.Trim());
            // Bare letters are the line's; the commands (palette, run, quit, the pane keys) still work.
            case KeyMsg k when (k.Ctrl || k.Alt || k.Key is >= ConsoleKey.F1 and <= ConsoleKey.F12) && KilnKeys.For(KeyContext).Handle(k) is not null:
                return null;
            case KeyMsg k:
                return FilterEdited(set, input.HandleKey(k));
        }
        return null;
    }

    private Step FilterEdited(ResultSetState set, TextInputState input)
    {
        if (ReferenceEquals(input, set.FilterInput)) return this;
        var edited = set with { FilterInput = input };
        // Live while the set is small enough that a keystroke is cheap.
        if (set.Rows.Count <= LiveFilterRows && input.Value.Trim() != set.View.FilterText)
            edited = edited.WithView(set.View.SortColumn, set.View.Descending, input.Value.Trim());
        return this with { Results = Results.WithCurrent(edited) };
    }
}
