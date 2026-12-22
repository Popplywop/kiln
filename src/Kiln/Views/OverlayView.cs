using ConsoleForge.Core;
using ConsoleForge.Layout;
using ConsoleForge.Styling;
using ConsoleForge.Widgets;

namespace Kiln.Views;

/// <summary>The dialogs drawn over the main screen.</summary>
internal static class OverlayView
{
    /// <summary>The widget for the open overlay.</summary>
    public static IWidget Render(KilnModel m) => m.Overlay switch
    {
        PaletteOverlay p => Dialog(m, "Commands", new CommandPalette(p.State), 60, p.State.Selection.ViewportHeight + 3),
        ConfirmUnsavedOverlay c => Dialog(m,
            "Unsaved changes",
            new Container(Axis.Vertical,
            [
                new TextBlock($"{m.Editor.DisplayName} has unsaved changes."),
                new TextBlock($"[s] save and {Verb(c.Then)}   [d] discard   [c] cancel", Theming.Muted),
            ]),
            56, 5),
        OpenFileOverlay o => OpenFile(o, m),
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
    private static IWidget Dialog(KilnModel m, string title, IWidget body, int width, int height) =>
        new Modal($" {title} ", body, Math.Min(width, Math.Max(20, m.Width - 2)), Math.Min(height, Math.Max(3, m.Height - 2)), style: Theming.Border(true));

    private static string Verb(PendingAction then) => then switch
    {
        QuitAction => "quit",
        NewFileAction => "start new file",
        _ => "open",
    };

    private static IWidget OpenFile(OpenFileOverlay o, KilnModel m)
    {
        var matches = o.Matches;
        var items = matches.Select(e => e.Name + (e.IsDirectory ? "/" : "")).ToList();
        var dir = o.ListedDirectory ?? o.Requested ?? o.BaseDirectory;
        // Until the user moves the highlight Enter opens the typed text, so no row looks chosen.
        var selected = o.Picked ? Style.Default.Reverse(true) : Style.Default;
        var body = new List<IWidget>
        {
            new TextInput(o.Path, "path/to/script.sql") { HasFocus = o.Reading is null },
            new TextBlock(" in " + dir + (o.Entries is null ? " …" : ""), Theming.Muted) { Wrap = false },
            new List(items, o.Selection ?? new ListState(), selectedItemStyle: selected) { Height = SizeConstraint.Fixed(OpenFileOverlay.Rows) },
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
