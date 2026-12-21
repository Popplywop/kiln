namespace Kiln.Running;

/// <summary>
/// The way to stop a run from outside its subscription. The model keeps one per run, and
/// <c>Cancel</c> is called from a command, never from <c>Update</c>.
/// <para>
/// Cancelling by dropping the subscription would stop reading events but lose the final
/// <c>QueryCancelled</c> and could leave the session busy for the next run; going through the
/// runner's own token lets it cancel the command on the server and end the stream properly.
/// </para>
/// </summary>
internal sealed class RunHandle : IDisposable
{
    private readonly CancellationTokenSource _source = new();

    /// <summary>Cancelled by <see cref="Cancel"/>.</summary>
    public CancellationToken Token => _source.Token;

    /// <summary>Whether <see cref="Cancel"/> was called.</summary>
    public bool IsCancelled => _source.IsCancellationRequested;

    /// <summary>Asks the run to stop. Safe to call twice, or after the run ended.</summary>
    public void Cancel()
    {
        try { _source.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    /// <inheritdoc/>
    public void Dispose() => _source.Dispose();
}
