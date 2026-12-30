using Kiln.Cli;
using Kiln.Data.Connections;

namespace Kiln.Tests.Cli;

public class ArgumentParserTests
{
    private static ParseResult Parse(string[] args, string? env = null) =>
        ArgumentParser.Parse(args, name => name == ArgumentParser.ConnectionVariable ? env : null);

    [Fact]
    public void No_arguments_names_nothing()
    {
        var o = Parse([]).Options!;
        Assert.Null(o.File);
        Assert.False(o.HasTarget);
        Assert.Null(o.ResolveTarget([]));
    }

    [Fact]
    public void Reads_file_and_connection_options()
    {
        var o = Parse(["q.sql", "-S", "db1", "-d", "sales", "-U", "bob", "-C"]).Options!;
        Assert.Equal("q.sql", o.File);
        Assert.Equal("db1", o.Server);
        Assert.Equal("sales", o.Database);
        Assert.Equal("bob", o.User);
        Assert.True(o.TrustServerCertificate);
    }

    [Fact]
    public void Server_with_a_user_needs_a_password_and_without_one_is_integrated()
    {
        var sql = Parse(["-S", "db1", "-U", "bob"]).Options!.ResolveTarget([])!;
        Assert.True(sql.NeedsPassword);
        Assert.Equal("bob", sql.UserName);

        var integrated = Parse(["-S", "db1"]).Options!.ResolveTarget([])!;
        Assert.False(integrated.NeedsPassword);
        Assert.Contains("Integrated Security=True", integrated.ConnectionString);
    }

    [Fact]
    public void Connection_string_with_password_needs_none_and_options_adjust_it()
    {
        var o = Parse(["--connection-string", "Server=a;User Id=u;Password=secret", "-d", "other"]).Options!;
        var target = o.ResolveTarget([])!;
        Assert.False(target.NeedsPassword);
        Assert.Contains("Initial Catalog=other", target.ConnectionString);
        Assert.DoesNotContain("secret", target.ToString());
    }

    [Fact]
    public void Environment_connection_is_used_only_when_nothing_else_names_a_server()
    {
        const string env = "Server=fromenv;Integrated Security=true";
        Assert.Equal("fromenv", Parse([], env).Options!.ResolveTarget([])!.DisplayName);
        Assert.Equal("cli", Parse(["-S", "cli"], env).Options!.ResolveTarget([])!.DisplayName);
    }

    [Fact]
    public void Profile_is_found_case_insensitively_and_missing_one_is_an_error()
    {
        var profiles = new[] { new ConnectionProfile("Dev", "devbox", "app", AuthenticationKind.SqlLogin, "sa") };
        var target = Parse(["--profile", "dev"]).Options!.ResolveTarget(profiles)!;
        Assert.Equal("Dev", target.DisplayName);
        Assert.True(target.NeedsPassword);
        Assert.Throws<LaunchException>(() => Parse(["--profile", "nope"]).Options!.ResolveTarget(profiles));
    }

    [Theory]
    [InlineData("-U", "x", "-E")]
    public void Integrated_and_user_conflict(params string[] args) =>
        Assert.NotNull(Parse(args).Error);

    [Fact]
    public void Unknown_option_missing_value_and_second_file_are_errors()
    {
        Assert.Contains("Unknown option", Parse(["--wat"]).Error);
        Assert.Contains("needs a value", Parse(["-S"]).Error);
        Assert.Contains("More than one file", Parse(["a.sql", "b.sql"]).Error);
    }

    [Fact]
    public void Help_and_double_dash()
    {
        Assert.Equal(ArgumentParser.Usage, Parse(["--help"]).Exit);
        Assert.Equal("-x.sql", Parse(["--", "-x.sql"]).Options!.File);
    }

    [Fact]
    public void Vim_is_unset_by_default_and_set_by_either_flag()
    {
        Assert.Null(Parse([]).Options!.Vim);
        Assert.True(Parse(["--vim"]).Options!.Vim);
        Assert.False(Parse(["--no-vim"]).Options!.Vim);
        Assert.False(Parse(["--vim", "--no-vim"]).Options!.Vim);
        Assert.Equal("a.sql", Parse(["--vim", "a.sql"]).Options!.File);
    }

    [Fact]
    public void The_keys_can_be_asked_for()
    {
        Assert.False(Parse([]).Options!.ListKeys);
        Assert.True(Parse(["--keys"]).Options!.ListKeys);
        Assert.Contains("--keys", ArgumentParser.Usage);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("0.3.1")]
    [InlineData("v0.3.1")]
    public void Update_takes_a_version_or_none(string? version)
    {
        var o = Parse(version is null ? ["--update"] : ["--update", version]).Options!;
        Assert.True(o.Update);
        Assert.Equal(version is null ? null : "0.3.1", o.UpdateVersion);
    }

    [Theory]
    [InlineData("q.sql")]
    [InlineData("1.2")]
    [InlineData("1.2.3.4")]
    [InlineData("../1.2.3")]
    public void Update_refuses_what_is_not_a_version(string version) => Assert.Contains(version, Parse(["--update", version]).Error);
}
