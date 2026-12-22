using System.Globalization;

using ConsoleForge.Core;

using Kiln.Data.Connections;
using Kiln.Running;

namespace Kiln;

// How long a run may take and how many rows of each result set it keeps. Three places say, nearest first: the buffer
// (`:set timeout=30`, `:set maxrows=1000`, or the palette), the saved connection the buffer is on (`queryTimeoutSeconds` and
// `maxRows` in connections.json), and settings.json. Each of the two is settled on its own, when a run starts, and
// stays with the run: changing a limit does not reach a query already going.
internal sealed partial record KilnModel
{
    /// <summary>Where a limit's value came from, for saying so.</summary>
    internal enum LimitSource
    {
        /// <summary>The default: no limit.</summary>
        Default,

        /// <summary><c>settings.json</c>.</summary>
        Settings,

        /// <summary>The saved connection the buffer is on.</summary>
        Connection,

        /// <summary><c>:set</c> or the palette, for this buffer.</summary>
        Buffer,
    }

    /// <summary>The saved connection the active buffer is on, if it was opened from one.</summary>
    internal ConnectionProfile? ProfileInUse
    {
        get
        {
            var name = Opener?.Name ?? Deferred?.DisplayName;
            return name is null ? null : Connect.Profiles.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>The timeout that applies to the active buffer's next run, in seconds (0 for none), and whose it is.</summary>
    internal (int Seconds, LimitSource Source) EffectiveTimeout() =>
        Editor.Limits?.TimeoutSeconds is { } own ? (own, LimitSource.Buffer)
        : ProfileInUse?.QueryTimeoutSeconds is { } saved ? (Math.Max(0, saved), LimitSource.Connection)
        : StoredSettings.QueryTimeoutSeconds > 0 ? (StoredSettings.QueryTimeoutSeconds, LimitSource.Settings)
        : (0, LimitSource.Default);

    /// <summary>The most rows kept per result set for the active buffer's next run (0 for no limit), and whose it is.</summary>
    internal (long Rows, LimitSource Source) EffectiveMaxRows() =>
        Editor.Limits?.MaxRows is { } own ? (own, LimitSource.Buffer)
        : ProfileInUse?.MaxRows is { } saved ? (Math.Max(0, saved), LimitSource.Connection)
        : StoredSettings.MaxRows > 0 ? (StoredSettings.MaxRows, LimitSource.Settings)
        : (0, LimitSource.Default);

    private Step? UpdateLimits(IMsg msg)
    {
        switch (msg)
        {
            case PromptTimeoutMsg:
                return PromptLimit(RunLimit.Timeout);
            case PromptMaxRowsMsg:
                return PromptLimit(RunLimit.MaxRows);
        }
        return null;
    }

    private Step PromptLimit(RunLimit limit)
    {
        var current = limit == RunLimit.Timeout ? EffectiveTimeout().Seconds : (int)Math.Min(int.MaxValue, EffectiveMaxRows().Rows);
        return this with { Overlay = new LimitOverlay(limit, new TextInputState(current.ToString(CultureInfo.InvariantCulture)).SelectAll()) };
    }

    private Step UpdateLimitPrompt(LimitOverlay o, IMsg msg)
    {
        switch (msg)
        {
            case KeyMsg { Key: ConsoleKey.Escape }:
                return this with { Overlay = null };
            case KeyMsg { Key: ConsoleKey.Enter }:
                {
                    var typed = o.Value.Value.Trim();
                    // Empty gives the buffer back to the connection's and the settings' value.
                    if (typed.Length == 0) return (this with { Overlay = null }).ResetLimit(o.Limit);
                    if (!TryLimit(typed, out var value)) return this with { Overlay = o with { Error = "A whole number, 0 or more (0 for no limit)." } };
                    return (this with { Overlay = null }).ApplyLimit(o.Limit, value);
                }
            case KeyMsg k:
                return this with { Overlay = o with { Value = o.Value.HandleKey(k), Error = null } };
            case PasteMsg p:
                return this with { Overlay = o with { Value = o.Value.Insert(p.Text.ReplaceLineEndings("")), Error = null } };
        }
        return this;
    }

    private static bool TryLimit(string text, out long value) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value <= int.MaxValue;

    /// <summary>
    /// <c>:set timeout=30</c>, <c>:set maxrows=1000</c>, and with <c>?</c> or nothing after the name the value in force; <c>&amp;</c>
    /// puts the buffer back on the connection's and the settings' value (Vim's <c>:set opt&amp;</c>). Null when the option is not one of these.
    /// </summary>
    private Step? SetLimitOption(string option)
    {
        var at = option.IndexOfAny(['=', '?', '&']);
        var name = (at < 0 ? option : option[..at]).ToLowerInvariant();
        var limit = name switch
        {
            "timeout" or "querytimeout" or "tmo" => (RunLimit?)RunLimit.Timeout,
            "maxrows" or "maxrow" => RunLimit.MaxRows,
            _ => null,
        };
        if (limit is not { } which) return null;

        var op = at < 0 ? '?' : option[at];
        var rest = at < 0 ? "" : option[(at + 1)..].Trim();
        if (op == '?' || (op == '&' && rest.Length > 0)) return Say(DescribeLimit(which));
        if (op == '&') return ResetLimit(which);
        if (!TryLimit(rest, out var value)) return Say($"{name}= takes a whole number, 0 or more (0 for no limit): {(rest.Length == 0 ? "nothing given" : rest)}", error: true);
        return ApplyLimit(which, value);
    }

    private string DescribeLimit(RunLimit limit)
    {
        string Where(LimitSource s) => s switch
        {
            LimitSource.Buffer => "this buffer",
            LimitSource.Connection => $"connection {ProfileInUse?.Name}",
            LimitSource.Settings => "settings.json",
            _ => "default",
        };
        if (limit == RunLimit.Timeout)
        {
            var (seconds, source) = EffectiveTimeout();
            return $"timeout={(seconds == 0 ? "0 (none)" : seconds + " s")} ({Where(source)})";
        }
        var (rows, from) = EffectiveMaxRows();
        return $"maxrows={(rows == 0 ? "0 (no limit)" : rows.ToString("N0", CultureInfo.InvariantCulture))} ({Where(from)})";
    }

    private Step ApplyLimit(RunLimit limit, long value)
    {
        var current = Editor.Limits ?? new RunLimits();
        var next = limit == RunLimit.Timeout ? current with { TimeoutSeconds = (int)value } : current with { MaxRows = value };
        var model = this with { Editor = Editor with { Limits = next } };
        // The run in flight keeps what it started with; say so rather than let it look ignored.
        var note = model.DescribeLimit(limit) + (Run is not null ? "; applies from the next run" : "");
        return model.Say(note);
    }

    private Step ResetLimit(RunLimit limit)
    {
        var current = Editor.Limits ?? new RunLimits();
        var next = limit == RunLimit.Timeout ? current with { TimeoutSeconds = null } : current with { MaxRows = null };
        var model = this with { Editor = Editor with { Limits = next.IsEmpty ? null : next } };
        return model.Say(model.DescribeLimit(limit));
    }
}
