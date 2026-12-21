namespace Kiln.Tests;

public class SmokeTests
{
    [Fact]
    public void TheAppQuitsOnQ()
    {
        var (_, cmd) = new KilnModel().Update(new ConsoleForge.Core.KeyMsg(ConsoleKey.Q, 'q'));
        Assert.NotNull(cmd);
    }
}
