using Microsoft.Data.SqlClient;

namespace Kiln.Data.Catalog;

public sealed partial class CatalogClient
{
    // SQL Server error 1205: chosen as the deadlock victim. A catalog read takes metadata locks, so DDL running at
    // the same time (a script creating tables, another tool) can deadlock it. The read changes nothing, so the
    // server's own advice, "Rerun the transaction", is safe to follow.
    private const int DeadlockVictim = 1205;
    private const int Attempts = 3;

    internal static async Task<T> RetryOnDeadlockAsync<T>(
        Func<CancellationToken, Task<T>> attempt,
        CancellationToken ct,
        Func<Exception, bool>? isVictim = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        isVictim ??= e => e is SqlException { Number: DeadlockVictim };
        delay ??= Task.Delay;
        for (var tried = 1; ; tried++)
        {
            try
            {
                return await attempt(ct).ConfigureAwait(false);
            }
            catch (Exception e) when (tried < Attempts && isVictim(e))
            {
                // A short, growing pause lets the other transaction finish before the read takes its locks again.
                await delay(TimeSpan.FromMilliseconds(50 * tried), ct).ConfigureAwait(false);
            }
        }
    }
}
