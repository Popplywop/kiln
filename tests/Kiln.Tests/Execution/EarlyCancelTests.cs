#pragma warning disable xUnit1051

using System.Diagnostics;

using Kiln.Data.Execution;

namespace Kiln.Tests.Execution;

/// <summary>Esc right after F5: a cancel that lands while the request is still leaving must not be lost.</summary>
public class EarlyCancelTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(20)]
    public async Task CancellingJustAfterStartingStopsAWaitingQueryPromptly(int ms)
    {
        await using var session = await TestServer.OpenAsync();
        for (var i = 0; i < 5; i++)
        {
            using var cts = new CancellationTokenSource();
            var sw = Stopwatch.StartNew();
            var run = TestServer.RunAsync(session, "waitfor delay '00:00:30'", ct: cts.Token);
            if (ms > 0) await Task.Delay(ms);
            await cts.CancelAsync();
            var events = await run;
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"took {sw.Elapsed} at {ms}ms iteration {i}");
        }
    }
}
