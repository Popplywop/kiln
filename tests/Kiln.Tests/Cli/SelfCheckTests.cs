using Kiln.Cli;
using Kiln.Tests.Execution;

namespace Kiln.Tests.Cli;

/// <summary><c>kiln --check</c>, here on the ordinary build; the native workflow runs it on the release binaries.</summary>
public class SelfCheckTests
{
    private static async Task<(int Exit, string Output)> Run(string? connection)
    {
        var output = new StringWriter();
        var exit = await SelfCheck.RunAsync(connection, output, TestContext.Current.CancellationToken);
        return (exit, output.ToString());
    }

    [Fact]
    public void The_option_is_read() => Assert.True(ArgumentParser.Parse(["--check", "-S", "x"], _ => null).Options!.Check);

    [Fact]
    public async Task Without_a_server_the_rest_is_checked()
    {
        var (exit, output) = await Run(null);
        Assert.Equal(0, exit);
        Assert.Contains("ok      files", output);
        Assert.Contains("ok      T-SQL parser", output);
        Assert.Contains("skipped server", output);
    }

    [Fact]
    public async Task A_server_that_cannot_be_reached_fails_without_showing_the_password()
    {
        var (exit, output) = await Run("Server=127.0.0.1,1;User Id=someone;Password=hunter2;Connect Timeout=1;Encrypt=false");
        Assert.Equal(1, exit);
        Assert.Contains("FAILED  connect", output);
        Assert.DoesNotContain("hunter2", output);
    }

    [Fact]
    public async Task Everything_passes_against_a_server()
    {
        var (exit, output) = await Run(TestServer.ConnectionString());
        Assert.True(exit == 0, output);
        Assert.Contains("ok      schema", output);
    }
}
