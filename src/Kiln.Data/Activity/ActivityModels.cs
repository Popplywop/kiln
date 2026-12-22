namespace Kiln.Data.Activity;

/// <summary>One session of the server, as the activity monitor lists it.</summary>
/// <param name="Spid">The session id (SPID).</param>
/// <param name="IsUserProcess">False for the server's own sessions (checkpoint, lazy writer, and the like).</param>
/// <param name="Login">The login.</param>
/// <param name="Host">The client's machine.</param>
/// <param name="Program">The client program, as it names itself.</param>
/// <param name="Database">The database it is working in.</param>
/// <param name="Status">The request's status while it has one (running, runnable, suspended), the session's otherwise (sleeping).</param>
/// <param name="Command">What the request is doing (SELECT, UPDATE, WAITFOR, …); null while sleeping.</param>
/// <param name="WaitType">What it waits for, if it waits.</param>
/// <param name="WaitMs">For how long it has waited on that.</param>
/// <param name="BlockedBy">The session it waits for, or 0.</param>
/// <param name="CpuMs">CPU time of the request, or of the whole session while it has none.</param>
/// <param name="Reads">Logical reads, likewise.</param>
/// <param name="ElapsedMs">How long the request has run, or for a sleeping session how long it has been idle.</param>
/// <param name="OpenTransactions">Transactions it has open.</param>
/// <param name="WaitResource">The resource it waits on (a lock's key or page), when it says.</param>
/// <param name="Statement">
/// The statement it is running, cut out of its batch by the request's offsets; for a sleeping session the batch it
/// ran last (the one that left a transaction open, say). At most <see cref="ActivityClient.TextLimit"/> characters.
/// </param>
public sealed record ActivitySession(
    int Spid, bool IsUserProcess, string? Login, string? Host, string? Program, string? Database, string Status, string? Command,
    string? WaitType, long WaitMs, int BlockedBy, long CpuMs, long Reads, long ElapsedMs, int OpenTransactions, string? WaitResource, string? Statement)
{
    /// <summary>Whether it is waiting for something to run (not sleeping).</summary>
    public bool IsSleeping => string.Equals(Status, "sleeping", StringComparison.OrdinalIgnoreCase);
}

/// <summary>What the activity query found.</summary>
/// <param name="Sessions">Every session but the monitor's own connection.</param>
/// <param name="Permitted">
/// False when the login may not look at other sessions (no VIEW SERVER STATE): the server then shows it only itself,
/// so <paramref name="Sessions"/> is empty rather than a list that looks complete and is not.
/// </param>
public sealed record ActivitySnapshot(IReadOnlyList<ActivitySession> Sessions, bool Permitted = true);
