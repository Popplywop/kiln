using System.Globalization;

using ConsoleForge.Core;
using ConsoleForge.Layout;
using ConsoleForge.Styling;
using ConsoleForge.Widgets;

using Kiln.Data.Connections;
using Kiln.Keys;

namespace Kiln.Views;

/// <summary>The bottom line: connection, run state, parse errors, file and cursor position.</summary>
internal static class StatusBar
{
    /// <summary>The status bar widget: coloured segments on the terminal's own background, as lazygit draws it.</summary>
    public static IWidget Render(KilnModel m) => new Container(Axis.Horizontal,
    [
        new TextBlock(Styled(LeftSegments(m)), Style.Default) { Wrap = false, Width = SizeConstraint.Flex(1) },
        new TextBlock(Styled(RightSegments(m)), Style.Default) { Wrap = false, Width = SizeConstraint.Auto },
    ])
    { Height = SizeConstraint.Fixed(1) };

    private static StyledText Styled(IEnumerable<(string Text, Style Style)> segments) =>
        new([.. segments.Select(s => new StyledSpan(s.Text, s.Style))]);

    /// <summary>
    /// Vim's <c>:</c> or <c>/</c> line, which takes the last row (where the help bar is) while it is
    /// being typed, as in Vim, with the cursor in it.
    /// </summary>
    public static IWidget CommandLine(char prompt, VimState vim) => new Container(Axis.Horizontal,
    [
        new TextBlock(prompt.ToString(), Style.Default) { Wrap = false, Width = SizeConstraint.Fixed(1) },
        new TextInput(vim.CommandInput) { HasFocus = true },
    ])
    { Height = SizeConstraint.Fixed(1) };

    /// <summary>Left side of the bar as text.</summary>
    public static string Left(KilnModel m) => string.Concat(LeftSegments(m).Select(s => s.Text));

    /// <summary>Right side of the bar as text.</summary>
    public static string Right(KilnModel m) => string.Concat(RightSegments(m).Select(s => s.Text));

    // The mode is a chip in the colour of what the keys do, the connection is plain, and
    // the run state and errors take the colours they have in the results. The text is the same as
    // it was in one colour, so Left and Right stay the source of what the bar says.
    private static IEnumerable<(string Text, Style Style)> LeftSegments(KilnModel m)
    {
        var parts = new List<(string Text, Style Style)>();
        // First, as in Vim: what the editor is doing matters more than where it is connected.
        if (m.Editor.Vim is { } vim)
        {
            parts.Add(($" {vim.Label}{(m.WindowPrefix ? " ^W" : vim.PendingKeys.Length > 0 ? " " + vim.PendingKeys : "")} ", Theming.ModeChip(vim.Mode)));
            if (vim.Message.Length > 0) parts.Add((vim.Message, Style.Default));
        }
        // A buffer opens its own session on its first run, so until then there is no SPID to show.
        // A tagged connection says so and takes the tag's colour: production is the one thing that looks wrong.
        if (m.Info is { } info)
        {
            var env = m.Env;
            parts.Add(((env == Data.Connections.ConnectionEnvironment.None ? "" : env.Label() + " · ") + $"{info.Server} · {info.Database}" + (info.Spid > 0 ? $" · spid {info.Spid}" : " · connects on run"),
                env == Data.Connections.ConnectionEnvironment.None ? Theming.Accent : Theming.Env(env).Bold()));
        }
        // A transaction left open holds locks and is rolled back by closing: never to be forgotten.
        if (DebugView.Status(m) is { } debugging) parts.Add((debugging, Theming.Chip(Theming.Warning.Bold())));
        if (m.OpenTransactions > 0) parts.Add(($"TRAN {m.OpenTransactions}", Theming.Warning.Bold()));
        parts.Add((m.Notice ?? State(m), m.Notice is null ? StateStyle(m) : Style.Default));
        if (m.IncludeActualPlan) parts.Add(("actual plan on", Theming.Accent));
        if (m.IncludeStatistics) parts.Add(("stats on", Theming.Accent));
        // Queries running in buffers that are not in front, which the state above does not speak of.
        var elsewhere = m.AllBuffers.Where((b, i) => i != m.ActiveIndex && b.IsBusy).Count();
        if (elsewhere > 0) parts.Add(($"▶ {elsewhere} running in {(elsewhere == 1 ? "another buffer" : "other buffers")}", Theming.Success));
        if (m.Editor.Errors.Count > 0)
        {
            var n = m.Editor.Errors.Count;
            var what = m.Editor.Language == Editor.EditorLanguage.Sql ? "parse error" : "problem";
            parts.Add(($"✗ {n} {what}{(n == 1 ? "" : "s")}", m.Editor.Errors.All(e => e.IsWarning) ? Theming.Warning : Theming.Error));
            if (m.Editor.ErrorOn(m.Editor.Text.CursorRow + 1) is { } here) parts.Add((here.Message, here.IsWarning ? Theming.Warning : Theming.Error));
        }

        var first = m.Editor.Vim is not null;
        for (var i = 0; i < parts.Count; i++)
        {
            // The chip is padded, so it needs no margin; every other part starts with a space or a separator.
            if (i == 0 && !first) yield return (" ", Style.Default);
            else if (i > 0) yield return (i == 1 && first ? " " : "  │  ", Theming.Muted);
            yield return parts[i];
        }
    }

    private static IEnumerable<(string Text, Style Style)> RightSegments(KilnModel m)
    {
        yield return (" " + m.Editor.DisplayName, Style.Default);
        if (m.Editor.IsDirty) yield return (" [+]", Theming.Warning);
        yield return ("  │  ", Theming.Muted);
        if (m.Buffers.Count > 1)
        {
            yield return ($"buffer {m.ActiveIndex + 1}/{m.Buffers.Count}", Theming.Muted);
            yield return ("  │  ", Theming.Muted);
        }
        yield return ($"Ln {m.Editor.Text.CursorRow + 1}, Col {m.Editor.Text.CursorCol + 1} ", Theming.Muted);
    }

    private static Style StateStyle(KilnModel m) => m switch
    {
        { Run: not null } => Theming.Success,
        { Last: null } => Theming.Muted,
        { Last: { Failure: not null } } or { Last: { Errors: > 0 } } => Theming.Error,
        { Last: { Cancelled: true } } => Theming.Warning,
        _ => Theming.Success,
    };

    private static string State(KilnModel m)
    {
        if (m.Switching is { } switching) return $"connecting to {switching.Name}…" + (m.KeysInUse.Best(KeyCommands.Cancel, m.KeyContext with { VimBusy = false }) is { } key ? $" ({KeyText.Label(key)} cancels)" : "");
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
