using ConsoleForge.Core;

using Kiln.Connection;
using Kiln.Data.Catalog;
using Kiln.Data.Execution;

using Microsoft.Data.SqlClient;

using static Kiln.Tests.Buffers.BufferTests;
using static Kiln.Tests.Connections.BufferConnectionTests;

namespace Kiln.Tests.Connections;

public class ChangeConnectionTests
{
    // A session that was never opened: enough to see which one a buffer holds and whether it was closed.
    internal static SqlSession Unopened() => new(new SqlConnection("Server=nowhere.invalid"), "Server=nowhere.invalid");

    internal static ConnectionTarget Other(string name = "other") => new(name, Loopback);

    /// <summary>A connected model whose buffer has a session of its own.</summary>
    internal static KilnModel WithSession(out SqlSession session)
    {
        session = Unopened();
        return Connected() with { Session = session };
    }

    private static BufferSwitchedMsg Switched(KilnModel m, SqlSession session, string database = "master") =>
        new(m.ActiveId, m.Switching!.Token, session, new SessionInfo("127.0.0.1", database, 61), new SessionOpener(Loopback, "other"), new CatalogClient(Loopback));

    [Fact]
    public void Changing_the_connection_starts_opening_a_session_and_leaves_the_buffer_alone_meanwhile()
    {
        var m = WithSession(out var old);
        var (connecting, cmd) = Step(m, new ConnectBufferMsg(Other()));

        Assert.NotNull(cmd);
        Assert.Equal("Connecting to other…", connecting.Notice);
        Assert.Equal("other", Assert.IsType<KilnModel.ConnectionSwitch>(connecting.Switching).Name);
        Assert.Same(old, connecting.Session);
        Assert.Same(m.Opener, connecting.Opener);
        Assert.False(old.IsDisposed);
    }

    [Fact]
    public void A_query_running_in_the_buffer_refuses_the_change()
    {
        var m = WithRun(WithSession(out _));
        var (refused, cmd) = Step(m, new ConnectBufferMsg(Other()));

        Assert.Null(cmd);
        Assert.Null(refused.Switching);
        Assert.True(refused.NoticeIsError);
        Assert.Contains("query is running", refused.Notice, StringComparison.Ordinal);
    }

    [Fact]
    public void A_run_waiting_for_its_session_refuses_the_change_too()
    {
        var m = WithSession(out _) with { PendingRun = new KilnModel.RunRequest("select 1", 1, 1) };
        var (refused, cmd) = Step(m, new ConnectBufferMsg(Other()));
        Assert.Null(cmd);
        Assert.Null(refused.Switching);
    }

    [Fact]
    public void A_change_already_in_flight_refuses_a_second()
    {
        var (first, _) = Step(WithSession(out _), new ConnectBufferMsg(Other()));
        var (second, cmd) = Step(first, new ConnectBufferMsg(Other("third")));
        Assert.Null(cmd);
        Assert.Equal("other", second.Switching!.Name);
        Assert.True(second.NoticeIsError);
    }

    [Fact]
    public async Task The_new_session_replaces_the_old_which_is_closed_only_then()
    {
        var (connecting, _) = Step(WithSession(out var old), new ConnectBufferMsg(Other()));
        var fresh = Unopened();
        var (done, cmd) = Step(connecting, Switched(connecting, fresh, "Archive"));

        Assert.Same(fresh, done.Session);
        Assert.Equal("Archive", done.Info!.Database);
        Assert.Equal("other", done.Opener!.Name);
        Assert.Equal("127.0.0.1", done.Opener.Server);
        Assert.Null(done.Switching);
        Assert.Equal("Connected to other", done.Notice);
        Assert.False(done.NoticeIsError);

        Assert.False(old.IsDisposed);
        await cmd!();
        Assert.True(old.IsDisposed);
        Assert.False(fresh.IsDisposed);
    }

    [Fact]
    public void A_failure_is_shown_and_the_old_connection_stays()
    {
        var (connecting, _) = Step(WithSession(out var old), new ConnectBufferMsg(Other()));
        var opener = connecting.Opener;
        var failed = Send(connecting, new BufferSwitchFailedMsg(connecting.ActiveId, connecting.Switching!.Token, "Login failed for user 'sa'."));

        Assert.Null(failed.Switching);
        Assert.Same(old, failed.Session);
        Assert.Same(opener, failed.Opener);
        Assert.True(failed.NoticeIsError);
        Assert.Equal("Could not connect to other: Login failed for user 'sa'.", failed.Notice);
        Assert.False(old.IsDisposed);
    }

    [Fact]
    public async Task Esc_gives_up_and_the_late_session_is_closed_not_adopted()
    {
        var (connecting, _) = Step(WithSession(out var old), new ConnectBufferMsg(Other()));
        var late = Switched(connecting, Unopened());
        var cancelled = Send(connecting, Key(ConsoleKey.Escape));

        Assert.Null(cancelled.Switching);
        Assert.Equal("Cancelled.", cancelled.Notice);

        var (after, cmd) = Step(cancelled, late);
        Assert.Same(old, after.Session);
        await cmd!();
        Assert.True(late.Session.IsDisposed);
    }

    [Fact]
    public void A_buffer_that_is_changing_does_not_run()
    {
        var (connecting, _) = Step(WithSession(out _), new ConnectBufferMsg(Other()));
        var typed = Type(connecting, "select 1");
        var (tried, cmd) = Step(typed, Key(ConsoleKey.F5));
        Assert.Null(tried.Run);
        Assert.Null(cmd);
        Assert.True(tried.NoticeIsError);
    }

    [Fact]
    public async Task A_reply_for_a_buffer_closed_meanwhile_closes_its_session()
    {
        var (connecting, _) = Step(WithSession(out _), new ConnectBufferMsg(Other()));
        var reply = Switched(connecting, Unopened());
        // Open a second buffer, then close the first, the one that was changing.
        var two = Send(connecting, new NewBufferMsg());
        var gone = Send(Send(two, new SwitchBufferMsg(0)), new CloseBufferMsg());
        Assert.DoesNotContain(gone.AllBuffers, b => b.Id == reply.BufferId);

        var (after, cmd) = Step(gone, reply);
        Assert.DoesNotContain(after.AllBuffers, b => b.Session == reply.Session);
        await cmd!();
        Assert.True(reply.Session.IsDisposed);
    }

    [Fact]
    public void A_reply_for_a_buffer_behind_the_active_one_lands_in_that_buffer()
    {
        var (connecting, _) = Step(WithSession(out var old), new ConnectBufferMsg(Other()));
        var reply = Switched(connecting, Unopened(), "Hr");
        var elsewhere = Send(connecting, new NewBufferMsg());
        var landed = Send(elsewhere, reply);

        // The one in front is untouched; the first buffer took the new session.
        Assert.Null(landed.Session);
        var first = landed.AllBuffers[0];
        Assert.Same(reply.Session, first.Session);
        Assert.Equal("Hr", first.Info!.Database);
        Assert.Null(first.Switching);
        Assert.Equal("other", first.Opener!.Name);
        Assert.NotSame(old, first.Session);
        // A new buffer made from it now joins the new server.
        Assert.Equal("other", Send(landed, new SwitchBufferMsg(0)).Opener!.Name);
    }
}
