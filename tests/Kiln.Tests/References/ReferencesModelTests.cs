using ConsoleForge.Core;

using Kiln.Connection;
using Kiln.Data.Catalog;
using Kiln.Data.Completion;
using Kiln.Data.Execution;
using Kiln.Data.References;
using Kiln.Editor;
using Kiln.Keys;
using Kiln.References;
using Kiln.Results;
using Kiln.Settings;
using Kiln.Tests.Completion;
using Kiln.Tests.Explorer;
using Kiln.Tests.Views;
using Kiln.Views;

using static Kiln.Tests.Buffers.BufferTests;

namespace Kiln.Tests.References;

/// <summary>Find references through the model: every way in, the tab as results stream in, opening objects, and which buffer it all belongs to.</summary>
public class ReferencesModelTests
{
    private const string Database = "Shop";
    private static readonly SessionOpener Opener = new("Server=nowhere;User Id=u;Password=p;TrustServerCertificate=true", "dev");
    private static readonly CatalogClient Catalog = new("Server=nowhere;User Id=u;Password=p;TrustServerCertificate=true");

    private static readonly ReferenceObject Orders = new(Database, 1, "Sales", "Orders", "U");
    private static readonly ReferenceObject Report = new(Database, 2, "dbo", "Report", "P");
    private static readonly ReferenceObject Nightly = new(Database, 3, "dbo", "Nightly", "P");
    private static readonly ReferenceObject Lines = new(Database, 4, "Sales", "Lines", "U");

    // Connected to a made-up server, with a schema read, and the cursor where the | is.
    internal static KilnModel Model(string marked = "SELECT * FROM Sales.Cust|omer", bool vim = false)
    {
        var (text, at) = Kiln.Tests.Completion.Assist.Split(marked);
        var m = InMain(text) with
        {
            Opener = Opener,
            Catalog = Catalog,
            Info = new SessionInfo("nowhere", Database, 55),
            StoredSettings = new KilnSettings { Autocomplete = false, Vim = vim },
            SettingsPath = "/nonexistent/settings.json",
        };
        m = Send(m, new WindowResizeMsg(140, 44));
        m = m with { Editor = m.Editor.WithVim(vim) };
        var schema = new SchemaSnapshot(TestSchema.Snapshot.Objects, TestSchema.Snapshot.Routines) { Database = Database, Databases = [Database, "Other"], LinkedServers = ["LS1"] };
        m = Send(m, new SchemaLoadedMsg(Opener.Key, Database, schema, m.ActiveId));
        return m with { Editor = m.Editor.WithCursorAt(at) };
    }

    private static ObjectReference In(ReferenceObject o, int line, ReferenceUsage usage, ReferenceSource source = ReferenceSource.Code) =>
        new(o, source == ReferenceSource.Possible ? ReferenceGroup.Possible : o.Group, usage, source) { Line = line };

    private static FoundReference Found(ObjectReference r) => new(r, r.Line == 0 && r.Code is null ? null : new ReferenceCode(Highlighting.Compute(r.Code ?? string.Join('\n', Enumerable.Range(1, 90).Select(i => $"-- row {i}"))), 1));

    /// <summary>The tab for Sales.Orders, both its searches going.</summary>
    internal static KilnModel Asked(KilnModel? from = null)
    {
        var m = Send(from ?? Model(), new FindReferencesMsg());
        return Send(m, new ReferenceTargetMsg(m.ActiveId, m.Results.References.Asked, Opener.Key, Catalog, Orders));
    }

    private static int Search(KilnModel m, string node) => m.Results.References.Searches[node].Id;

    private static KilnModel Add(KilnModel m, string node, params ObjectReference[] found) => Send(m, new ReferencesFoundMsg(m.ActiveId, Search(m, node), [.. found.Select(Found)]));

    private static KilnModel End(KilnModel m, string node, int hidden = 0, bool dependencies = true, bool all = true) =>
        Send(m, new ReferencesEndedMsg(m.ActiveId, Search(m, node), new ReferencesSearched(hidden, dependencies, all), null));

    /// <summary>The tab with everything found: a procedure twice, a foreign key and a possible match, and nothing that Orders uses.</summary>
    internal static KilnModel Answered(KilnModel? from = null)
    {
        var m = Asked(from);
        m = Add(m, ReferencesState.ReferencedBy,
            new ObjectReference(Report, ReferenceGroup.Procedures, ReferenceUsage.Unknown, ReferenceSource.Catalog),
            new ObjectReference(Lines, ReferenceGroup.ForeignKeys, ReferenceUsage.ForeignKey, ReferenceSource.Catalog) { Through = "FK_Lines", Column = "OrderId", Code = "ALTER TABLE x" });
        m = Add(m, ReferencesState.ReferencedBy, In(Report, 12, ReferenceUsage.Update), In(Report, 40, ReferenceUsage.Select, ReferenceSource.Dynamic), In(Nightly, 3, ReferenceUsage.Unknown, ReferenceSource.Possible));
        return Frame.Settle(End(End(m, ReferencesState.ReferencedBy, hidden: 2), ReferencesState.Uses));
    }

    private static IEnumerable<TreeRow> RowsOf(ReferencesState state)
    {
        var rows = state.Nav.Rows(state.Roots);
        for (var i = 0; i < rows.Count; i++) yield return rows[i];
    }

    // The rows of the tree: indentation, label and detail.
    private static List<string> Rows(KilnModel m) =>
        [.. RowsOf(m.Results.References).Select(r => new string(' ', r.Depth * 2) + (r.Node is { } n ? $"{n.Label} | {n.DetailText}" : "(loading)"))];

    private static KilnModel On(KilnModel m, string label, int nth = 0)
    {
        var state = m.Results.References;
        var node = RowsOf(state).Where(r => r.Node?.Label == label).ElementAt(nth).Node!;
        return m with { Results = m.Results with { References = state with { Nav = state.Nav.Select(node.Id, state.Roots) } } };
    }

    // ── Ways in ──────────────────────────────────────────────────────────────

    private static void Asks(KilnModel m, ICmd? cmd, string what)
    {
        Assert.NotNull(cmd);
        Assert.Equal($"Looking up {what}…", m.Notice);
        Assert.Equal(1, m.Results.References.Asked);
    }

    [Theory]
    [InlineData(ConsoleKey.F12, true, false)]
    [InlineData(ConsoleKey.R, false, true)]
    public void The_keys_ask_about_the_name_under_the_cursor(ConsoleKey key, bool shift, bool alt)
    {
        var (m, cmd) = Step(Model(), new KeyMsg(key, null, shift, alt, false));

        Asks(m, cmd, "Sales.Customer");
    }

    [Fact]
    public void F12_alone_still_goes_to_the_definition() =>
        Assert.StartsWith("Reading", Send(Model(), new KeyMsg(ConsoleKey.F12, null)).Notice);

    [Fact]
    public void Gr_asks_in_vims_normal_mode_and_leaves_no_half_typed_command()
    {
        var m = Send(Model(vim: true), new KeyMsg(ConsoleKey.G, 'g'));
        (m, var cmd) = Step(m, new KeyMsg(ConsoleKey.R, 'r'));

        Asks(m, cmd, "Sales.Customer");
        Assert.Equal("", m.Editor.Vim!.PendingKeys);
        Assert.Equal("SELECT * FROM Sales.Customer", m.Editor.FullText);
    }

    [Theory]
    [InlineData(":refs dbo.uspLogError", "dbo.uspLogError")]
    [InlineData(":refs ufnGetStock", "dbo.ufnGetStock")]
    [InlineData(":refs customer.personid", "Sales.Customer.PersonID")]
    [InlineData(":refs Sales.Customer.PersonID", "Sales.Customer.PersonID")]
    [InlineData(":refs", "Sales.Customer")]
    public void The_refs_command_asks_about_a_name(string line, string what)
    {
        var m = line.Aggregate(Model(vim: true), (acc, c) => Send(acc, new KeyMsg(ConsoleKey.A, c)));
        (m, var cmd) = Step(m, new KeyMsg(ConsoleKey.Enter, null));

        Asks(m, cmd, what);
    }

    [Fact]
    public void D_in_the_explorer_asks_about_the_object_there()
    {
        var (m, cmd) = Step(KilnModelExplorerTests.WithTable(), new KeyMsg(ConsoleKey.D, 'd'));

        Asks(m, cmd, "Sales.Order");
    }

    [Theory]
    [InlineData("SELECT CustomerID| FROM Sales.Customer", "Sales.Customer.CustomerID")]
    [InlineData("SELECT c.PersonID| FROM Sales.Customer c", "Sales.Customer.PersonID")]
    [InlineData("SELECT c|.PersonID FROM Sales.Customer c", "Sales.Customer")]
    public void On_a_column_it_is_the_column_and_on_an_alias_the_table(string marked, string what)
    {
        var (m, cmd) = Step(Model(marked), new FindReferencesMsg());

        Asks(m, cmd, what);
    }

    [Theory]
    [InlineData("WITH x AS (SELECT 1 AS a) SELECT * FROM x|", "made by the query itself")]
    [InlineData("SELECT |1", "No name")]
    public void What_has_no_references_here_says_so(string marked, string notice)
    {
        var m = Send(Model(marked), new FindReferencesMsg());

        Assert.Equal(0, m.Results.References.Asked);
        Assert.False(m.Results.References.HasTarget);
        Assert.Contains(notice, m.Notice);
    }

    [Fact]
    public void A_linked_servers_table_is_out_of_scope_and_says_so()
    {
        var m = Send(Model("SELECT * FROM LS1.Alpha.dbo.Remote|One"), new FindReferencesMsg());
        IReadOnlyList<SchemaColumn> columns = [new("Id", "int", false)];
        m = Send(m, new RemoteLoadedMsg(m.ServerKey!, new RemoteKey(RemoteKind.Columns, "LS1", "Alpha", "dbo", "RemoteOne"), columns, m.ActiveId));

        Assert.Contains("on a linked server", m.Notice);
    }

    [Fact]
    public void A_name_in_another_database_is_looked_up_there()
    {
        var m = Model("SELECT * FROM Other.Sales.Customer|");
        m = Send(m, new SchemaLoadedMsg(Opener.Key, "Other", new SchemaSnapshot(TestSchema.Snapshot.Objects, []) { Database = "Other" }, m.ActiveId));

        var (asked, cmd) = Step(m, new FindReferencesMsg());

        Asks(asked, cmd, "Sales.Customer");
    }

    [Fact]
    public void It_waits_for_a_schema_that_is_still_loading()
    {
        var m = Send(Model("SELECT * FROM Other.Sales.Customer|"), new FindReferencesMsg());

        Assert.Equal(Kiln.Assist.AssistAction.References, m.AssistWaiting?.Action);
        m = Send(m, new SchemaLoadedMsg(Opener.Key, "Other", new SchemaSnapshot(TestSchema.Snapshot.Objects, []) { Database = "Other" }, m.ActiveId));
        Assert.Null(m.AssistWaiting);
        Assert.Equal("Looking up Sales.Customer…", m.Notice);
    }

    [Fact]
    public void A_name_the_server_does_not_have_keeps_the_tab_there_was()
    {
        var m = Send(Answered(), new FindReferencesMsg());
        m = Send(m, new ReferenceTargetFailedMsg(m.ActiveId, m.Results.References.Asked, "Nothing called x."));

        Assert.True(m.NoticeIsError);
        Assert.Equal(Orders, m.Results.References.Target);
    }

    // ── The tab ──────────────────────────────────────────────────────────────

    [Fact]
    public void The_tab_comes_up_searching_both_ways()
    {
        var m = Asked();

        Assert.Equal((ResultsTab.References, Pane.Results), (m.Results.Tab, m.Focus));
        Assert.Contains("References", ResultTabs.Labels(m.Results));
        Assert.Equal(["Referenced by | searching…", "  (loading)", "Uses | searching…", "  (loading)", "Other databases | not searched"], Rows(m));
        Assert.Equal(2, m.Subscriptions().Count(s => s.Key.StartsWith("kiln/references/", StringComparison.Ordinal)));
    }

    [Fact]
    public void References_are_grouped_by_kind_with_their_use_and_line()
    {
        var m = Answered();

        // The catalog's word for dbo.Report went when its text said where.
        Assert.Equal(
        [
            "Referenced by | 2 objects",
            "  Procedures | 2",
            "    dbo.Report | UPDATE · 12",
            "    dbo.Report | dynamic · 40",
            "  Foreign keys | 1",
            "    Sales.Lines | FK_Lines · foreign key",
            "  Possible matches | 1",
            "    dbo.Nightly | text · 3",
            "Uses | none",
            "Other databases | not searched",
        ], Rows(m));
        Assert.DoesNotContain(m.Subscriptions(), s => s.Key.StartsWith("kiln/references/", StringComparison.Ordinal));
    }

    [Fact]
    public void Results_streaming_in_leave_the_cursor_and_closed_groups_alone()
    {
        var m = Add(Asked(), ReferencesState.ReferencedBy, In(Report, 12, ReferenceUsage.Update));
        m = Send(On(m, "Procedures"), new KeyMsg(ConsoleKey.LeftArrow, null));
        m = Add(m, ReferencesState.ReferencedBy, In(Nightly, 1, ReferenceUsage.Exec));

        Assert.Equal("Procedures", m.Results.References.Nav.SelectedNode(m.Results.References.Roots)!.Label);
        Assert.Equal(["Referenced by | 2 objects, searching…", "  Procedures | 2", "Uses | searching…", "  (loading)", "Other databases | not searched"], Rows(m));
    }

    [Fact]
    public void Opening_an_object_searches_for_its_own_references_the_same_way()
    {
        var m = Send(On(Answered(), "dbo.Report"), new KeyMsg(ConsoleKey.RightArrow, null));

        var search = Assert.Single(m.Results.References.Running);
        Assert.Equal((Report, ReferenceDirection.ReferencedBy), (search.Target, search.Direction));
        Assert.Contains("      (loading)", Rows(m));

        m = Send(m, new ReferencesFoundMsg(m.ActiveId, search.Id, [Found(In(Nightly, 7, ReferenceUsage.Exec))]));
        Assert.Equal(["    dbo.Report | UPDATE · 12", "      Procedures | 1", "        dbo.Nightly | EXEC · 7"], Rows(m)[2..5]);
    }

    [Fact]
    public void An_object_that_is_above_itself_is_marked_and_not_followed()
    {
        var m = Send(On(Answered(), "dbo.Report"), new KeyMsg(ConsoleKey.RightArrow, null));
        m = Send(m, new ReferencesFoundMsg(m.ActiveId, m.Results.References.Running.Single().Id, [Found(In(Report, 9, ReferenceUsage.Exec)), Found(In(Orders with { Type = "V" }, 2, ReferenceUsage.Select))]));

        Assert.Contains("        dbo.Report | ↻ EXEC · 9", Rows(m));
        Assert.Contains("        Sales.Orders | ↻ SELECT · 2", Rows(m));
        Assert.Empty(Send(On(m, "dbo.Report", nth: 1), new KeyMsg(ConsoleKey.RightArrow, null)).Results.References.Running.Skip(1));
    }

    [Fact]
    public void An_object_with_no_references_of_its_own_says_so()
    {
        var m = Send(On(Answered(), "dbo.Nightly"), new KeyMsg(ConsoleKey.RightArrow, null));
        m = Send(m, new ReferencesEndedMsg(m.ActiveId, m.Results.References.Running.Single().Id, new ReferencesSearched(0, true, true), null));

        Assert.Contains("    dbo.Nightly | text · 3 · none", Rows(m));
    }

    [Theory]
    [InlineData(ConsoleKey.Escape, false)]
    [InlineData(ConsoleKey.C, true)]
    public void Cancel_stops_the_searches_and_keeps_what_they_found(ConsoleKey key, bool ctrl)
    {
        var m = Add(Asked(), ReferencesState.ReferencedBy, In(Report, 12, ReferenceUsage.Update));
        m = Send(m, new KeyMsg(key, null, false, false, ctrl));

        Assert.False(m.Results.References.Searching);
        Assert.DoesNotContain(m.Subscriptions(), s => s.Key.StartsWith("kiln/references/", StringComparison.Ordinal));
        Assert.Equal(["Referenced by | 1 object, stopped", "  Procedures | 1", "    dbo.Report | UPDATE · 12", "Uses | stopped", "Other databases | not searched"], Rows(m));
        // One that was on its way is late.
        var late = Send(m, new ReferencesFoundMsg(m.ActiveId, 1, [Found(In(Nightly, 1, ReferenceUsage.Exec))]));
        Assert.Equal(Rows(m), Rows(late));
    }

    [Fact]
    public void Esc_in_the_editor_does_not_stop_a_search() =>
        Assert.True(Send(Asked() with { Focus = Pane.Editor }, new KeyMsg(ConsoleKey.Escape, null)).Results.References.Searching);

    [Fact]
    public void Asking_again_starts_over_and_drops_what_the_old_search_still_sends()
    {
        var first = Asked();
        var again = Send(first with { Focus = Pane.Editor }, new FindReferencesMsg());
        var stale = Send(again, new ReferenceTargetMsg(again.ActiveId, 1, Opener.Key, Catalog, Lines));
        Assert.Equal(Orders, stale.Results.References.Target);

        var m = Send(again, new ReferenceTargetMsg(again.ActiveId, 2, Opener.Key, Catalog, Report));
        Assert.Equal(Report, m.Results.References.Target);
        Assert.Same(m.Results, Send(m, new ReferencesFoundMsg(m.ActiveId, Search(first, ReferencesState.ReferencedBy), [Found(In(Nightly, 1, ReferenceUsage.Exec))])).Results);
        Assert.Empty(m.Subscriptions().Select(s => s.Key).Intersect(first.Subscriptions().Select(s => s.Key)));
    }

    // ── Whose tab it is ──────────────────────────────────────────────────────

    [Fact]
    public void The_tab_survives_running_a_query()
    {
        var m = Answered();
        m = m with { Results = m.Results.ForNewRun() };
        Assert.Equal(ResultsTab.References, m.Results.Tab);
        var ran = m.Results.Apply(new ResultSetStarted(0, 0, Kiln.Tests.Extras.Models.Columns)).Apply(new QueryCompleted(TimeSpan.Zero, 0));

        Assert.Equal(ResultsTab.Results, ran.Tab);
        Assert.Contains(ResultsTab.References, ResultTabs.Order(ran));
        Assert.Same(m.Results.References, ran.References);
    }

    [Fact]
    public void Answers_go_to_the_buffer_that_asked_and_leave_the_one_in_front_alone()
    {
        var m = Send(Model(), new FindReferencesMsg());
        var asker = m.ActiveId;
        m = NewBuffer(m);
        m = Send(m, new ReferenceTargetMsg(asker, 1, Opener.Key, Catalog, Orders));
        m = Send(m, new ReferencesFoundMsg(asker, 1, [Found(In(Report, 12, ReferenceUsage.Update))]));

        Assert.Equal((Pane.Editor, false), (m.Focus, m.Results.References.HasTarget));
        Assert.Contains(m.Subscriptions(), s => s.Key == ReferenceSubscription.Key(asker, 1));
        var back = Send(m, new MoveBufferMsg(-1));
        Assert.Equal(ResultsTab.References, back.Results.Tab);
        Assert.Contains("    dbo.Report | UPDATE · 12", Rows(back));
        // Closed: nobody is waiting, and the searches end with it.
        var closed = Send(back, new CloseBufferMsg());
        Assert.DoesNotContain(closed.Subscriptions(), s => s.Key.StartsWith("kiln/references/", StringComparison.Ordinal));
        Assert.False(Send(closed, new ReferenceTargetMsg(asker, 1, Opener.Key, Catalog, Orders)).Results.References.HasTarget);
    }

    // ── Opening ──────────────────────────────────────────────────────────────

    private static readonly ObjectDefinition ReportText = new(Database, "dbo", "Report", "P", "CREATE OR ALTER PROCEDURE dbo.Report AS\n" + string.Join('\n', Enumerable.Range(2, 60).Select(i => $"  PRINT {i};")));

    private static KilnModel OpenReport(KilnModel m)
    {
        (m, var cmd) = Step(On(m, "dbo.Report"), new KeyMsg(ConsoleKey.Enter, null));
        Assert.NotNull(cmd);
        // What the read would answer, with the place it was asked with.
        return Send(m, new DefinitionReadMsg(m.AssistRequestId, DefinitionMode.Open, Opener.Key, m.ActiveId, ReportText) { Place = new DefinitionPlace(12, null, null) });
    }

    [Fact]
    public void Enter_opens_the_object_at_the_line()
    {
        var m = OpenReport(Answered());

        Assert.Equal((2, "dbo.Report", Pane.Editor), (m.Buffers.Count, m.Editor.DisplayName, m.Focus));
        Assert.Equal(11, m.Editor.Text.CursorRow);
        Assert.Equal("PRINT 12;", m.Editor.Text.Lines[11].Trim());
    }

    [Fact]
    public void Enter_on_an_object_that_is_open_goes_to_its_buffer()
    {
        var m = OpenReport(Answered());
        m = Send(m, new MoveBufferMsg(-1)) with { Focus = Pane.Results };
        var (again, _) = Step(On(m, "dbo.Report", nth: 1), new KeyMsg(ConsoleKey.Enter, null));

        Assert.Equal((2, 1, Pane.Editor), (again.Buffers.Count, again.ActiveIndex, again.Focus));
        Assert.Equal(39, again.Editor.Text.CursorRow);
    }

    [Fact]
    public void A_buffer_of_the_same_name_in_another_database_is_not_it()
    {
        var m = OpenReport(Answered());
        m = m with { Info = m.Info! with { Database = "Other" } };
        m = Send(m, new MoveBufferMsg(-1)) with { Focus = Pane.Results };

        Assert.Equal(0, Send(On(m, "dbo.Report"), new KeyMsg(ConsoleKey.Enter, null)).ActiveIndex);
    }

    [Fact]
    public void Enter_on_a_heading_closes_it() =>
        Assert.DoesNotContain("    dbo.Report | UPDATE · 12", Rows(Send(On(Answered(), "Procedures"), new KeyMsg(ConsoleKey.Enter, null))));

    [Theory]
    [InlineData(0, "DF_Total", null, 4)]
    [InlineData(0, "FK_Lines", "OrderId", 3)]
    [InlineData(0, "CK_Gone", null, null)]
    [InlineData(2, null, null, 2)]
    public void A_tables_script_is_opened_where_the_constraint_or_its_column_is(int line, string? named, string? column, int? expected) =>
        Assert.Equal(expected, new DefinitionPlace(line, named, column).LineIn(["CREATE TABLE [Sales].[Lines]", "(", "    [OrderId] int NULL,", "    [Total] int CONSTRAINT [DF_Total] DEFAULT ((0))", ");"]));

    // ── Columns and other databases ──────────────────────────────────────────

    [Fact]
    public void D_on_a_column_in_the_explorer_asks_about_the_column()
    {
        var m = KilnModelExplorerTests.WithTable();
        var folder = m.Explorer.Infos.Values.Single(i => i.Kind == Kiln.Explorer.ExplorerKind.Columns);
        var state = m.Explorer.Open(folder.Id).State;
        state = state.Loaded(folder.Id, folder.FromColumns([new CatalogColumn("Total", "int", false, false)])).State;
        var column = state.Infos.Values.Single(i => i.Kind == Kiln.Explorer.ExplorerKind.Column);

        var (asked, cmd) = Step(m with { Explorer = state with { Nav = state.Nav.WithExpanded(state.Infos.Keys).Select(column.Id, state.Shown) } }, new KeyMsg(ConsoleKey.D, 'd'));

        Asks(asked, cmd, "Sales.Order.Total");
    }

    [Fact]
    public void Code_that_names_no_column_is_a_group_of_its_own()
    {
        var m = Send(Model(), new FindReferencesMsg());
        m = Send(m, new ReferenceTargetMsg(m.ActiveId, m.Results.References.Asked, Opener.Key, Catalog, Orders with { Column = "Status" }));
        m = Add(m, ReferencesState.ReferencedBy,
            In(Report, 12, ReferenceUsage.Update),
            In(Nightly, 3, ReferenceUsage.Select) with { Group = ReferenceGroup.AllColumns },
            In(Nightly, 9, ReferenceUsage.Select, ReferenceSource.Possible),
            new ObjectReference(Orders, ReferenceGroup.Indexes, ReferenceUsage.Index, ReferenceSource.Catalog) { Through = "IX_Status", Code = "CREATE INDEX x" });

        Assert.Equal(
        [
            "  Procedures | 1", "    dbo.Report | UPDATE · 12",
            "  Indexes | 1", "    IX_Status | index",
            "  All columns (*) | 1", "    dbo.Nightly | SELECT * · 3",
            "  Possible matches | 1", "    dbo.Nightly | SELECT? · 9",
        ], Rows(m)[1..9]);
        Assert.StartsWith(" Sales.Orders.Status in Shop", ReferencesView.Title(m.Results.References));
    }

    private static readonly ReferenceObject Far = new("Reports", 2, "dbo", "Daily", "P");

    private static KilnModel InOthers(KilnModel m) => Send(On(m, "Other databases"), new KeyMsg(ConsoleKey.RightArrow, null));

    [Fact]
    public void Other_databases_are_searched_when_their_row_is_opened()
    {
        var m = InOthers(Answered());

        var search = Assert.Single(m.Results.References.Running);
        Assert.Equal((true, Orders), (search.Elsewhere, search.Target));
        m = Send(m, new ReferencesReachedMsg(m.ActiveId, search.Id, "Reports (1 of 2)"));
        Assert.Contains("Other databases | searching Reports (1 of 2)…", Rows(m));

        // The same id as dbo.Report has in Shop, which is another object.
        m = Send(m, new ReferencesFoundMsg(m.ActiveId, search.Id, [Found(In(Far, 5, ReferenceUsage.Select))]));
        m = Send(m, new ReferencesEndedMsg(m.ActiveId, search.Id, new ReferencesSearched(0, true, true) { Unsearched = ["Payroll"] }, null));

        Assert.Equal(["Other databases | 1 object", "  Reports | 1 object", "    Procedures | 1", "      dbo.Daily | SELECT · 5"], Rows(m)[^4..]);
        Assert.Contains("closed to this sign-in: Payroll.", Drawn(m).Replace("\n   ", " ", StringComparison.Ordinal));
    }

    [Fact]
    public void An_object_of_another_database_is_looked_into_there()
    {
        var m = InOthers(Answered());
        m = Send(m, new ReferencesFoundMsg(m.ActiveId, m.Results.References.Running.Single().Id, [Found(In(Far, 5, ReferenceUsage.Select))]));
        m = Send(On(m, "dbo.Daily"), new KeyMsg(ConsoleKey.RightArrow, null));

        Assert.Contains(m.Results.References.Running, s => s is { Elsewhere: false, Target.Database: "Reports", Target.Name: "Daily" });
    }

    // ── What is drawn ────────────────────────────────────────────────────────

    private static string Drawn(KilnModel m)
    {
        var state = m.Results.References;
        var (lines, first) = ReferencesView.Shown(m, state, new ReferencesGeometry(true, 70, 10));
        return string.Join('\n', lines.Skip(first).Take(10).Select(l => l.PlainText));
    }

    [Fact]
    public void The_code_around_the_reference_is_beside_the_tree_and_scrolls()
    {
        var m = On(Answered(), "dbo.Report", nth: 1);

        Assert.Contains("▌40  -- row 40", Drawn(m));
        var down = Send(m, new KeyMsg(ConsoleKey.D, null, false, false, true));
        Assert.True(down.Results.References.CodeScroll > 0);
        Assert.Equal(0, Send(down, new KeyMsg(ConsoleKey.U, null, false, false, true)).Results.References.CodeScroll);
        Assert.Equal(0, Send(down, new KeyMsg(ConsoleKey.UpArrow, null)).Results.References.CodeScroll);
    }

    [Fact]
    public void The_line_of_the_reference_is_a_band_with_the_name_marked()
    {
        var m = Asked();
        m = Send(m, new ReferencesFoundMsg(m.ActiveId, Search(m, ReferencesState.ReferencedBy),
            [new FoundReference(In(Report, 2, ReferenceUsage.Select), new ReferenceCode(Highlighting.Compute("SELECT *\nFROM Sales.Orders o"), 1), new ReferenceMatch(11, 6))]));
        m = On(m, "dbo.Report");

        var line = ReferencesView.Shown(m, m.Results.References, new ReferencesGeometry(true, 40, 10)).Lines[1];

        Assert.Equal("▌2  FROM Sales.Orders o".PadRight(40), line.PlainText);
        Assert.Equal("Orders", string.Concat(line.Spans.Where(s => s.Style == Theming.Theme.SearchMatchStyle).Select(s => s.Text)));
        Assert.All(line.Spans, s => Assert.NotNull(s.Style.Bg));
    }

    [Fact]
    public void A_name_far_along_a_line_is_brought_into_view()
    {
        var m = Asked();
        var line = "SELECT " + new string('x', 80) + " FROM Sales.Orders o";
        m = Send(m, new ReferencesFoundMsg(m.ActiveId, Search(m, ReferencesState.ReferencedBy),
            [new FoundReference(In(Report, 1, ReferenceUsage.Select), new ReferenceCode(Highlighting.Compute(line), 1), new ReferenceMatch(line.IndexOf("Orders", StringComparison.Ordinal), 6))]));
        m = On(m, "dbo.Report");

        var shown = ReferencesView.Shown(m, m.Results.References, new ReferencesGeometry(true, 40, 10)).Lines[0];

        Assert.StartsWith("▌1  …", shown.PlainText, StringComparison.Ordinal);
        Assert.InRange(shown.PlainText.IndexOf("Orders", StringComparison.Ordinal), 4, 33);
        Assert.Equal("Orders", string.Concat(shown.Spans.Where(s => s.Style == Theming.Theme.SearchMatchStyle).Select(s => s.Text)));
    }

    [Theory]
    [InlineData("FROM dbo.Orders o", 9, 9, 6)]
    [InlineData("\t\tFROM [Orders] o", 7, 13, 8)]
    [InlineData("x", -1, 0, 0)]
    public void The_name_is_marked_where_it_is_shown(string line, int at, int start, int length) =>
        Assert.Equal(new ReferenceMatch(start, length), ReferenceSubscription.MatchIn(line, at));

    [Fact]
    public void What_could_not_be_searched_is_said()
    {
        var m = Answered();
        Assert.Contains("2 modules skipped: encrypted", Drawn(m));
        Assert.Contains("2 modules skipped", ReferencesView.Title(m.Results.References));

        var limited = End(Asked(), ReferencesState.ReferencedBy, dependencies: false, all: false);
        Assert.Contains("cannot read the server's record of dependencies", Drawn(limited).Replace("\n   ", " ", StringComparison.Ordinal));
        Assert.Contains("text only", ReferencesView.Title(limited.Results.References));

        var failed = Send(Asked(), new ReferencesEndedMsg(1, 1, null, "Timed out."));
        Assert.Contains("The search failed: Timed out.", Drawn(failed));
    }

    [Theory]
    [InlineData(140, 44)]
    [InlineData(70, 24)]
    [InlineData(40, 12)]
    public void It_draws_at_any_size(int width, int height)
    {
        var m = Frame.Settle(Send(Answered(), new WindowResizeMsg(width, height)));

        Assert.NotNull(LayoutOf(m));
        Assert.True(m.Results.References.Viewport > 0);
    }

    private static object LayoutOf(KilnModel m) => ConsoleForge.Layout.LayoutEngine.Resolve(m.View(), m.Width, m.Height);

    [Fact]
    public void Copy_takes_the_objects_name() =>
        Assert.Equal("dbo.Report", Kiln.Tests.Extras.Models.ClipboardOf(Step(On(Answered(), "dbo.Report"), new KeyMsg(ConsoleKey.C, null, false, false, true)).Cmd));

    [Fact]
    public void Vim_keys_move_in_the_tab()
    {
        var m = Answered(Model(vim: true));
        m = Send(Send(m, new KeyMsg(ConsoleKey.J, 'j')), new KeyMsg(ConsoleKey.J, 'j'));

        Assert.Equal("dbo.Report", m.Results.References.Selected?.Found?.Reference.Object.DisplayName);
    }

    // ── The stream ───────────────────────────────────────────────────────────

    private static async IAsyncEnumerable<ReferenceEvent> Events(params ReferenceEvent[] events)
    {
        foreach (var e in events) { await Task.Yield(); yield return e; }
    }

    [Fact]
    public async Task The_stream_brings_the_code_around_each_reference_and_then_its_end()
    {
        var text = string.Join("\r\n", Enumerable.Range(1, 200).Select(i => "line " + i));
        var end = new ReferencesSearched(0, true, true);
        var messages = new List<IMsg>();
        await foreach (var msg in ReferenceSubscription.Stream(_ => Events(new CatalogReferences([]), new ModuleReferences(Report, text, [In(Report, 100, ReferenceUsage.Select)]), end), 7, 3, TestContext.Current.CancellationToken)) messages.Add(msg);

        var found = Assert.Single(messages.OfType<ReferencesFoundMsg>().SelectMany(f => f.Found));
        Assert.Equal(100 - ReferenceSubscription.Around, found.Code!.FirstLine);
        Assert.Equal(2 * ReferenceSubscription.Around + 1, found.Code.Lines.Count);
        Assert.Equal("line 100", found.Code.Lines[ReferenceSubscription.Around].PlainText);
        Assert.Equal(new ReferencesEndedMsg(7, 3, end, null), messages[^1]);
    }

    private static async IAsyncEnumerable<ReferenceEvent> Failing()
    {
        await Task.Yield();
        yield return new CatalogReferences([In(Report, 0, ReferenceUsage.Unknown, ReferenceSource.Catalog)]);
        throw new InvalidOperationException("Gone.");
    }

    [Fact]
    public async Task A_search_that_fails_keeps_what_it_had_and_says_why()
    {
        var messages = new List<IMsg>();
        await foreach (var msg in ReferenceSubscription.Stream(_ => Failing(), 7, 3, TestContext.Current.CancellationToken)) messages.Add(msg);

        Assert.Single(messages.OfType<ReferencesFoundMsg>());
        Assert.Equal(new ReferencesEndedMsg(7, 3, null, "Gone."), messages[^1]);
    }
}
