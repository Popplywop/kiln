using ConsoleForge.Core;
using ConsoleForge.Layout;
using ConsoleForge.Styling;
using ConsoleForge.Widgets;

using Kiln.Data.Connections;

namespace Kiln.Views;

/// <summary>The dialogs drawn over the main screen.</summary>
internal static class OverlayView
{
    /// <summary>The widget for the open overlay.</summary>
    public static IWidget Render(KilnModel m) => m.Overlay switch
    {
        PaletteOverlay p => Dialog(m, "Commands", new CommandPalette(p.State), 60, p.State.Selection.ViewportHeight + 3),
        ConfirmUnsavedOverlay { Dirty: { } dirty } c => ConfirmMany(m, dirty, c.Then),
        ConfirmUnsavedOverlay c => Dialog(m,
            "Unsaved changes",
            new Container(Axis.Vertical,
            [
                new TextBlock($"{m.Editor.DisplayName} has unsaved changes."),
                new TextBlock($"[s] save and {Verb(c.Then)}   [d] discard   [c] cancel", Theming.Muted) { Wrap = false },
            ]),
            62, 5, dim: true),
        ConfirmRunningOverlay => Dialog(m,
            "Query running",
            new Container(Axis.Vertical,
            [
                new TextBlock($"A query is running in {m.Editor.DisplayName}."),
                new TextBlock("[y] cancel it and close   [n] keep the buffer", Theming.Muted) { Wrap = false },
            ]),
            62, 5, dim: true),
        ConfirmTransactionOverlay t => SafetyView.Transactions(m, t),
        ConfirmDangerousOverlay d => SafetyView.Dangerous(m, d),
        Debugging.DebugEndOverlay e => DebugView.End(m, e),
        Debugging.WatchPromptOverlay w => DebugView.WatchPrompt(m, w),
        BuffersOverlay b => Buffers(m, b),
        PeekOverlay p => AssistView.Peek(m, p),
        OpenFileOverlay o => OpenFile(o, m),
        HistoryOverlay h => HistoryView.Render(m, h),
        PickerOverlay p => Dialog(m, p.Title, new CommandPalette(p.State), 60, p.State.Selection.ViewportHeight + 3),
        ExportPathOverlay e => ExportView.Render(m, e),
        CellViewerOverlay v => CellViewerView.Render(m, v),
        Activity.ActivityOverlay a => ActivityView.Render(m, a),
        ConnectPasswordOverlay pw => Dialog(m,
            "Password",
            new Container(Axis.Vertical,
            [
                new TextBlock($" {pw.Target.UserName} on {pw.Target.DisplayName}", Theming.Muted) { Wrap = false },
                new TextInput(pw.Password) { MaskChar = '•', HasFocus = true },
                new TextBlock(" Used for this connection only; never saved.", Theming.Muted) { Wrap = false },
                new TextBlock("enter to connect · esc to cancel", Theming.Muted),
            ]),
            62, 7),
        SaveProfileOverlay p => Dialog(m,
            "Save connection",
            new Container(Axis.Vertical,
            [
                new TextInput(p.Name, "name") { HasFocus = true },
                p.Error is { } error
                    ? new TextBlock(" " + error, Theming.Error) { Wrap = false }
                    : new TextBlock(" Saves server, database and login; never the password.", Theming.Muted) { Wrap = false },
                new TextBlock("enter to save · esc to cancel", Theming.Muted),
            ]),
            62, 6),
        LimitOverlay l => LimitView.Render(m, l),
        SaveAsOverlay a => Dialog(m,
            "Save as",
            new Container(Axis.Vertical,
            [
                new TextInput(a.Path, "path/to/script.sql") { HasFocus = true },
                new TextBlock("enter to save · esc to cancel", Theming.Muted),
            ]),
            60, 5),
        _ => new TextBlock(""),
    };

    /// <summary>
    /// A dialog in the same rounded box as the panes, in the focus colour: it has the keys while it is open.
    /// It keeps a column of margin on each side of a narrow window, and does not grow past what it asked for.
    /// </summary>
    internal static IWidget Dialog(KilnModel m, string title, IWidget body, int width, int height, bool dim = false) =>
        new Modal($" {title} ", body, Math.Min(width, Math.Max(20, m.Width - 2)), Math.Min(height, Math.Max(3, m.Height - 2)), style: Theming.Border(true))
        {
            // The questions about what would be lost dim the screen behind them, so what they are about is the one
            // thing at full strength; the palette and prompts leave it as it is.
            Backdrop = dim ? ModalBackdrop.Dim : ModalBackdrop.None,
        };

    // One question for every buffer with unsaved changes, named so the user can see what would be lost.
    private static IWidget ConfirmMany(KilnModel m, IReadOnlyList<int> dirty, PendingAction then)
    {
        var names = m.AllBuffers.Select((b, i) => (b, i)).Where(x => dirty.Contains(x.b.Id)).Select(x => $" {x.i + 1}  {x.b.Editor.DisplayName}").ToList();
        const int Shown = 8;
        var lines = new List<IWidget> { new TextBlock($"{dirty.Count} buffers have unsaved changes:") };
        lines.AddRange(names.Take(Shown).Select(n => (IWidget)new TextBlock(n, Theming.Warning) { Wrap = false }));
        if (names.Count > Shown) lines.Add(new TextBlock($" … and {names.Count - Shown} more", Theming.Muted));
        lines.Add(new TextBlock($"[s] save all and {Verb(then)}   [d] discard all   [c] cancel", Theming.Muted) { Wrap = false });
        return Dialog(m, "Unsaved changes", new Container(Axis.Vertical, [.. lines]), 64, lines.Count + 2, dim: true);
    }

    private static IWidget Buffers(KilnModel m, BuffersOverlay overlay)
    {
        var tabs = m.Tabs;
        var items = tabs.Select(t => $"{t.Number,2}  {t.Name}{(t.Dirty ? " ●" : "")}{(t.Running ? " ▶" : "")}{(t.Database is { } db ? "   " + db : "")}{(t.Env == ConnectionEnvironment.None ? "" : "  " + t.Env.Label())}{(t.Transactions > 0 ? $"  TRAN {t.Transactions}" : "")}").ToList();
        var rows = Math.Min(items.Count, BuffersOverlay.Rows);
        return Dialog(m, "Buffers",
            new Container(Axis.Vertical,
            [
                new List(items, overlay.Selection) { Height = SizeConstraint.Fixed(rows) },
                new TextBlock("enter or 1-9 switches · esc cancels", Theming.Muted) { Wrap = false },
            ]),
            56, rows + 4, dim: true);
    }

    private static string Verb(PendingAction then) => then switch
    {
        QuitAction => "quit",
        CloseBufferAction => "close the buffer",
        _ => "open",
    };

    private static IWidget OpenFile(OpenFileOverlay o, KilnModel m)
    {
        var matches = o.Matches;
        var items = matches.Select(e => e.Name + (e.IsDirectory ? "/" : "")).ToList();
        var dir = o.ListedDirectory ?? o.Requested ?? o.BaseDirectory;
        // Until the user moves the highlight Enter opens the typed text, so no row looks chosen. An unset row style is the
        // theme's, not none, so it is the row that is left out.
        var selection = o.Selection ?? new ListState();
        var body = new List<IWidget>
        {
            new TextInput(o.Path, "path/to/script.sql") { HasFocus = o.Reading is null },
            new TextBlock(" in " + dir + (o.Entries is null ? " …" : ""), Theming.Muted) { Wrap = false },
            new List(items, selection) { Height = SizeConstraint.Fixed(OpenFileOverlay.Rows), SelectedIndex = o.Picked ? Math.Clamp(selection.SelectedIndex, 0, Math.Max(0, items.Count - 1)) : -1 },
            o switch
            {
                { Reading: { } r } => new TextBlock(" reading " + Path.GetFileName(r) + "… (esc cancels)", Theming.Muted) { Wrap = false },
                { Error: { } e } => new TextBlock(" " + e, Theming.Error) { Wrap = false },
                { ListError: { } e } => new TextBlock(" " + e, Theming.Muted) { Wrap = false },
                _ when o.Entries is not null && items.Count == 0 => new TextBlock(" no matches", Theming.Muted),
                _ => new TextBlock(" tab completes · ↑/↓ choose · enter opens · esc cancels", Theming.Muted) { Wrap = false },
            },
        };
        return Dialog(m, "Open file", new Container(Axis.Vertical, [.. body]), 78, OpenFileOverlay.Rows + 6);
    }
}
