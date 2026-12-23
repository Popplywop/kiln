using System.Collections.Immutable;

using Kiln.Data.Debugging;

namespace Kiln.Tests.Debugging;

/// <summary>Finding calls in a script and compiling and binding modules: pure, no server.</summary>
public class DebugCallsBindingTests
{
    private static ModuleLookup Lookup(string definition, string type = "P") =>
        new(42, type, "db", "dbo", "p", definition, false, false, "db", 0);

    [Fact]
    public void An_exec_names_its_target_and_arguments()
    {
        var x = DebugCompiler.Compile("DECLARE @x int, @rc int;\nEXEC @rc = db.dbo.p 1, @b = @x OUTPUT, @c = DEFAULT;").Program!.Code.OfType<ExecuteInstruction>().Single(i => i.Call is not null);
        var call = x.Call!;
        Assert.Equal(("db", "dbo", "p"), (call.Database, call.Schema, call.Name));
        Assert.Equal("@rc", call.ResultVariable);
        Assert.Equal([null, "@b", "@c"], call.Arguments.Select(a => a.Parameter));
        Assert.Equal("1", call.Arguments[0].Sql);
        Assert.Equal("@x", call.Arguments[1].OutputVariable);
        Assert.True(call.Arguments[2].IsDefault);
    }

    [Theory]
    [InlineData("SELECT @y = dbo.f(1);")]
    [InlineData("SET @y = (dbo.f(1));")]
    public void A_function_as_the_whole_value_of_an_assignment_is_a_call(string statement)
    {
        var x = DebugCompiler.Compile("DECLARE @y int;\n" + statement).Program!.Code.OfType<ExecuteInstruction>().Single(i => i.Kind == StatementKind.Other);
        Assert.True(x.Call!.IsFunction);
        Assert.Equal("@y", x.Call.ResultVariable);
    }

    [Theory]
    [InlineData("SET @y = UPPER(N'a');")]
    [InlineData("SELECT @y = dbo.f(a) FROM t;")]
    [InlineData("SET @y = dbo.f(1) + 1;")]
    public void Other_function_uses_are_not_calls(string statement)
    {
        var x = DebugCompiler.Compile("DECLARE @y int;\n" + statement).Program!.Code.OfType<ExecuteInstruction>().Single(i => i.Kind == StatementKind.Other);
        Assert.Null(x.Call);
    }

    [Fact]
    public void A_procedure_body_compiles_with_its_lines_parameters_and_defaults()
    {
        var program = DebugCompiler.CompileModule(Lookup("CREATE PROCEDURE dbo.p\n  @a int,\n  @b nvarchar(10) = N'x' OUTPUT\nAS\nSET NOCOUNT ON;\nSELECT @a;\nRETURN 3;"), 1, "t", out var why);
        Assert.Null(why);
        var module = program!.Module!;
        Assert.Equal("db.dbo.p", module.Key);
        Assert.Equal([("@a", "int", (string?)null, false), ("@b", "nvarchar(10)", "N'x'", true)], module.Parameters.Select(p => (p.Name, p.Type, p.Default, p.IsOutput)));
        Assert.True(module.SetsOptions);
        Assert.Equal([5, 6, 7], program.Code.Where(i => i.IsStoppable).Select(i => i.Span!.Value.StartLine));
        Assert.Contains(program.Code.OfType<ExecuteInstruction>(), i => i.Sql == "SET @__kiln_rv = (3)");
    }

    [Theory]
    [InlineData("PC", "CLR")]
    [InlineData("IF", "table-valued")]
    [InlineData("TF", "table-valued")]
    public void Modules_that_cannot_be_stepped_into_say_why(string type, string why)
    {
        Assert.Null(DebugCompiler.CompileModule(Lookup("CREATE PROCEDURE dbo.p AS SELECT 1", type), 1, "t", out var reason));
        Assert.Contains(why, reason, StringComparison.Ordinal);
    }

    [Fact]
    public void An_encrypted_module_cannot_be_stepped_into()
    {
        Assert.Null(DebugCompiler.CompileModule(Lookup(null!), 1, "t", out var reason));
        Assert.Contains("encrypted", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_natively_compiled_module_cannot_be_stepped_into()
    {
        Assert.Null(DebugCompiler.CompileModule(Lookup("CREATE PROCEDURE dbo.p AS SELECT 1") with { NativelyCompiled = true }, 1, "t", out var reason));
        Assert.Contains("natively compiled", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_system_procedure_cannot_be_stepped_into()
    {
        Assert.Null(DebugCompiler.CompileModule(Lookup("CREATE PROCEDURE sys.sp_who AS SELECT 1") with { IsSystem = true }, 1, "t", out var reason));
        Assert.Contains("system", reason, StringComparison.Ordinal);
    }

    private static DebugModule Module(string definition) => DebugCompiler.CompileModule(Lookup(definition), 1, "t", out _)!.Module!;

    private static CallInfo Call(params CallArgument[] args) => new(null, "dbo", "p", [.. args], false, null);

    [Fact]
    public void Binding_matches_positional_then_named_arguments_and_fills_defaults()
    {
        var module = Module("CREATE PROCEDURE dbo.p @a int, @b int = 2, @c int = NULL OUTPUT AS SELECT 1");
        var binding = DebugCalls.Bind(Call(new CallArgument(null, "@x", ["@x"]), new CallArgument("@c", "@y", ["@y"], OutputVariable: "@y")), module, out var why);
        Assert.Null(why);
        Assert.Equal(["@x", "2", "@y"], binding!.Values);
        Assert.Equal(["@x", "@y"], binding.Variables);
        Assert.Equal([("@c", "@y")], binding.Outputs);
        Assert.Equal("DECLARE @__kiln_p0 int = @x, @__kiln_p1 int = 2, @__kiln_p2 int = @y;", DebugCalls.BindSql(module, binding));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("too many")]
    [InlineData("unknown")]
    [InlineData("output")]
    [InlineData("twice")]
    public void Binding_refuses_what_the_server_would_refuse(string what)
    {
        var module = Module("CREATE PROCEDURE dbo.p @a int, @b int AS SELECT 1");
        CallArgument[] args = what switch
        {
            "missing" => [new(null, "1", [])],
            "too many" => [new(null, "1", []), new(null, "2", []), new(null, "3", [])],
            "unknown" => [new("@z", "1", [])],
            "output" => [new("@a", "@x", ["@x"], OutputVariable: "@x"), new("@b", "1", [])],
            _ => [new("@a", "1", []), new("@a", "2", [])],
        };
        Assert.Null(DebugCalls.Bind(Call(args), module, out var why));
        Assert.NotNull(why);
    }

    [Fact]
    public void A_table_valued_parameter_is_refused()
    {
        var module = Module("CREATE PROCEDURE dbo.p @t dbo.Rows READONLY AS SELECT 1");
        Assert.Null(DebugCalls.Bind(Call(new CallArgument(null, "@rows", ["@rows"])), module, out var why));
        Assert.Contains("table-valued", why, StringComparison.Ordinal);
    }

    [Fact]
    public void The_hand_back_casts_to_the_callees_type()
    {
        Assert.Equal("SET @x = CAST(6 AS int);", DebugCalls.Assign("@x", 6, "int"));
        Assert.Equal("SET @x = N'a';", DebugCalls.Assign("@x", "a", "sql_variant"));
    }

    [Fact]
    public void Restoring_options_sets_each_one_back()
    {
        var sql = DebugCalls.RestoreOptionsSql(512);
        Assert.Contains("SET NOCOUNT ON;", sql, StringComparison.Ordinal);
        Assert.Contains("SET XACT_ABORT OFF;", sql, StringComparison.Ordinal);
    }
}
