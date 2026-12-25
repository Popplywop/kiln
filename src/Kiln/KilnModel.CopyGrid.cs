using ConsoleForge.Core;

using Kiln.Keys;
using Kiln.Results;

namespace Kiln;

// Copying from the result grid beyond the one-key "copy row".
internal sealed partial record KilnModel
{
    // The grid has one cell cursor, no range (TableState has no multi-row selection), so these copy the
    // cursor's cell, row or column, of the rows the sort and filter leave in view; the whole set goes through the export picker (TSV to clipboard).
    private Step CopyFromGrid(GridPart part) =>
        Results.Tab == ResultsTab.Results && Results.CurrentSet is { } set && GridCommands.Copy(set, part) is var (text, notice)
            ? Copied(text, notice)
            : Say("Nothing in the grid to copy.");

    private Step Copied(string text, string notice) =>
        text.Length > ClipboardLimit
            ? Say($"Too much for the clipboard ({text.Length:N0} characters); export to a file with {Press(KeyCommands.Export)}.", error: true)
            : (Say(notice), Cmd.SetClipboard(text));
}
