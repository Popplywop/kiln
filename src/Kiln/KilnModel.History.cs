using ConsoleForge.Core;

using Kiln.History;
using Kiln.Keys;

namespace Kiln;

// Query history: every finished run is appended to a file, and a picker finds an old one again.
internal sealed partial record KilnModel
{
    /// <summary>The file the history lives in.</summary>
    public string HistoryPath { get; init; } = HistoryStore.DefaultPath;

    /// <summary>
    /// What the run that just finished (<paramref name="done"/>) leaves in the history, from the model as it
    /// was before the run's state was cleared. Null with history off, or when there was no run to speak of.
    /// </summary>
    internal HistoryEntry? HistoryEntryFor(RunFinishedMsg done)
    {
        if (!StoredSettings.History || Run is not { } run || Info is not { } info) return null;
        var summary = Last;
        var status = summary switch
        {
            null => HistoryStatus.Error,
            { Cancelled: true } => HistoryStatus.Cancelled,
            { Failure: not null } or { Errors: > 0 } => HistoryStatus.Error,
            _ => HistoryStatus.Success,
        };
        var elapsed = summary?.Elapsed ?? TimeSpan.Zero;
        // The clock is read here only as a fallback: a run that never started has no start time of its own.
        var started = run.Started ?? DateTimeOffset.Now - elapsed;
        return new HistoryEntry(started, info.Server, info.Database, run.Script, (long)elapsed.TotalMilliseconds, summary?.Rows ?? 0, status);
    }

    // The model after a run finished, with the history write that goes with it.
    private Step WithHistory(RunFinishedMsg done, KilnModel next) =>
        HistoryEntryFor(done) is { } entry ? (next, HistoryCommands.Append(HistoryPath, entry)) : next;

    private Step OpenHistory()
    {
        if (!StoredSettings.History) return Say("History is off. Set \"history\": true in settings.json to record runs.");
        return (this with { Overlay = new HistoryOverlay(new TextInputState()) }, HistoryCommands.Load(HistoryPath));
    }

    private Step OnHistoryLoaded(HistoryLoadedMsg loaded)
    {
        if (Overlay is not HistoryOverlay open) return this;
        return this with { Overlay = (open with { Entries = loaded.Entries, Error = loaded.Error, Skipped = loaded.Skipped }).Refitted() };
    }

    private Step UpdateHistory(HistoryOverlay h, IMsg msg)
    {
        switch (msg)
        {
            case KeyMsg { Key: ConsoleKey.Escape }:
                return this with { Overlay = null };
            case KeyMsg { Key: ConsoleKey.Enter }:
                return h.Highlighted is { } open
                    ? (this with { Overlay = null }).NewBuffer(text: open.Text, notice: "Opened from history")
                    : this;
            // Tab and not Alt+Enter: it is a dialog with one text line, so Tab has nothing else to do.
            case KeyMsg { Key: ConsoleKey.Tab }:
                {
                    if (h.Highlighted is not { } insert) return this;
                    var (model, cmd) = EditedWith(Editor.Insert(insert.Text, out var changed), changed);
                    return (model with { Overlay = null, Focus = Pane.Editor, Maximized = model.Maximized == Pane.Results ? null : model.Maximized }, cmd);
                }
            case KeyMsg { Key: ConsoleKey.UpArrow or ConsoleKey.DownArrow or ConsoleKey.PageUp or ConsoleKey.PageDown } move:
                return this with { Overlay = h with { Selection = (h.Selection ?? new ListState()).HandleKey(move) } };
            case KeyMsg key:
                return Filtered(h, h.Query.HandleKey(key));
            case PasteMsg paste:
                return Filtered(h, h.Query.Insert(paste.Text.ReplaceLineEndings(" ")));
        }
        return this;
    }

    private Step Filtered(HistoryOverlay h, TextInputState query) =>
        ReferenceEquals(query, h.Query) ? this : this with { Overlay = (h with { Query = query }).Refitted() };
}
