using ConsoleForge.Core;

using Kiln.Data.Connections;
using Kiln.Data.Execution;
using Kiln.Data.Scripting;
using Kiln.Keys;
using Kiln.Settings;

namespace Kiln;

// Guard rails for working on a server that matters: the environment tag a connection carries, the open
// transactions of a buffer's session, and the questions asked before a dangerous statement runs or work
// is left with a transaction open.
internal sealed partial record KilnModel
{
    /// <summary>
    /// How many transactions are open on the active buffer's session, as of its last run or commit/rollback.
    /// The other buffers' are on <see cref="Buffers.ScriptBuffer.OpenTransactions"/>.
    /// </summary>
    public int OpenTransactions { get; init; }

    /// <summary>What the active buffer's connection is tagged: none, dev, test or prod.</summary>
    public ConnectionEnvironment Env => Opener?.Environment ?? ConnectionEnvironment.None;

    /// <summary>The messages and keys of the safety features, or null when <paramref name="msg"/> is not one of them.</summary>
    private Step? UpdateSafety(IMsg msg)
    {
        switch (msg)
        {
            case CommitMsg:
                return EndTransactionsNow(commit: true);
            case RollbackMsg:
                return EndTransactionsNow(commit: false);
            case TransactionsEndedMsg ended:
                return OnTransactionsEnded(ended);
            case EnvironmentMsg:
                return OpenEnvironments();
            case SetEnvironmentMsg set:
                return SetEnvironment(set.Environment);
            case CycleDangerGuardMsg:
                return SetDangerGuard(StoredSettings.ConfirmDangerous switch
                {
                    DangerGuard.Prod => DangerGuard.Always,
                    DangerGuard.Always => DangerGuard.Never,
                    _ => DangerGuard.Prod,
                });
        }
        return null;
    }

    /// <summary>The dialogs of the safety features, or null when the open one is not theirs.</summary>
    private Step? UpdateSafetyOverlay(IMsg msg)
    {
        if (Overlay is not (ConfirmTransactionOverlay or ConfirmDangerousOverlay)) return null;
        if (msg is not KeyMsg k) return this;
        // A chord (Ctrl+C, Alt+R) is not an answer.
        var answer = k.Ctrl || k.Alt ? null : k.Character?.ToString().ToLowerInvariant();
        switch (Overlay)
        {
            case ConfirmTransactionOverlay open:
                switch (answer)
                {
                    case "c": return EndTransactionsOf(open, commit: true);
                    case "r": return EndTransactionsOf(open, commit: false);
                    // Closing the session rolls the transaction back (SqlSession.DisposeAsync does it first, so the locks go with it).
                    case "a": return Perform(open.Then, force: true);
                }
                return k.Key == ConsoleKey.Escape ? this with { Overlay = null } : this;

            case ConfirmDangerousOverlay risky:
                if (answer == "r")
                {
                    var r = risky.Request;
                    if (r.Debug) return (this with { Overlay = null }).StartDebug(r, confirmed: true);
                    return (this with { Overlay = null }).StartRun(r.Script, r.StartLine, r.LastLine, r.Plan, r.Statistics, confirmed: true);
                }
                // Enter is not an answer: the question is about something that cannot be taken back.
                return k.Key == ConsoleKey.Escape || answer is "c" or "n" ? (this with { Overlay = null }).Say("Not run.") : this;
        }
        return null;
    }

    // ── Open transactions ────────────────────────────────────────────────────

    /// <summary>
    /// The buffers whose open transaction <paramref name="action"/> would leave behind. Closing the last buffer keeps its
    /// session (the next buffer inherits it), so it leaves nothing behind.
    /// </summary>
    private List<int> TransactionsLeftBy(PendingAction action)
    {
        var all = AllBuffers;
        switch (action)
        {
            case QuitAction:
                return [.. all.Where(b => b.OpenTransactions > 0).Select(b => b.Id)];
            case CloseBufferAction close when all.Count > 1:
                return all.Any(b => b.Id == close.BufferId && b.OpenTransactions > 0) ? [close.BufferId] : [];
        }
        return [];
    }

    private Step EndTransactionsOf(ConfirmTransactionOverlay open, bool commit)
    {
        var targets = AllBuffers.Where(b => open.BufferIds.Contains(b.Id)).Select(b => (b.Id, b.Session)).ToList();
        return ((this with { Overlay = null }).Say(commit ? "Committing…" : "Rolling back…"), SafetyCommands.EndTransactions(targets, commit, open.Then));
    }

    // The palette's and :commit's way: the active buffer, nothing to go on to afterwards.
    private Step EndTransactionsNow(bool commit)
    {
        if (Debugging) return Say($"Stop debugging first ({Press(KeyCommands.StopDebugging)}).", error: true);
        if (OpenTransactions == 0) return Say("No open transaction.");
        if (Session is null) return Say("Not connected.", error: true);
        if (Run is not null || PendingRun is not null) return Say("A query is running; cancel it or wait.", error: true);
        return (Say(commit ? "Committing…" : "Rolling back…"), SafetyCommands.EndTransactions([(ActiveId, Session)], commit, null));
    }

    private Step OnTransactionsEnded(TransactionsEndedMsg ended)
    {
        var model = this;
        string? problem = null;
        foreach (var end in ended.Ends)
        {
            if (end.Remaining is { } left) model = model.WithOpenTransactions(end.BufferId, left);
            if (end.Error is { } error)
            {
                var number = model.AllBuffers.FindIndex(b => b.Id == end.BufferId) + 1;
                problem ??= (ended.Ends.Count > 1 && number > 0 ? $"buffer {number}: " : "") + error;
            }
        }
        if (problem is not null) return model.Say($"Could not {(ended.Commit ? "commit" : "roll back")}: {problem}", error: true);
        var done = model.Say(ended.Commit ? "Committed." : "Rolled back.");
        return ended.Then is { } then ? done.Perform(then, force: true) : done;
    }

    // The count of one buffer, wherever it is: the properties hold the active one's.
    private KilnModel WithOpenTransactions(int bufferId, int count)
    {
        if (bufferId == ActiveId) return this with { OpenTransactions = count };
        var i = Buffers.FindIndex(b => b.Id == bufferId);
        return i < 0 ? this : this with { Buffers = Buffers.SetItem(i, Buffers[i] with { OpenTransactions = count }) };
    }

    // ── The environment tag ──────────────────────────────────────────────────

    private Step OpenEnvironments()
    {
        if (Opener is null) return Say("Not connected.", error: true);
        var entries = Enum.GetValues<ConnectionEnvironment>()
            .Select(e => new CommandPaletteEntry(e == Env ? "current" : "tag", e == ConnectionEnvironment.None ? "none" : e.Label(), Cmd.Msg(new SetEnvironmentMsg(e))))
            .ToList();
        return this with { Overlay = new PickerOverlay("Tag this connection", CommandPaletteState.From(entries, entries.Count)), Notice = null };
    }

    private Step SetEnvironment(ConnectionEnvironment environment)
    {
        if (Opener is not { } opener) return Say("Not connected.", error: true);
        var next = this with { Opener = opener.WithEnvironment(environment), Overlay = null };
        return next.Say(environment == ConnectionEnvironment.None
            ? "Connection untagged (for this session; saved connections keep their own tag)."
            : $"Connection tagged {environment.Label()} (for this session; edit the saved connection to keep it).");
    }

    // ── The dangerous-statement guard ────────────────────────────────────────

    /// <summary>Whether a run on the active buffer is checked, by the setting and the connection's tag.</summary>
    internal bool GuardApplies => StoredSettings.ConfirmDangerous switch
    {
        DangerGuard.Always => true,
        DangerGuard.Never => false,
        _ => Env == ConnectionEnvironment.Prod,
    };

    /// <summary>
    /// What in <paramref name="script"/> would ask for a confirmation, with lines in the buffer. An estimated plan runs
    /// nothing, so it is never asked about.
    /// </summary>
    internal IReadOnlyList<DangerousStatement> DangerousIn(string script, int startLine, PlanMode mode)
    {
        if (mode == PlanMode.Estimated || !GuardApplies) return [];
        return [.. DangerousStatements.Find(script).Select(d => d with { Line = d.Line + startLine - 1 })];
    }

    private Step SetDangerGuard(DangerGuard value)
    {
        var text = value switch
        {
            DangerGuard.Always => "always, on every connection",
            DangerGuard.Never => "never",
            _ => "prod, only on connections tagged prod",
        };
        return Remember(this, StoredSettings with { ConfirmDangerous = value }, "Confirm dangerous statements: " + text, "confirmDangerous");
    }

    /// <summary><c>:set confirmdangerous=always</c> and its kin; null when <paramref name="option"/> is not about the guard.</summary>
    private Step? SetSafety(string option)
    {
        const string Name = "confirmdangerous";
        if (!option.StartsWith(Name, StringComparison.OrdinalIgnoreCase)) return null;
        var value = option[Name.Length..].TrimStart('=', ' ').ToLowerInvariant();
        return value switch
        {
            "prod" => SetDangerGuard(DangerGuard.Prod),
            "always" => SetDangerGuard(DangerGuard.Always),
            "never" => SetDangerGuard(DangerGuard.Never),
            _ => Say($"confirmdangerous is prod, always or never, not '{value}'.", error: true),
        };
    }

    /// <summary><c>:env</c> names the tag; <c>:env prod</c>, <c>:env none</c> sets it.</summary>
    private Step EnvCommand(string args)
    {
        var word = args.Trim();
        if (word.Length == 0)
            return Say(Env == ConnectionEnvironment.None ? "This connection is not tagged (:env dev, test, prod or none)." : $"This connection is tagged {Env.Label()}.");
        return ConnectionEnvironments.TryParse(word, out var environment)
            ? SetEnvironment(environment)
            : Say($"Environments are dev, test, prod and none, not '{word}'.", error: true);
    }
}
