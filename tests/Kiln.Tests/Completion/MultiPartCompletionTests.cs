using Kiln.Data.Completion;

namespace Kiln.Tests.Completion;

/// <summary>An <see cref="IRemoteSchemas"/> that answers from what a test puts in it, and counts what it was asked.</summary>
internal sealed class FakeRemote : IRemoteSchemas
{
    private static string K(params string?[] parts) => string.Join('\n', parts).ToLowerInvariant();

    public Dictionary<string, Remote<SchemaSnapshot>> Databases { get; } = [];
    public Dictionary<string, Remote<IReadOnlyList<string>>> CatalogsOf { get; } = [];
    public Dictionary<string, Remote<IReadOnlyList<RemoteTable>>> TablesOf { get; } = [];
    public Dictionary<string, Remote<IReadOnlyList<SchemaColumn>>> ColumnsOf { get; } = [];

    public FakeRemote Db(string name, Remote<SchemaSnapshot> answer) { Databases[K(name)] = answer; return this; }
    public FakeRemote Catalogs(string linked, Remote<IReadOnlyList<string>> answer) { CatalogsOf[K(linked)] = answer; return this; }
    public FakeRemote Tables(string linked, string db, Remote<IReadOnlyList<RemoteTable>> answer) { TablesOf[K(linked, db)] = answer; return this; }
    public FakeRemote Columns(string linked, string db, string schema, string table, Remote<IReadOnlyList<SchemaColumn>> answer) { ColumnsOf[K(linked, db, schema, table)] = answer; return this; }

    public Remote<SchemaSnapshot> Database(string database) => Databases.GetValueOrDefault(K(database), Remote<SchemaSnapshot>.Missing);
    public Remote<IReadOnlyList<string>> Catalogs(string linkedServer) => CatalogsOf.GetValueOrDefault(K(linkedServer), Remote<IReadOnlyList<string>>.Missing);
    public Remote<IReadOnlyList<RemoteTable>> Tables(string linkedServer, string database) => TablesOf.GetValueOrDefault(K(linkedServer, database), Remote<IReadOnlyList<RemoteTable>>.Missing);
    public Remote<IReadOnlyList<SchemaColumn>> Columns(string linkedServer, string database, string schema, string table) =>
        ColumnsOf.GetValueOrDefault(K(linkedServer, database, schema, table), Remote<IReadOnlyList<SchemaColumn>>.Missing);
}

/// <summary>Completion of names with a database or a linked server in front: <c>db.schema.table</c> and <c>linked.db.schema.table</c>.</summary>
public class MultiPartCompletionTests
{
    // The connected database, "master", has one table of its own; the others are what the fake remote answers with.
    internal static readonly SchemaSnapshot Local = new(
        [new SchemaObject("dbo", "LocalTable", SchemaObjectKind.Table, [new("LocalId", "int", false)])],
        [new SchemaRoutine("dbo", "LocalProc", RoutineKind.Procedure, [])])
    {
        Database = "master",
        Databases = ["master", "AdventureWorks2022", "Other DB", "we]ird", "a.b"],
        LinkedServers = ["LS1", "Link Server"],
    };

    internal static readonly SchemaSnapshot Adventure = TestSchema.Snapshot;

    private static readonly IReadOnlyList<RemoteTable> RemoteTables =
    [
        new("dbo", "RemoteOne", SchemaObjectKind.Table),
        new("dbo", "RemoteView", SchemaObjectKind.View),
        new("Sales", "Orders", SchemaObjectKind.Table),
        new("we]ird", "Odd Name", SchemaObjectKind.Table),
    ];

    private static FakeRemote Remote() => new FakeRemote()
        .Db("AdventureWorks2022", Remote<SchemaSnapshot>.Ready(Adventure))
        .Db("Other DB", Remote<SchemaSnapshot>.Ready(Adventure))
        .Db("we]ird", Remote<SchemaSnapshot>.Ready(Adventure))
        .Db("a.b", Remote<SchemaSnapshot>.Ready(Adventure))
        .Catalogs("LS1", Remote<IReadOnlyList<string>>.Ready(["Alpha", "master", "Two Words"]))
        .Tables("LS1", "Alpha", Remote<IReadOnlyList<RemoteTable>>.Ready(RemoteTables))
        .Columns("LS1", "Alpha", "dbo", "RemoteOne", Remote<IReadOnlyList<SchemaColumn>>.Ready([new("RemoteId", "int", false), new("Label", "nvarchar(20)", true)]))
        .Columns("LS1", "Alpha", "Sales", "Orders", Remote<IReadOnlyList<SchemaColumn>>.Ready([new("OrderRef", "int", false)]));

    private static CompletionResult At(string marked, FakeRemote? remote = null, SchemaSnapshot? schema = null)
    {
        var at = marked.IndexOf('|');
        Assert.True(at >= 0);
        return SqlCompleter.Complete(marked.Remove(at, 1), at, schema ?? Local, new CompletionOptions { Remote = remote ?? Remote() });
    }

    private static List<string> Labels(string marked, FakeRemote? remote = null) => [.. At(marked, remote).Items.Select(i => i.Label)];

    // ── The names in front ───────────────────────────────────────────────────

    [Fact]
    public void After_FROM_databases_and_linked_servers_are_offered_with_a_dot()
    {
        var items = At("SELECT * FROM |").Items;

        Assert.Contains(items, i => i is { Label: "AdventureWorks2022", Kind: CompletionKind.Database, InsertText: "AdventureWorks2022." });
        Assert.Contains(items, i => i is { Label: "LS1", Kind: CompletionKind.LinkedServer, InsertText: "LS1." });
        // Names that need brackets get them, with the closer doubled.
        Assert.Contains(items, i => i.Label == "Other DB" && i.InsertText == "[Other DB].");
        Assert.Contains(items, i => i.Label == "we]ird" && i.InsertText == "[we]]ird].");
        Assert.Contains(items, i => i.Label == "Link Server" && i.InsertText == "[Link Server].");
        Assert.Contains(items, i => i.Label == "LocalTable");
    }

    [Fact]
    public void Databases_are_offered_where_a_procedure_goes_too_but_linked_servers_are_not()
    {
        var items = At("EXEC |").Items;
        Assert.Contains(items, i => i.Kind == CompletionKind.Database && i.Label == "AdventureWorks2022");
        Assert.DoesNotContain(items, i => i.Kind == CompletionKind.LinkedServer);
    }

    [Fact]
    public void Nothing_is_offered_that_the_snapshot_did_not_list_when_it_lists_no_databases()
    {
        var items = SqlCompleter.Complete("SELECT * FROM ", 14, TestSchema.Snapshot, new CompletionOptions { Remote = Remote() }).Items;
        Assert.DoesNotContain(items, i => i.Kind is CompletionKind.Database or CompletionKind.LinkedServer);
    }

    // ── db. and db.schema. ───────────────────────────────────────────────────

    [Fact]
    public void After_a_database_dot_its_schemas_are_offered_and_nothing_is_asked_for_when_they_are_read()
    {
        var result = At("SELECT * FROM AdventureWorks2022.|");

        Assert.Equal(["dbo", "Production", "Sales"], result.Items.Select(i => i.Label).Order(StringComparer.OrdinalIgnoreCase));
        Assert.All(result.Items, i => Assert.Equal(CompletionKind.Schema, i.Kind));
        Assert.Contains(result.Items, i => i.InsertText == "Sales.");
        Assert.Empty(result.Requests);
        Assert.Empty(result.Needs);
    }

    [Fact]
    public void After_db_schema_dot_the_tables_and_views_of_that_schema_are_offered_unqualified()
    {
        var result = At("SELECT * FROM AdventureWorks2022.Sales.|");

        Assert.Contains(result.Items, i => i is { Label: "SalesOrderHeader", Kind: CompletionKind.Table, InsertText: "SalesOrderHeader" });
        Assert.Contains(result.Items, i => i is { Label: "vSalesPerson", Kind: CompletionKind.View });
        Assert.DoesNotContain(result.Items, i => i.Label == "Product");
    }

    [Fact]
    public void The_span_replaced_is_the_last_part_only()
    {
        var (script, at) = ("SELECT * FROM AdventureWorks2022.Sales.Cus", 42);
        var result = SqlCompleter.Complete(script, at, Local, new CompletionOptions { Remote = Remote() });

        Assert.Equal("Cus", script[result.Start..result.End]);
        Assert.Equal("Customer", result.Items[0].Label);
    }

    [Theory]
    [InlineData("SELECT * FROM [AdventureWorks2022].[Sales].|")]
    [InlineData("SELECT * FROM adventureworks2022.SALES.|")]
    [InlineData("SELECT * FROM [adventureworks2022].sales.[|")]
    [InlineData("SELECT * FROM AdventureWorks2022 . Sales . |")]
    public void Brackets_and_case_do_not_matter_to_what_is_found(string script) =>
        Assert.Contains("SalesOrderHeader", Labels(script));

    [Fact]
    public void A_bracketed_name_with_a_space_a_dot_or_an_escaped_closer_is_found()
    {
        Assert.Contains("Sales", Labels("SELECT * FROM [Other DB].|"));
        Assert.Contains("Sales", Labels("SELECT * FROM [we]]ird].|"));
        Assert.Contains("Sales", Labels("SELECT * FROM [a.b].|"));
        Assert.Contains("SalesOrderHeader", Labels("SELECT * FROM [a.b].[Sales].|"));
    }

    [Fact]
    public void A_bracket_still_open_replaces_from_the_bracket()
    {
        var script = "SELECT * FROM [Other DB].[Sales].[Cus";
        var result = SqlCompleter.Complete(script, script.Length, Local, new CompletionOptions { Remote = Remote() });

        Assert.Equal("[Cus", script[result.Start..result.End]);
        Assert.Equal("Customer", result.Items[0].Label);
    }

    [Fact]
    public void A_name_that_needs_brackets_is_inserted_with_them_after_a_bracketed_database()
    {
        var script = "SELECT * FROM [Other DB].dbo.|";
        Assert.Contains(Labels(script), l => l == "Order Details");
        var result = At(script);
        Assert.Equal("[Order Details]", result.Items.First(i => i.Label == "Order Details").InsertText);
    }

    [Fact]
    public void The_connected_database_named_in_front_is_read_from_the_snapshot_already_here()
    {
        var result = At("SELECT * FROM master.dbo.|", new FakeRemote());

        Assert.Equal(["LocalTable"], result.Items.Select(i => i.Label));
        Assert.Empty(result.Requests);
        Assert.Contains("dbo", Labels("SELECT * FROM MASTER.|", new FakeRemote()));
    }

    [Fact]
    public void A_local_schema_wins_over_a_database_of_the_same_name()
    {
        var snapshot = new SchemaSnapshot(Adventure.Objects, Adventure.Routines) { Database = "master", Databases = ["Sales", "master"] };
        var labels = SqlCompleter.Complete("SELECT * FROM Sales.", 20, snapshot, new CompletionOptions { Remote = new FakeRemote() }).Items.Select(i => i.Label);

        Assert.Contains("SalesOrderHeader", labels);
    }

    // ── db..table ────────────────────────────────────────────────────────────

    [Fact]
    public void Two_dots_leave_the_schema_out_and_list_the_default_schema()
    {
        var labels = Labels("SELECT * FROM AdventureWorks2022..|");

        Assert.Contains("Orders", labels);
        Assert.DoesNotContain("SalesOrderHeader", labels);
    }

    [Fact]
    public void A_table_written_db_dot_dot_t_resolves_for_its_alias()
    {
        Assert.Equal(["Id"], Labels("SELECT o.| FROM AdventureWorks2022..[Order] o"));
        Assert.Contains("Total", Labels("SELECT * FROM AdventureWorks2022..Orders o WHERE o.|"));
    }

    // ── Columns of a 3-part table ────────────────────────────────────────────

    [Fact]
    public void An_alias_of_a_3_part_table_completes_its_columns()
    {
        var labels = Labels("SELECT * FROM AdventureWorks2022.Sales.Customer c WHERE c.|");

        Assert.Equal(["CustomerID", "PersonID", "StoreID"], labels);
    }

    [Fact]
    public void A_3_part_table_with_no_alias_completes_its_columns_by_its_name_or_in_full()
    {
        Assert.Contains("StoreID", Labels("SELECT Customer.| FROM AdventureWorks2022.Sales.Customer"));
        Assert.Contains("StoreID", Labels("SELECT AdventureWorks2022.Sales.Customer.| FROM AdventureWorks2022.Sales.Customer"));
        Assert.Contains("StoreID", Labels("SELECT * FROM x WHERE AdventureWorks2022.Sales.Customer.|"));
        Assert.Contains("StoreID", Labels("SELECT * FROM AdventureWorks2022.Sales.Customer.|"));
    }

    [Fact]
    public void Columns_in_scope_in_a_select_list_come_from_a_3_part_table_too()
    {
        var labels = Labels("SELECT | FROM AdventureWorks2022.Sales.Customer c");

        Assert.Contains("StoreID", labels);
        Assert.Contains("c", labels);
    }

    [Fact]
    public void INSERT_INTO_a_3_part_table_completes_its_columns()
    {
        Assert.Contains("StoreID", Labels("INSERT INTO AdventureWorks2022.Sales.Customer (|"));
    }

    [Fact]
    public void A_3_part_table_of_the_connected_database_is_looked_up_in_the_snapshot()
    {
        Assert.Equal(["LocalId"], Labels("SELECT l.| FROM master.dbo.LocalTable l", new FakeRemote()));
        Assert.Equal(["LocalId"], Labels("SELECT l.| FROM master..LocalTable l", new FakeRemote()));
    }

    [Fact]
    public void A_database_the_snapshot_does_not_know_keeps_the_old_reading_by_the_last_two_parts()
    {
        Assert.Contains("StoreID", SqlCompleter.Complete("SELECT * FROM Nope.Sales.Customer c WHERE c.", 44, Adventure, new CompletionOptions { Remote = new FakeRemote() }).Items.Select(i => i.Label));
    }

    // ── Procedures ───────────────────────────────────────────────────────────

    [Fact]
    public void After_EXEC_db_schema_dot_the_procedures_of_that_database_are_offered()
    {
        var labels = Labels("EXEC AdventureWorks2022.dbo.|");

        Assert.Contains("uspLogError", labels);
        Assert.DoesNotContain("ufnGetStock", labels);
        Assert.Contains("dbo", Labels("EXEC AdventureWorks2022.|"));
    }

    // ── Loading and failing ──────────────────────────────────────────────────

    [Fact]
    public void A_database_not_read_yet_shows_a_loading_row_and_asks_for_it_once()
    {
        var result = At("SELECT * FROM AdventureWorks2022.|", new FakeRemote());

        var row = Assert.Single(result.Items);
        Assert.Equal(("loading…", CompletionKind.Status), (row.Label, row.Kind));
        Assert.False(result.HasChoices);
        Assert.Equal(new RemoteKey(RemoteKind.Database, Database: "AdventureWorks2022"), Assert.Single(result.Requests));
        Assert.Equal(result.Requests, result.Needs);
    }

    [Fact]
    public void A_read_in_flight_shows_the_row_but_is_not_asked_for_again()
    {
        var remote = new FakeRemote().Db("AdventureWorks2022", Remote<SchemaSnapshot>.Loading);
        var result = At("SELECT * FROM AdventureWorks2022.|", remote);

        Assert.Equal("loading…", Assert.Single(result.Items).Label);
        Assert.Empty(result.Requests);
        Assert.Single(result.Needs);
    }

    [Fact]
    public void A_failed_read_shows_why_in_a_row_and_is_not_asked_for_again()
    {
        var remote = new FakeRemote().Db("AdventureWorks2022", Remote<SchemaSnapshot>.Failed("Timeout expired.\nSecond line"));
        var result = At("SELECT * FROM AdventureWorks2022.Sales.|", remote);

        var row = Assert.Single(result.Items);
        Assert.Equal(CompletionKind.Status, row.Kind);
        Assert.Equal("could not read: Timeout expired.", row.Label);
        Assert.Empty(result.Requests);
    }

    [Fact]
    public void Status_rows_come_after_the_candidates_and_whatever_is_typed_does_not_filter_them()
    {
        var remote = new FakeRemote().Catalogs("LS1", Remote<IReadOnlyList<string>>.Loading);
        var result = At("SELECT * FROM LS1.zz|", remote);
        Assert.Equal("loading…", Assert.Single(result.Items).Label);

        var mixed = At("SELECT o.| FROM AdventureWorks2022.Sales.Customer o JOIN LS1.Alpha.dbo.RemoteOne r ON 1 = 1", Remote());
        Assert.Equal(CompletionKind.Column, mixed.Items[0].Kind);
    }

    [Fact]
    public void An_alias_of_a_table_whose_columns_have_not_come_shows_loading_in_dot_and_select_list()
    {
        var script = "SELECT r.| FROM LS1.Alpha.dbo.RemoteOne r";
        var dot = At(script, new FakeRemote());
        Assert.Equal("loading…", Assert.Single(dot.Items).Label);
        Assert.Equal(new RemoteKey(RemoteKind.Columns, "LS1", "Alpha", "dbo", "RemoteOne"), Assert.Single(dot.Requests));

        var list = At("SELECT | FROM LS1.Alpha.dbo.RemoteOne r", new FakeRemote());
        Assert.Contains(list.Items, i => i is { Kind: CompletionKind.Status, Label: "loading…" });
        Assert.Contains(list.Items, i => i.Label == "SELECT" || i.Kind == CompletionKind.Keyword);
    }

    // ── Linked servers ───────────────────────────────────────────────────────

    [Fact]
    public void After_a_linked_server_dot_its_databases_are_offered()
    {
        var items = At("SELECT * FROM LS1.|").Items;

        Assert.Equal(["Alpha", "master", "Two Words"], items.Select(i => i.Label));
        Assert.All(items, i => Assert.Equal(CompletionKind.Database, i.Kind));
        Assert.Contains(items, i => i.InsertText == "[Two Words].");
    }

    [Fact]
    public void After_linked_dot_db_dot_the_schemas_are_offered()
    {
        Assert.Equal(["dbo", "Sales", "we]ird"], Labels("SELECT * FROM LS1.Alpha.|"));
        Assert.Equal("[we]]ird].", At("SELECT * FROM LS1.Alpha.|").Items.Last().InsertText);
    }

    [Fact]
    public void After_linked_db_schema_dot_the_tables_and_views_are_offered()
    {
        var result = At("SELECT * FROM LS1.Alpha.dbo.|");

        Assert.Equal(["RemoteOne", "RemoteView"], result.Items.Select(i => i.Label));
        Assert.Equal([CompletionKind.Table, CompletionKind.View], result.Items.Select(i => i.Kind));
        Assert.Equal("[Odd Name]", At("SELECT * FROM [LS1].[Alpha].[we]]ird].|").Items.Single().InsertText);
    }

    [Fact]
    public void Two_dots_after_a_linked_database_list_the_default_schema()
    {
        Assert.Equal(["RemoteOne", "RemoteView"], Labels("SELECT * FROM LS1.Alpha..|"));
    }

    [Fact]
    public void An_alias_of_a_4_part_table_completes_its_columns()
    {
        Assert.Equal(["Label", "RemoteId"], Labels("SELECT * FROM LS1.Alpha.dbo.RemoteOne r WHERE r.|").Order(StringComparer.Ordinal));
        Assert.Equal(["OrderRef"], Labels("SELECT * FROM [ls1].[Alpha].[Sales].[Orders] AS o WHERE o.|"));
        Assert.Equal(["Label", "RemoteId"], Labels("SELECT * FROM LS1.Alpha..RemoteOne r WHERE r.|").Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_4_part_table_with_no_alias_completes_its_columns_by_its_name_or_in_full()
    {
        Assert.Contains("RemoteId", Labels("SELECT RemoteOne.| FROM LS1.Alpha.dbo.RemoteOne"));
        Assert.Contains("RemoteId", Labels("SELECT * FROM LS1.Alpha.dbo.RemoteOne.|"));
        Assert.Contains("RemoteId", Labels("SELECT * FROM x WHERE LS1.Alpha.dbo.RemoteOne.|"));
    }

    [Fact]
    public void The_columns_of_a_4_part_table_carry_their_types()
    {
        var item = At("SELECT * FROM LS1.Alpha.dbo.RemoteOne r WHERE r.|").Items.Single(i => i.Label == "Label");
        Assert.Equal("nvarchar(20)", item.Detail);
    }

    [Fact]
    public void A_linked_database_not_listed_yet_is_asked_for_by_its_linked_server_alone()
    {
        var result = At("SELECT * FROM LS1.|", new FakeRemote());
        Assert.Equal(new RemoteKey(RemoteKind.Catalogs, "LS1"), Assert.Single(result.Requests));

        var tables = At("SELECT * FROM LS1.Alpha.|", new FakeRemote());
        Assert.Equal(new RemoteKey(RemoteKind.Tables, "LS1", "Alpha"), Assert.Single(tables.Requests));
        Assert.Equal(new RemoteKey(RemoteKind.Tables, "LS1", "Alpha"), Assert.Single(At("SELECT * FROM LS1.Alpha.dbo.|", new FakeRemote()).Requests));
    }

    [Fact]
    public void Requests_that_differ_only_in_case_are_the_same_question()
    {
        Assert.Equal(new RemoteKey(RemoteKind.Columns, "LS1", "Alpha", "dbo", "RemoteOne").Id, new RemoteKey(RemoteKind.Columns, "ls1", "ALPHA", "DBO", "remoteone").Id);
    }

    [Fact]
    public void With_no_provider_a_database_name_gets_an_error_row_not_a_crash()
    {
        var result = SqlCompleter.Complete("SELECT * FROM AdventureWorks2022.", 33, Local);

        Assert.Equal(CompletionKind.Status, Assert.Single(result.Items).Kind);
        Assert.Empty(result.Requests);
    }

    [Fact]
    public void Five_parts_and_a_leading_dot_complete_nothing()
    {
        Assert.Empty(Labels("SELECT * FROM a.b.c.d.e.|"));
        Assert.Empty(Labels("SELECT * FROM ..|"));
    }
}
