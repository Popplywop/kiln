using ConsoleForge.Styling;

namespace Kiln.Views;

/// <summary>Styles the views share. Light/dark pairs, so they follow the terminal under <c>Theme.Adaptive</c>.</summary>
internal static class Theming
{
    private static IColor Pair(string light, string dark) => Color.Adaptive(Color.FromHex(light), Color.FromHex(dark));

    private static readonly IColor ErrorColor = Pair("#CC0000", "#FF6B6B");
    private static readonly IColor SuccessColor = Pair("#007700", "#4EC9B0");
    private static readonly IColor WarningColor = Pair("#B35900", "#E5C07B");

    /// <summary>Errors.</summary>
    public static readonly Style Error = Style.Default.Foreground(ErrorColor);

    /// <summary>Secondary text.</summary>
    public static readonly Style Muted = Style.Default.Foreground(Pair("#888888", "#8A8A8A"));

    /// <summary>Good news.</summary>
    public static readonly Style Success = Style.Default.Foreground(SuccessColor);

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
    public static readonly Style Warning = Style.Default.Foreground(WarningColor);

    /// <summary>
    /// The colour of a connection's environment tag: red for production (the error colour, so it is the one thing that
    /// looks wrong), amber for test, green for dev, and plain for none.
    /// </summary>
    public static Style Env(Data.Connections.ConnectionEnvironment environment) => environment switch
    {
        Data.Connections.ConnectionEnvironment.Prod => Error,
        Data.Connections.ConnectionEnvironment.Test => Warning,
        Data.Connections.ConnectionEnvironment.Dev => Success,
        _ => Style.Default,
    };

    /// <summary>
    /// The border of a pane on a tagged connection: the tag's colour whether or not the pane has the keys, so the
    /// warning never dims, with a heavier line for the focused one (the colour no longer says where the keys are).
    /// Untagged: <see cref="Border"/>.
    /// </summary>
    public static Style EnvBorder(Data.Connections.ConnectionEnvironment environment, bool focused) => environment switch
    {
        Data.Connections.ConnectionEnvironment.None => Border(focused),
        _ => Style.Default.Border(focused ? Borders.Thick : Borders.Rounded).BorderForeground(environment switch
        {
            Data.Connections.ConnectionEnvironment.Prod => ErrorColor,
            Data.Connections.ConnectionEnvironment.Test => WarningColor,
            _ => SuccessColor,
        }),
    };

    /// <summary>The tag's label as a reversed chip, so it reads at a glance.</summary>
    public static Style EnvChip(Data.Connections.ConnectionEnvironment environment) => Env(environment).Bold().Reverse(true);

    /// <summary>The Vim mode in the status bar: a reversed chip, green for typing, accent for the rest.</summary>
    public static Style ModeChip(ConsoleForge.Core.VimMode mode) => mode switch
    {
        ConsoleForge.Core.VimMode.Insert => Success.Bold().Reverse(true),
        ConsoleForge.Core.VimMode.Visual or ConsoleForge.Core.VimMode.VisualLine => Warning.Bold().Reverse(true),
        _ => Accent.Reverse(true),
    };
}
