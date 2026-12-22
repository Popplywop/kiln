using Kiln.Data.Completion;
using Kiln.Data.Scripting;

namespace Kiln.Tests.Completion;

/// <summary>A small AdventureWorks-shaped catalog, and a way to write "the script, with | where the cursor is".</summary>
internal static class TestSchema
{
    private static SchemaColumn C(string name, string type, bool nullable = false) => new(name, type, nullable);

    public static readonly SchemaSnapshot Snapshot = new(
    [
        new("Sales", "SalesOrderHeader", SchemaObjectKind.Table, [C("SalesOrderID", "int"), C("CustomerID", "int"), C("OrderDate", "datetime"), C("TotalDue", "money"), C("Status", "tinyint")]),
        new("Sales", "SalesOrderDetail", SchemaObjectKind.Table, [C("SalesOrderID", "int"), C("SalesOrderDetailID", "int"), C("ProductID", "int"), C("OrderQty", "smallint"), C("UnitPrice", "money")]),
        new("Sales", "Customer", SchemaObjectKind.Table, [C("CustomerID", "int"), C("PersonID", "int", true), C("StoreID", "int", true)]),
        new("Sales", "vSalesPerson", SchemaObjectKind.View, [C("BusinessEntityID", "int"), C("FirstName", "nvarchar(50)")]),
        new("Production", "Product", SchemaObjectKind.Table, [C("ProductID", "int"), C("Name", "nvarchar(50)"), C("ListPrice", "money"), C("order_id", "int", true)]),
        new("dbo", "Order Details", SchemaObjectKind.Table, [C("OrderID", "int"), C("Unit Price", "money"), C("Group", "int")]),
        new("dbo", "Order", SchemaObjectKind.Table, [C("Id", "int")]),
        new("dbo", "Orders", SchemaObjectKind.Table, [C("OrderID", "int"), C("Total", "money")]),
    ],
    [
        new("dbo", "uspGetBillOfMaterials", RoutineKind.Procedure, [new("@StartProductID", "int", false), new("@CheckDate", "datetime", false), new("@Total", "int", true)]),
        new("dbo", "uspLogError", RoutineKind.Procedure, []),
        new("dbo", "ufnGetStock", RoutineKind.ScalarFunction, [new("@ProductID", "int", false)]),
        new("dbo", "ufnOrdersFor", RoutineKind.TableFunction, [new("@CustomerID", "int", false)]),
    ]);

    /// <summary>
    /// Completes at the <c>|</c> in <paramref name="marked"/> (the bar is removed first).
    /// </summary>
    public static (CompletionResult Result, string Script) At(string marked, SchemaSnapshot? schema = null, CompletionOptions? options = null)
    {
        var at = marked.IndexOf('|');
        Assert.True(at >= 0, "the script needs a | for the cursor");
        var script = marked.Remove(at, 1);
        return (SqlCompleter.Complete(script, at, schema ?? Snapshot, options), script);
    }

    public static List<string> Labels(string marked, SchemaSnapshot? schema = null, CompletionOptions? options = null) =>
        [.. At(marked, schema, options).Result.Items.Select(i => i.Label)];

    public static CompletionResult Result(string marked, SchemaSnapshot? schema = null, CompletionOptions? options = null) => At(marked, schema, options).Result;

    /// <summary>The script after taking <paramref name="label"/> from the list at the bar.</summary>
    public static string Accept(string marked, string label, SchemaSnapshot? schema = null)
    {
        var (result, script) = At(marked, schema);
        var item = result.Items.First(i => i.Label == label);
        return script[..result.Start] + item.InsertText + script[result.End..];
    }

    public static CompletionOptions Case(KeywordCase c) => new() { KeywordCase = c };
}
