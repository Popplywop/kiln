using System.Threading.Channels;

using ConsoleForge.Core;

using Kiln.Connection;
using Kiln.Data.Catalog;
using Kiln.Editor;
using Kiln.Explorer;
using Kiln.Tests.Execution;

using Microsoft.Data.SqlClient;

using static Kiln.Tests.Buffers.BufferTests;

namespace Kiln.Tests.Connections;

/// <summary>
/// Two buffers on two "servers" that are one local server under two names (<c>localhost</c> and <c>127.0.0.1</c>, which
/// SSMS also lists as two). Skipped without <c>KILN_TEST_CONNECTION</c> and AdventureWorks2022.
/// </summary>
public sealed class ChangeConnectionIntegrationTests
{
    /// <summary>The app's loop, played in the test: messages in, subscriptions started, replies of Kiln's own commands fed back.</summary>
    private sealed class Harness(KilnModel model) : IAsyncDisposable
    {
        private readonly Channel<IMsg> _inbox = Channel.CreateUnbounded<IMsg>();
        private readonly HashSet<string> _started = [];
        private readonly CancellationTokenSource _stop = new(TimeSpan.FromSeconds(90));

        public KilnModel Model { get; private set; } = model;

        public async Task SendAsync(IMsg msg)
        {
            var (updated, cmd) = Model.Update(msg);
            Model = (KilnModel)updated;
            if (cmd is not null) await RunAsync(cmd);
            StartRuns();
        }

        // A batch is the framework's own message holding more commands, which the loop would run; Kiln's replies go back to the model.
        private async Task RunAsync(ICmd cmd)
        {
            var reply = await cmd();
            if (reply?.GetType().GetProperty("Cmds")?.GetValue(reply) is IEnumerable<ICmd> inner)
                foreach (var c in inner) await RunAsync(c);
            else if (reply?.GetType().Namespace == "Kiln")
                _inbox.Writer.TryWrite(reply);
        }

        private void StartRuns()
        {
            foreach (var (key, sub) in Model.Subscriptions())
            {
                if (!key.StartsWith("kiln/run/", StringComparison.Ordinal) || !_started.Add(key)) continue;
                _ = Task.Run(async () =>
                {
                    await foreach (var msg in sub(_stop.Token)) _inbox.Writer.TryWrite(msg);
                }, _stop.Token);
            }
        }

        public async Task PumpAsync(Func<KilnModel, bool> until)
        {
            StartRuns();
            while (!until(Model)) await SendAsync(await _inbox.Reader.ReadAsync(_stop.Token));
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            foreach (var b in Model.AllBuffers)
                if (b.Session is { } s) await s.DisposeAsync();
        }
    }

    /// <summary>The same server under its other name, in AdventureWorks2022, or a skipped test when the name is not one that has a twin.</summary>
    private static string TwinOf(string connectionString)
    {
        var b = new SqlConnectionStringBuilder(connectionString);
        var host = b.DataSource;
        b.DataSource = host.StartsWith("localhost", StringComparison.OrdinalIgnoreCase) ? "127.0.0.1" + host["localhost".Length..]
            : host.StartsWith("127.0.0.1", StringComparison.Ordinal) ? "localhost" + host["127.0.0.1".Length..]
            : "";
        Assert.SkipWhen(b.DataSource.Length == 0, "KILN_TEST_CONNECTION does not name localhost or 127.0.0.1, so there is no second name for the server.");
        b.InitialCatalog = "AdventureWorks2022";
        return b.ConnectionString;
    }

    private static string Cell(KilnModel m, int buffer) => Convert.ToString(m.AllBuffers[buffer].Results.Sets[0].Rows[0][0])!;

    [Fact]
    public async Task A_buffer_pointed_at_the_other_name_runs_there_while_the_first_stays_on_its_own()
    {
        await TestServer.SkipUnlessAdventureWorksAsync();
        var first = TestServer.ConnectionString();
        var second = TwinOf(first);

        var session = await TestServer.OpenAsync();
        var start = (KilnModel.Start(new ConnectState(), EditorState.Open(null, "SELECT DB_NAME();")) with
        {
            Screen = Screen.Main,
            Session = session,
            Info = new SessionInfo(session.Server, session.Database, session.Spid),
            Opener = new SessionOpener(first, "first"),
            Catalog = new CatalogClient(first),
            Width = 140,
            Height = 40,
        }).Relayout();
        (start, _) = start.StartedExplorer();
        await using var app = new Harness(start);
        var firstSpid = session.Spid;
        var firstDatabase = session.Database;

        // Buffer 2 joins the first server with the same credential, runs there on a session of its own, then is pointed at the other name.
        await app.SendAsync(new NewBufferMsg());
        await app.SendAsync(new PasteMsg("SELECT DB_NAME();"));
        await app.SendAsync(new RunScriptMsg());
        await app.PumpAsync(m => m.Run is null && m.Last is not null);
        var innerSession = app.Model.Session!;
        Assert.NotEqual(firstSpid, innerSession.Spid);
        Assert.Single(app.Model.Explorer.Servers);

        await app.SendAsync(new ConnectBufferMsg(new ConnectionTarget("twin", second)));
        Assert.NotNull(app.Model.Switching);
        await app.PumpAsync(m => m.Switching is null);

        Assert.Equal("Connected to twin", app.Model.Notice);
        Assert.NotSame(innerSession, app.Model.Session);
        Assert.True(innerSession.IsDisposed);
        Assert.Equal("AdventureWorks2022", app.Model.Session!.Database);
        Assert.Equal("AdventureWorks2022", app.Model.Info!.Database);
        Assert.NotEqual(app.Model.AllBuffers[0].Opener!.Key, app.Model.Opener!.Key);
        // What the buffer produced before the change stays.
        Assert.Equal(firstDatabase, Cell(app.Model, 1));

        // The new connection runs a query of its own.
        await app.SendAsync(new SelectAllMsg());
        await app.SendAsync(new PasteMsg("SELECT DB_NAME();"));
        await app.SendAsync(new RunScriptMsg());
        await app.PumpAsync(m => m.Run is null);
        Assert.Equal("AdventureWorks2022", Cell(app.Model, 1));

        // The first buffer is as it was: the same live session on the first name.
        Assert.Same(session, app.Model.AllBuffers[0].Session);
        Assert.False(session.IsDisposed);
        Assert.Equal(firstSpid, session.Spid);
        await app.SendAsync(new SwitchBufferMsg(0));
        await app.SendAsync(new RunScriptMsg());
        await app.PumpAsync(m => m.Run is null);
        Assert.Equal(firstDatabase, Cell(app.Model, 0));

        // The explorer has a root for each name and reads each one's databases from its own server.
        Assert.Equal(2, app.Model.Explorer.Servers.Count);
        foreach (var (key, _) in app.Model.Explorer.Servers)
        {
            var folder = app.Model.Explorer.Infos.Values.Single(i => i.Kind == ExplorerKind.Databases && i.ServerKey == key);
            var children = await ExplorerLoader.LoadAsync(app.Model.CatalogFor(key)!, folder, TestContext.Current.CancellationToken);
            await app.SendAsync(new ExplorerLoadedMsg(folder.Id, children));
        }
        var adventureWorks = app.Model.Explorer.Infos.Values.Where(i => i.Kind == ExplorerKind.Database && i.Name == "AdventureWorks2022").ToList();
        Assert.Equal(2, adventureWorks.Select(i => i.ServerKey).Distinct().Count());
    }

    [Fact]
    public async Task A_wrong_password_leaves_the_buffer_on_its_connection()
    {
        var first = TestServer.ConnectionString();
        var wrong = new SqlConnectionStringBuilder(first) { Password = "definitely-not-the-password", ConnectTimeout = 10 };
        Assert.SkipWhen(wrong.IntegratedSecurity, "The test connection is integrated, which has no password to get wrong.");

        var session = await TestServer.OpenAsync();
        var start = (KilnModel.Start(new ConnectState(), EditorState.Open(null, "SELECT 1;")) with
        {
            Screen = Screen.Main,
            Session = session,
            Info = new SessionInfo(session.Server, session.Database, session.Spid),
            Opener = new SessionOpener(first, "first"),
        }).Relayout();
        await using var app = new Harness(start);

        await app.SendAsync(new ConnectBufferMsg(new ConnectionTarget("bad", wrong.ConnectionString)));
        await app.PumpAsync(m => m.Switching is null);

        Assert.True(app.Model.NoticeIsError);
        Assert.StartsWith("Could not connect to bad: ", app.Model.Notice, StringComparison.Ordinal);
        Assert.DoesNotContain("definitely-not-the-password", app.Model.Notice, StringComparison.Ordinal);
        Assert.Same(session, app.Model.Session);
        Assert.False(session.IsDisposed);
        Assert.Equal("first", app.Model.Opener!.Name);
    }
}
