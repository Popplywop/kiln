using System.Data.SqlTypes;

using Kiln.Data.Debugging;

namespace Kiln.Tests.Debugging;

public class DebugBatchTests
{
    private static DebugRequest Request(DebugRequestKind kind, string sql, bool inTry = false, CaughtError? handling = null, params DebugVariable[] inputs) =>
        new(kind, sql, 10, [.. inputs], [], inTry, new SystemValues(RowCount: 3, Error: 0, TranCount: 1), handling);

    [Fact]
    public void A_statement_starts_on_the_second_line_with_its_variables_declared_on_the_first()
    {
        var b = DebugBatch.Build(Request(DebugRequestKind.Statement, "SET @a = @a + 1;", inputs: new DebugVariable("@a", "int", 41)));
        var lines = b.Sql.Split('\n');
        Assert.StartsWith("IF @@TRANCOUNT = 0 BEGIN TRANSACTION; DECLARE @__kiln_rowcount bigint = 3,", lines[0], StringComparison.Ordinal);
        Assert.EndsWith(", @a int = 41;", lines[0], StringComparison.Ordinal);
        Assert.Equal("SET @a = @a + 1;", lines[1]);
        Assert.StartsWith(";SELECT N'' AS [__kiln_capture__], @@ROWCOUNT, @@ERROR,", lines[2], StringComparison.Ordinal);
        Assert.EndsWith(", @a;", lines[2], StringComparison.Ordinal);
        // The runner is told the batch starts a line above the statement, so the statement's lines are the editor's.
        Assert.Equal(9, b.StartLine);
    }

    [Fact]
    public void Inside_try_the_statement_is_wrapped_so_its_error_is_caught_and_read()
    {
        var b = DebugBatch.Build(Request(DebugRequestKind.Statement, "SELECT 1/0;", inTry: true));
        Assert.EndsWith(" BEGIN TRY", b.Sql.Split('\n')[0], StringComparison.Ordinal);
        Assert.Contains("END TRY BEGIN CATCH SELECT N'' AS [__kiln_capture__], 0, ERROR_NUMBER()", b.Sql, StringComparison.Ordinal);
        Assert.EndsWith("END CATCH", b.Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void A_condition_sets_a_flag_the_capture_reads()
    {
        var b = DebugBatch.Build(Request(DebugRequestKind.Condition, "EXISTS (SELECT 1)"));
        Assert.Contains("IF EXISTS (SELECT 1)\nSET @__kiln_cond = 1 ELSE SET @__kiln_cond = 0", b.Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void The_error_being_handled_is_declared_for_error_message()
    {
        var b = DebugBatch.Build(Request(DebugRequestKind.Statement, "PRINT @__kiln_error_message;", handling: new CaughtError(8134, "Divide by zero.", Line: 4)));
        Assert.Contains("@__kiln_error_number int = 8134", b.Sql, StringComparison.Ordinal);
        Assert.Contains("@__kiln_error_message nvarchar(4000) = N'Divide by zero.'", b.Sql, StringComparison.Ordinal);
        Assert.Contains("@__kiln_error_line int = 4", b.Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void A_raw_request_is_sent_as_it_is()
    {
        var b = DebugBatch.Build(Request(DebugRequestKind.Raw, "CREATE PROCEDURE p AS SELECT 1"));
        Assert.Equal("CREATE PROCEDURE p AS SELECT 1", b.Sql);
        Assert.Equal(10, b.StartLine);
    }

    [Fact]
    public void A_capture_row_gives_variables_system_values_and_a_caught_error()
    {
        var r = Request(DebugRequestKind.Statement, "x", inTry: true, inputs: new DebugVariable("@A", "int", 1)) with
        {
            Declares = [new DeclaredVariable("@b", "nvarchar(10)", true)],
        };
        object?[] row = ["", 0, 8134, null, null, 2, 1, 0, 8134, "Divide by zero.", 16, 1, 3, null, null, 5, "x"];
        var o = DebugBatch.Read(r, row);
        Assert.True(o.Completed);
        Assert.Equal(5, o.Values["@a"]);
        Assert.Equal("x", o.Values["@b"]);
        Assert.Equal(2, o.System!.TranCount);
        Assert.Equal(1, o.System.ScriptTranCount);
        Assert.Equal(8134, o.Caught!.Number);
        // ERROR_LINE() 3 is the statement's second line; the statement starts on editor line 10.
        Assert.Equal(11, o.Caught.ScriptLine);
    }

    [Theory]
    [InlineData(null, "NULL")]
    [InlineData("it's", "N'it''s'")]
    [InlineData(true, "1")]
    [InlineData(42, "42")]
    [InlineData(-7L, "-7")]
    [InlineData(1.5, "1.5E0")]
    [InlineData(-1e20, "(-1E+20)")]
    public void Literals_give_the_value_back(object? value, string literal) => Assert.Equal(literal, SqlLiteral.Of(value));

    [Fact]
    public void Literals_of_other_types_do_not_depend_on_the_language()
    {
        Assert.Equal("(-12.50)", SqlLiteral.Of(-12.50m));
        Assert.Equal("123456789012345678901234567890.12", SqlLiteral.Of(SqlDecimal.Parse("123456789012345678901234567890.12")));
        Assert.Equal("CONVERT(datetime2(7), '2024-01-02T03:04:05.1230000', 126)", SqlLiteral.Of(new DateTime(2024, 1, 2, 3, 4, 5, 123)));
        Assert.Equal("CAST('2024-01-02T03:04:05.0000000+02:00' AS datetimeoffset(7))", SqlLiteral.Of(new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.FromHours(2))));
        Assert.Equal("CAST('01:02:03.0000000' AS time(7))", SqlLiteral.Of(new TimeSpan(1, 2, 3)));
        Assert.Equal("0x00FF", SqlLiteral.Of(new byte[] { 0, 255 }));
        Assert.Equal("CONVERT(uniqueidentifier, '00000000-0000-0000-0000-000000000001')", SqlLiteral.Of(Guid.Parse("00000000-0000-0000-0000-000000000001")));
    }

    [Fact]
    public void A_sql_variant_comes_back_with_its_base_type_and_goes_out_cast_to_it()
    {
        var r = Request(DebugRequestKind.Statement, "SET @v = @v;", inputs: new DebugVariable("@v", "sql_variant", null));
        Assert.Contains("SQL_VARIANT_PROPERTY(@v, 'BaseType')", DebugBatch.Build(r).Sql, StringComparison.Ordinal);

        var row = new object?[15].Concat(["ascii", "varchar(20)"]).ToArray();
        var read = Assert.IsType<SqlVariant>(DebugBatch.Read(r, row).Values["@v"]);
        Assert.Equal(new SqlVariant("ascii", "varchar(20)"), read);
        Assert.Equal("CAST(N'ascii' AS varchar(20))", SqlLiteral.Of(read));
    }
}
