using ConsoleForge.Core;

using Kiln.Data.Scripting;
using Kiln.Debugging;
using Kiln.Editor;
using Kiln.Keys;
using Kiln.Session;
using Kiln.Explorer;
using Kiln.Tests.Connections;

using static Kiln.Tests.Extras.Models;

namespace Kiln.Tests.Editor;

/// <summary>A buffer that is JSON: nothing about T-SQL applies to it, the rest of the editor does.</summary>
public class JsonBufferTests
{
    private const string Refusal = "a.json is JSON, not a script.";

    private static KilnModel Json(string text = "{ \"select\": 1 }", string path = "/work/a.json")
    {
        var m = WithResults(text, path);
        return Send(m, new FocusPaneMsg(Pane.Editor)) with
        {
            Opener = new Connection.SessionOpener("Server=nowhere.invalid;User Id=u;Password=never-used;TrustServerCertificate=true", "x"),
            Catalog = new Data.Catalog.CatalogClient("Server=nowhere.invalid;User Id=u;Password=never-used;TrustServerCertificate=true"),
        };
    }

    [Theory]
    [InlineData("a.json", true)]
    [InlineData("a.JSON", true)]
    [InlineData("a.jsonc", true)]
    [InlineData("a.sql", false)]
    [InlineData("json", false)]
    [InlineData("a.txt", false)]
    [InlineData(null, false)]
    public void The_extension_decides(string? path, bool json) =>
        Assert.Equal(json ? EditorLanguage.Json : EditorLanguage.Sql, EditorState.Open(path, "").Language);

    public static TheoryData<string> Refused => ["run", "statement", "estimate", "estimateStatement", "debug", "debugRollback", "breakpoint", "format", "formatDocument", "complete", "define", "peek", "hover", "expand", "snippets", "snippet"];

    [Theory]
    [MemberData(nameof(Refused))]
    public void What_needs_a_script_says_that_it_is_not_one(string what)
    {
        IMsg msg = what switch
        {
            "run" => new RunScriptMsg(),
            "statement" => new RunStatementMsg(),
            "estimate" => new EstimatedPlanMsg(),
            "estimateStatement" => new EstimatedStatementPlanMsg(),
            "debug" => new StartDebugMsg(),
            "debugRollback" => new StartDebugMsg(Rollback: true),
            "breakpoint" => new ToggleBreakpointMsg(),
            "format" => new FormatMsg(),
            "formatDocument" => new FormatDocumentMsg(),
            "complete" => new CompleteMsg(),
            "define" => new GoToDefinitionMsg(),
            "peek" => new PeekDefinitionMsg(),
            "hover" => new HoverMsg(),
            "expand" => new ExpandStarMsg(),
            "snippets" => new OpenSnippetsMsg(),
            _ => new InsertSnippetMsg("sel"),
        };
        var m = Send(Json(), msg);
        Assert.Equal(Refusal, m.Notice);
        Assert.Null(m.Run);
        Assert.Null(m.PendingRun);
        Assert.Null(m.Overlay);
        Assert.False(m.Debugging);
        Assert.Empty(m.Debugger.Breakpoints);
        Assert.Equal("{ \"select\": 1 }", m.Editor.FullText);
    }

    [Fact]
    public void Typing_opens_no_list_and_tab_expands_no_snippet()
    {
        var m = Type(Json(""), "sel");
        Assert.Null(m.Completion);
        Assert.Null(m.ActiveSignature);
        m = Send(m, Key(ConsoleKey.Tab, '\t'));
        Assert.Equal("sel ", m.Editor.FullText);
        Assert.Null(m.Editor.Snippet);
        // The same keys in a script do both.
        Assert.NotNull(Type(Json("", "/work/a.sql"), "sel").Completion);
    }

    [Fact]
    public async Task It_gets_json_colours_and_json_errors()
    {
        var m = Json("{\n  \"a\": true\n  \"b\": 1\n}");
        foreach (var reply in await Replies(Step(m, new HighlightDueMsg(m.Editor.Version, m.ActiveId)).Cmd)) m = Send(m, reply);
        Assert.Equal(3, Assert.Single(m.Editor.Errors).Line);
        Assert.Equal(m.Editor.Text.Lines, m.Editor.Highlight!.Select(l => l.PlainText));
        Assert.True(m.Editor.Highlight![1].Spans.Count > 2);

        m = Json("");
        foreach (var reply in await Replies(Step(m, new HighlightDueMsg(m.Editor.Version, m.ActiveId)).Cmd)) m = Send(m, reply);
        Assert.Empty(m.Editor.Errors);
    }

    [Fact]
    public async Task Saving_under_another_extension_changes_the_language()
    {
        var m = Json("select 1 from", "/work/a.sql");
        m = Send(m, new ToggleBreakpointMsg());
        m = Send(m, new DiagnosticsMsg(m.Editor.Version, [new ScriptError(1, 1, 0, "sql")], m.ActiveId));
        // Asked for while it still was SQL, answered after: not for the text as JSON.
        var late = await Replies(Step(m, new HighlightDueMsg(m.Editor.Version, m.ActiveId)).Cmd);

        var (json, cmd) = Step(m, new SavedMsg("/work/a.json", m.Editor.Version, m.ActiveId));
        Assert.Empty(json.Editor.Errors);
        Assert.Null(json.Editor.Highlight);
        Assert.Empty(json.Debugger.Breakpoints);
        Assert.False(json.Editor.IsDirty);
        json = late.Aggregate(json, Send);
        Assert.Empty(json.Editor.Errors);
        Assert.Null(json.Editor.Highlight);
        var due = Assert.IsType<HighlightDueMsg>(Assert.Single(await Replies(cmd)));
        foreach (var reply in await Replies(Step(json, due).Cmd)) json = Send(json, reply);
        Assert.Equal(1, Assert.Single(json.Editor.Errors).Line);
        Assert.NotNull(json.Editor.Highlight);

        // And back.
        var (sql, again) = Step(json, new SavedMsg("/work/b.sql", json.Editor.Version, json.ActiveId));
        Assert.Equal(EditorLanguage.Sql, sql.Editor.Language);
        Assert.IsType<HighlightDueMsg>(Assert.Single(await Replies(again)));
        // The same extension is nothing new.
        Assert.Empty(await Replies(Step(sql, new SavedMsg("/work/c.sql", sql.Editor.Version, sql.ActiveId)).Cmd));
    }

    [Fact]
    public void Vim_find_and_undo_work_as_in_any_buffer()
    {
        var m = Json("{ \"a\": 1 }");
        m = m with { Editor = m.Editor.WithVim(true) };
        m = Send(Send(m, Char('x')), Char('u'));
        Assert.Equal("{ \"a\": 1 }", m.Editor.FullText);
        Assert.Equal(Refusal, Send(m, new KeyMsg(ConsoleKey.K, 'K', true, false, false)).Notice);
        Assert.Equal(Refusal, Send(Send(m, Char('g')), Char('d')).Notice);
        m = Type(Send(m, new FindMsg()), "a");
        Assert.Single(m.Find!.Matches);
    }

    [Fact]
    public void A_table_picked_in_the_explorer_is_queried_in_a_buffer_of_its_own()
    {
        var m = BufferConnectionTests.Connected(database: "Sales") with { Width = 140, Height = 36, Editor = EditorState.Open("/work/a.json", "{}") };
        (m, _) = m.StartedExplorer();
        ExplorerNodeInfo Node(ExplorerKind kind) => m.Explorer.Infos.Values.Single(i => i.Kind == kind);
        m = Send(m, new ExplorerLoadedMsg(Node(ExplorerKind.Databases).Id, Node(ExplorerKind.Databases).FromDatabases([new("Sales", "ONLINE", true, false)])));
        m = m with { Explorer = m.Explorer.Open(Node(ExplorerKind.Database).Id).State };
        m = m with { Explorer = m.Explorer.Open(Node(ExplorerKind.Tables).Id).State };
        m = Send(m, new ExplorerLoadedMsg(Node(ExplorerKind.Tables).Id, Node(ExplorerKind.Tables).FromObjects([new(7, "dbo", "T", Data.Catalog.ObjectKind.Table, 3)])));
        m = m with { Explorer = m.Explorer with { Nav = m.Explorer.Nav.Reveal(Node(ExplorerKind.Table).Id, m.Explorer.Shown) } };

        var next = Send(m, new ExplorerSelectMsg(false));
        Assert.Equal(["{}", next.Editor.FullText], next.AllBuffers.Select(b => b.Editor.FullText));
        Assert.Contains("[T]", next.Editor.FullText);
        // From a script it goes where it always did.
        var script = Send(m with { Editor = EditorState.Open("/work/a.sql", "") }, new ExplorerSelectMsg(false));
        Assert.Contains("[T]", Assert.Single(script.AllBuffers).Editor.FullText);
    }

    [Fact]
    public void It_comes_back_with_the_session_as_json()
    {
        var dir = Directory.CreateTempSubdirectory("kiln-json-session-").FullName;
        try
        {
            var path = Path.Combine(dir, "a.json");
            File.WriteAllText(path, "{}");
            var store = new SessionStore(dir);
            store.Save(Type(Json("{}", path), " ").SessionNow());
            var editor = Assert.Single(SessionRestorer.Restore(store, out _)!.Buffers).Editor;
            Assert.Equal((EditorLanguage.Json, " {}", true), (editor.Language, editor.FullText, editor.IsDirty));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    private static async Task<List<IMsg>> Replies(ICmd? cmd)
    {
        if (cmd is null) return [];
        var reply = await cmd();
        if (reply.GetType().GetProperty("Cmds")?.GetValue(reply) is not IEnumerable<ICmd> inner) return [reply];
        var all = new List<IMsg>();
        foreach (var c in inner) all.AddRange(await Replies(c));
        return all;
    }
}
