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

    /// <summary>The status bar.</summary>
    public static readonly Style Bar = Style.Default.Reverse(true);
}
