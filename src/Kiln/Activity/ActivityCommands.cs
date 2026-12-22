using ConsoleForge.Core;

using Kiln.Data.Activity;

namespace Kiln.Activity;

/// <summary>The commands of the activity monitor: each is one round trip to the server and answers with a message.</summary>
internal static class ActivityCommands
{
    /// <summary>Reads the sessions; replies with <see cref="ActivityLoadedMsg"/> or <see cref="ActivityFailedMsg"/>.</summary>
    public static ICmd Load(ActivityClient client, string key) => Cmd.Run(async ct =>
    {
        try
        {
            var snapshot = await client.LoadAsync(ct).ConfigureAwait(false);
            return new ActivityLoadedMsg(key, snapshot, DateTimeOffset.Now);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new ActivityFailedMsg(key, e.Message);
        }
    });

    /// <summary>Reads what <paramref name="spid"/> last sent; replies with <see cref="ActivityInputMsg"/>.</summary>
    public static ICmd LoadInput(ActivityClient client, string key, int spid) => Cmd.Run(async ct =>
    {
        try
        {
            return new ActivityInputMsg(key, spid, await client.InputBufferAsync(spid, ct).ConfigureAwait(false), null);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new ActivityInputMsg(key, spid, null, e.Message);
        }
    });

    /// <summary>Kills <paramref name="spid"/>; replies with <see cref="ActivityKilledMsg"/> or <see cref="ActivityKillFailedMsg"/> carrying the server's reason.</summary>
    public static ICmd Kill(ActivityClient client, string key, int spid) => Cmd.Run(async ct =>
    {
        try
        {
            await client.KillAsync(spid, ct).ConfigureAwait(false);
            return (IMsg)new ActivityKilledMsg(key, spid);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new ActivityKillFailedMsg(key, spid, e.Message);
        }
    });
}
