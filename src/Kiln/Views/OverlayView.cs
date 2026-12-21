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
        PaletteOverlay p => new Modal("Commands", new CommandPalette(p.State), 60, p.State.Selection.ViewportHeight + 3),
        ConfirmQuitOverlay => new Modal(
            "Unsaved changes",
            new Container(Axis.Vertical,
            [
                new TextBlock($"{m.Editor.DisplayName} has unsaved changes."),
                new TextBlock("[s] save and quit   [d] discard   [c] cancel", Theming.Muted),
            ]),
            56, 5),
        SaveAsOverlay a => new Modal(
            "Save as",
            new Container(Axis.Vertical,
            [
                new TextInput(a.Path, "path/to/script.sql") { HasFocus = true },
                new TextBlock("enter to save · esc to cancel", Theming.Muted),
            ]),
            60, 5),
        _ => new TextBlock(""),
    };
}
