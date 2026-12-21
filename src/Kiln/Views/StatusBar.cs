using System.Globalization;

using ConsoleForge.Layout;
using ConsoleForge.Styling;
using ConsoleForge.Widgets;

namespace Kiln.Views;

/// <summary>The bottom line: connection, run state, parse errors, file and cursor position.</summary>
internal static class StatusBar
{
    /// <summary>The status bar widget.</summary>
    public static IWidget Render(KilnModel m) => new Container(Axis.Horizontal,
    [
        new TextBlock(Left(m), Theming.Bar) { Wrap = false, Width = SizeConstraint.Flex(1) },
        new TextBlock(Right(m), Theming.Bar) { Wrap = false, Width = SizeConstraint.Auto },
    ])
    { Height = SizeConstraint.Fixed(1), Style = Theming.Bar };

    /// <summary>Left side of the bar as text.</summary>
    public static string Left(KilnModel m)
    {
        var parts = new List<string>();
        if (m.Info is { } info) parts.Add($"{info.Server} · {info.Database} · spid {info.Spid}");
        parts.Add(m.Notice ?? State(m));
        if (m.Editor.Errors.Count > 0)
        {
            var n = m.Editor.Errors.Count;
            parts.Add($"✗ {n} parse error{(n == 1 ? "" : "s")}");
            if (m.Editor.ErrorOn(m.Editor.Text.CursorRow + 1) is { } here) parts.Add(here.Message);
        }
        return " " + string.Join("  │  ", parts);
    }

    /// <summary>Right side of the bar as text.</summary>
    public static string Right(KilnModel m) =>
        $" {m.Editor.DisplayName}{(m.Editor.IsDirty ? " [+]" : "")}  │  Ln {m.Editor.Text.CursorRow + 1}, Col {m.Editor.Text.CursorCol + 1} ";

    private static string State(KilnModel m)
    {
        if (m.Run is { } run)
            return (run.Cancelling ? "cancelling " : "▶ running ") + Elapsed(run.Elapsed);
        return m.Last switch
        {
            null => "ready",
            { Failure: not null } => "✗ failed to run",
            { Cancelled: true } l => $"cancelled after {Elapsed(l.Elapsed)}",
            var l => $"{(l.Errors > 0 ? "✗" : "✓")} {Elapsed(l.Elapsed)} · {l.Rows.ToString("N0", CultureInfo.InvariantCulture)} rows"
                + (l.Errors > 0 ? $" · {l.Errors} error{(l.Errors == 1 ? "" : "s")}" : ""),
        };
    }

    /// <summary>Elapsed time as <c>0:03.2</c>, or <c>0.21s</c> under a second.</summary>
    public static string Elapsed(TimeSpan t) => t.TotalSeconds < 1
        ? t.TotalSeconds.ToString("0.00", CultureInfo.InvariantCulture) + "s"
        : $"{(int)t.TotalMinutes}:{t.Seconds:00}.{t.Milliseconds / 100}";
}
