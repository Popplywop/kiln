namespace Kiln.Data.Snippets;

/// <summary>
/// The snippets Kiln ships. Written with capitals and tabs; the keyword case setting and the indent setting decide what
/// is inserted. A user's snippet of the same name replaces one of these (see <see cref="SnippetLibrary"/>).
/// </summary>
public static class BuiltInSnippets
{
    /// <summary>All of them, in the order they are listed.</summary>
    public static IReadOnlyList<Snippet> All { get; } =
    [
        new("sel", "SELECT TOP (100) * FROM ${1:table}", "SELECT TOP (100) * FROM"),
        new("selc", "SELECT COUNT(*) FROM ${1:table}", "SELECT COUNT(*) FROM"),
        new("ins", "INSERT INTO ${1:table} (${2:columns})\nVALUES (${3:values});$0", "INSERT INTO ... VALUES"),
        new("upd", "UPDATE ${1:table}\nSET ${2:column} = ${3:value}\nWHERE ${4:condition};$0", "UPDATE ... SET ... WHERE"),
        new("del", "DELETE FROM ${1:table}\nWHERE ${2:condition};$0", "DELETE ... WHERE"),
        new("ift", "IF EXISTS (SELECT 1 FROM ${1:table} WHERE ${2:condition})\nBEGIN\n\t$0\nEND", "IF EXISTS (...) BEGIN END"),
        new("ifo", "IF OBJECT_ID(N'${1:dbo.table}', N'U') IS NOT NULL\n\tDROP TABLE $1;$0", "drop a table if it exists"),
        new("cte", "WITH ${1:cte} AS\n(\n\tSELECT ${2:*}\n\tFROM ${3:table}\n)\nSELECT *\nFROM $1$0", "common table expression"),
        new("tran", "BEGIN TRAN;\n\n$0\n\nROLLBACK TRAN; -- COMMIT TRAN;", "transaction that rolls back until you say commit"),
        new("tc", "BEGIN TRY\n\t$0\nEND TRY\nBEGIN CATCH\n\tTHROW;\nEND CATCH", "TRY ... CATCH ... THROW"),
        new("proc", "CREATE OR ALTER PROCEDURE ${1:dbo.proc_name}\n\t${2:@param INT = NULL}\nAS\nBEGIN\n\tSET NOCOUNT ON;\n\n\t$0\nEND", "CREATE OR ALTER PROCEDURE"),
        new("fn", "CREATE OR ALTER FUNCTION ${1:dbo.fn_name}\n(\n\t${2:@param INT}\n)\nRETURNS TABLE\nAS\nRETURN\n(\n\tSELECT ${3:*}\n\tFROM ${4:table}\n\tWHERE ${5:condition}\n);$0", "inline table-valued function"),
        new("cur", "DECLARE ${1:@id} ${2:INT};\n\nDECLARE ${3:cur} CURSOR LOCAL FAST_FORWARD FOR\n\tSELECT ${4:id}\n\tFROM ${5:table};\n\nOPEN $3;\nFETCH NEXT FROM $3 INTO $1;\nWHILE @@FETCH_STATUS = 0\nBEGIN\n\t$0\n\n\tFETCH NEXT FROM $3 INTO $1;\nEND\n\nCLOSE $3;\nDEALLOCATE $3;", "cursor loop"),
        new("tmp", "CREATE TABLE #${1:t}\n(\n\t${2:id} ${3:INT} NOT NULL\n);$0", "CREATE TABLE #t"),
        new("decl", "DECLARE @${1:name} ${2:INT} = ${3:NULL};$0", "DECLARE @variable"),
    ];
}
