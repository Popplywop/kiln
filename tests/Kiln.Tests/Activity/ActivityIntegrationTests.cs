#pragma warning disable xUnit1051

using ConsoleForge.Core;

using Kiln.Activity;
using Kiln.Connection;
using Kiln.Editor;
using Kiln.Tests.Execution;

namespace Kiln.Tests.Activity;

/// <summary>
/// The monitor end to end: the model's own commands against a real server, their replies fed back into <c>Update</c> as the loop
/// would. Two sessions of the test's own, one blocking the other; the blocker is killed through the dialog.
/// </summary>
public class ActivityIntegrationTests
{
    private static KeyMsg Letter(char c) => new(ConsoleKey.A, c, false, false, false);

    private static KilnModel Connected() =>
        (KilnModel.Start(new ConnectState(), EditorState.Open(null, "select 1")) with
        {
            Screen = Screen.Main,
            // Not one of the test's sessions: the monitor must not treat the pair as Kiln's own.
            Info = new SessionInfo("srv", "master", 1),
            Opener = new SessionOpener(TestServer.ConnectionString()),
            Width = 160,
            Height = 45,
        }).Relayout();

    // Sends `msg`, then runs the command it asks for and feeds the reply back, and again for what the reply asks for (a kill's answer reads the list).
    private static async Task<KilnModel> RoundTripAsync(KilnModel m, IMsg msg)
    {
        var (model, cmd) = m.Update(msg);
        m = (KilnModel)model;
        for (var i = 0; i < 3 && cmd is not null; i++)
        {
            var reply = await cmd();
            if (reply is null) break;
            (model, cmd) = m.Update(reply);
            m = (KilnModel)model;
        }
        return m;
    }

    private static async Task<KilnModel> UntilAsync(KilnModel m, Func<KilnModel, bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < until)
        {
            if (done(m)) return m;
            await Task.Delay(100);
            m = await RoundTripAsync(m, Letter('r'));
        }
        return m;
    }

    [Fact]
    public async Task The_blocking_chain_is_listed_and_killing_the_head_blocker_through_the_dialog_frees_the_waiter()
    {
        var table = "##kiln_activity_ui_" + Guid.NewGuid().ToString("N");
        await using var pair = await Sessions.BlockedPair.StartAsync(table);

        var m = await RoundTripAsync(Connected(), new ActivityMsg());
        m = await UntilAsync(m, x => x.Overlay is ActivityOverlay a && a.Rows.Any(r => r.Spid == pair.WaiterSpid && r.IsBlocked));

        var overlay = (ActivityOverlay)m.Overlay!;
        var rows = overlay.Rows.ToList();
        var head = rows.FindIndex(r => r.Spid == pair.BlockerSpid);
        Assert.True(head >= 0, "the blocker is listed");
        Assert.True(rows[head].IsHeadBlocker);
        Assert.Equal(pair.WaiterSpid, rows[head + 1].Spid);
        Assert.Equal(1, rows[head + 1].Depth);
        Assert.Equal(1, rows[head].Blocking);

        // Down to the blocker, then kill it: the question names it, and answering y sends the KILL.
        while (((ActivityOverlay)m.Overlay!).SelectedSpid != pair.BlockerSpid)
            m = (KilnModel)m.Update(new KeyMsg(ConsoleKey.DownArrow, null)).Model;
        m = (KilnModel)m.Update(Letter('k')).Model;
        var confirm = ((ActivityOverlay)m.Overlay!).Confirm;
        Assert.Equal(pair.BlockerSpid, confirm!.Session.Spid);
        Assert.Contains("update " + table, confirm.Session.Statement, StringComparison.OrdinalIgnoreCase);

        m = await RoundTripAsync(m, Letter('y'));
        Assert.Contains($"Killed session {pair.BlockerSpid}", ((ActivityOverlay)m.Overlay!).Message);
        Assert.Equal(1, await pair.Waiting.WaitAsync(TimeSpan.FromSeconds(20)));

        // The list read after the kill has neither the blocker nor a blocked session.
        m = await UntilAsync(m, x => x.Overlay is ActivityOverlay a && a.Rows.All(r => r.Spid != pair.BlockerSpid));
        var after = ((ActivityOverlay)m.Overlay!).Rows;
        Assert.DoesNotContain(after, r => r.Spid == pair.BlockerSpid);
        Assert.DoesNotContain(after, r => r.Spid == pair.WaiterSpid && r.IsBlocked);
    }

    [Fact]
    public async Task A_session_the_server_will_not_kill_shows_the_servers_error_in_the_dialog()
    {
        var m = await RoundTripAsync(Connected(), new ActivityMsg());
        // The server's own sessions are listed on request; killing one is refused by Kiln before it asks, so ask the client directly
        // for a session id that is not there, which the server refuses with its own words.
        var overlay = (ActivityOverlay)m.Overlay!;
        var gone = await overlay.Client.KillAsync(short.MaxValue).ContinueWith(t => t.Exception?.GetBaseException().Message);
        Assert.Contains("not an active process ID", gone);

        var reply = await Commands_KillAsync(overlay);
        Assert.Contains("not an active process ID", reply.Error);
        m = (KilnModel)m.Update(reply).Model;
        Assert.True(((ActivityOverlay)m.Overlay!).MessageIsError);
        Assert.Contains("Could not kill session " + short.MaxValue, ((ActivityOverlay)m.Overlay!).Message);
    }

    private static async Task<ActivityKillFailedMsg> Commands_KillAsync(ActivityOverlay overlay) =>
        Assert.IsType<ActivityKillFailedMsg>(await ActivityCommands.Kill(overlay.Client, overlay.Key, short.MaxValue)());

    [Fact]
    public async Task A_login_without_view_server_state_gets_the_explanation_instead_of_a_list()
    {
        var login = "kiln_noview_" + Guid.NewGuid().ToString("N")[..12];
        var password = "Aa1!" + Guid.NewGuid().ToString("N");
        await using var admin = await Sessions.OpenAsync();
        try
        {
            try { await Sessions.Exec(admin, $"create login [{login}] with password = '{password}', check_policy = off"); }
            catch (Microsoft.Data.SqlClient.SqlException e) { Assert.Skip("Cannot create a login here: " + e.Message); }

            var b = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(TestServer.ConnectionString()) { UserID = login, Password = password, IntegratedSecurity = false, Pooling = false };
            var m = Connected() with { Opener = new SessionOpener(b.ConnectionString) };
            m = await RoundTripAsync(m, new ActivityMsg());

            Assert.False(((ActivityOverlay)m.Overlay!).Snapshot!.Permitted);
            var screen = Views.TextScreen.Draw(Views.Frame.Settle(m).View(), m.Width, m.Height);
            Assert.Contains(screen, l => l.Contains("VIEW SERVER STATE"));
        }
        finally
        {
            try { await Sessions.Exec(admin, $"drop login [{login}]"); } catch (Microsoft.Data.SqlClient.SqlException) { /* never created */ }
        }
    }
}
