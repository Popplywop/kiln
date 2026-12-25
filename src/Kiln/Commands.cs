using System.Text;

using ConsoleForge.Core;

using Kiln.Connection;
using Kiln.Data.Execution;

namespace Kiln;

/// <summary>The commands that touch the world: the network and the disk. Update builds them; the loop runs them.</summary>
internal static class Commands
{
    /// <summary>Opens a session; replies with <see cref="ConnectedMsg"/> or <see cref="ConnectFailedMsg"/>.</summary>
    public static ICmd Connect(ConnectionTarget target, int attempt) => Cmd.Run(async ct =>
    {
        try
        {
            var session = await SqlSession.OpenAsync(target.ConnectionString, ct).ConfigureAwait(false);
            return new ConnectedMsg(attempt, session, new SessionInfo(session.Server, session.Database, session.Spid), new Data.Catalog.CatalogClient(target.ConnectionString), new Connection.SessionOpener(target.ConnectionString, target.DisplayName, target.Environment));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new ConnectFailedMsg(attempt, e.Message);
        }
    });

    /// <summary>Closes a session nobody wants any more (a reply to an abandoned attempt).</summary>
    public static ICmd Discard(SqlSession session) => Cmd.Run(async _ =>
    {
        await session.DisposeAsync().ConfigureAwait(false);
        return new RedrawMsg();
    });

    /// <summary>Where a save can turn out to be of the settings file: its path, what writes it, the last of Kiln's own changes that are in the text, and those only just put in it.</summary>
    internal sealed record SettingsTarget(string Path, Settings.SettingsWriter Writer, int UpTo, IReadOnlyList<string> Kept);

    /// <summary>
    /// Writes <paramref name="text"/> to <paramref name="path"/>; replies with <see cref="SavedMsg"/> or <see cref="SaveFailedMsg"/>
    /// for buffer <paramref name="bufferId"/>. Unless <paramref name="existing"/> says to replace it, a file that is there is
    /// left alone, and the reply is <see cref="SaveExistsMsg"/>. A path that leads to the file of <paramref name="settings"/> is
    /// written by its writer, and the reply says so.
    /// </summary>
    public static ICmd Save(string path, string text, int version, int bufferId = 0, ExistingFile existing = ExistingFile.Replace, SettingsTarget? settings = null) => Cmd.Run(async ct =>
    {
        try
        {
            var full = Path.GetFullPath(path);
            if (existing != ExistingFile.Replace && File.Exists(full)) return new SaveExistsMsg(full, bufferId, Ask: existing == ExistingFile.Ask);
            if (settings is not null && Settings.SettingsDisk.Same(full, settings.Path))
            {
                var written = await Task.Run(() => settings.Writer.Save(settings.Path, text, settings.UpTo, bufferId, version), ct).ConfigureAwait(false);
                return new SavedMsg(full, written.Version, bufferId, new SettingsEditedMsg(written, settings.Kept));
            }
            // No BOM: a UTF-8 file written by Kiln is the same bytes any other editor writes.
            await File.WriteAllTextAsync(full, text, new UTF8Encoding(false), ct).ConfigureAwait(false);
            return new SavedMsg(full, version, bufferId);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new SaveFailedMsg(e.Message, bufferId);
        }
    });

    /// <summary>
    /// Writes the saved connections to <paramref name="path"/>. Takes profiles, which have no password
    /// field, so there is nothing secret to leak into the file from here; replies with
    /// <see cref="ProfilesSavedMsg"/> or <see cref="ProfilesSaveFailedMsg"/>.
    /// </summary>
    public static ICmd SaveProfiles(string path, IReadOnlyList<Data.Connections.ConnectionProfile> profiles) => Cmd.Run(ct =>
        Task.Run(() =>
        {
            try
            {
                new Data.Connections.ProfileStore(path).Save(profiles);
                return (IMsg)new ProfilesSavedMsg();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return new ProfilesSaveFailedMsg(e.Message);
            }
        }, ct));

    /// <summary>
    /// Makes <paramref name="changes"/> in the settings file at <paramref name="path"/>, which starts from <paramref name="missing"/> when
    /// it is gone; replies with <see cref="SettingsSavedMsg"/> or <see cref="SettingsSaveFailedMsg"/>.
    /// </summary>
    public static ICmd SaveSettings(string path, Settings.SettingsWriter writer, IReadOnlyList<Settings.SettingChange> changes, Func<string> missing) => Cmd.Run(ct =>
        Task.Run(() =>
        {
            try
            {
                return writer.Write(path, changes, missing, out var fault) is { } file
                    ? (IMsg)new SettingsSavedMsg(file)
                    : new SettingsSaveFailedMsg($"{Path.GetFileName(path)} has an error on line {fault?.Line}.");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException)
            {
                return new SettingsSaveFailedMsg(e.Message);
            }
        }, ct));

    /// <summary>Reads the settings file, making it first, with <paramref name="missing"/> in it, when there is none; replies with <see cref="SettingsOpenedMsg"/> or <see cref="SettingsOpenFailedMsg"/>.</summary>
    public static ICmd OpenSettings(string path, Settings.SettingsWriter writer, Func<string> missing) => Cmd.Run(ct =>
        Task.Run(() =>
        {
            try
            {
                var created = writer.Create(path, missing());
                return Files.FileLoader.Read(path) switch
                {
                    ({ } text, _) => (IMsg)new SettingsOpenedMsg(path, text, created),
                    (_, var error) => new SettingsOpenFailedMsg(error ?? "Cannot read " + path),
                };
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return new SettingsOpenFailedMsg(e.Message);
            }
        }, ct));

    /// <summary>Lists <paramref name="directory"/>; replies with <see cref="DirectoryListedMsg"/>.</summary>
    public static ICmd ListDirectory(string directory) => Cmd.Run(ct =>
        Task.Run(() =>
        {
            var (entries, error) = Files.FileLoader.List(directory);
            return (IMsg)new DirectoryListedMsg(directory, entries, error);
        }, ct));

    /// <summary>Reads <paramref name="path"/>; replies with <see cref="FileReadMsg"/> or <see cref="FileReadFailedMsg"/>.</summary>
    public static ICmd ReadFile(string path) => Cmd.Run(ct =>
        Task.Run(() => Files.FileLoader.Read(path) switch
        {
            ({ } text, _) => (IMsg)new FileReadMsg(path, text),
            (_, var error) => new FileReadFailedMsg(path, error ?? "Cannot read " + path),
        }, ct));

    /// <summary>Reads the children of <paramref name="node"/>; replies with <see cref="ExplorerLoadedMsg"/> or <see cref="ExplorerLoadFailedMsg"/>.</summary>
    public static ICmd LoadExplorer(Data.Catalog.CatalogClient catalog, Explorer.ExplorerNodeInfo node) => Cmd.Run(async ct =>
    {
        try
        {
            return new ExplorerLoadedMsg(node.Id, await Explorer.ExplorerLoader.LoadAsync(catalog, node, ct).ConfigureAwait(false));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new ExplorerLoadFailedMsg(node.Id, e.Message);
        }
    });

    /// <summary>Reads the definition of <paramref name="node"/>; replies with <see cref="ScriptReadyMsg"/> or <see cref="ScriptFailedMsg"/>.</summary>
    public static ICmd ReadDefinition(Data.Catalog.CatalogClient catalog, Explorer.ExplorerNodeInfo node) => Cmd.Run(async ct =>
    {
        try
        {
            return new ScriptReadyMsg(node, node.Kind == Explorer.ExplorerKind.Trigger
                ? await catalog.TriggerScriptAsync(node.Database, node.ObjectId, ct).ConfigureAwait(false)
                : await catalog.ScriptAsync(node.Database!, node.ObjectId, ct).ConfigureAwait(false));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new ScriptFailedMsg(e.Message);
        }
    });

    /// <summary>Switches the session's database; replies with <see cref="DatabaseChangedMsg"/> or <see cref="UseFailedMsg"/>.</summary>
    public static ICmd UseDatabase(SqlSession session, string database, int bufferId = 0) => Cmd.Run(async ct =>
    {
        try
        {
            await session.ChangeDatabaseAsync(database, ct).ConfigureAwait(false);
            return new DatabaseChangedMsg(session.Database, bufferId);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new UseFailedMsg(e.Message, bufferId);
        }
    });

    /// <summary>
    /// Writes a plan's XML to <c>name.sqlplan</c> in <paramref name="directory"/>, or <c>name-2.sqlplan</c> and so on when
    /// that exists: a plan is not worth overwriting a file for. Replies with <see cref="PlanSavedMsg"/> or <see cref="PlanSaveFailedMsg"/>.
    /// </summary>
    public static ICmd SavePlan(string directory, string name, string xml, int bufferId = 0) => Cmd.Run(async ct =>
    {
        try
        {
            var path = Path.Combine(directory, name + ".sqlplan");
            for (var n = 2; File.Exists(path); n++) path = Path.Combine(directory, $"{name}-{n}.sqlplan");
            await File.WriteAllTextAsync(path, xml, new UTF8Encoding(false), ct).ConfigureAwait(false);
            return new PlanSavedMsg(path, bufferId);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new PlanSaveFailedMsg(e.Message, bufferId);
        }
    });

    /// <summary>Asks a running query to stop; the run's own event stream reports that it did.</summary>
    public static ICmd CancelRun(Running.RunHandle handle) => Cmd.Run(_ =>
    {
        handle.Cancel();
        return Task.FromResult<IMsg>(new RedrawMsg());
    });

    /// <summary>Opens the session of buffer <paramref name="bufferId"/> in <paramref name="database"/>; replies with <see cref="BufferConnectedMsg"/> or <see cref="BufferConnectFailedMsg"/>.</summary>
    public static ICmd OpenBufferSession(Connection.SessionOpener opener, int bufferId, string? database) => Cmd.Run(async ct =>
    {
        try
        {
            var session = await opener.OpenAsync(database, ct).ConfigureAwait(false);
            return new BufferConnectedMsg(bufferId, session, new SessionInfo(session.Server, session.Database, session.Spid));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new BufferConnectFailedMsg(bufferId, e.Message);
        }
    });

    /// <summary>
    /// Opens a session to <paramref name="target"/> for buffer <paramref name="bufferId"/>, with the opener and
    /// catalog client that go with it; replies with <see cref="BufferSwitchedMsg"/> or <see cref="BufferSwitchFailedMsg"/>.
    /// The buffer's old session is left alone until the reply arrives.
    /// </summary>
    public static ICmd SwitchConnection(ConnectionTarget target, int bufferId, int token) => Cmd.Run(async ct =>
    {
        try
        {
            var session = await SqlSession.OpenAsync(target.ConnectionString, ct).ConfigureAwait(false);
            return new BufferSwitchedMsg(bufferId, token, session, new SessionInfo(session.Server, session.Database, session.Spid),
                new Connection.SessionOpener(target.ConnectionString, target.DisplayName, target.Environment), new Data.Catalog.CatalogClient(target.ConnectionString));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new BufferSwitchFailedMsg(bufferId, token, e.Message);
        }
    });

    /// <summary>
    /// Cancels the run of a buffer being closed and closes its session, giving a cancelled query a moment to
    /// let go of it first.
    /// </summary>
    public static ICmd CloseSession(SqlSession? session, Running.RunHandle? run) => Cmd.Run(async _ =>
    {
        run?.Cancel();
        await DisposeBriefly(session).ConfigureAwait(false);
        return new RedrawMsg();
    });

    /// <summary>
    /// Stops every buffer's run, closes their sessions (briefly: a server that does not answer must not keep
    /// the terminal), then quits.
    /// </summary>
    public static ICmd Shutdown(IEnumerable<Buffers.ScriptBuffer> buffers, Session.SessionStore? session = null, Session.SessionSnapshot? snapshot = null) => Cmd.Run(async _ =>
    {
        // First, and where a failure is only a missed restore: the terminal must not stay because the disk is full.
        if (session is not null && snapshot is not null)
        {
            try { session.Save(snapshot); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { }
        }
        var all = buffers.ToList();
        foreach (var b in all) b.Run?.Handle.Cancel();
        await Task.WhenAll(all.Select(b => DisposeBriefly(b.Session))).ConfigureAwait(false);
        return new QuitMsg();
    });

    private static async Task DisposeBriefly(SqlSession? session)
    {
        if (session is null) return;
        try
        {
            var wait = System.Diagnostics.Stopwatch.StartNew();
            while (session.IsRunning && wait.ElapsedMilliseconds < 1000) await Task.Delay(25).ConfigureAwait(false);
            await session.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Closing was what was asked; a connection that will not close is the OS's to reap.
        }
    }
}
