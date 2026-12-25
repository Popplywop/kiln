using ConsoleForge.Core;

using Kiln.Connection;
using Kiln.Data.Connections;
using Kiln.Keys;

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
        if (Switching is { } busy) return Say($"Still connecting to {busy.Name} ({Press(KeyCommands.Cancel)} cancels).", error: true);

        var token = NextSwitchToken;
        var next = this with { Switching = new ConnectionSwitch(token, target.DisplayName), NextSwitchToken = token + 1 };
        return (next.Say("Connecting to " + target.DisplayName + "…"), Commands.SwitchConnection(target, ActiveId, token));
    }

    // ── Choosing where to go ─────────────────────────────────────────────────

    /// <summary>One place a buffer can be pointed at, as the picker and <c>:connect</c> name it.</summary>
    /// <param name="Name">The saved connection's name, or the server of an open one.</param>
    /// <param name="Detail">Server and database, to tell two with similar names apart.</param>
    /// <param name="Note">Why it is listed: <c>current</c>, <c>open</c> (some buffer is on it, so its password is known) or <c>saved</c>.</param>
    /// <param name="Target">What to connect to; for an open connection it carries the password already typed.</param>
    internal sealed record ConnectionChoice(string Name, string Detail, string Note, ConnectionTarget Target);

    /// <summary>
    /// The places the active buffer can go: the connection it is on, the others some buffer is on (their
    /// credentials are in memory, so no password is asked for again), then the saved connections not already
    /// listed as one of those.
    /// </summary>
    internal IReadOnlyList<ConnectionChoice> ConnectionChoices()
    {
        var choices = new List<ConnectionChoice>();
        var seen = new HashSet<string>();
        foreach (var opener in new[] { Opener }.Concat(AllBuffers.Select(b => b.Opener)))
        {
            if (opener is null || !seen.Add(opener.Key)) continue;
            choices.Add(new ConnectionChoice(opener.Name, opener.Server, opener.Key == ServerKey ? "current" : "open", opener.Target));
        }
        foreach (var p in Connect.Profiles)
        {
            var target = ConnectionTarget.FromProfile(p);
            // The profile this very connection came from is listed once, as the open one.
            if (choices.Any(c => c.Note != "saved" && c.Target.Key == target.Key && string.Equals(c.Name, p.Name, StringComparison.OrdinalIgnoreCase))) continue;
            choices.Add(new ConnectionChoice(p.Name, p.Server + (string.IsNullOrEmpty(p.Database) ? "" : "/" + p.Database), "saved", target));
        }
        return choices;
    }

    private Step OpenConnections()
    {
        if (Screen != Screen.Main) return this;
        if (Refusal() is { } why) return Say(why, error: true);
        var entries = ConnectionChoices()
            .Select(c => new CommandPaletteEntry(c.Note, (c.Name == c.Detail ? c.Name : $"{c.Name}  {c.Detail}") + (c.Target.Environment == ConnectionEnvironment.None ? "" : $"  [{c.Target.Environment.Label()}]"), Cmd.Msg(new ConnectBufferMsg(c.Target))))
            // The key column is never empty: a keyless palette row has its text cut short.
            .Append(new CommandPaletteEntry("new", "New connection…", Cmd.Msg(new NewConnectionMsg())))
            .ToList();
        return this with { Overlay = new PickerOverlay("Change connection", CommandPaletteState.From(entries, 12)), Notice = null };
    }

    /// <summary>The connect form, opened over the main screen and returning to the active buffer, which connects to what is saved there.</summary>
    private Step NewConnection()
    {
        if (Refusal() is { } why) return Say(why, error: true);
        return this with
        {
            Overlay = null,
            Screen = Screen.Connect,
            Connect = Connect with { Phase = ConnectPhase.EditingProfile, Form = ProfileForm.New(), Note = null, ReturnTo = ActiveId },
        };
    }

    // Why the active buffer cannot change connection now, or null.
    private string? Refusal() =>
        Run is not null || PendingRun is not null ? "A query is running; cancel it or wait before changing connection."
        : Debugging ? $"Stop debugging first ({Press(KeyCommands.StopDebugging)})."
        : Switching is { } busy ? $"Still connecting to {busy.Name} ({Press(KeyCommands.Cancel)} cancels)."
        : null;

    /// <summary>Asks for the password first when the target is a SQL login without one, then changes the connection.</summary>
    private Step ConnectBuffer(ConnectionTarget target, bool force = false)
    {
        if (Refusal() is { } why) return (this with { Overlay = null }).Say(why, error: true);
        // The old session is closed once the new one is open, which rolls its transaction back: ask first.
        if (!force && OpenTransactions > 0)
            return this with { Overlay = new ConfirmTransactionOverlay(new SwitchConnectionAction(target), [ActiveId]) };
        if (!target.NeedsPassword) return (this with { Overlay = null }).ChangeConnection(target);
        return this with { Overlay = new ConnectPasswordOverlay(target, new TextInputState()), Notice = null };
    }

    private Step UpdateConnectPassword(ConnectPasswordOverlay o, IMsg msg)
    {
        switch (msg)
        {
            case KeyMsg { Key: ConsoleKey.Escape }:
                return this with { Overlay = null };
            case KeyMsg { Key: ConsoleKey.Enter }:
                // The password goes into the connection string for this attempt only; the overlay is gone with it.
                return (this with { Overlay = null }).ChangeConnection(o.Target.WithPassword(o.Password.Value));
            case KeyMsg k:
                return this with { Overlay = o with { Password = o.Password.HandleKey(k) } };
            case PasteMsg p:
                return this with { Overlay = o with { Password = o.Password.Insert(p.Text.ReplaceLineEndings("")) } };
        }
        return this;
    }

    /// <summary><c>:connect</c> opens the list; <c>:connect name</c> goes straight to an open or saved connection (a part of the name will do, if it is unique).</summary>
    private Step ConnectCommand(string args)
    {
        var name = args.Trim();
        if (name.Length == 0) return OpenConnections();
        var all = ConnectionChoices();
        var exact = all.Where(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
        var matches = exact.Count > 0 ? exact : [.. all.Where(c => c.Name.Contains(name, StringComparison.OrdinalIgnoreCase))];
        return matches.Count switch
        {
            0 => Say($"No connection matches {name}.", error: true),
            1 => ConnectBuffer(matches[0].Target),
            _ => Say($"More than one connection matches {name}.", error: true),
        };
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
            Deferred = null,
            // A new session has no transaction; the old one's went with it (or was ended at the prompt).
            OpenTransactions = 0,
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
