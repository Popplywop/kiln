using System.Collections.Immutable;

using ConsoleForge.Core;

using Kiln.Buffers;
using Kiln.Connection;
using Kiln.Data.Connections;
using Kiln.Keys;
using Kiln.Session;

namespace Kiln;

// Keeping the open buffers across launches: the session (which buffers, where the cursor was, which connection and
// database) and the text that is not on disk. It is written shortly after something changes and on quitting, and read
// before the first frame. Connections are not opened for it: a restored buffer keeps where it was (ScriptBuffer.Deferred)
// and connects on its first run, as a buffer made from another does today; no password is ever written.
internal sealed partial record KilnModel
{
    /// <summary>How long after a change the session is written: changes arriving meanwhile ride along, so typing costs one write.</summary>
    public static readonly TimeSpan SessionSaveDelay = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Where the session lives; null in a model that does not keep one (tests, mostly). The store is a handle to the
    /// disk, as a <see cref="Data.Execution.SqlSession"/> is to a server.
    /// </summary>
    public SessionStore? SessionFiles { get; init; }

    /// <summary>A write of the session is waiting for <see cref="SessionSaveDelay"/> to pass.</summary>
    public bool SessionSavePending { get; init; }

    /// <summary>Whether the session is being kept: there is somewhere to put it and the setting is on.</summary>
    public bool KeepsSession => SessionFiles is not null && StoredSettings.RestoreSession;

    /// <summary>The model with the buffers of <paramref name="restored"/> open, the one it names in front.</summary>
    internal KilnModel WithRestored(RestoredSession restored)
    {
        var buffers = restored.Buffers.ToImmutableList();
        var model = this with { Buffers = buffers, NextBufferId = restored.NextBufferId, AlternateId = null };
        return model.Loaded(buffers[restored.ActiveIndex], restored.ActiveIndex).Relayout();
    }

    /// <summary>Highlighting for the restored buffers that are not in front, which only the active one gets from <see cref="Init"/>.</summary>
    private ICmd? RestoredHighlights() =>
        Cmd.Batch([.. Buffers.Where((b, i) => i != ActiveIndex && b.Editor.FullText.Length > 0).Select(b => (ICmd?)Cmd.Msg(new HighlightDueMsg(b.Editor.Version, b.Id)))]);

    // ── What to write ────────────────────────────────────────────────────────

    /// <summary>The buffers as <c>session.json</c> and the autosave directory are to hold them.</summary>
    internal SessionSnapshot SessionNow()
    {
        var all = AllBuffers;
        var entries = new List<SessionBufferSnapshot>(all.Count);
        foreach (var b in all)
        {
            var e = b.Editor;
            // Text that exists nowhere else: a buffer with no file, or changes the file does not have.
            var needsText = e.IsDirty || (e.Path is null && e.FullText.Length > 0);
            var connection = ConnectionOf(b);
            entries.Add(new SessionBufferSnapshot(new SessionBuffer
            {
                Id = b.Id,
                // Relative to where Kiln was started, which is not where the next launch will be.
                Path = e.Path is null ? null : System.IO.Path.GetFullPath(e.Path, WorkingDirectory),
                CursorRow = e.Text.CursorRow,
                CursorCol = e.Text.CursorCol,
                ScrollRow = e.ScrollRow,
                Connection = connection.Profile,
                Database = connection.Database,
            }, e.Version, needsText ? () => e.FileText : null));
        }
        return new SessionSnapshot(ActiveIndex, entries);
    }

    // The connection a buffer is on as a profile, which cannot hold a password (it has no field for one): the opener's string
    // is read into it and the password it carried is let go.
    private static (ConnectionProfile? Profile, string? Database) ConnectionOf(ScriptBuffer b)
    {
        try
        {
            if (b.Opener is { } opener)
                return (ConnectionProfile.FromConnectionString(opener.Name, opener.Target.ConnectionString).Profile, b.Info?.Database);
            if (b.Deferred is { } target)
            {
                var (profile, _) = ConnectionProfile.FromConnectionString(target.DisplayName, target.ConnectionString);
                return (profile with { Database = null }, string.IsNullOrEmpty(profile.Database) ? null : profile.Database);
            }
        }
        catch (ArgumentException)
        {
            // A connection string that does not parse is not worth losing the session over.
        }
        return (null, null);
    }

    // What decides whether the session on disk is out of date. Cheap enough to take of every message: a few ints
    // for each buffer. The cursor is left out on purpose, as it moves with every key; it is written with the next change
    // and on quitting.
    private int SessionFingerprint()
    {
        var h = new HashCode();
        h.Add(Buffers.Count);
        h.Add(ActiveIndex);
        for (var i = 0; i < Buffers.Count; i++)
        {
            var b = i == ActiveIndex ? null : Buffers[i];
            var editor = b?.Editor ?? Editor;
            h.Add(b?.Id ?? ActiveId);
            h.Add(editor.Version);
            h.Add(editor.IsDirty);
            h.Add(editor.Path);
            h.Add((b?.Opener ?? Opener)?.Key);
            h.Add((b?.Deferred ?? Deferred)?.Key);
            h.Add((b?.Info ?? Info)?.Database);
        }
        return h.ToHashCode();
    }

    /// <summary>
    /// Asks for a write of the session once <see cref="SessionSaveDelay"/> has passed, when <paramref name="after"/> differs
    /// from this model in what the session holds. Called by <c>Update</c> for every message.
    /// </summary>
    private Step SessionScheduled(Step after)
    {
        var (m, cmd) = after;
        var model = (KilnModel)m;
        if (!model.KeepsSession || model.SessionSavePending || model.Screen != Screen.Main) return after;
        if (SessionFingerprint() == model.SessionFingerprint()) return after;
        // The time is the loop's: the message that comes back says when the delay was over.
        return (model with { SessionSavePending = true }, Cmd.Batch(cmd, Cmd.Debounce("kiln/session", SessionSaveDelay, now => new SessionDueMsg(now))));
    }

    private Step? UpdateSession(IMsg msg)
    {
        switch (msg)
        {
            case SessionDueMsg:
                return KeepsSession && Screen == Screen.Main
                    ? (this with { SessionSavePending = false }, SessionCommands.Save(SessionFiles!, SessionNow()))
                    : this with { SessionSavePending = false };
            case SessionSavedMsg:
                return this;
            case SessionSaveFailedMsg failed:
                return Say("Could not save the session: " + failed.Error, error: true);
        }
        return null;
    }

    // ── The setting ──────────────────────────────────────────────────────────

    private Step ToggleRestoreSession()
    {
        var on = !StoredSettings.RestoreSession;
        var settings = StoredSettings with { RestoreSession = on };
        var next = (this with { StoredSettings = settings }).Say(on ? "Session restore on" : "Session restore off");
        // Off forgets what is kept, so turning it on again later does not bring back a session from long ago.
        var session = on ? SessionCommands.Save(SessionFiles, SessionNow()) : SessionCommands.Clear(SessionFiles);
        return (next with { SessionSavePending = false }, Cmd.Batch(session, Commands.SaveSettings(SettingsPath, settings)));
    }

    // ── Buffers that have not connected yet ──────────────────────────────────

    /// <summary>The first run of a restored buffer: it gets the connection it was on, asking for a SQL login's password first.</summary>
    private Step RunOnDeferred(ConnectionTarget target, RunRequest request)
    {
        if (target.NeedsPassword)
        {
            return (this with { Overlay = new ConnectPasswordOverlay(target, new TextInputState()) })
                .Say($"{target.DisplayName} needs a password; run again once connected.");
        }
        var opener = new SessionOpener(target.ConnectionString, target.DisplayName);
        var database = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(target.ConnectionString).InitialCatalog;
        var model = this with
        {
            Deferred = null,
            Opener = opener,
            Catalog = new Data.Catalog.CatalogClient(target.ConnectionString),
            Info = new SessionInfo(opener.Server, database, 0),
        };
        return model.ConnectThenRun(request);
    }

    /// <summary>
    /// A connection just opened for the window (the launch connection) is what the restored buffers on the same server and
    /// sign-in share, with the password it carries: they open their sessions from it on first run. Buffers on another
    /// server keep waiting.
    /// </summary>
    private ImmutableList<ScriptBuffer> WithLaunchConnection(ConnectedMsg ok)
    {
        if (ok.Opener is not { } opener) return Buffers;
        return Buffers.Select((b, i) =>
        {
            if (i == ActiveIndex || b.Opener is not null || b.Deferred is not { } wanted || wanted.Key != opener.Key) return b;
            var database = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(wanted.ConnectionString).InitialCatalog;
            return b with
            {
                Deferred = null,
                Opener = opener,
                Catalog = ok.Catalog,
                Info = new SessionInfo(ok.Info.Server, string.IsNullOrEmpty(database) ? ok.Info.Database : database, 0),
            };
        }).ToImmutableList();
    }
}
