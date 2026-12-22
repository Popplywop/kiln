using System.Threading.Channels;

using ConsoleForge.Core;

using Kiln.Connection;
using Kiln.Editor;
using Kiln.Tests.Execution;

using static Kiln.Tests.Buffers.BufferTests;

namespace Kiln.Tests.Buffers;

/// <summary>
/// Several buffers against a real server, with the loop played by <see cref="Harness"/>. Skipped without
/// <c>KILN_TEST_CONNECTION</c>.
/// </summary>
public sealed class BufferIntegrationTests
{
    /// <summary>
    /// Plays the app's loop: feeds messages to <c>Update</c>, starts the run subscriptions the model asks
    /// for (each one once, in the background), and runs the commands whose replies matter to a buffer.
    /// </summary>
    private sealed class Harness : IAsyncDisposable
    {
        private readonly Channel<IMsg> _inbox = Channel.CreateUnbounded<IMsg>();
        private readonly HashSet<string> _started = [];
        private readonly CancellationTokenSource _stop = new(TimeSpan.FromSeconds(90));

        public Harness(KilnModel model) => Model = model;

        public KilnModel Model { get; private set; }

        /// <summary>Run ids in the order their streams ended.</summary>
        public List<int> Finished { get; } = [];

        public static async Task<Harness> StartAsync(string initialText)
        {
            var connection = TestServer.ConnectionString();
            var session = await TestServer.OpenAsync();
            var model = (KilnModel.Start(new ConnectState(), EditorState.Open(null, initialText)) with
            {
                Screen = Screen.Main,
                Session = session,
                Info = new SessionInfo(session.Server, session.Database, session.Spid),
                Opener = new SessionOpener(connection),
            }).Relayout();
            return new Harness(model);
        }

        public async Task SendAsync(IMsg msg)
        {
            var (updated, cmd) = Model.Update(msg);
            Model = (KilnModel)updated;
            if (msg is RunFinishedMsg done) Finished.Add(done.RunId);
            if (cmd is not null)
            {
                var reply = await cmd();
                // Framework bookkeeping (batches, debounces) is not for a buffer; Kiln's own replies are.
                if (reply?.GetType().Namespace == "Kiln") _inbox.Writer.TryWrite(reply);
            }
            StartRuns();
        }

        public Task TypeAsync(string text) => SendAsync(new PasteMsg(text));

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

        /// <summary>Delivers what arrives until <paramref name="until"/> holds.</summary>
        public async Task PumpAsync(Func<KilnModel, bool> until)
        {
            StartRuns();
            while (!until(Model))
            {
                var msg = await _inbox.Reader.ReadAsync(_stop.Token);
                await SendAsync(msg);
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            foreach (var b in Model.AllBuffers)
                if (b.Session is { } s) await s.DisposeAsync();
        }
    }

    private static string Cell(KilnModel m, int bufferIndex) =>
        Convert.ToString(m.AllBuffers[bufferIndex].Results.Sets[0].Rows[0][0])!;

    [Fact]
    public async Task A_quick_query_in_one_buffer_finishes_while_a_slow_one_runs_in_another()
    {
        await using var app = await Harness.StartAsync("WAITFOR DELAY '00:00:03'; SELECT 'slow' AS v;");
        await app.SendAsync(new RunScriptMsg());
        var slowRun = app.Model.Run!.Id;
        var slowSpid = app.Model.Info!.Spid;

        // A second buffer, which opens a session of its own on its first run.
        await app.SendAsync(new NewBufferMsg());
        Assert.Null(app.Model.Session);
        await app.TypeAsync("SELECT 'quick' AS v;");
        await app.SendAsync(new RunScriptMsg());
        await app.PumpAsync(m => m.Run is not null);
        var quickRun = app.Model.Run!.Id;
        Assert.NotNull(app.Model.Session);
        Assert.NotEqual(slowSpid, app.Model.Info!.Spid);

        await app.PumpAsync(m => m.Run is null);
        // The quick one is done and the slow one is still going, behind it.
        Assert.Equal([quickRun], app.Finished);
        Assert.Equal("quick", Cell(app.Model, 1));
        Assert.NotNull(app.Model.AllBuffers[0].Run);
        Assert.Contains("running in another buffer", Kiln.Views.StatusBar.Left(app.Model));

        await app.PumpAsync(m => m.AllBuffers[0].Run is null);
        Assert.Equal([quickRun, slowRun], app.Finished);
        Assert.Equal("slow", Cell(app.Model, 0));
        // Each buffer kept its own results.
        Assert.Single(app.Model.AllBuffers[0].Results.Sets);
        Assert.Single(app.Model.AllBuffers[1].Results.Sets);
        Assert.Empty(app.Model.Subscriptions());
    }

    [Fact]
    public async Task Rows_of_a_run_keep_streaming_into_its_buffer_while_another_is_in_front()
    {
        await using var app = await Harness.StartAsync("SELECT TOP 5000 a.object_id FROM sys.all_objects a CROSS JOIN sys.all_columns b;");
        await app.SendAsync(new RunScriptMsg());
        await app.SendAsync(new NewBufferMsg());
        await app.PumpAsync(m => m.AllBuffers[0].Run is null);

        Assert.Equal(1, app.Model.ActiveIndex);
        Assert.Empty(app.Model.Results.Sets);
        Assert.Equal(5000, app.Model.AllBuffers[0].Results.Sets[0].Rows.Count);
        Assert.Equal(5000, app.Model.AllBuffers[0].Last!.Rows);
    }

    [Fact]
    public async Task USE_in_one_buffer_does_not_change_the_database_of_another()
    {
        await using var app = await Harness.StartAsync("SELECT DB_NAME() AS db;");
        var home = app.Model.Info!.Database;

        // The second buffer is opened before the first moves.
        await app.SendAsync(new NewBufferMsg());
        await app.SendAsync(new SwitchBufferMsg(0));
        await app.TypeAsync("USE tempdb; SELECT DB_NAME() AS db;");
        await app.SendAsync(new RunScriptMsg());
        await app.PumpAsync(m => m.Run is null);
        Assert.Equal("tempdb", Cell(app.Model, 0));
        Assert.Equal("tempdb", app.Model.Info!.Database);
        Assert.Contains("tempdb", Kiln.Views.StatusBar.Left(app.Model));

        await app.SendAsync(new SwitchBufferMsg(1));
        await app.TypeAsync("SELECT DB_NAME() AS db;");
        await app.SendAsync(new RunScriptMsg());
        await app.PumpAsync(m => m.Run is not null);
        await app.PumpAsync(m => m.Run is null);
        Assert.Equal(home, Cell(app.Model, 1));
        Assert.Equal(home, app.Model.Info!.Database);
        Assert.Contains(home, Kiln.Views.StatusBar.Left(app.Model));
        Assert.DoesNotContain("tempdb", Kiln.Views.StatusBar.Left(app.Model));

        // And the first one is still in tempdb for its next run.
        await app.SendAsync(new SwitchBufferMsg(0));
        Assert.Equal("tempdb", app.Model.Info!.Database);
        Assert.Equal("tempdb", app.Model.Session!.Database);
    }

    [Fact]
    public async Task A_new_buffer_opens_in_the_database_the_current_one_is_in()
    {
        await using var app = await Harness.StartAsync("USE tempdb;");
        await app.SendAsync(new RunScriptMsg());
        await app.PumpAsync(m => m.Run is null);

        await app.SendAsync(new NewBufferMsg());
        Assert.Equal("tempdb", app.Model.Info!.Database);
        await app.TypeAsync("SELECT DB_NAME() AS db;");
        await app.SendAsync(new RunScriptMsg());
        await app.PumpAsync(m => m.Run is not null);
        await app.PumpAsync(m => m.Run is null);
        Assert.Equal("tempdb", Cell(app.Model, 1));
    }

    [Fact]
    public async Task Cancel_stops_the_buffer_in_front_and_the_one_behind_runs_on()
    {
        await using var app = await Harness.StartAsync("WAITFOR DELAY '00:00:02'; SELECT 'finished' AS v;");
        await app.SendAsync(new RunScriptMsg());
        await app.SendAsync(new NewBufferMsg());
        await app.TypeAsync("WAITFOR DELAY '00:00:30'; SELECT 'never' AS v;");
        await app.SendAsync(new RunScriptMsg());
        // Cancel once the query is under way on the server, as a user would.
        await app.PumpAsync(m => m.Run?.Started is not null);
        await Task.Delay(500, TestContext.Current.CancellationToken);

        await app.SendAsync(new CancelRunMsg());
        await app.PumpAsync(m => m.Run is null);
        Assert.True(app.Model.Last!.Cancelled);
        Assert.Empty(app.Model.Results.Sets);
        Assert.NotNull(app.Model.AllBuffers[0].Run);

        await app.PumpAsync(m => m.AllBuffers[0].Run is null);
        Assert.False(app.Model.AllBuffers[0].Last!.Cancelled);
        Assert.Equal("finished", Cell(app.Model, 0));
    }

    [Fact]
    public async Task Closing_a_running_buffer_cancels_its_query_and_closes_its_session()
    {
        await using var app = await Harness.StartAsync("");
        await app.SendAsync(new NewBufferMsg());
        await app.TypeAsync("WAITFOR DELAY '00:00:30'; SELECT 1;");
        await app.SendAsync(new RunScriptMsg());
        await app.PumpAsync(m => m.Run is not null);
        var session = app.Model.Session!;
        var run = app.Model.Run!.Id;

        await app.SendAsync(new CloseBufferMsg());
        await app.SendAsync(new KeyMsg(ConsoleKey.Y, 'y', false, false, false));   // cancel the query
        await app.SendAsync(new KeyMsg(ConsoleKey.D, 'd', false, false, false));   // discard the text
        Assert.Single(app.Model.Buffers);
        Assert.Empty(app.Model.Subscriptions());

        // The close command ran in SendAsync; the connection goes away once the cancelled query lets go.
        for (var i = 0; i < 100 && session.IsOpen; i++) await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.False(session.IsOpen);
        Assert.DoesNotContain(run, app.Finished);
    }

    [Fact]
    public async Task Quitting_closes_every_buffers_session()
    {
        await using var app = await Harness.StartAsync("");
        var first = app.Model.Session!;
        await app.SendAsync(new NewBufferMsg());
        await app.TypeAsync("SELECT 1;");
        await app.SendAsync(new RunScriptMsg());
        await app.PumpAsync(m => m.Run is not null);
        await app.PumpAsync(m => m.Run is null);
        var second = app.Model.Session!;

        var (asked, _) = app.Model.Update(new QuitRequestedMsg());
        var (_, cmd) = asked.Update(new KeyMsg(ConsoleKey.D, 'd', false, false, false));   // discard the typed text
        Assert.IsType<QuitMsg>(await cmd!());
        Assert.False(first.IsOpen);
        Assert.False(second.IsOpen);
    }
}
