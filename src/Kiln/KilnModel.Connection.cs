using ConsoleForge.Core;

using Kiln.Connection;

namespace Kiln;

// Pointing the active buffer at another connection, as SSMS's "Change Connection" does: the buffer keeps its
// text, undo history, results and plans (they are what that buffer produced, and stay readable) and gets a
// new session, so everything that lived on the old one (USE, SET options, temp tables, a transaction) is gone
// with it, as it would be in SSMS.
internal sealed partial record KilnModel
{
    /// <summary>Id for the next change of connection; unique across buffers.</summary>
    public int NextSwitchToken { get; init; } = 1;

    /// <summary>
    /// Opens a session to <paramref name="target"/> for the active buffer. Refused while the buffer's query runs
    /// (the session is in use) or while it is already changing. The old session is closed only once the new one is
    /// open, so a wrong password or an unreachable server leaves the buffer as it was.
    /// </summary>
    internal Step ChangeConnection(ConnectionTarget target)
    {
        if (Run is not null || PendingRun is not null)
            return Say("A query is running; cancel it or wait before changing connection.", error: true);
        if (Switching is { } busy) return Say("Still connecting to " + busy.Name + " (Esc cancels).", error: true);

        var token = NextSwitchToken;
        var next = this with { Switching = new ConnectionSwitch(token, target.DisplayName), NextSwitchToken = token + 1 };
        return (next.Say("Connecting to " + target.DisplayName + "…"), Commands.SwitchConnection(target, ActiveId, token));
    }

    private Step OnBufferSwitched(BufferSwitchedMsg ok)
    {
        // Cancelled, or superseded: nobody wants this session.
        if (Switching?.Token != ok.Token) return (this, Commands.Discard(ok.Session));

        var old = Session;
        var model = this with
        {
            Session = ok.Session,
            Info = ok.Info,
            Opener = ok.Opener,
            Catalog = ok.Catalog,
            Switching = null,
            // A list made from the old server's schema.
            Completion = Completion is { } c && c.BufferId == ActiveId ? null : Completion,
        };
        return (model.Say("Connected to " + ok.Opener.Name), old is null ? null : Commands.CloseSession(old, null));
    }

    private Step OnBufferSwitchFailed(BufferSwitchFailedMsg bad)
    {
        if (Switching?.Token != bad.Token) return this;
        return (this with { Switching = null }).Say("Could not connect to " + Switching.Name + ": " + bad.Error, error: true);
    }
}
