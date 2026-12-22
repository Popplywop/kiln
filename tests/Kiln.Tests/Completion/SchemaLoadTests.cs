// Integration tests against a real server; they pass their own tokens, see QueryRunnerTests.
#pragma warning disable xUnit1051

using Kiln.Data.Catalog;
using Kiln.Data.Completion;
using Kiln.Tests.Execution;

namespace Kiln.Tests.Completion;

public class SchemaLoadTests
{
    private static async Task<SchemaSnapshot> LoadAdventureWorksAsync()
    {
        var client = new CatalogClient(TestServer.ConnectionString());
        var databases = await client.ListDatabasesAsync();
        Assert.SkipUnless(databases.Any(d => d.Name == "AdventureWorks2022"), "AdventureWorks2022 is not restored on this server.");
        return await client.LoadSchemaAsync("AdventureWorks2022");
    }

    [Fact]
    public async Task Tables_views_and_their_columns_load_with_types()
    {
        var snapshot = await LoadAdventureWorksAsync();

        var header = snapshot.FindObject("Sales", "SalesOrderHeader");
        Assert.NotNull(header);
        Assert.Equal(SchemaObjectKind.Table, header.Kind);
        var id = Assert.Single(header.Columns, c => c.Name == "SalesOrderID");
        Assert.Equal("int", id.Type);
        Assert.False(id.Nullable);
        Assert.Contains(header.Columns, c => c.Name == "OrderDate" && c.Type == "datetime");

        var view = snapshot.FindObject("Sales", "vIndividualCustomer");
        Assert.Equal(SchemaObjectKind.View, view?.Kind);
        Assert.Contains("Sales", snapshot.Schemas);
    }

    [Fact]
    public async Task Routines_load_with_their_parameters()
    {
        var snapshot = await LoadAdventureWorksAsync();

        var proc = snapshot.FindRoutine("dbo", "uspGetBillOfMaterials");
        Assert.NotNull(proc);
        Assert.Equal(RoutineKind.Procedure, proc.Kind);
        Assert.Contains(proc.Parameters, p => p.Name == "@StartProductID" && p.Type == "int");

        var scalar = snapshot.FindRoutine("dbo", "ufnGetStock");
        Assert.Equal(RoutineKind.ScalarFunction, scalar?.Kind);
    }

    [Fact]
    public async Task System_catalog_views_are_there_and_other_shipped_objects_are_not()
    {
        var snapshot = await LoadAdventureWorksAsync();

        Assert.NotNull(snapshot.FindObject("sys", "objects"));
        Assert.NotNull(snapshot.FindObject("INFORMATION_SCHEMA", "TABLES"));
        Assert.Null(snapshot.FindRoutine("sys", "sp_help"));
    }
}
