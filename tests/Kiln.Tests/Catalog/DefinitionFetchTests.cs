// Integration tests against a real server; they pass their own tokens, see QueryRunnerTests.
#pragma warning disable xUnit1051

using Kiln.Data.Catalog;
using Kiln.Tests.Execution;

namespace Kiln.Tests.Catalog;

public class DefinitionFetchTests
{
    private static async Task<CatalogClient> AdventureWorksAsync()
    {
        var client = new CatalogClient(TestServer.ConnectionString());
        Assert.SkipUnless((await client.ListDatabasesAsync()).Any(d => d.Name == "AdventureWorks2022"), "AdventureWorks2022 is not restored on this server.");
        return client;
    }

    [Fact]
    public async Task A_procedure_comes_back_as_create_or_alter()
    {
        var client = await AdventureWorksAsync();

        var def = await client.FindDefinitionAsync("AdventureWorks2022", "dbo", "uspGetBillOfMaterials");

        Assert.Equal(("dbo", "uspGetBillOfMaterials", "P"), (def.Schema, def.Name, def.Type));
        Assert.Equal("procedure", def.Description);
        Assert.Contains("CREATE OR ALTER PROCEDURE", def.Text);
        Assert.DoesNotContain("CREATE PROCEDURE", def.Text);
        Assert.Contains("WITH [BOM_cte]", def.Text);
    }

    [Fact]
    public async Task A_view_a_function_and_a_trigger_come_back_as_create_or_alter()
    {
        var client = await AdventureWorksAsync();

        var view = await client.FindDefinitionAsync("AdventureWorks2022", "Sales", "vIndividualCustomer");
        Assert.Equal("view", view.Description);
        Assert.Contains("CREATE OR ALTER VIEW", view.Text);

        var function = await client.FindDefinitionAsync("AdventureWorks2022", "dbo", "ufnGetStock");
        Assert.Equal("function", function.Description);
        Assert.Contains("CREATE OR ALTER FUNCTION", function.Text);

        var trigger = await client.FindDefinitionAsync("AdventureWorks2022", "HumanResources", "dEmployee");
        Assert.Equal("trigger", trigger.Description);
        Assert.Contains("CREATE OR ALTER TRIGGER", trigger.Text);
    }

    [Fact]
    public async Task A_table_is_scripted_as_create_table()
    {
        var client = await AdventureWorksAsync();

        var def = await client.FindDefinitionAsync("AdventureWorks2022", "Production", "ProductCategory");

        Assert.Equal("table", def.Description);
        Assert.StartsWith("CREATE TABLE [Production].[ProductCategory]", def.Text);
    }

    [Fact]
    public async Task Without_a_schema_dbo_wins_and_then_the_first_by_name()
    {
        var client = await AdventureWorksAsync();

        Assert.Equal("dbo", (await client.FindDefinitionAsync("AdventureWorks2022", null, "uspLogError")).Schema);
        // Product is only in Production here; with no schema it is still found.
        Assert.Equal("Production", (await client.FindDefinitionAsync("AdventureWorks2022", null, "Product")).Schema);
    }

    [Fact]
    public async Task The_name_is_data_not_sql()
    {
        var client = await AdventureWorksAsync();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => client.FindDefinitionAsync("AdventureWorks2022", "dbo", "x'; DROP TABLE y; --"));
        Assert.Contains("No table, view, procedure, function or trigger", error.Message);
    }

    [Fact]
    public async Task A_missing_object_says_where_it_looked()
    {
        var client = await AdventureWorksAsync();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => client.FindDefinitionAsync("AdventureWorks2022", "dbo", "NoSuchThing"));
        Assert.Contains("[dbo].[NoSuchThing]", error.Message);
        Assert.Contains("AdventureWorks2022", error.Message);
    }

    [Fact]
    public async Task The_definition_of_another_database_is_read_from_it()
    {
        // The client is on the server, not in a database: what it reads depends on the database it is told.
        var client = await AdventureWorksAsync();

        var def = await client.FindDefinitionAsync("AdventureWorks2022", "dbo", "uspGetBillOfMaterials");
        Assert.Equal("AdventureWorks2022", def.Database);
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.FindDefinitionAsync("master", "dbo", "uspGetBillOfMaterials"));
    }

    [Fact]
    public async Task Parameter_defaults_come_from_the_text()
    {
        var client = await AdventureWorksAsync();

        var defaults = await client.ReadParameterDefaultsAsync("AdventureWorks2022", "dbo", "uspGetWhereUsedProductID");
        Assert.Empty(defaults);
        // uspLogError takes @ErrorLogID int = 0 OUTPUT.
        var log = await client.ReadParameterDefaultsAsync("AdventureWorks2022", "dbo", "uspLogError");
        Assert.Equal("0", log["@ErrorLogID"]);
    }
}
