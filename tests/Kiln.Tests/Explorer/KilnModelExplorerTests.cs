using ConsoleForge.Core;

using Kiln.Connection;
using Kiln.Data.Catalog;
using Kiln.Data.Execution;
using Kiln.Editor;
using Kiln.Explorer;
using Kiln.Keys;
using Kiln.Settings;

namespace Kiln.Tests.Explorer;

/// <summary>The explorer as <c>KilnModel.Update</c> drives it: messages in, model and command out. Nothing touches a server.</summary>
public class KilnModelExplorerTests
{
    // A catalog that is never asked: building the client opens nothing, and tests feed the answers in as messages.
    internal static readonly CatalogClient Catalog = new("Server=nowhere.invalid;User Id=u;Password=never-used;TrustServerCertificate=true");

    internal static KilnModel Model(int width = 140, string text = "", bool? visible = null) =>
        (KilnModel.Start(new ConnectState(), EditorState.Open("demo.sql", text)) with
        {
            Screen = Screen.Main,
            Info = new SessionInfo("srv", "AdventureWorks", 55),
            Catalog = Catalog,
            Width = width,
            Height = 36,
            SettingsPath = Path.Combine(Path.GetTempPath(), "kiln-explorer-tests-never-written", "settings.json"),
            StoredSettings = new KilnSettings { Explorer = new ExplorerSettings { Visible = visible } },
        }).Relayout();

    internal static KilnModel Send(KilnModel m, IMsg msg) => (KilnModel)m.Update(msg).Model;

    private static (KilnModel Model, ICmd? Cmd) Step(KilnModel m, IMsg msg)
    {
        var (model, cmd) = m.Update(msg);
        return ((KilnModel)model, cmd);
    }

    private static KeyMsg Press(ConsoleKey key, char? c = null, bool ctrl = false, bool alt = false) => new(key, c, Ctrl: ctrl, Alt: alt);

    private static KilnModel Typed(KilnModel m, string text)
    {
        foreach (var c in text) m = Send(m, new KeyMsg(ConsoleKey.A, c));
        return m;
    }

    /// <summary>Started, with the databases answered, the tables of AdventureWorks open and the cursor on the table Sales.Order.</summary>
    internal static KilnModel WithTable(int width = 140, string text = "", string kind = "table")
    {
        var m = Model(width, text);
        (m, _) = m.StartedExplorer();
        var dbs = ExplorerNodeInfoOf(m, ExplorerKind.Databases);
        m = Send(m, new ExplorerLoadedMsg(dbs.Id, dbs.FromDatabases([new("AdventureWorks", "ONLINE", true, false), new("master", "ONLINE", true, true)])));
        var db = m.Explorer.Infos.Values.Single(i => i.Kind == ExplorerKind.Database && i.Name == "AdventureWorks");
        m = Open(m, db.Id);
        var folder = m.Explorer.Infos.Values.Single(i => i.Database == "AdventureWorks" && i.Kind == (kind == "table" ? ExplorerKind.Tables : ExplorerKind.Views));
        m = Open(m, folder.Id);
        m = Send(m, new ExplorerLoadedMsg(folder.Id, folder.FromObjects(
            [new CatalogObject(7, "Sales", "Order", kind == "table" ? ObjectKind.Table : ObjectKind.View, 3)])));
        var obj = m.Explorer.Infos.Values.Single(i => i.IsObject);
        return m with { Explorer = m.Explorer with { Nav = m.Explorer.Nav.Select(obj.Id, m.Explorer.Shown) }, Focus = Pane.Explorer };
    }

    private static ExplorerNodeInfo ExplorerNodeInfoOf(KilnModel m, ExplorerKind kind) => m.Explorer.Infos.Values.Single(i => i.Kind == kind);

    private static KilnModel Open(KilnModel m, string id) =>
        m with { Explorer = m.Explorer.Open(id).State };

    // ── Showing ──────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(140, true)]
    [InlineData(100, true)]
    [InlineData(99, false)]
    [InlineData(80, false)]
    public void ItShowsByDefaultOnlyInWideWindows(int width, bool shown) => Assert.Equal(shown, Model(width).ExplorerShown);

    [Fact]
    public void TheUsersChoiceBeatsTheWidthInEitherDirection()
    {
        Assert.False(Model(140, visible: false).ExplorerShown);
        Assert.True(Model(80, visible: true).ExplorerShown);
    }

    [Fact]
    public void ItNeverTakesTheRoomOfAUsableEditor()
    {
        Assert.False(Model(57, visible: true).ExplorerShown);
        Assert.False(Model(50, visible: true).ExplorerShown);
        var wide = Model(120, visible: true) with { StoredSettings = new KilnSettings { Explorer = new() { Visible = true, Width = 500 } } };
        Assert.Equal(120 - KilnModel.MinMainWidth, wide.ExplorerWidth);
        var thin = Model(120, visible: true) with { StoredSettings = new KilnSettings { Explorer = new() { Visible = true, Width = 2 } } };
        Assert.Equal(ExplorerSettings.MinWidth, thin.ExplorerWidth);
    }

    [Fact]
    public void ToggleShowsFocusesRemembersAndStartsTheTree()
    {
        var (m, cmd) = Step(Model(80), new ToggleExplorerMsg());

        Assert.True(m.ExplorerShown);
        Assert.Equal(Pane.Explorer, m.Focus);
        Assert.True(m.StoredSettings.Explorer.Visible);
        Assert.True(m.Explorer.Started);
        Assert.NotNull(cmd);
    }

    [Fact]
    public void ToggleOffReturnsFocusToTheEditorAndRemembersIt()
    {
        var shown = Send(Model(140), new ToggleExplorerMsg());
        Assert.False(shown.ExplorerShown); // was shown by default, so the toggle hides it
        Assert.Equal(false, shown.StoredSettings.Explorer.Visible);

        var focused = Model(140) with { Focus = Pane.Explorer };
        Assert.Equal(Pane.Editor, Send(focused, new ToggleExplorerMsg()).Focus);
    }

    [Fact]
    public void ToggleInATinyWindowSaysWhy()
    {
        var m = Send(Model(50), new ToggleExplorerMsg());

        Assert.False(m.ExplorerShown);
        Assert.Contains("too small", m.Notice);
        Assert.Null(m.StoredSettings.Explorer.Visible);
    }

    [Fact]
    public void ANeverShownExplorerDoesNotTouchTheServer()
    {
        // Autocomplete reads the catalog too, for itself; this is about the explorer's own reads.
        var model = Model(80) with { StoredSettings = new Kiln.Settings.KilnSettings { Autocomplete = false } };
        var (m, cmd) = Step(model, new WindowResizeMsg(90, 30));

        Assert.False(m.Explorer.Started);
        Assert.Null(cmd);
    }

    [Fact]
    public void GrowingTheWindowPastTheAutoWidthStartsIt()
    {
        var (m, cmd) = Step(Model(80), new WindowResizeMsg(120, 36));

        Assert.True(m.Explorer.Started);
        Assert.NotNull(cmd);
    }

    [Fact]
    public void ConnectingWithTheExplorerShownStartsIt()
    {
        var m = Model() with { Screen = Screen.Connect, Info = null, Catalog = null };
        m = m with { Connect = m.Connect with { Phase = ConnectPhase.Connecting, Attempt = 1 } };
        Assert.Equal(Screen.Connect, m.Screen);

        // The session is never used: only the model's reaction is under test.
        var (after, cmd) = Step(m, new ConnectedMsg(1, null!, new SessionInfo("srv", "master", 3), Catalog));

        Assert.Equal(Screen.Main, after.Screen);
        Assert.True(after.Explorer.Started);
        Assert.NotNull(cmd);
        Assert.Same(Catalog, after.Catalog);
    }

    [Fact]
    public void ShrinkingTheWindowTakesFocusOffAnExplorerThatIsGone()
    {
        var m = Model(140) with { Focus = Pane.Explorer };

        m = Send(m, new WindowResizeMsg(80, 36));

        Assert.False(m.ExplorerShown);
        Assert.Equal(Pane.Editor, m.Focus);
    }

    // ── Keys ─────────────────────────────────────────────────────────────────

    [Fact]
    public void CtrlBAndF2Toggle()
    {
        Assert.False(Send(Model(140), Press(ConsoleKey.B, ctrl: true)).ExplorerShown);
        Assert.False(Send(Model(140), Press(ConsoleKey.F2)).ExplorerShown);
    }

    [Fact]
    public void VimKeepsCtrlBInNormalModeAndF2StillToggles()
    {
        var m = Model(140);
        m = m with { Editor = m.Editor.WithVim(true) };

        var paged = Send(m, Press(ConsoleKey.B, ctrl: true));
        Assert.True(paged.ExplorerShown);

        Assert.False(Send(m, Press(ConsoleKey.F2)).ExplorerShown);
    }

    [Fact]
    public void VimInInsertModeLeavesCtrlBToKiln()
    {
        var m = Model(140);
        m = m with { Editor = m.Editor.WithVim(true) };
        m = Send(m, new KeyMsg(ConsoleKey.I, 'i'));

        Assert.False(Send(m, Press(ConsoleKey.B, ctrl: true)).ExplorerShown);
    }

    [Fact]
    public void F6CyclesExplorerEditorResults()
    {
        var m = Model(140);
        var order = new List<Pane> { m.Focus };
        for (var i = 0; i < 3; i++)
        {
            m = Send(m, Press(ConsoleKey.F6));
            order.Add(m.Focus);
        }

        Assert.Equal([Pane.Editor, Pane.Results, Pane.Explorer, Pane.Editor], order);
    }

    [Fact]
    public void F6WithoutTheExplorerStillSwitchesTwoPanes()
    {
        var m = Model(80);

        Assert.Equal(Pane.Results, Send(m, Press(ConsoleKey.F6)).Focus);
        Assert.Equal(Pane.Editor, Send(m with { Focus = Pane.Results }, Press(ConsoleKey.F6)).Focus);
    }

    [Fact]
    public void TabLeavesTheExplorerForTheEditor()
    {
        var m = Model(140) with { Focus = Pane.Explorer };

        Assert.Equal(Pane.Editor, Send(m, Press(ConsoleKey.Tab)).Focus);
        Assert.Equal(Pane.Editor, Send(m with { Focus = Pane.Results }, Press(ConsoleKey.Tab)).Focus);
    }

    [Fact]
    public void CtrlF9DoesNotMaximizeTheExplorer()
    {
        var m = Send(Model(140) with { Focus = Pane.Explorer }, Press(ConsoleKey.F9, ctrl: true));

        Assert.Null(m.Maximized);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CtrlAndAltArrowsSizeTheExplorerAndItIsRemembered(bool alt)
    {
        var m = Model(140) with { Focus = Pane.Explorer };
        var width = m.ExplorerWidth;

        var (wider, cmd) = Step(m, Press(ConsoleKey.RightArrow, ctrl: !alt, alt: alt));
        Assert.Equal(width + 2, wider.ExplorerWidth);
        Assert.Equal(width + 2, wider.StoredSettings.Explorer.Width);
        Assert.NotNull(cmd);

        Assert.Equal(width - 2, Send(m, Press(ConsoleKey.LeftArrow, ctrl: !alt, alt: alt)).ExplorerWidth);
    }

    [Fact]
    public void ResizingStopsAtTheMinimumAndAtTheEditorsRoom()
    {
        var m = Model(140) with { Focus = Pane.Explorer };
        for (var i = 0; i < 60; i++) m = Send(m, Press(ConsoleKey.LeftArrow, ctrl: true));
        Assert.Equal(ExplorerSettings.MinWidth, m.ExplorerWidth);

        var (stuck, cmd) = Step(m, Press(ConsoleKey.LeftArrow, ctrl: true));
        Assert.Null(cmd); // nothing to remember when nothing moved
        for (var i = 0; i < 100; i++) stuck = Send(stuck, Press(ConsoleKey.RightArrow, ctrl: true));
        Assert.Equal(140 - KilnModel.MinMainWidth, stuck.ExplorerWidth);
    }

    [Fact]
    public void AltArrowsStillSwitchResultSetsOutsideTheExplorer()
    {
        // The explorer takes them for sizing only while it has the keys; with the editor focused they are the result-set keys.
        var m = Model(140) with { Focus = Pane.Editor };
        var width = m.ExplorerWidth;

        Assert.Equal(width, Send(m, Press(ConsoleKey.RightArrow, alt: true)).ExplorerWidth);
    }

    [Fact]
    public void LettersAreTextInTheEditorAndActionsInTheExplorer()
    {
        var typed = Send(Model(140, "x"), new KeyMsg(ConsoleKey.S, 's'));
        Assert.Contains("s", typed.Editor.FullText);

        var m = WithTable(text: "");
        var acted = Send(m, new KeyMsg(ConsoleKey.S, 's'));
        Assert.Equal("SELECT TOP 1000 * FROM [Sales].[Order];", acted.Editor.FullText);
    }

    // ── Loading ──────────────────────────────────────────────────────────────

    [Fact]
    public void OpeningAFolderWithTheKeyboardAsksTheServerOnce()
    {
        var m = WithTable();
        var table = m.Explorer.Selected!;

        // Table -> its Columns folder: down to it after opening the table.
        m = Send(m, Press(ConsoleKey.RightArrow));
        m = Send(m, Press(ConsoleKey.RightArrow));
        Assert.Equal(ExplorerKind.Columns, m.Explorer.Selected!.Kind);
        var (opened, cmd) = Step(m, Press(ConsoleKey.RightArrow));

        Assert.NotNull(cmd);
        Assert.True(opened.Explorer.Nav.IsLoading(opened.Explorer.Selected!.Id));
        Assert.Equal(table.Id, ExplorerNodeInfoOf(opened, ExplorerKind.Table).Id);
        // Enter on the node already loading closes it rather than asking again.
        var (closed, none) = Step(opened, Press(ConsoleKey.Enter));
        Assert.Null(none);
        Assert.False(closed.Explorer.Nav.IsExpanded(closed.Explorer.Selected!.Id));
    }

    [Fact]
    public void AnAnswerPutsTheColumnsUnderTheTable()
    {
        var m = WithTable();
        m = Send(m, Press(ConsoleKey.RightArrow));
        m = Send(m, Press(ConsoleKey.RightArrow));
        m = Send(m, Press(ConsoleKey.RightArrow));
        var columns = m.Explorer.Selected!;

        m = Send(m, new ExplorerLoadedMsg(columns.Id, columns.FromColumns([new CatalogColumn("SalesOrderID", "int", false, true)])));

        var rows = m.Explorer.Nav.Rows(m.Explorer.Shown);
        var names = Enumerable.Range(0, rows.Count).Select(i => rows[i].Node?.Text).ToList();
        Assert.Contains("SalesOrderID", names);
    }

    [Fact]
    public void AFailedLoadCollapsesTheNodeAndSaysWhy()
    {
        var m = WithTable();
        m = Send(m, Press(ConsoleKey.RightArrow));
        m = Send(m, Press(ConsoleKey.RightArrow));
        m = Send(m, Press(ConsoleKey.RightArrow));
        var columns = m.Explorer.Selected!;

        m = Send(m, new ExplorerLoadFailedMsg(columns.Id, "The SELECT permission was denied on the object 'x'."));

        Assert.False(m.Explorer.Nav.IsExpanded(columns.Id));
        Assert.False(m.Explorer.Nav.IsLoading(columns.Id));
        Assert.True(m.NoticeIsError);
        Assert.Contains("permission was denied", m.Notice);
    }

    [Fact]
    public void TheTreesRegionSetsItsViewport()
    {
        var m = Model(140);
        (m, _) = m.StartedExplorer();

        m = Send(m, new RegionChangedMsg(global::Kiln.Views.KilnView.ExplorerKey, new ConsoleForge.Layout.Region(1, 1, 30, 20)));

        Assert.Equal(20, m.Explorer.Nav.ViewportHeight);
    }

    [Fact]
    public void RefreshOnItsLetterAsksAgainForTheFolderUnderTheCursor()
    {
        var m = WithTable();
        var databases = ExplorerNodeInfoOf(m, ExplorerKind.Databases);
        m = m with { Explorer = m.Explorer with { Nav = m.Explorer.Nav.Select(databases.Id, m.Explorer.Shown) } };

        var (after, cmd) = Step(m, new KeyMsg(ConsoleKey.R, 'r'));

        Assert.NotNull(cmd);
        Assert.True(after.Explorer.Nav.IsLoading(databases.Id));
    }

    [Fact]
    public void RefreshOnAnObjectWithNothingOpenBelowItAsksForNothing()
    {
        var (after, cmd) = Step(WithTable(), new KeyMsg(ConsoleKey.R, 'r'));

        Assert.Null(cmd);
        Assert.Equal(ExplorerKind.Table, after.Explorer.Selected!.Kind);
    }

    // ── Actions ──────────────────────────────────────────────────────────────

    [Fact]
    public void SelectReplacesAnEmptyBufferAndLeavesTheCursorAtTheEnd()
    {
        var m = Send(WithTable(), new ExplorerSelectMsg(false));

        Assert.Equal("SELECT TOP 1000 * FROM [Sales].[Order];", m.Editor.FullText);
        Assert.Equal(Pane.Editor, m.Focus);
        Assert.Equal(0, m.Editor.Text.CursorRow);
        Assert.Equal(m.Editor.FullText.Length, m.Editor.Text.CursorCol);
        Assert.Null(m.Run);
        Assert.True(m.Editor.IsDirty);
    }

    [Fact]
    public void SelectGoesAfterExistingTextWithABlankLine()
    {
        var m = Send(WithTable(text: "select 1"), new ExplorerSelectMsg(false));

        Assert.Equal("select 1\n\nSELECT TOP 1000 * FROM [Sales].[Order];", m.Editor.FullText);
    }

    [Theory]
    [InlineData("select 1\n", "select 1\n\nSELECT")]
    [InlineData("select 1\n\n", "select 1\n\nSELECT")]
    [InlineData("select 1\n\n\n", "select 1\n\n\nSELECT")]
    public void TheGapIsExactlyOneBlankLine(string before, string expectedStart)
    {
        var m = Send(WithTable(text: before), new ExplorerSelectMsg(false));

        Assert.StartsWith(expectedStart, m.Editor.FullText);
    }

    [Fact]
    public void AnEditorOfOnlyWhitespaceIsReplaced()
    {
        var m = Send(WithTable(text: "  \n \n"), new ExplorerSelectMsg(false));

        Assert.Equal("SELECT TOP 1000 * FROM [Sales].[Order];", m.Editor.FullText);
    }

    [Fact]
    public void SelectAndRunWithoutAConnectionStillPutsTheTextInAndSaysSo()
    {
        var after = Send(WithTable(), new ExplorerSelectMsg(true));

        Assert.Contains("SELECT TOP 1000", after.Editor.FullText);
        Assert.Equal("Not connected.", after.Notice);
        Assert.Null(after.Run);
    }

    [Fact]
    public void SelectOnAnotherDatabaseUsesAThreePartName()
    {
        var m = WithTable() with { Info = new SessionInfo("srv", "master", 55) };

        m = Send(m, new ExplorerSelectMsg(false));

        Assert.Equal("SELECT TOP 1000 * FROM [AdventureWorks].[Sales].[Order];", m.Editor.FullText);
    }

    [Fact]
    public void SelectIsRefusedOnAFolderWithoutTouchingTheEditor()
    {
        var m = Model(140, "keep") with { Focus = Pane.Explorer };
        (m, _) = m.StartedExplorer();

        m = Send(m, new ExplorerSelectMsg(false));

        Assert.Equal("keep", m.Editor.FullText);
        Assert.Contains("table or view", m.Notice);
    }

    [Fact]
    public void ViewsAreSelectableToo()
    {
        var m = Send(WithTable(kind: "view"), new ExplorerSelectMsg(false));

        Assert.Equal("SELECT TOP 1000 * FROM [Sales].[Order];", m.Editor.FullText);
    }

    [Fact]
    public void InsertNamePutsTheQuotedNameAtTheCursor()
    {
        var m = WithTable(text: "select * from ");
        m = m with { Editor = m.Editor.WithCursorAt(m.Editor.FullText.Length) };

        m = Send(m, new KeyMsg(ConsoleKey.I, 'i'));

        Assert.Equal("select * from [Sales].[Order]", m.Editor.FullText);
        Assert.Equal(Pane.Editor, m.Focus);
    }

    [Fact]
    public void ScriptAsksForTheDefinitionAndTheAnswerLandsInTheEditor()
    {
        var m = WithTable();
        var (asked, cmd) = Step(m, new ExplorerScriptMsg());
        Assert.NotNull(cmd);
        Assert.Equal(Pane.Explorer, asked.Focus);

        var node = m.Explorer.Selected!;
        var done = Send(asked, new ScriptReadyMsg(node, "CREATE TABLE [Sales].[Order]\r\n(\r\n    [Id] int NOT NULL\r\n);\r\n"));

        Assert.Equal("CREATE TABLE [Sales].[Order]\n(\n    [Id] int NOT NULL\n);\n", done.Editor.FullText.TrimEnd('\n') + "\n");
        Assert.Equal(Pane.Editor, done.Focus);
        Assert.Contains("Scripted", done.Notice);
    }

    [Fact]
    public void AScriptForAnotherDatabaseStartsWithUseAndGo()
    {
        var m = WithTable() with { Info = new SessionInfo("srv", "master", 55) };
        var node = m.Explorer.Selected!;

        m = Send(m, new ScriptReadyMsg(node, "CREATE VIEW v AS SELECT 1"));

        Assert.StartsWith("USE [AdventureWorks];\nGO\nCREATE VIEW v AS SELECT 1", m.Editor.FullText);
    }

    [Fact]
    public void AScriptGoesToANewBufferWhenTheEditorHasText()
    {
        var after = WithTable(text: "select 1;", kind: "view");
        var view = after.Explorer.Selected!;
        var done = Send(after, new ScriptReadyMsg(view, "CREATE VIEW v AS SELECT 1"));

        // The query being written is left alone; the definition has a tab of its own, so it needs no GO.
        Assert.Equal(2, done.Buffers.Count);
        Assert.Equal(1, done.ActiveIndex);
        Assert.Equal("CREATE VIEW v AS SELECT 1", done.Editor.FullText.TrimEnd((char)10));
        Assert.Null(done.Editor.Path);
        Assert.Equal("select 1;", done.AllBuffers[0].Editor.FullText);
        Assert.Equal(Pane.Editor, done.Focus);
        Assert.Contains("Scripted", done.Notice);
    }

    [Fact]
    public void AScriptGoesInPlaceOfAnEmptyUntouchedBuffer()
    {
        var empty = WithTable(kind: "view") with { Editor = new Kiln.Editor.EditorState() };
        var done = Send(empty, new ScriptReadyMsg(empty.Explorer.Selected!, "CREATE VIEW v AS SELECT 1"));
        Assert.Single(done.Buffers);
        Assert.Equal("CREATE VIEW v AS SELECT 1", done.Editor.FullText.TrimEnd('\n'));
    }

    [Fact]
    public void SelectGoesToTheBufferInFrontAndTheOthersAreLeftAlone()
    {
        var m = WithTable(text: "select 1;");
        m = Send(m, new NewBufferMsg());
        m = Send(m, new SwitchBufferMsg(0));
        m = Send(m, new ExplorerSelectMsg(false));
        Assert.Contains("[Order]", m.Editor.FullText);
        Assert.Equal("", m.AllBuffers[1].Editor.FullText);
    }

    [Fact]
    public void AScriptFailureIsANotice()
    {
        var m = Send(WithTable(), new ScriptFailedMsg("denied"));

        Assert.True(m.NoticeIsError);
        Assert.Contains("denied", m.Notice);
    }

    [Fact]
    public void UseAsksTheSessionAndTheAnswerUpdatesTheStatusAndTheTree()
    {
        var m = WithTable();
        // Cursor on the database itself.
        m = m with { Explorer = m.Explorer with { Nav = m.Explorer.Nav.Select(m.Explorer.Infos.Values.Single(i => i.Kind == ExplorerKind.Database && i.Name == "master").Id, m.Explorer.Shown) } };

        var (asked, cmd) = Step(m with { Session = null }, new ExplorerUseMsg());
        Assert.Contains("Not connected", asked.Notice);
        Assert.Null(cmd);

        var done = Send(m, new DatabaseChangedMsg("master"));
        Assert.Equal("master", done.Info!.Database);
        Assert.Equal("master", done.Explorer.Current);
        Assert.Equal(global::Kiln.Views.Theming.Accent, TreeNode.Find(done.Explorer.Roots, m.Explorer.Selected!.Id)!.Style);
    }

    [Fact]
    public void UseWhileAQueryRunsIsRefused()
    {
        var m = WithTable() with { Run = new Kiln.Running.RunState { Id = 1, Handle = new Kiln.Running.RunHandle(), Script = "x", Started = default, Now = default } };

        var (after, cmd) = Step(m, new ExplorerUseMsg());

        Assert.Null(cmd);
        Assert.True(after.NoticeIsError);
    }

    [Fact]
    public void AUseFailureIsANotice()
    {
        var m = Send(WithTable(), new UseFailedMsg("Cannot open database"));

        Assert.True(m.NoticeIsError);
        Assert.Contains("Cannot open database", m.Notice);
    }

    [Fact]
    public void AScriptRunThatEndsInAnotherDatabaseMarksItInTheTree()
    {
        var m = WithTable();
        m = m with { Run = new Kiln.Running.RunState { Id = 1, Handle = new Kiln.Running.RunHandle(), Script = "use master", Started = default, Now = default } };

        m = Send(m, new RunFinishedMsg(1, "master"));

        Assert.Equal("master", m.Explorer.Current);
    }

    // ── Filter ───────────────────────────────────────────────────────────────

    [Fact]
    public void SlashStartsAFilterThatNarrowsAsYouTypeAndEscClears()
    {
        var m = WithTable();
        m = Send(m, new KeyMsg(ConsoleKey.Oem2, '/'));
        Assert.True(m.Explorer.Filtering);

        m = Typed(m, "ord");
        Assert.Equal("ord", m.Explorer.FilterText);
        var rows = m.Explorer.Nav.Rows(m.Explorer.Shown);
        Assert.Contains("Sales.Order", Enumerable.Range(0, rows.Count).Select(i => rows[i].Node?.Text));
        Assert.DoesNotContain("master", Enumerable.Range(0, rows.Count).Select(i => rows[i].Node?.Text));

        m = Send(m, Press(ConsoleKey.Escape));
        Assert.False(m.Explorer.Filtering);
        Assert.Equal("", m.Explorer.FilterText);
        Assert.Same(m.Explorer.Roots, m.Explorer.Shown);
    }

    [Fact]
    public void WhileTypingTheFilterLettersAreTextNotActions()
    {
        var m = Send(WithTable(), new KeyMsg(ConsoleKey.Oem2, '/'));

        m = Typed(m, "sic");

        Assert.Equal("sic", m.Explorer.FilterText);
        Assert.Equal("", m.Editor.FullText);
    }

    [Fact]
    public void WhileTypingTheFilterKilnsOwnKeysStillWork()
    {
        var m = Send(WithTable(), new KeyMsg(ConsoleKey.Oem2, '/'));

        Assert.Equal(Pane.Editor, Send(m, Press(ConsoleKey.F6)).Focus);
        Assert.False(Send(m, Press(ConsoleKey.F2)).ExplorerShown);
    }

    [Fact]
    public void EnterKeepsTheFilterAndReturnsTheLettersToTheTree()
    {
        var m = Send(WithTable(), new KeyMsg(ConsoleKey.Oem2, '/'));
        m = Typed(m, "order");
        m = Send(m, Press(ConsoleKey.Enter));

        Assert.False(m.Explorer.Filtering);
        Assert.Equal("order", m.Explorer.FilterText);
        // Esc with a kept filter clears it.
        Assert.Equal("", Send(m, Press(ConsoleKey.Escape)).Explorer.FilterText);
    }

    // ── Palette ──────────────────────────────────────────────────────────────

    private static IReadOnlyList<string> Palette(KilnModel m) => KilnKeys.For(m.KeyContext).Actions.Where(a => a.Binding.Enabled && a.Binding.HelpDescription.Length > 0).Select(a => a.Binding.HelpDescription).ToList();

    [Fact]
    public void ThePaletteOffersTheToggleAlwaysAndTheActionsWhenTheNodeAllowsThem()
    {
        var none = Palette(Model(80));
        Assert.Contains("toggle object explorer", none);
        Assert.DoesNotContain(none, d => d.StartsWith("explorer:", StringComparison.Ordinal));

        var table = Palette(WithTable(width: 140) with { Focus = Pane.Editor });
        Assert.Contains("explorer: SELECT TOP 1000", table);
        Assert.Contains("explorer: script CREATE", table);
        Assert.Contains("explorer: USE database", table);
        Assert.Contains("explorer: filter", table);
    }

    [Fact]
    public void AFolderOffersNoSelectOrScript()
    {
        var m = Model(140) with { Focus = Pane.Explorer };
        (m, _) = m.StartedExplorer();

        var items = Palette(m);

        Assert.DoesNotContain("explorer: SELECT TOP 1000", items);
        Assert.DoesNotContain("explorer: script CREATE", items);
        Assert.Contains("explorer: refresh", items);
    }

    [Fact]
    public void TheExplorersLettersAreNotBoundFromTheEditor()
    {
        var m = WithTable() with { Focus = Pane.Editor };

        Assert.Null(KilnKeys.For(m.KeyContext).Handle(new KeyMsg(ConsoleKey.S, 's')));
        Assert.NotNull(KilnKeys.For(m.KeyContext with { Focus = Pane.Explorer }).Handle(new KeyMsg(ConsoleKey.S, 's')));
    }

    [Fact]
    public void HelpListsTheExplorersKeysWhileItIsFocused()
    {
        var help = KilnKeys.Help(WithTable().KeyContext).Select(b => b.HelpDescription).ToList();

        Assert.Contains("select", help);
        Assert.Contains("script", help);
        Assert.Contains("filter", help);
    }
}
