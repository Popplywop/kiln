using System.Globalization;

using ConsoleForge.Core;

using Kiln.Data.Export;
using Kiln.Files;
using Kiln.Results;

namespace Kiln;

// Results export: a picker for format and destination, a prompt for the file, the write.
internal sealed partial record KilnModel
{
    /// <summary>
    /// Most characters one clipboard export carries. The clipboard goes through the terminal (OSC 52), and many
    /// terminals and multiplexers drop a payload much past this; a file has no limit.
    /// </summary>
    public const int ClipboardLimit = 256 * 1024;

    private static readonly ExportFormat[] ExportFormats = [ExportFormat.Csv, ExportFormat.Tsv, ExportFormat.Json, ExportFormat.SqlInsert];

    /// <summary>The picker's choices: each format to the clipboard and to a file.</summary>
    internal static IReadOnlyList<CommandPaletteEntry> ExportChoices() =>
    [
        .. ExportFormats.SelectMany(f => new[]
        {
            // A keyless entry would have its description cut short by the palette widget (it subtracts the dialog's own
            // column from the room); the right-hand note avoids that and says what the choice does.
            new CommandPaletteEntry("clipboard", ResultExporter.Label(f) + " to clipboard", Cmd.Msg(new ExportChosenMsg(f, ToFile: false))),
            new CommandPaletteEntry(ResultExporter.Extension(f), ResultExporter.Label(f) + " to file…", Cmd.Msg(new ExportChosenMsg(f, ToFile: true))),
        }),
    ];

    private Step OpenExport()
    {
        if (Results.CurrentSet is not { } set) return Say("No result set to export. Run a query first.");
        var rows = set.ViewCount.ToString("N0", CultureInfo.InvariantCulture);
        return this with { Overlay = new PickerOverlay($"Export {rows} {(set.ViewCount == 1 ? "row" : "rows")}", CommandPaletteState.From(ExportChoices(), ExportChoices().Count)) };
    }

    private Step OnExportChosen(ExportChosenMsg chosen)
    {
        if (Results.CurrentSet is not { } set) return Say("No result set to export.");
        return chosen.ToFile
            ? this with { Overlay = new ExportPathOverlay(chosen.Format, new TextInputState(DefaultExportPath(chosen.Format))) }
            : ExportToClipboard(chosen.Format, set);
    }

    /// <summary>
    /// Where an export goes unless the user says: beside the script (or in the directory Kiln started in) and
    /// named after it, with a number when the run has several result sets.
    /// </summary>
    internal string DefaultExportPath(ExportFormat format)
    {
        var name = Editor.Path is { } path ? Path.GetFileNameWithoutExtension(path) : "results";
        if (Results.Sets.Count > 1) name += "-" + (Results.Current + 1).ToString(CultureInfo.InvariantCulture);
        return Path.Combine(BaseDirectory, name + ResultExporter.Extension(format));
    }

    private Step ExportToClipboard(ExportFormat format, ResultSetState set)
    {
        var (text, summary) = ResultExporter.ToText(format, set.Columns, set.Visible, new ExportOptions(MaxChars: ClipboardLimit));
        var label = ResultExporter.Label(format);
        var rows = summary.Rows.ToString("N0", CultureInfo.InvariantCulture);
        var notice = summary.Truncated
            ? $"Copied {rows} of {set.ViewCount:N0} rows as {label}: that is all the clipboard takes; export to a file for the rest."
            : $"Copied {rows} {(summary.Rows == 1 ? "row" : "rows")} as {label}" + (set.Completed ? "" : " so far (the query is still running)");
        return (Say(notice), Cmd.SetClipboard(text));
    }

    private Step ExportToFile(ExportPathOverlay o, bool overwrite)
    {
        if (Results.CurrentSet is not { } set) return (this with { Overlay = null }).Say("No result set to export.");
        var typed = o.Path.Value.Trim();
        if (typed.Length == 0) return this;
        var full = PathPrompt.Resolve(typed, BaseDirectory, HomeDirectory);
        return (this with { Overlay = o with { Writing = true, ConfirmOverwrite = false, Error = null } },
            ExportCommands.ToFile(full, o.Format, set.Columns, set.Visible, overwrite));
    }

    private Step OnExportDone(ExportDoneMsg done)
    {
        var rows = done.Rows.ToString("N0", CultureInfo.InvariantCulture);
        var closed = Overlay is ExportPathOverlay ? this with { Overlay = null } : this;
        return closed.Say($"Exported {rows} {(done.Rows == 1 ? "row" : "rows")} to {done.Path}");
    }

    private Step OnExportExists(ExportExistsMsg exists) =>
        Overlay is ExportPathOverlay o ? this with { Overlay = o with { Writing = false, ConfirmOverwrite = true, Path = new TextInputState(exists.Path) } } : this;

    private Step OnExportFailed(ExportFailedMsg failed) =>
        Overlay is ExportPathOverlay o
            ? this with { Overlay = o with { Writing = false, ConfirmOverwrite = false, Error = failed.Error } }
            : Say("Export failed: " + failed.Error, error: true);

    private Step UpdateExportPath(ExportPathOverlay o, IMsg msg)
    {
        // Esc leaves at any point; a write already started finishes and reports in the status bar.
        if (msg is KeyMsg { Key: ConsoleKey.Escape })
            return o.ConfirmOverwrite ? this with { Overlay = o with { ConfirmOverwrite = false } } : this with { Overlay = null };
        if (o.Writing) return this;

        if (o.ConfirmOverwrite)
        {
            return (msg as KeyMsg)?.Character?.ToString().ToLowerInvariant() switch
            {
                "y" => ExportToFile(o, overwrite: true),
                "n" => this with { Overlay = o with { ConfirmOverwrite = false } },
                _ => this,
            };
        }

        switch (msg)
        {
            case KeyMsg { Key: ConsoleKey.Enter }:
                return ExportToFile(o, overwrite: false);
            case KeyMsg k:
                return this with { Overlay = o with { Path = o.Path.HandleKey(k), Error = null } };
            case PasteMsg p:
                return this with { Overlay = o with { Path = o.Path.Insert(p.Text.ReplaceLineEndings("")), Error = null } };
        }
        return this;
    }

    private Step UpdatePicker(PickerOverlay p, IMsg msg)
    {
        if (msg is not KeyMsg k) return this;
        var (state, cmd) = p.State.Handle(k);
        return (this with { Overlay = state is null ? null : p with { State = state } }, cmd);
    }
}
