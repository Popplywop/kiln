using System.Collections.Immutable;

using Kiln.Data.Debugging;
using Kiln.Data.Execution;
using Kiln.Tests.Execution;

namespace Kiln.Tests.Debugging;

/// <summary>
/// A variable's value goes from the server to Kiln and back as a <see cref="SqlLiteral"/> in the next statement's
/// <c>DECLARE</c>. These check, on a real server, that it comes back as exactly the value it was: the same bytes and,
/// for <c>sql_variant</c>, the same base type. Skipped without <c>KILN_TEST_CONNECTION</c>.
/// </summary>
public sealed class SqlLiteralRoundTripTests : IAsyncLifetime
{
    private SqlSession? _session;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (_session is not null) await _session.DisposeAsync();
    }

    public static TheoryData<string, string> Values() => new()
    {
        { "nvarchar(100)", "N'it''s a ''''quoted'''' 𝄞 clef 😀'" },
        { "nvarchar(max)", "REPLICATE(CAST(N'x' AS nvarchar(max)), 9000) + N'😀'" },
        { "varchar(50)", "'plain ascii, it''s'" },
        { "varchar(10)", "CAST(N'café' AS varchar(10))" },
        { "decimal(38,10)", "CAST(-1234567890123456789012345678.0123456789 AS decimal(38,10))" },
        { "decimal(38,10)", "CAST(-0.0000000001 AS decimal(38,10))" },
        { "numeric(5,2)", "CAST(999.99 AS numeric(5,2))" },
        { "float", "CAST(1e308 AS float)" },
        { "float", "CAST(-1e308 AS float)" },
        { "float", "CAST(0.1 AS float)" },
        { "float", "CAST(4.9406564584124654E-324 AS float)" },
        { "float", "-CAST(0 AS float)" },
        { "real", "CAST(0.1 AS real)" },
        { "datetime", "CAST('2024-02-29T23:59:59.997' AS datetime)" },
        { "datetime", "CAST('1753-01-01T00:00:00.003' AS datetime)" },
        { "smalldatetime", "CAST('2024-02-29T23:59:00' AS smalldatetime)" },
        { "datetime2(7)", "CAST('9999-12-31T23:59:59.9999999' AS datetime2(7))" },
        { "datetime2(7)", "CAST('0001-01-01T00:00:00.0000001' AS datetime2(7))" },
        { "datetime2(3)", "CAST('2024-06-01T12:34:56.789' AS datetime2(3))" },
        { "datetimeoffset(7)", "CAST('2024-06-01T12:34:56.1234567-05:30' AS datetimeoffset(7))" },
        { "datetimeoffset(7)", "CAST('2024-06-01T12:34:56.1234567+14:00' AS datetimeoffset(7))" },
        { "date", "CAST('0001-01-01' AS date)" },
        { "time(7)", "CAST('23:59:59.9999999' AS time(7))" },
        { "time(0)", "CAST('08:00:01' AS time(0))" },
        { "uniqueidentifier", "CAST('6F9619FF-8B86-D011-B42D-00C04FC964FF' AS uniqueidentifier)" },
        { "varbinary(10)", "0x00FF0001" },
        { "varbinary(max)", "CAST(0x00 AS varbinary(max))" },
        { "binary(4)", "0x0000" },
        { "bit", "CAST(1 AS bit)" },
        { "bit", "CAST(0 AS bit)" },
        { "money", "CAST(-922337203685477.5808 AS money)" },
        { "smallmoney", "CAST(-214748.3648 AS smallmoney)" },
        { "bigint", "CAST(-9223372036854775808 AS bigint)" },
        { "tinyint", "CAST(255 AS tinyint)" },
        { "sql_variant", "CAST(42 AS int)" },
        { "sql_variant", "CAST(N'it''s 😀' AS nvarchar(20))" },
        { "sql_variant", "CAST('ascii' AS varchar(20))" },
        { "sql_variant", "CAST(-1.50 AS decimal(10,2))" },
        { "sql_variant", "CAST('2024-02-29T23:59:59.997' AS datetime)" },
        { "sql_variant", "CAST('2024-06-01T12:34:56.1234567' AS datetime2(7))" },
        { "sql_variant", "CAST(0.1 AS float)" },
        { "sql_variant", "CAST(12.5 AS money)" },
        { "sql_variant", "CAST(1 AS bit)" },
        { "sql_variant", "CAST(0x00FF AS varbinary(10))" },
        { "sql_variant", "CAST('6F9619FF-8B86-D011-B42D-00C04FC964FF' AS uniqueidentifier)" },
    };

    [Theory]
    [MemberData(nameof(Values))]
    public async Task A_captured_value_comes_back_as_the_same_value(string type, string expression)
    {
        _session ??= await TestServer.OpenAsync();
        // Statement 1 sets @v on the server and brings it back; statement 2 declares it again from the literal and
        // compares it with a fresh copy, byte for byte (varbinary is case and collation blind, and sees -0.0), and
        // for sql_variant by base type, precision, scale and collation too.
        var script = $"""
            DECLARE @v {type} = {expression};
            DECLARE @same bit = CASE WHEN {Same(type, expression)} THEN 1 ELSE 0 END;
            """;
        var compiled = DebugCompiler.Compile(script, tag: "lit");
        Assert.Empty(compiled.Errors);
        var executor = new DebugExecutor(_session);
        var errors = new List<string>();
        var (state, request) = DebugState.Start(compiled.Program!).State.Go(DebugMode.Continue, ImmutableHashSet<int>.Empty);
        string? literal = null;
        while (request is not null)
        {
            if (request.Inputs.FirstOrDefault(i => i.Name == "@v") is { } input) literal = SqlLiteral.Of(input.Value);
            DebugOutcome? outcome = null;
            await foreach (var e in executor.RunAsync(request, 0, Ct))
            {
                if (e is DebugQueryEvent { Event: QueryError error }) errors.Add(error.Message);
                else if (e is DebugCompleted done) outcome = done.Outcome;
            }
            (state, request) = state.Apply(outcome!, ImmutableHashSet<int>.Empty);
        }
        await new DebugExecutor(_session).EndAsync(commit: false, compiled.Program!.CleanupSql, Ct);

        Assert.Empty(errors);
        Assert.Equal(DebugStatus.Finished, state.Status);
        var value = state.Frame.Find("@v")!.Value;
        Assert.True(Equals(true, state.Frame.Find("@same")!.Value),
            $"{type} {expression} came back different: read {value} ({value?.GetType().Name}), sent back as {literal}");
    }

    private static string Same(string type, string expression)
    {
        var bytes = $"CAST(@v AS varbinary(max)) = CAST(CAST({expression} AS {type}) AS varbinary(max))";
        if (type != "sql_variant") return bytes;
        string Property(string name) =>
            $"ISNULL(CAST(SQL_VARIANT_PROPERTY(@v, '{name}') AS nvarchar(128)), N'') = ISNULL(CAST(SQL_VARIANT_PROPERTY(CAST({expression} AS sql_variant), '{name}') AS nvarchar(128)), N'')";
        return $"{bytes} AND {Property("BaseType")} AND {Property("Precision")} AND {Property("Scale")} AND {Property("Collation")} AND {Property("MaxLength")}";
    }
}
