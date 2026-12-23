using ConsoleForge.Core;

using Kiln.Connection;

using Kiln.Data.Connections;
using Kiln.Data.Debugging;
using Kiln.Debugging;
using Kiln.Editor;
using Kiln.Keys;
using Kiln.Results;
using Kiln.Settings;
using Kiln.Tests.Views;

using static Kiln.Tests.Buffers.BufferTests;
using static Kiln.Tests.Connections.BufferConnectionTests;
using static Kiln.Tests.Connections.ChangeConnectionTests;

namespace Kiln.Tests.Debugging;

/// <summary>Frames in the window: F11 and Shift+F11, the procedure in the editor, its breakpoints, and the Call stack tab.</summary>
public class DebugFramesModelTests
{
    private const string Script = "DECLARE @x int = 1;\nEXEC dbo.p @a = 5, @b = @x OUTPUT;\nSELECT @x AS x;";

    private const string Proc = "CREATE PROCEDURE dbo.p @a int, @b int OUTPUT\nAS\nBEGIN\n    SET @b = @a + @b;\n    RETURN 7;\nEND";

    private readonly FakeDebugServer _server = new();

    public DebugFramesModelTests() => _server.Modules["dbo.p"] = Proc;

    private static KilnModel On(string text = Script)
    {
        var m = WithSession(out _);
        return m with
        {
            Editor = EditorState.Open(null, text),
            Opener = new SessionOpener(Local, "local", ConnectionEnvironment.None),
            StoredSettings = new KilnSettings { Autocomplete = false },
            Width = 120,
            Height = 30,
        };
    }

    private static string Screen(KilnModel m) => string.Join('\n', TextScreen.Draw(m.View(), m.Width, m.Height));

    private static KeyMsg F11 => Key(ConsoleKey.F11);

    private static KeyMsg ShiftF11 => Key(ConsoleKey.F11, null, shift: true);

    // Answers every request the session sends until it pauses: the model's own loop, with the fake as the server.
    private KilnModel Serve(KilnModel m)
    {
        for (var guard = 0; guard < 1000 && m.Run is { Debug: DebugStepWork work } run; guard++)
            m = Send(m, new DebugStepDoneMsg(run.Id, _server.Answer(work.Request)));
        return m;
    }

    private KilnModel Press(KilnModel m, KeyMsg key) => Serve(Send(m, key));

    private static int? PausedLine(KilnModel m) => m.Debugger.Session?.State.CurrentSpan?.StartLine;

    // Paused in dbo.p, on its first statement.
    private KilnModel InProc() => Press(Press(Press(On(), Key(ConsoleKey.F10)), Key(ConsoleKey.F10)), F11);

    [Fact]
    public void F11_on_an_exec_shows_the_procedure_in_the_editor_read_only()
    {
        var m = InProc();
        Assert.Equal(2, m.Debugger.Session!.State.Frames.Count);
        Assert.Equal(Proc, m.Editor.FullText);
        Assert.Equal("dbo.p (debug)", m.Editor.DisplayName);
        Assert.Equal(3, m.Editor.Text.CursorRow);
        Assert.Contains("DEBUG dbo.p line 4", Screen(m));
        Assert.Contains("dbo.p (debug)", Screen(m));

        var typed = Send(m, Key(ConsoleKey.X, 'x'));
        Assert.Equal(Proc, typed.Editor.FullText);
        Assert.Equal(KilnModel.ReadOnlyWhileDebugging, typed.Notice);
        Assert.Equal(KilnModel.ModuleNotSaved, Send(m, Key(ConsoleKey.S, 's', ctrl: true)).Notice);
    }

    [Fact]
    public void The_statement_paused_on_in_the_procedure_is_marked_in_its_text()
    {
        var m = InProc();
        var area = Frame.Focusable<ConsoleForge.Widgets.TextArea>(m.View()).Single();
        var mark = Assert.Single(area.Marks!);
        Assert.Equal(new ConsoleForge.Widgets.TextMark(3, 4, "    SET @b = @a + @b;".Length, Kiln.Views.DebugView.Current), mark);

        var screen = TextScreen.Paint(m.View(), m.Width, m.Height, Kiln.Views.Theming.Theme);
        var row = Array.FindIndex(screen.Lines, l => l.Contains("SET @b = @a + @b;"));
        var set = screen.Lines[row].IndexOf("SET", StringComparison.Ordinal);
        Assert.Equal(Kiln.Views.DebugView.Current.Bg, screen.StyleAt(set, row).Bg);
        Assert.Null(screen.StyleAt(set, row + 1).Bg); // RETURN 7 is not current
        Assert.False(screen.AnyReverse);
    }

    [Fact]
    public void A_statement_that_failed_is_marked_where_the_debugger_stopped_on_it()
    {
        var m = Press(Press(On("PRINT 1;\nPRINT 1/0;\nPRINT 2;"), Key(ConsoleKey.F10)), Key(ConsoleKey.F5));
        Assert.Equal(2, PausedLine(m));
        Assert.NotNull(m.Debugger.Session!.State.Error);
        var mark = Assert.Single(Frame.Focusable<ConsoleForge.Widgets.TextArea>(m.View()).Single().Marks!);
        Assert.Equal(new ConsoleForge.Widgets.TextMark(1, 0, "PRINT 1/0;".Length, Kiln.Views.DebugView.Current), mark);
    }

    [Fact]
    public void Shift_F11_returns_to_the_script_with_the_output_handed_back()
    {
        var m = Press(InProc(), ShiftF11);
        Assert.Single(m.Debugger.Session!.State.Frames);
        Assert.Equal(Script, m.Editor.FullText);
        Assert.Equal("[No Name]", m.Editor.DisplayName);
        Assert.Equal(3, PausedLine(m));
        Assert.Equal(6L, m.Debugger.Session.State.Frame.Find("@x")!.Value);
    }

    [Fact]
    public void Locals_show_the_procedures_own_variables_and_its_return_code()
    {
        var m = Press(InProc(), Key(ConsoleKey.F10));
        var screen = Screen(m);
        Assert.Contains("@a", screen);
        Assert.Contains("RETURN code", screen);
        Assert.DoesNotContain("@x", screen);
        Assert.DoesNotContain("__kiln", screen);
    }

    [Fact]
    public void F9_in_the_procedure_sets_a_breakpoint_on_it_that_continue_hits_in_a_later_session()
    {
        var m = InProc();
        m = Send(m with { Editor = m.Editor.GoToLine(5) }, Key(ConsoleKey.F9));
        Assert.Empty(m.Debugger.Breakpoints);
        Assert.Equal([5], Assert.Single(m.ModuleBreakpoints).Value);
        Assert.Contains("●", Screen(m));

        // End the session: the script's editor is back, and the procedure's breakpoint stays.
        m = Send(m, Key(ConsoleKey.F5, null, shift: true));
        m = Send(m, Key(ConsoleKey.R, 'r'));
        m = Send(m, new DebugEndedMsg(m.ActiveId, false, 0, null));
        Assert.False(m.Debugging);
        Assert.Equal(Script, m.Editor.FullText);
        Assert.Single(m.ModuleBreakpoints);

        // A new session: F5 runs the EXEC, goes into dbo.p for its breakpoint, and stops on it.
        m = Press(Press(m, Key(ConsoleKey.F5, null, alt: true)), Key(ConsoleKey.F5));
        Assert.Equal(2, m.Debugger.Session!.State.Frames.Count);
        Assert.Equal(5, PausedLine(m));
        Assert.Equal(Proc, m.Editor.FullText);
    }

    [Fact]
    public void The_call_stack_tab_lists_the_frames_and_enter_shows_the_callers_text_and_locals()
    {
        var m = Ex(InProc(), ":callstack");
        Assert.Equal(ResultsTab.CallStack, m.Results.Tab);
        var screen = Screen(m);
        Assert.Contains("Call stack", screen);
        Assert.Contains("@a = 5, @b = 1", screen);
        Assert.Contains("script", screen);

        m = Send(Send(m with { Focus = Pane.Results }, Key(ConsoleKey.DownArrow)), Key(ConsoleKey.Enter, '\r'));
        Assert.Equal(Script, m.Editor.FullText);
        Assert.Equal(1, m.Editor.Text.CursorRow);
        Assert.Equal(2, m.Debugger.Session!.State.Frames.Count);
        Assert.Equal("script", m.ShownDebugFrame!.Program.Name);

        // A step goes on in the procedure, and the editor follows it there.
        m = Press(m, Key(ConsoleKey.F10));
        Assert.Equal(Proc, m.Editor.FullText);
        Assert.Equal(5, PausedLine(m));
    }

    [Fact]
    public void Stopping_inside_a_procedure_gives_the_buffer_its_script_back()
    {
        var m = InProc();
        m = Send(m, Key(ConsoleKey.F5, null, shift: true));
        var (ending, cmd) = m.Update(Key(ConsoleKey.R, 'r'));
        Assert.NotNull(cmd);
        m = Send((KilnModel)ending, new DebugEndedMsg(m.ActiveId, false, 0, null));
        Assert.Equal(Script, m.Editor.FullText);
        Assert.Equal("[No Name]", m.Editor.DisplayName);
    }

    [Fact]
    public void The_help_bar_shows_step_into_and_step_out()
    {
        var screen = Screen(InProc());
        Assert.Contains("F11 into", screen);
        Assert.Contains("shift+F11 out", screen);
    }

    private static KilnModel Ex(KilnModel m, string command) =>
        Send(Type(Send(m with { Editor = m.Editor.WithVim(true) }, Key(ConsoleKey.Oem1, ':')), command[1..]), Key(ConsoleKey.Enter, '\r'));
}
