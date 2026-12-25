using ConsoleForge.Core;
using ConsoleForge.Layout;
using ConsoleForge.Styling;
using ConsoleForge.Widgets;

using Kiln.Data.Connections;
using Kiln.Data.Debugging;
using Kiln.Data.Execution;
using Kiln.Debugging;
using Kiln.Editor;
using Kiln.Keys;

namespace Kiln.Views;

/// <summary>What the debugger draws: the Locals, Watch and Call stack tabs, the gutter and current-statement marks, its dialogs.</summary>
internal static class DebugView
{
    private static readonly StyledText BreakpointMarker = new([new StyledSpan("●", Theming.Error)]);
    private static readonly StyledText CurrentMarker = new([new StyledSpan("▶", Theming.Warning.Bold())]);
    private static readonly StyledText CurrentOnBreakpointMarker = new([new StyledSpan("▶", Theming.Error.Bold())]);

    /// <summary>The background of the statement the debugger is paused on.</summary>
    public static readonly Style Current = Style.Default.Background(Color.Adaptive(Color.FromHex("#CFE8FF"), Color.FromHex("#1E3A5F")));

    /// <summary>
    /// The statement the debugger is paused on in the frame the editor shows (for a caller picked in the Call stack tab, the
    /// call it is in), or null when it is not paused on one.
    /// </summary>
    public static SourceSpan? PausedOn(KilnModel m) =>
        m.Debugger.Session is { State.Status: DebugStatus.Paused } ? m.ShownDebugFrame?.Current?.Span : null;

    /// <summary>The frame the editor and the Locals tab show, or null when not debugging.</summary>
    public static DebugFrame? ShownFrame(KilnModel m) => m.ShownDebugFrame;

    /// <summary>
    /// The statement the editor is paused on as text marks, one per line it covers, from its first column on its first line
    /// to its last column on its last, and from the indent on the lines between: the statement's own text, as Visual Studio
    /// marks it, rather than whole rows. Null when not paused. Find matches and the selection draw over them.
    /// </summary>
    public static IReadOnlyList<TextMark>? Marks(KilnModel m) =>
        PausedOn(m) is { } span ? StatementMarks(span, m.Editor.Text.Lines) : null;

    /// <summary>The marks of <paramref name="span"/> over <paramref name="lines"/>, in row order as <c>TextArea.Marks</c> wants.</summary>
    public static IReadOnlyList<TextMark> StatementMarks(SourceSpan span, IReadOnlyList<string> lines)
    {
        var marks = new List<TextMark>();
        for (var line = span.StartLine; line <= span.EndLine && line <= lines.Count; line++)
        {
            var row = line - 1;
            var text = lines[row];
            var start = line == span.StartLine ? Math.Min(span.StartColumn, text.Length) : Indent(text);
            var end = line == span.EndLine ? Math.Min(span.EndColumn, text.Length) : text.Length;
            if (end > start) marks.Add(new TextMark(row, start, end, Current));
        }
        return marks;
    }

    private static int Indent(string text)
    {
        var i = 0;
        while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
        return i;
    }

    /// <summary>Adds the breakpoints and the current statement to the gutter markers of the rows in view.</summary>
    public static void AddMarkers(KilnModel m, Dictionary<int, StyledText> markers, int firstRow, int lastRow)
    {
        var breakpoints = m.ShownBreakpoints;
        var current = PausedOn(m);
        if (breakpoints.IsEmpty && current is null) return;
        for (var row = firstRow; row < lastRow; row++)
        {
            var line = row + 1;
            var onBreakpoint = breakpoints.Contains(line);
            if (current is { } c && c.StartLine == line) markers[row] = onBreakpoint ? CurrentOnBreakpointMarker : CurrentMarker;
            else if (onBreakpoint && !markers.ContainsKey(row)) markers[row] = BreakpointMarker;
        }
    }

    /// <summary>The Locals tab: each variable with its type and value, then the values the server keeps for the script.</summary>
    public static IWidget Locals(KilnModel m, bool focused)
    {
        if (m.Debugger.Session is not { } session || m.ShownDebugFrame is not { } frame) return new TextBlock($"Not debugging. {m.Press(KeyCommands.StartDebugging)} starts.", Theming.Muted);
        var state = session.State;
        var variables = frame.Visible.ToList();
        var rows = new List<StyledText>();
        var nameWidth = Math.Clamp(variables.Count == 0 ? 0 : variables.Max(v => v.Name.Length), 8, 32);
        var typeWidth = Math.Clamp(variables.Count == 0 ? 0 : variables.Max(v => v.Type.Length), 6, 24);
        for (var i = 0; i < variables.Count; i++)
        {
            var v = variables[i];
            var value = v.IsTable ? "(table: watch " + v.Name + " to see its rows)" : Value(v.Value, v.Type);
            var line = new StyledText(
            [
                new StyledSpan(" " + Fit(v.Name, nameWidth) + "  ", Theming.Accent),
                new StyledSpan(Fit(v.Type, typeWidth) + "  ", Theming.Muted),
                new StyledSpan(value, v.Value is null && !v.IsTable ? Theming.Muted : Style.Default),
            ]);
            rows.Add(line);
        }
        if (variables.Count == 0) rows.Add(new StyledText([new StyledSpan(" No variables declared yet.", Theming.Muted)]));

        if (frame.Program.Module is { } module && frame.ReturnValue is { } returned)
            rows.Add(new StyledText([new StyledSpan(module.IsFunction ? " RETURN value  " : " RETURN code   ", Theming.Muted), new StyledSpan(Value(returned.Value, returned.Type))]));
        if (!ReferenceEquals(frame, state.Frame))
            rows.Add(new StyledText([new StyledSpan($" Showing {frame.Program.Name} from the call stack; execution is in {state.Frame.Program.Name}.", Theming.Warning)]));

        var s = state.System;
        rows.Add(StyledText.Empty);
        rows.Add(new StyledText([new StyledSpan(
            $" @@ROWCOUNT {s.RowCount} · @@ERROR {s.Error} · SCOPE_IDENTITY() {Value(s.ScopeIdentity, "")} · @@TRANCOUNT {s.ScriptTranCount}{(s.RollbackMode ? " (plus the debugger's)" : "")} · XACT_STATE() {s.ScriptXactState} · @@FETCH_STATUS {s.FetchStatus}",
            Theming.Muted)]));
        if (frame.Caught.LastOrDefault() is { } caught)
            rows.Add(new StyledText([new StyledSpan($" In CATCH: error {caught.Number}, line {caught.Line}: {caught.Message}", Theming.Warning)]));
        if (state.Error is { } error && state.Status == DebugStatus.Paused)
            rows.Add(new StyledText([new StyledSpan($" Stopped on error {error.Number}: {error.Message} ({m.Press(KeyCommands.StepOver)} goes on after it)", Theming.Error)]));
        return Rows(rows, m.Debugger.Locals.WithCount(variables.Count).WithViewport(m.Layout.LogRows), focused);
    }

    /// <summary>The Watch tab: each expression and its value at the last pause.</summary>
    public static IWidget Watch(KilnModel m, bool focused)
    {
        var watches = m.Debugger.Watches;
        var values = m.Debugger.Session?.WatchValues ?? [];
        var rows = new List<StyledText>();
        var width = Math.Clamp(watches.Count == 0 ? 0 : watches.Max(w => w.Length), 10, 40);
        for (var i = 0; i < watches.Count; i++)
        {
            var value = i < values.Count && values[i].Expression == watches[i] ? values[i] : null;
            var shown = value switch
            {
                null => new StyledSpan(m.Debugger.Session is null ? "" : "…", Theming.Muted),
                { Error: { } e } => new StyledSpan(e, Theming.Error),
                // One cell is a value that happens to come from a query, and reads better as one.
                { Rows: { Rows: [{ Length: 1 } only], Columns: [var column] } } => new StyledSpan(Value(only[0], column.TypeName) + "  ", only[0] is null ? Theming.Muted : Style.Default),
                { Rows: { } table } => new StyledSpan(WatchRowsView.Size(table.Rows.Count, table.Columns.Count, table.More)),
                _ => new StyledSpan(Value(value.Value, value.Type) + (value.Type.Length > 0 ? "  " : ""), value.Value is null ? Theming.Muted : Style.Default),
            };
            var line = new StyledText(
            [
                new StyledSpan($" {i + 1,2}  " + Fit(watches[i], width) + "  ", Theming.Accent),
                shown,
                new StyledSpan(value is { Error: null, Type.Length: > 0 } ? value.Type : "", Theming.Muted),
            ]);
            rows.Add(line);
        }
        if (watches.Count == 0) rows.Add(new StyledText([new StyledSpan($" No watches. {AddingWatches(m)} adds a T-SQL expression, such as @total * 2, or a table: #t, SELECT * FROM #t WHERE …", Theming.Muted)]));
        else rows.Add(new StyledText([new StyledSpan(" " + m.KeyLine(KeySurface.Window, (KeyCommands.ShowWatchRows, "opens a table's rows"), (null, WatchLetter(m) is { } add ? add + " adds" : ""), (KeyCommands.RemoveWatch, "removes"), (null, "evaluated on the server after each step")), Theming.Muted)]));
        return Rows(rows, m.Debugger.WatchList.WithCount(watches.Count).WithViewport(m.Layout.LogRows), focused);
    }

    // The key that adds a watch from the Watch tab only, where it can be a letter.
    private static string? WatchLetter(KilnModel m) => m.KeysInUse.Best(KeyCommands.AddWatch, OnWatches(m), k => k.IsBare) is { } key ? KeyText.Label(key) : null;

    private static KeyContext OnWatches(KilnModel m) => m.KeyContext with { Focus = Pane.Results, OnWatch = true };

    // "Shift+F9 (or a here)": the key that works everywhere, and the one that works here.
    private static string AddingWatches(KilnModel m) => (m.KeysInUse.Best(KeyCommands.AddWatch, OnWatches(m), k => !k.IsBare), WatchLetter(m)) switch
    {
        ({ } anywhere, { } here) => $"{KeyText.Title(anywhere)} (or {here} here)",
        ({ } anywhere, null) => KeyText.Title(anywhere),
        (null, { } here) => here,
        _ => m.Press(KeyCommands.AddWatch),
    };

    /// <summary>The Call stack tab: each frame, top first, with the line it is at and the arguments it was called with.</summary>
    public static IWidget CallStack(KilnModel m, bool focused)
    {
        if (m.Debugger.Session is not { } session) return new TextBlock($"Not debugging. {m.Press(KeyCommands.StartDebugging)} starts.", Theming.Muted);
        var frames = session.State.Frames;
        var shown = session.ShownFrame ?? frames.Count - 1;
        var width = Math.Clamp(frames.Max(f => f.Program.Name.Length), 8, 40);
        var rows = new List<StyledText>();
        for (var row = 0; row < frames.Count; row++)
        {
            var index = frames.Count - 1 - row;
            var f = frames[index];
            var line = f.Current?.Span?.StartLine is { } l ? $"line {l}" : "";
            var text = new StyledText(
            [
                new StyledSpan(index == shown ? " ▶ " : "   ", Theming.Warning),
                new StyledSpan(Fit(f.Program.Name, width) + "  ", Theming.Accent),
                new StyledSpan(line.PadRight(10), Theming.Muted),
                new StyledSpan(f.Call?.Arguments ?? ""),
            ]);
            rows.Add(text);
        }
        rows.Add(new StyledText([new StyledSpan(" " + m.KeyLine(KeySurface.Window, (KeyCommands.ShowFrame, "shows a frame's text and locals"), (null, "execution stays in the top frame")), Theming.Muted)]));
        return Rows(rows, m.Debugger.CallStack.WithCount(frames.Count).WithViewport(m.Layout.LogRows), focused);
    }

    // The rows from the list's scroll offset on, its selected one marked. The notes after the list's own rows (the
    // server's values, a hint) scroll with it but are never selected: the list's count, which the caller brings up to
    // date (the model only does on a key), stops before them.
    private static IWidget Rows(List<StyledText> rows, ListState list, bool focused)
    {
        var first = Math.Min(list.ScrollOffset, Math.Max(0, rows.Count - 1));
        return new RowBlock(rows[first..], list.HasSelection ? list.SelectedIndex - first : -1, focused);
    }

    private static string Fit(string text, int width) => text.Length > width ? text[..(width - 1)] + "…" : text.PadRight(width);

    private static string Value(object? value, string type)
    {
        if (value is null or DBNull) return CellFormatter.Null;
        if (value is SqlVariant variant) return Value(variant.Value, variant.BaseType) + "  (" + variant.BaseType + ")";
        var paren = type.IndexOf('(');
        var text = CellFormatter.Format(value, (paren < 0 ? type : type[..paren]).Trim());
        if (value is string or System.Data.SqlTypes.SqlString) text = "'" + text + "'";
        return text.ReplaceLineEndings(" ");
    }

    /// <summary>The status bar's debug chip: where the session is.</summary>
    public static string? Status(KilnModel m)
    {
        if (m.Debugger.Session is not { } s) return null;
        if (s.Ending) return " DEBUG ending ";
        var state = s.State;
        return state.Status switch
        {
            DebugStatus.Finished => " DEBUG finished ",
            DebugStatus.Running => " DEBUG running ",
            _ when state.CurrentSpan is { } span => $" DEBUG {(state.Frames.Count > 1 ? state.Frame.Program.Name + " " : "")}line {span.StartLine}{(state.Error is null ? "" : " error")} ",
            _ => " DEBUG paused ",
        };
    }

    /// <summary>"Commit or roll back?" at the end of a debug session.</summary>
    public static IWidget End(KilnModel m, DebugEndOverlay o)
    {
        var tran = m.OpenTransactions;
        var ours = m.Debugger.Session?.State.System.RollbackMode == true;
        var lines = new List<IWidget>
        {
            new TextBlock(o.Finished ? "The script has finished." : "Stop debugging.") { Wrap = false },
            new TextBlock(ours ? "Everything it changed is in the debugger's transaction" + (tran > 1 ? $" (and {tran - 1} the script left open)." : ".")
                : "The script left a transaction open.", Theming.Muted) { Wrap = false },
            new TextBlock(o.RollbackByDefault
                ? "[r] roll back (enter)   [c] commit   [esc] keep debugging"
                : "[c] commit (enter)   [r] roll back   [esc] keep debugging", Theming.Muted) { Wrap = false },
        };
        if (o.RollbackByDefault) lines.Insert(2, new TextBlock($"This is a {m.Env.Label()} connection: Enter rolls back.", Theming.Env(m.Env).Bold()) { Wrap = false });
        return OverlayView.Dialog(m, "End debugging", new Container(Axis.Vertical, [.. lines]), 72, lines.Count + 2, dim: true);
    }

    /// <summary>How to debug on a prod connection.</summary>
    public static IWidget Prod(KilnModel m) => OverlayView.Dialog(m, "Debug on prod?", new Container(Axis.Vertical,
        [
            new TextBlock($"This is a {m.Env.Label()} connection.", Theming.Env(m.Env).Bold()) { Wrap = false },
            new TextBlock("Debug: every change is kept, as in a normal run.", Theming.Muted) { Wrap = false },
            new TextBlock("With rollback: changes can be undone, but locks stay while paused.", Theming.Muted) { Wrap = false },
            new TextBlock("[d] debug   [r] debug with rollback   [esc] cancel", Theming.Muted) { Wrap = false },
        ]), 72, 6, dim: true);

    /// <summary>The watch expression being typed.</summary>
    public static IWidget WatchPrompt(KilnModel m, WatchPromptOverlay o) => OverlayView.Dialog(m,
        "Add watch",
        new Container(Axis.Vertical,
        [
            new TextInput(o.Input, "an expression (@a + @b) or a table (#t, SELECT * FROM #t)") { HasFocus = true },
            new TextBlock("enter to add · esc to cancel", Theming.Muted),
        ]),
        72, 4);
}
