using ConsoleForge.Styling;

namespace Kiln.Views;

/// <summary>Styles the views share. Light/dark pairs, so they follow the terminal under <c>Theme.Adaptive</c>.</summary>
internal static class Theming
{
    /// <summary>
    /// The theme Kiln runs with. Its highlight styles (selection, search matches, cursor line, selected rows) are Vim-style
    /// backgrounds that keep each character's own colour; the rows Kiln draws itself take theirs from here too.
    /// </summary>
    public static readonly Theme Theme = Theme.Adaptive;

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

    /// <summary>The tag's label as a chip, so it reads at a glance.</summary>
    public static Style EnvChip(Data.Connections.ConnectionEnvironment environment) => Chip(Env(environment).Bold());

    /// <summary>The Vim mode in the status bar: a chip, green for typing, amber for Visual, accent for the rest.</summary>
    public static Style ModeChip(ConsoleForge.Core.VimMode mode) => mode switch
    {
        ConsoleForge.Core.VimMode.Insert => Chip(Success.Bold()),
        ConsoleForge.Core.VimMode.Visual or ConsoleForge.Core.VimMode.VisualLine => Chip(Warning.Bold()),
        _ => Chip(Accent),
    };

    // Dark text on the light colours a dark terminal gets, light text on the dark ones a light terminal gets.
    private static readonly IColor ChipText = Pair("#FFFFFF", "#1C1C1C");

    /// <summary>
    /// A label on a block of <paramref name="style"/>'s own colour. Set as a background with text that reads on it, not
    /// as reverse video: a reversed label's text is the terminal's background, which Kiln does not choose.
    /// </summary>
    public static Style Chip(Style style) => style.Fg is { } colour ? style.Background(colour).Foreground(ChipText) : style;

    /// <summary>
    /// A selected row Kiln draws itself (a line of a <c>TextBlock</c>), in the theme's style for a selected row, as
    /// <c>List</c> and <c>Table</c> draw theirs: <paramref name="active"/> while the pane has the keys, dimmer otherwise.
    /// </summary>
    public static Style SelectedRow(bool active) => active ? Theme.SelectedRowStyle : Theme.SelectedRowInactiveStyle;

    /// <summary><paramref name="line"/> as the selected row: the row's background under every span, each keeping its colour.</summary>
    public static StyledText OnSelectedRow(StyledText line, bool active)
    {
        var row = SelectedRow(active);
        return new([.. line.Spans.Select(s => new StyledSpan(s.Text, row.Inherit(s.Style)))]);
    }
}
