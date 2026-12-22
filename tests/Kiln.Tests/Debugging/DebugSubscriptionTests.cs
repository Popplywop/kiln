using System.Runtime.CompilerServices;

using ConsoleForge.Core;

using Kiln.Data.Debugging;
using Kiln.Data.Execution;
using Kiln.Debugging;
using Kiln.Editor;
using Kiln.Results;
using Kiln.Running;

using static Kiln.Tests.Buffers.BufferTests;
using static Kiln.Tests.Connections.ChangeConnectionTests;

namespace Kiln.Tests.Debugging;

/// <summary>A debug step always reports back, however the executor fails, so the session never waits for ever.</summary>
public class DebugSubscriptionTests
{
    // An executor whose statement fails with an exception QueryRunner did not turn into a message: a dropped
    // connection, a disposed session.
    private sealed class Throwing(Exception error, bool afterAnEvent = false) : IDebugExecutor
    {
        public async IAsyncEnumerable<DebugEvent> RunAsync(DebugRequest request, int resultSetBase, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            if (afterAnEvent) yield return new DebugQueryEvent(new InfoMessage { BatchIndex = 0, Message = "before" });
            throw error;
        }

        public Task<WatchValue> WatchAsync(string expression, DebugRequest request, CancellationToken cancellationToken = default) =>
            Task.FromException<WatchValue>(error);
    }

    public static TheoryData<Exception> Failures() =>
    [
        new IOException("Unable to read data from the transport connection."),
        new ObjectDisposedException("SqlSession"),
        new InvalidOperationException("A query is already running on this session."),
        new NullReferenceException("boom"),
    ];

    private static async Task<List<IMsg>> Drain(IDebugExecutor executor, DebugWork work, int runId, CancellationToken ct)
    {
        var messages = new List<IMsg>();
        using var handle = new RunHandle();
        // Bounded, so a regression fails the test instead of hanging it.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        await foreach (var msg in DebugSubscription.Stream(executor, work, runId, handle, timeout.Token)) messages.Add(msg);
        return messages;
    }

    private static KilnModel Debugging()
    {
        var m = WithSession(out _) with { Editor = EditorState.Open(null, "DECLARE @i int = 1;\nSELECT @i;"), Width = 120, Height = 30 };
        m = Send(Send(m, Key(ConsoleKey.F5, null, alt: true)), Key(ConsoleKey.F10));
        Assert.IsType<DebugStepWork>(m.Run!.Debug);
        return m;
    }

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task A_step_whose_executor_throws_ends_in_a_done_message_with_the_error(Exception error)
    {
        var m = Debugging();
        var messages = await Drain(new Throwing(error), m.Run!.Debug!, m.Run.Id, TestContext.Current.CancellationToken);

        var done = Assert.IsType<DebugStepDoneMsg>(messages[^1]);
        Assert.Equal(m.Run.Id, done.RunId);
        Assert.Contains(error.Message, done.Outcome.Error!.Message, StringComparison.Ordinal);
        var shown = Assert.Single(messages.OfType<QueryEventMsg>().Select(q => q.Event).OfType<QueryError>());
        Assert.Contains(error.Message, shown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_model_pauses_on_the_statement_with_the_error_in_the_messages()
    {
        var m = Debugging();
        var messages = await Drain(new Throwing(new IOException("connection reset"), afterAnEvent: true), m.Run!.Debug!, m.Run.Id, TestContext.Current.CancellationToken);
        foreach (var msg in messages) m = Send(m, msg);

        Assert.Null(m.Run);
        Assert.True(m.Debugging);
        var state = m.Debugger.Session!.State;
        Assert.Equal(DebugStatus.Paused, state.Status);
        Assert.Contains("connection reset", state.Error!.Message, StringComparison.Ordinal);
        Assert.Equal(ResultsTab.Messages, m.Results.Tab);
        Assert.Contains(m.Results.Log, l => l.Text.Contains("connection reset", StringComparison.Ordinal));
        // The session can still be stopped: the end question opens.
        Assert.IsType<DebugEndOverlay>(Send(m, Key(ConsoleKey.F5, null, shift: true)).Overlay);
    }

    [Fact]
    public async Task A_watch_whose_executor_throws_shows_the_error_as_its_value()
    {
        var work = new DebugWatchWork([("@i", new DebugRequest(DebugRequestKind.Watch, "@i", 1, [], [], false, new SystemValues(), null), null)]);
        var messages = await Drain(new Throwing(new IOException("gone")), work, 7, TestContext.Current.CancellationToken);
        var done = Assert.IsType<WatchesEvaluatedMsg>(messages[^1]);
        Assert.Equal("gone", Assert.Single(done.Values).Error);
    }
}
