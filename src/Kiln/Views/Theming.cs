using ConsoleForge.Styling;

namespace Kiln.Views;

/// <summary>Styles the views share. Light/dark pairs, so they follow the terminal under <c>Theme.Adaptive</c>.</summary>
internal static class Theming
{
    private static IColor Pair(string light, string dark) => Color.Adaptive(Color.FromHex(light), Color.FromHex(dark));

    /// <summary>Errors.</summary>
    public static readonly Style Error = Style.Default.Foreground(Pair("#CC0000", "#FF6B6B"));

    /// <summary>Secondary text.</summary>
    public static readonly Style Muted = Style.Default.Foreground(Pair("#888888", "#8A8A8A"));

    /// <summary>Good news.</summary>
    public static readonly Style Success = Style.Default.Foreground(Pair("#007700", "#4EC9B0"));

    /// <summary>Emphasis that is not an error.</summary>
    public static readonly Style Accent = Style.Default.Foreground(Pair("#0066CC", "#4EC9B0")).Bold();

    /// <summary>A find match. Sets only a background, so the syntax colour of the text shows through.</summary>
    public static readonly Style Match = Style.Default.Background(Pair("#FFE98A", "#5A4A00"));

    /// <summary>The match the editor is on.</summary>
    public static readonly Style CurrentMatch = Style.Default.Background(Pair("#FF9E3D", "#A8550A")).Bold();

    /// <summary>Border of the pane that has the keys.</summary>
    public static readonly IColor FocusedBorder = Pair("#0066CC", "#4EC9B0");

    /// <summary>Border of a pane that does not. Dim enough that the focused one stands out at a glance, on either background.</summary>
    public static readonly IColor IdleBorder = Pair("#B0B0B0", "#5C5C5C");

    /// <summary>A rounded border in the focused or idle colour.</summary>
    public static Style Border(bool focused) =>
        Style.Default.Border(Borders.Rounded).BorderForeground(focused ? FocusedBorder : IdleBorder);

    /// <summary>Something that needs a look but is not wrong, such as unsaved changes.</summary>
    public static readonly Style Warning = Style.Default.Foreground(Pair("#B35900", "#E5C07B"));

    /// <summary>The Vim mode in the status bar: a reversed chip, green for typing, accent for the rest.</summary>
    public static Style ModeChip(ConsoleForge.Core.VimMode mode) => mode switch
    {
        ConsoleForge.Core.VimMode.Insert => Success.Bold().Reverse(true),
        ConsoleForge.Core.VimMode.Visual or ConsoleForge.Core.VimMode.VisualLine => Warning.Bold().Reverse(true),
        _ => Accent.Reverse(true),
    };
}
