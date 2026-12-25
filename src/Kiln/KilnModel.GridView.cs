using ConsoleForge.Core;

using Kiln.Keys;
using Kiln.Results;

namespace Kiln;

// Sorting and filtering the result grid, client side: the rows are the server's, the grid looks at them through
// a GridView. Copy and export read the same view ("what is on screen is what is copied").
internal sealed partial record KilnModel
{
    private bool GridFilterEditing => Focus == Pane.Results && Results is { Tab: ResultsTab.Results, CurrentSet.FilterInput: not null };

    private Step SortGrid() =>
        Results.Tab == ResultsTab.Results && Results.CurrentSet is { } set ? Shown(GridCommands.Sort(set)) : Say("Nothing in the grid to sort.");

    private Step ClearSort()
    {
        if (Results.Tab != ResultsTab.Results || Results.CurrentSet is not { View.SortColumn: >= 0 } set) return this;
        return Shown(GridCommands.Unsorted(set));
    }

    private Step OpenGridFilter(string? text)
    {
        if (Results.Tab != ResultsTab.Results || Results.CurrentSet is not { } set || set.Columns.Count == 0) return Say("Nothing in the grid to filter.");
        if (text is not null) return Shown(GridCommands.Filter(set, text.Trim()));
        return this with { Results = Results.WithCurrent(GridCommands.OpenFilter(set)) };
    }

    private Step ClearGridFilter()
    {
        if (Results.Tab != ResultsTab.Results || Results.CurrentSet is not { } set) return this;
        if (set.FilterInput is null && set.View.FilterText.Length == 0) return this;
        return Shown(GridCommands.Filter(set, ""));
    }

    private Step Shown((ResultSetState Set, string Notice) done) =>
        (this with { Results = Results.WithCurrent(done.Set) }).Say(done.Notice);

    /// <summary>The filter line has the keyboard: what it takes, or null to let the key through to Kiln's own keys.</summary>
    private Step? GridFilterInput(IMsg msg)
    {
        var set = Results.CurrentSet!;
        var input = set.FilterInput!;
        switch (msg)
        {
            case PasteMsg paste:
                return FilterEdited(set, input.Insert(paste.Text.ReplaceLineEndings("")));
            case KeyMsg given when IsGiven(given):
                return null;
            // Esc ends the filtering altogether, as it does everywhere else a bar is open.
            case KeyMsg { Key: ConsoleKey.Escape }:
                return ClearGridFilter();
            case KeyMsg { Key: ConsoleKey.Enter }:
                return Shown(GridCommands.Filter(set, input.Value.Trim()));
            // Bare letters are the line's; the commands (palette, run, quit, the pane keys) still work.
            case KeyMsg k when (k.Ctrl || k.Alt || k.Key is >= ConsoleKey.F1 and <= ConsoleKey.F24) && CommandFor(k) is not null:
                return null;
            case KeyMsg k:
                return FilterEdited(set, input.HandleKey(k));
        }
        return null;
    }

    private Step FilterEdited(ResultSetState set, TextInputState input)
    {
        var edited = GridCommands.FilterEdited(set, input);
        return ReferenceEquals(edited, set) ? this : this with { Results = Results.WithCurrent(edited) };
    }
}
