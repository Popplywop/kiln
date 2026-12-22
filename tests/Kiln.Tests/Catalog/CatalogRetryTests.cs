using Kiln.Data.Catalog;

namespace Kiln.Tests.Catalog;

public class CatalogRetryTests
{
    private sealed class Victim : Exception;

    private static bool IsVictim(Exception e) => e is Victim;

    private static Task NoWait(TimeSpan _, CancellationToken __) => Task.CompletedTask;

    [Fact]
    public async Task A_read_chosen_as_the_deadlock_victim_is_run_again()
    {
        var calls = 0;
        var result = await CatalogClient.RetryOnDeadlockAsync(_ => ++calls < 3 ? throw new Victim() : Task.FromResult(42),
            TestContext.Current.CancellationToken, IsVictim, NoWait);

        Assert.Equal(42, result);
        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task A_read_that_keeps_losing_gives_up_after_three_tries()
    {
        var calls = 0;
        await Assert.ThrowsAsync<Victim>(() => CatalogClient.RetryOnDeadlockAsync<int>(_ => { calls++; throw new Victim(); },
            TestContext.Current.CancellationToken, IsVictim, NoWait));

        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task Any_other_error_is_not_retried()
    {
        var calls = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() => CatalogClient.RetryOnDeadlockAsync<int>(_ => { calls++; throw new InvalidOperationException(); },
            TestContext.Current.CancellationToken, IsVictim, NoWait));

        Assert.Equal(1, calls);
    }
}
