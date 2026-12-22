using ConsoleForge.Core;
using ConsoleForge.Layout;
using ConsoleForge.Widgets;

namespace Kiln.Views;

/// <summary>The prompt for a run limit of the active buffer.</summary>
internal static class LimitView
{
    /// <summary>The dialog for <paramref name="o"/>.</summary>
    public static IWidget Render(KilnModel m, LimitOverlay o)
    {
        var (title, hint) = o.Limit == RunLimit.Timeout
            ? ("Query timeout", " Seconds a batch may run; 0 for no limit, empty for the default.")
            : ("Max rows", " Rows kept of each result set; 0 for no limit, empty for the default.");
        return OverlayView.Dialog(m, title,
            new Container(Axis.Vertical,
            [
                new TextInput(o.Value, "0") { HasFocus = true },
                o.Error is { } error ? new TextBlock(" " + error, Theming.Error) { Wrap = false } : new TextBlock(hint, Theming.Muted) { Wrap = false },
                new TextBlock("enter to set · esc to cancel", Theming.Muted),
            ]),
            76, 6);
    }
}
