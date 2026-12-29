using System.Collections.Immutable;

using ConsoleForge.Core;

using Kiln.Activity;
using Kiln.Connection;
using Kiln.Data.Activity;
using Kiln.Data.Connections;
using Kiln.Data.Debugging;
using Kiln.Data.Execution;
using Kiln.Debugging;
using Kiln.Editor;
using Kiln.Explorer;
using Kiln.History;
using Kiln.Keys;
using Kiln.Results;
using Kiln.Settings;
using Kiln.Tests.Debugging;
using Kiln.Tests.Explorer;
using Kiln.Tests.Extras;
using Kiln.Tests.Plans;
using Kiln.Tests.References;
using Kiln.Tests.Views;

using static Kiln.Tests.Buffers.BufferTests;
using static Kiln.Tests.Connections.BufferConnectionTests;
using static Kiln.Tests.Connections.ChangeConnectionTests;

namespace Kiln.Tests.Keymap;

/// <summary>The window in every state that takes keys in its own way: panes, tabs, lines of text, Vim's modes, dialogs and the connect screen.</summary>
internal static class WindowStates
{
    private static KilnModel Ch(KilnModel m, string text) => text.Aggregate(m, (acc, c) => Send(acc, TerminalKeys.Decode(c.ToString())[0]));

    private static KilnModel Editing(string text = "SELECT 1;\nSELECT 2;\nSELECT one, two three;", bool vim = false)
    {
        var m = WithSession(out _);
        return m with
        {
            Editor = EditorState.Open(null, text).WithVim(vim), Opener = new SessionOpener(Local, "local", ConnectionEnvironment.None),
            StoredSettings = new KilnSettings { Autocomplete = false, Vim = vim }, Width = 150, Height = 40, SettingsPath = "/nonexistent/settings.json", WorkingDirectory = "/work", HomeDirectory = "/home/u",
        };
    }

    private static WatchValue Table => new("#t", null, "", null)
    {
        Rows = new WatchRows([new(0, "id", "int", 4, null, null, false), new(1, "name", "nvarchar", 20, null, null, true)], [[2, "b"], [1, "a"]], false),
    };

    public static Dictionary<string, KilnModel> All()
    {
        var k = (ConsoleKey key) => new KeyMsg(key, null);
        var enter = new KeyMsg(ConsoleKey.Enter, '\r');
        var esc = new KeyMsg(ConsoleKey.Escape, '\x1b');
        KeyMsg Ctrl(ConsoleKey key) => new(key, (char)(key - ConsoleKey.A + 1), Ctrl: true);

        var plain = Send(Editing(), TerminalKeys.Decode("\x1b[B")[0]);
        var typed = Ch(plain, "xy ");
        var vim = Editing(vim: true);
        var debugging = Send(Editing(), new StartDebugMsg());
        var watching = Send(debugging, new AddWatchMsg("#t"));
        watching = Send(watching, new WatchesEvaluatedMsg(watching.Run!.Id, [Table])) with { Focus = Pane.Results };
        var popup = Send(watching, enter);
        var grid = Models.WithResults(width: 150);
        var filteringGrid = Ch(grid, "/");
        var explorer = KilnModelExplorerTests.WithTable(text: "select 1");
        var explorerFiltering = Ch(explorer, "/o");
        var plan = PlanModelTests.WithEstimatedPlan("missing-index-implicit-convert") with { Focus = Pane.Results };
        var activity = Send(PlanModelTests.InMain(), new ActivityMsg());
        activity = Send(activity, new ActivityLoadedMsg(((ActivityOverlay)activity.Overlay!).Key, new ActivitySnapshot([Tests.Activity.ActivityTreeTests.S(52, login: "alice"), Tests.Activity.ActivityTreeTests.S(53, login: "bob")]), DateTimeOffset.UnixEpoch));
        var history = Send(PlanModelTests.InMain(""), new HistoryMsg());
        history = Send(history, new HistoryLoadedMsg([new HistoryEntry(DateTimeOffset.UnixEpoch, "srv", "Sales", "select 7", 1, 1, HistoryStatus.Success), new HistoryEntry(DateTimeOffset.UnixEpoch, "srv", "Sales", "select 8", 1, 1, HistoryStatus.Success)], 0, null));
        ConnectionProfile[] saved = [new("dev", "localhost"), new("prod", "db1")];
        KilnModel Connect(ConnectState s) => KilnModel.Start(s, new EditorState()) with { Width = 120, Height = 36, SettingsPath = "/nonexistent/settings.json" };
        var list = Connect(ConnectState.Choose(saved));
        var error = Send(Send(plain, k(ConsoleKey.F5)), new QueryEventMsg(1, new QueryError { BatchIndex = 0, Message = "Bad", Severity = 16, ScriptLine = 2 }));
        error = Send(Send(error, new QueryEventMsg(1, new QueryCompleted(TimeSpan.Zero, 0))), new RunFinishedMsg(1, "Sales"));
        error = error with { Results = error.Results.WithTab(ResultsTab.Messages), Focus = Pane.Results };
        error = Send(error, k(ConsoleKey.UpArrow));

        var states = new Dictionary<string, KilnModel>
        {
            ["editor"] = plain, ["typed"] = typed, ["selection"] = Send(plain, Ctrl(ConsoleKey.A)), ["running"] = Send(plain, k(ConsoleKey.F5)), ["running with selection"] = Send(Send(plain, Ctrl(ConsoleKey.A)), k(ConsoleKey.F5)),
            ["find"] = Ch(Send(plain, Ctrl(ConsoleKey.F)), "sel"), ["replace"] = Ch(Send(plain, Ctrl(ConsoleKey.R)), "sel"), ["find while running"] = Ch(Send(Send(plain, k(ConsoleKey.F5)), Ctrl(ConsoleKey.F)), "sel"),
            ["list open"] = Send(Ch(Editing(""), "sel"), new KeyMsg(ConsoleKey.D2, null, Ctrl: true)),
            ["three buffers"] = NewBuffer(NewBuffer(plain)), ["buffers"] = Send(NewBuffer(NewBuffer(plain)), new BuffersMsg()),
            ["vim normal"] = vim, ["vim insert"] = Ch(vim, "ione two "), ["vim visual"] = Ch(vim, "vl"), ["vim line"] = Ch(vim, "V"), ["vim command"] = Ch(vim, ":no"), ["vim search"] = Ch(vim, "/sel"), ["vim operator"] = Ch(vim, "2d"), ["vim replace"] = Ch(vim, "r"),
            ["vim find char"] = Ch(vim, "f"), ["vim running"] = Send(vim, k(ConsoleKey.F5)), ["vim insert running"] = Send(Ch(vim, "i"), k(ConsoleKey.F5)), ["vim find bar"] = Ch(Send(Ch(vim, "i"), Ctrl(ConsoleKey.F)), "sel"),
            ["grid"] = grid, ["grid filtered"] = Ch(filteringGrid, "a") is var g ? Send(g, enter) : g, ["grid filtering"] = Ch(filteringGrid, "bo"), ["cell"] = Send(Send(grid, k(ConsoleKey.RightArrow)), enter), ["editor beside grid"] = grid with { Focus = Pane.Editor },
            ["messages error"] = error, ["editor with errors"] = error with { Focus = Pane.Editor }, ["plan"] = plan, ["editor beside plan"] = plan with { Focus = Pane.Editor },
            ["references"] = ReferencesModelTests.Answered() with { Focus = Pane.Results }, ["references searching"] = ReferencesModelTests.Asked(),
            ["debugging"] = debugging, ["debug locals"] = debugging with { Focus = Pane.Results, Results = debugging.Results.WithTab(ResultsTab.Locals) }, ["debug step running"] = Send(debugging, k(ConsoleKey.F10)),
            ["watch"] = watching, ["watch empty"] = debugging with { Focus = Pane.Results, Results = debugging.Results.WithTab(ResultsTab.Watch) }, ["call stack"] = Send(debugging, new ShowCallStackMsg()) with { Focus = Pane.Results },
            ["watch rows"] = popup, ["watch rows filter"] = Ch(popup, "/a"), ["watch rows cell"] = Send(Send(popup, k(ConsoleKey.RightArrow)), enter), ["watch, not debugging"] = plain with { Focus = Pane.Results, Results = plain.Results.WithTab(ResultsTab.Watch), Debugger = watching.Debugger with { Session = null } },
            ["explorer"] = explorer, ["explorer filtering"] = explorerFiltering, ["explorer filtered"] = Send(explorerFiltering, enter), ["editor beside explorer"] = explorer with { Focus = Pane.Editor },
            ["activity"] = activity, ["activity detail"] = Send(activity, enter), ["activity kill"] = Ch(activity, "k"), ["history"] = history, ["history typing"] = Ch(history, "sel"),
            ["connect empty"] = Connect(ConnectState.Choose([])), ["connect list"] = list, ["connect delete"] = Ch(list, "d"), ["connect edit"] = Ch(list, "e"), ["connect new"] = Ch(list, "n"),
            ["connect password"] = Connect(ConnectState.For(new ConnectionTarget("x", "Server=h;User Id=u"), saved) with { Phase = ConnectPhase.Password }),
            ["connect failed"] = list with { Connect = list.Connect with { Phase = ConnectPhase.Failed, Error = "no", Target = new("x", "Server=h") } }, ["connecting"] = list with { Connect = list.Connect with { Phase = ConnectPhase.Connecting, Target = new("x", "Server=h") } },
            ["connect from a buffer"] = Send(plain, new NewConnectionMsg()), ["switching"] = plain with { Switching = new KilnModel.ConnectionSwitch(1, "other") },
            ["unsaved question"] = Send(typed, new CloseBufferMsg()), ["dangerous"] = Send(Editing("drop table t") with { StoredSettings = new KilnSettings { ConfirmDangerous = DangerGuard.Always, Autocomplete = false } }, k(ConsoleKey.F5)),
            ["maximized"] = Send(plain, new KeyMsg(ConsoleKey.F9, null, Ctrl: true)), ["module frame"] = InModule(plain),
        };
        var running = Send(plain, k(ConsoleKey.F5)).Run;
        foreach (var name in new[] { "explorer", "explorer filtered", "grid filtered", "messages error", "watch", "call stack", "plan" }) states[name + ", running"] = states[name] with { Run = running };
        foreach (var name in new[] { "grid", "references", "watch", "watch rows", "activity", "history", "connect list", "connect edit", "explorer", "cell", "buffers" }) states[name + ", vim"] = states[name] with { Editor = states[name].Editor.WithVim(true) };
        // The directory the tests run in is another for each build.
        foreach (var name in states.Keys.ToList()) states[name] = states[name] with { WorkingDirectory = "/work", HomeDirectory = "/home/u" };
        return states;
    }

    // Paused in a procedure, whose text is in the editor.
    private static KilnModel InModule(KilnModel plain)
    {
        var server = new FakeDebugServer();
        server.Modules["dbo.p"] = "CREATE PROCEDURE dbo.p @a int, @b int OUTPUT\nAS\nBEGIN\n    SET @b = @a + @b;\n    RETURN 7;\nEND";
        var m = plain with { Editor = EditorState.Open(null, "DECLARE @x int = 1;\nEXEC dbo.p @a = 5, @b = @x OUTPUT;\nSELECT @x AS x;") };
        foreach (var key in new[] { ConsoleKey.F10, ConsoleKey.F10, ConsoleKey.F11 })
        {
            m = Send(m, new KeyMsg(key, null));
            for (var guard = 0; guard < 1000 && m.Run is { Debug: DebugStepWork work } run; guard++) m = Send(m, new DebugStepDoneMsg(run.Id, server.Answer(work.Request)));
        }
        Assert.Equal(2, m.Debugger.Session!.State.Frames.Count);
        return m;
    }

    /// <summary>All that a key can change, a line for each, but not how it looks: that names the keys.</summary>
    public static string Digest(KilnModel m, ICmd? cmd) => string.Join('\n', new[]
    {
        $"cmd {cmd is not null}", $"focus {m.Focus}", $"overlay {m.Overlay?.GetType().Name}", $"notice {m.Notice}", $"find {m.Find?.Query.Value} {m.Find?.Replacement.Value} {m.Find?.Options} {m.Find?.Field}", $"run {m.Run is not null} {m.Run?.Cancelling}",
        $"text {m.Editor.FullText.Length} {m.Editor.CursorOffset} {m.Editor.Text.SelectedText}", $"vim {m.Editor.Vim?.Mode}", $"buffer {m.ActiveIndex} of {m.Buffers.Count}", $"tab {m.Results.Tab}",
        $"grid {m.Results.CurrentSet?.Grid.SelectedIndex} {m.Results.CurrentSet?.Grid.SelectedColumn} {m.Results.CurrentSet?.View.SortColumn} {m.Results.CurrentSet?.View.FilterText} {m.Results.CurrentSet?.FilterInput?.Value}",
        $"screen {m.Screen} {m.Connect.Phase} {m.Connect.ProfileList.SelectedIndex} {m.Connect.Form?.Name.Value} {m.Connect.Password.Value}", $"explorer {m.Explorer.Filtering} {m.Explorer.FilterText} {m.Explorer.Nav.SelectedId}", $"watches {m.Debugger.Watches.Count}", $"list {Selected(m.Overlay)}",
    }.Select(part => part.ReplaceLineEndings(" ")));

    // What the dialog in front is at.
    private static string? Selected(Overlay? overlay) => overlay switch
    {
        BuffersOverlay b => b.Selection.SelectedIndex.ToString(),
        CellViewerOverlay c => $"{c.Viewer.Top} {c.Viewer.Wrap} {c.Note}",
        Kiln.Debugging.WatchRowsOverlay w => $"{w.Set.Grid.SelectedIndex} {w.Set.Grid.SelectedColumn} {w.Set.View.SortColumn} {w.Set.View.FilterText} {w.Set.FilterInput?.Value} {w.Note}",
        Kiln.Activity.ActivityOverlay a => $"{a.SelectedSpid} {a.Filter} {a.Detail?.Scroll} {a.Confirm is not null} {a.Loading} {a.Killing}",
        HistoryOverlay h => $"{h.Query.Value} {h.Selection?.SelectedIndex}",
        _ => null,
    };
}
