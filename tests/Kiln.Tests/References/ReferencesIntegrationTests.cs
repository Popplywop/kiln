// Integration tests against a real server; they pass their own tokens, see QueryRunnerTests.
#pragma warning disable xUnit1051

using Kiln.Data.Catalog;
using Kiln.Data.References;
using Kiln.Tests.Execution;

using Microsoft.Data.SqlClient;

namespace Kiln.Tests.References;

/// <summary>A database with a reference of every kind, made once for the tests that look through it.</summary>
public sealed class ReferencesDatabase : IAsyncLifetime
{
    public string Name { get; } = "kiln_refs_" + Guid.NewGuid().ToString("N")[..8];

    public async ValueTask InitializeAsync()
    {
        // Skipping is for the tests to do: here it would be a failure.
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KILN_TEST_CONNECTION"))) return;
        await using var session = await TestServer.OpenAsync();
        await TestServer.RunAsync(session, $"CREATE DATABASE {Name};");
        foreach (var statement in new[]
        {
            $"USE {Name};",
            "CREATE SCHEMA other;",
            "CREATE TABLE dbo.Orders (Id int PRIMARY KEY, Total int, CONSTRAINT CK_Own CHECK (Total > 0), Twice AS Total * 2);",
            "CREATE TABLE other.Orders (Id int);",
            "CREATE TABLE dbo.Log (Id int);",
            "CREATE TABLE dbo.Lines (Id int, OrderId int CONSTRAINT FK_Lines_Orders REFERENCES dbo.Orders (Id));",
            "CREATE FUNCTION dbo.Tax (@a int) RETURNS int AS\nBEGIN\n    RETURN (SELECT MAX(Total) FROM dbo.Orders);\nEND",
            "CREATE FUNCTION dbo.Rate (@a int) RETURNS int AS BEGIN RETURN @a END",
            "CREATE TABLE dbo.Prices (A int CONSTRAINT DF_A DEFAULT dbo.Rate(1), B AS dbo.Rate(A), CONSTRAINT CK_A CHECK (dbo.Rate(A) > 0));",
            "CREATE VIEW dbo.Recent AS\nSELECT Id\nFROM dbo.Orders;",
            "CREATE SYNONYM dbo.Purchases FOR dbo.Orders;",
            "CREATE TRIGGER dbo.OnOrder\nON dbo.Orders AFTER INSERT AS\nINSERT dbo.Log SELECT Id FROM inserted;",
            "CREATE PROCEDURE dbo.Change AS\nBEGIN\n    UPDATE dbo.Orders SET Total = 1;\n    DELETE o FROM Orders o;\n    EXEC Report;\n    SELECT * FROM dbo.Recent; SELECT * FROM Elsewhere.dbo.Thing; SELECT * FROM dbo.Nothing;\nEND",
            "CREATE PROCEDURE dbo.Report @s sysname AS\nDECLARE @q nvarchar(max) = N'SELECT *\nFROM dbo.Orders WHERE Id = ' + @s;\nEXEC sp_executesql @q;",
            "CREATE PROCEDURE dbo.Note AS\n-- dbo.Orders\nPRINT 'Orders are late';",
            "CREATE PROCEDURE dbo.Comment AS\n-- dbo.Orders\nSELECT 1 AS a;",
            "CREATE PROCEDURE other.Mine AS SELECT * FROM Orders;",
            "CREATE PROCEDURE dbo.Secret WITH ENCRYPTION AS SELECT * FROM dbo.Orders;",
            "CREATE TRIGGER Watch ON DATABASE FOR DROP_VIEW AS\nSELECT * FROM dbo.Orders;",
        })
        {
            var events = await TestServer.RunAsync(session, statement);
            Assert.DoesNotContain(events, e => e is Kiln.Data.Execution.QueryError);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KILN_TEST_CONNECTION"))) return;
        SqlConnection.ClearAllPools();
        await using var session = await TestServer.OpenAsync();
        await TestServer.RunAsync(session, $"USE master; ALTER DATABASE {Name} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {Name};");
    }
}

/// <summary>References as a real server has them: the catalog's, the modules' text, and what a user without rights is told.</summary>
public class ReferencesIntegrationTests(ReferencesDatabase database) : IClassFixture<ReferencesDatabase>
{
    private sealed record Answer(ReferenceObject Target, List<ObjectReference> Catalog, List<ModuleReferences> Modules, ReferencesSearched End)
    {
        // As a line of the tab: "Procedures dbo.Change 3 Update Code".
        public List<string> InText => [.. Modules.SelectMany(m => m.References).Select(r => $"{r.Group} {r.Object.DisplayName} {r.Line} {r.Usage} {r.Source}").Order(StringComparer.Ordinal)];

        public List<string> InCatalog => [.. Catalog.Select(r => $"{r.Group} {r.Object.DisplayName}{(r.Through is { } t ? " " + t : "")} {r.Usage}").Order(StringComparer.Ordinal)];
    }

    private async Task<Answer> FindAsync(string? schema, string name, ReferenceDirection direction, string? connection = null)
    {
        var client = new CatalogClient(connection ?? TestServer.ConnectionString());
        var target = await client.FindReferenceTargetAsync(database.Name, schema, name);
        var events = new List<ReferenceEvent>();
        await foreach (var e in client.FindReferencesAsync(target, direction)) events.Add(e);
        return new Answer(target, [.. Assert.IsType<CatalogReferences>(events[0]).References], [.. events.OfType<ModuleReferences>()], Assert.IsType<ReferencesSearched>(events[^1]));
    }

    [Fact]
    public async Task The_catalog_knows_every_kind_of_thing_that_refers_to_a_table()
    {
        var found = await FindAsync("dbo", "Orders", ReferenceDirection.ReferencedBy);

        Assert.Equal(
        [
            "ForeignKeys dbo.Lines FK_Lines_Orders ForeignKey",
            "Functions dbo.Tax Unknown",
            "Procedures dbo.Change Unknown",
            "Procedures dbo.Secret Unknown",
            "Synonyms dbo.Purchases Synonym",
            "Triggers Watch Unknown",
            "Triggers dbo.OnOrder TriggerOn",
            "Views dbo.Recent Unknown",
        ], found.InCatalog);
        Assert.Contains("FOREIGN KEY ([OrderId])", Assert.Single(found.Catalog, r => r.Group == ReferenceGroup.ForeignKeys).Code);
        Assert.Equal("dbo.Secret", Assert.Single(found.Catalog, r => r.Hidden).Object.DisplayName);
    }

    [Fact]
    public async Task The_text_says_where_and_how_and_finds_what_is_in_strings()
    {
        var found = await FindAsync("dbo", "Orders", ReferenceDirection.ReferencedBy);

        // Not dbo.Comment, which only has it in a comment, nor other.Mine, whose Orders is its own schema's.
        Assert.Equal(
        [
            "Functions dbo.Tax 3 Select Code",
            "Possible dbo.Note 3 Unknown Possible",
            "Procedures dbo.Change 3 Update Code",
            "Procedures dbo.Change 4 Delete Code",
            "Procedures dbo.Report 3 Select Dynamic",
            "Triggers Watch 2 Select Code",
            "Triggers dbo.OnOrder 2 TriggerOn Code",
            "Views dbo.Recent 3 Select Code",
        ], found.InText);
        Assert.Equal(new ReferencesSearched(Hidden: 1, DependenciesReadable: true, SeesAllObjects: true), found.End);
    }

    [Fact]
    public async Task A_name_without_a_schema_belongs_to_the_modules_schema()
    {
        var found = await FindAsync("other", "Orders", ReferenceDirection.ReferencedBy);

        Assert.Equal(["Possible dbo.Note 3 Unknown Possible", "Procedures other.Mine 1 Select Code"], found.InText);
    }

    [Fact]
    public async Task Constraints_and_computed_columns_refer_to_a_function()
    {
        var found = await FindAsync("dbo", "Rate", ReferenceDirection.ReferencedBy);

        Assert.Equal(["Constraints dbo.Prices CK_A Constraint", "Constraints dbo.Prices DF_A Constraint", "Tables dbo.Prices B ComputedColumn"], found.InCatalog);
        Assert.Contains("CHECK", Assert.Single(found.Catalog, r => r.Through == "CK_A").Code);
    }

    [Fact]
    public async Task What_a_procedure_uses_has_lines_and_names_what_is_missing_or_elsewhere()
    {
        var found = await FindAsync(null, "Change", ReferenceDirection.Uses);

        Assert.Equal(
        [
            "Elsewhere dbo.Thing Unknown",
            "Missing dbo.Nothing Unknown",
            "Procedures dbo.Report Unknown",
            "Tables dbo.Orders Unknown",
            "Views dbo.Recent Unknown",
        ], found.InCatalog);
        Assert.Equal(["Procedures dbo.Report 5 Exec Code", "Tables dbo.Orders 3 Update Code", "Tables dbo.Orders 4 Delete Code", "Views dbo.Recent 6 Select Code"], found.InText);
        Assert.Equal("Elsewhere", Assert.Single(found.Catalog, r => r.Group == ReferenceGroup.Elsewhere).Object.Database);
    }

    [Fact]
    public async Task A_late_bound_call_is_found_from_the_other_end_too() =>
        Assert.Equal(["Procedures dbo.Change 5 Exec Code"], (await FindAsync("dbo", "Report", ReferenceDirection.ReferencedBy)).InText);

    [Fact]
    public async Task Dynamic_sql_counts_among_what_a_procedure_uses()
    {
        var found = await FindAsync("dbo", "Report", ReferenceDirection.Uses);

        Assert.Empty(found.InCatalog);
        Assert.Equal(["Tables dbo.Orders 3 Select Dynamic"], found.InText);
    }

    [Theory]
    [InlineData("Lines", "ForeignKeys dbo.Orders FK_Lines_Orders ForeignKey")]
    [InlineData("Purchases", "Tables dbo.Orders Synonym")]
    [InlineData("Watch", "Tables dbo.Orders Unknown")]
    [InlineData("OnOrder", "Tables dbo.Log Unknown", "Tables dbo.Orders TriggerOn")]
    [InlineData("Prices", "Functions dbo.Rate B ComputedColumn", "Functions dbo.Rate CK_A Constraint", "Functions dbo.Rate DF_A Constraint")]
    [InlineData("Orders")]
    public async Task What_other_objects_use(string name, params string[] expected) =>
        Assert.Equal(expected, (await FindAsync(null, name, ReferenceDirection.Uses)).InCatalog);

    [Fact]
    public async Task An_encrypted_module_says_its_text_was_not_read() =>
        Assert.Equal(1, (await FindAsync(null, "Secret", ReferenceDirection.Uses)).End.Hidden);

    [Fact]
    public async Task Nothing_by_that_name_is_an_error()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => FindAsync("dbo", "Ordres", ReferenceDirection.Uses));

        Assert.Contains("Nothing called [dbo].[Ordres]", error.Message);
    }

    // ── Without the rights to read dependencies ──────────────────────────────

    // A login for one of the database's users: the client opens its own connections, so EXECUTE AS on one would not reach them.
    private async Task WithLoginAsync(string grants, Func<string, Task> test)
    {
        var builder = new SqlConnectionStringBuilder(TestServer.ConnectionString());
        var login = "kiln_refs_" + Guid.NewGuid().ToString("N")[..8];
        var password = "K1ln!" + Guid.NewGuid().ToString("N");
        await using var session = await TestServer.OpenAsync();
        Assert.DoesNotContain(await TestServer.RunAsync(session, $"CREATE LOGIN {login} WITH PASSWORD = '{password}', CHECK_POLICY = OFF; USE {database.Name}; CREATE USER {login}; {string.Format(System.Globalization.CultureInfo.InvariantCulture, grants, login)}"),
            e => e is Kiln.Data.Execution.QueryError);
        builder.IntegratedSecurity = false;
        (builder.UserID, builder.Password, builder.Pooling) = (login, password, false);
        try
        {
            await test(builder.ConnectionString);
        }
        finally
        {
            await TestServer.RunAsync(session, $"USE {database.Name}; DROP USER {login}; DROP LOGIN {login};");
        }
    }

    [Theory]
    // VIEW DEFINITION alone does not open sys.sql_expression_dependencies; SELECT alone leaves it empty.
    [InlineData("GRANT VIEW DEFINITION TO {0};", true)]
    [InlineData("GRANT SELECT TO {0}; GRANT VIEW DEFINITION ON dbo.Report TO {0}; GRANT VIEW DEFINITION ON dbo.Change TO {0};", false)]
    public async Task Without_the_rights_to_the_dependencies_the_text_is_still_searched_and_it_says_so(string grants, bool seesAll) =>
        await WithLoginAsync(grants, async connection =>
        {
            var found = await FindAsync("dbo", "Orders", ReferenceDirection.ReferencedBy, connection);

            Assert.False(found.End.DependenciesReadable);
            Assert.Equal(seesAll, found.End.SeesAllObjects);
            Assert.Contains("Procedures dbo.Change 3 Update Code", found.InText);
            Assert.Contains("Procedures dbo.Report 3 Select Dynamic", found.InText);
            Assert.DoesNotContain(found.InCatalog, r => r.StartsWith("Procedures", StringComparison.Ordinal));
        });

    [Fact]
    public async Task With_both_rights_and_no_more_the_dependencies_are_read() =>
        await WithLoginAsync("GRANT SELECT, VIEW DEFINITION TO {0};", async connection =>
            Assert.True((await FindAsync("dbo", "Orders", ReferenceDirection.ReferencedBy, connection)).End.DependenciesReadable));

    [Fact]
    public async Task A_search_can_be_stopped()
    {
        var client = new CatalogClient(TestServer.ConnectionString());
        var target = await client.FindReferenceTargetAsync(database.Name, "dbo", "Orders");
        using var stop = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            await foreach (var _ in client.FindReferencesAsync(target, ReferenceDirection.ReferencedBy, stop.Token)) await stop.CancelAsync();
        });
    }
}
