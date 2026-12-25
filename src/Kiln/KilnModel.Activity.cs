using ConsoleForge.Core;

using Kiln.Activity;
using Kiln.Data.Activity;
using Kiln.Keys;
using Kiln.Views;

namespace Kiln;

// The activity monitor: a dialog over the window that lists the active buffer's server's sessions and what blocks them,
// refreshes itself while it is open, and can kill a session after asking. The reading and the KILL happen in commands
// (ActivityCommands) over connections of their own; the dialog is only ever told what they found.
internal sealed partial record KilnModel
{
    /// <summary>How often the monitor looks again while it is open.</summary>
    public static readonly TimeSpan ActivityInterval = TimeSpan.FromSeconds(5);

    /// <summary>The model's answer to <paramref name="msg"/> when it is one of the diagnostics features', or null.</summary>
    private Step? UpdateDiagnostics(IMsg msg)
    {
        switch (msg)
        {
            case ToggleStatisticsMsg:
                return ToggleStatistics();
            case ShowStatsMsg:
                return ShowStats();
            case ActivityMsg:
                return OpenActivity();
            case ActivityTickMsg when Overlay is ActivityOverlay { Loading: false, Confirm: null, Killing: false } a:
                return Refreshing(a);
            case ActivityTickMsg:
                return this;
            case ActivityLoadedMsg loaded when Overlay is ActivityOverlay a && a.Key == loaded.Key:
                return this with { Overlay = a.Refreshed(loaded.Snapshot, loaded.At).WithViewRows(ActivityView.Geometry(this).ListRows) };
            case ActivityFailedMsg failed when Overlay is ActivityOverlay a && a.Key == failed.Key:
                return this with { Overlay = a with { Loading = false, Error = failed.Error } };
            case ActivityInputMsg input when Overlay is ActivityOverlay { Detail: { } d } a && a.Key == input.Key && d.Spid == input.Spid:
                return this with { Overlay = a with { Detail = d with { InputBuffer = input.Text, InputState = input.Error is { } e ? "could not read it: " + e : null } } };
            case ActivityKilledMsg killed when Overlay is ActivityOverlay a && a.Key == killed.Key:
                return Refreshing(a with
                {
                    Killing = false,
                    Detail = a.Detail?.Spid == killed.Spid ? null : a.Detail,
                    Message = $"Killed session {killed.Spid}; its open transaction is rolled back.",
                    MessageIsError = false,
                });
            case ActivityKillFailedMsg failed when Overlay is ActivityOverlay a && a.Key == failed.Key:
                return this with { Overlay = a with { Killing = false, Message = $"Could not kill session {failed.Spid}: {failed.Error}", MessageIsError = true } };
        }
        return null;
    }

    private Step OpenActivity()
    {
        // The monitor looks at the server the buffer is on, and needs its way in: the opener a connected buffer has.
        if (Opener is not { } opener) return Say("Not connected: run a query or connect first.", error: true);
        var own = AllBuffers.Select(b => b.Info?.Spid ?? 0).Append(Info?.Spid ?? 0).Where(s => s > 0).ToHashSet();
        var overlay = new ActivityOverlay(Info?.Server ?? opener.Server, new ActivityClient(opener.Target.ConnectionString), opener.Key, own);
        return (this with { Overlay = overlay.WithViewRows(ActivityView.Geometry(this).ListRows) }, ActivityCommands.Load(overlay.Client, overlay.Key));
    }

    // A new read of the sessions, unless one is already on its way.
    private Step Refreshing(ActivityOverlay a) =>
        a.Loading ? this with { Overlay = a } : (this with { Overlay = a with { Loading = true } }, ActivityCommands.Load(a.Client, a.Key));

    private Step UpdateActivity(ActivityOverlay open, IMsg msg)
    {
        if (msg is not KeyMsg key) return this;
        // The list's room follows the window, so a resize between keys is caught up with at the next one.
        var a = open.WithViewRows(ActivityView.Geometry(this).ListRows) with { Message = null, MessageIsError = false };

        if (a.Confirm is { } confirm)
        {
            switch (key.Character?.ToString().ToLowerInvariant())
            {
                case "y":
                    return (this with { Overlay = a with { Confirm = null, Killing = true } }, ActivityCommands.Kill(a.Client, a.Key, confirm.Session.Spid));
                case "n":
                    return this with { Overlay = a with { Confirm = null } };
            }
            return key.Key == ConsoleKey.Escape ? this with { Overlay = a with { Confirm = null } } : this;
        }
        // A KILL in flight is waited for; its answer is the next thing worth reading.
        if (a.Killing) return this;

        var command = On(KeySurface.Activity, key);
        if (command == KeyCommands.ActivityRefresh) return Refreshing(a);
        if (command == KeyCommands.ActivityKill) return AskKill(a);
        // Esc with any modifier, unless that is a command's.
        var esc = command is null && key.Key == ConsoleKey.Escape;
        if (a.Detail is not null && (esc || command == KeyCommands.ActivityBack)) return this with { Overlay = a with { Detail = null } };
        if (esc) return this with { Overlay = null };

        if (a.Detail is { } detail)
        {
            if (command is not null) return this with { Overlay = a };
            var lines = a.Selected is { } row ? ActivityView.DetailLines(a, row, ActivityView.Geometry(this).InnerWidth).Count : 0;
            var rows = ActivityView.Geometry(this).DetailRows;
            var step = key.Key switch
            {
                ConsoleKey.UpArrow => -1,
                ConsoleKey.DownArrow => 1,
                ConsoleKey.PageUp => -Math.Max(1, rows - 1),
                ConsoleKey.PageDown => Math.Max(1, rows - 1),
                ConsoleKey.Home => -detail.Scroll,
                ConsoleKey.End => lines,
                _ => 0,
            };
            return this with { Overlay = a with { Detail = detail with { Scroll = Math.Clamp(detail.Scroll + step, 0, Math.Max(0, lines - rows)) } } };
        }

        if (command == KeyCommands.ActivitySleeping) return this with { Overlay = a.Filtered(a.Filter with { HideSleeping = !a.Filter.HideSleeping }) };
        if (command == KeyCommands.ActivitySystem) return this with { Overlay = a.Filtered(a.Filter with { ShowSystem = !a.Filter.ShowSystem }) };
        if (key.Key == ConsoleKey.Enter && a.Selected is { } chosen)
            return (this with { Overlay = a with { Detail = new ActivityDetail(chosen.Spid) } }, ActivityCommands.LoadInput(a.Client, a.Key, chosen.Spid));
        return this with { Overlay = a.Moved(key) };
    }

    // KILL takes the session id only, and only from a parsed number (ActivityClient.KillAsync): the question names who it is
    // so the number is not all there is to go by, and refuses the sessions that are Kiln's own.
    private Step AskKill(ActivityOverlay a)
    {
        if (a.Selected is not { } row) return this with { Overlay = a with { Message = "No session selected.", MessageIsError = true } };
        if (a.OwnSpids.Contains(row.Spid))
            return this with { Overlay = a with { Message = $"Session {row.Spid} is one of Kiln's own connections; Kiln will not kill it.", MessageIsError = true } };
        if (!row.Session.IsUserProcess)
            return this with { Overlay = a with { Message = $"Session {row.Spid} is a system session; only user sessions can be killed.", MessageIsError = true } };
        return this with { Overlay = a with { Confirm = new KillConfirm(row.Session) } };
    }
}
