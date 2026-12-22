using ConsoleForge.Core;

using Kiln.Connection;
using Kiln.Data.Catalog;
using Kiln.Explorer;
using Kiln.Keys;

using static Kiln.Tests.Buffers.BufferTests;
using static Kiln.Tests.Connections.BufferConnectionTests;
using static Kiln.Tests.Connections.ChangeConnectionTests;

namespace Kiln.Tests.Explorer;

/// <summary>One explorer root per server the buffers are on, and actions on a node going to that node's server.</summary>
public class MultiServerExplorerTests
{
    private static readonly string LocalKey = SessionOpener.KeyOf(Local);
    private static readonly string LoopKey = SessionOpener.KeyOf(Loopback);

    private static SessionOpener LoopOpener => new(Loopback, "loop");

    /// <summary>Buffer 1 on localhost (in Sales), the explorer shown and started.</summary>
    private static KilnModel Started()
    {
        var m = Connected(database: "Sales") with { Width = 140, Height = 36, Info = new SessionInfo("localhost", "Sales", 55) };
        (m, _) = m.StartedExplorer();
        return m;
    }

    /// <summary>A second buffer, in front, on 127.0.0.1 in Hr; the explorer has caught up.</summary>
    private static (KilnModel Model, ICmd? Cmd) OnTwoServers(KilnModel m)
    {
        var two = NewBuffer(m) with
        {
            Opener = LoopOpener,
            Catalog = new CatalogClient(Loopback),
            Info = new SessionInfo("127.0.0.1", "Hr", 56),
        };
        return Step(two, new WindowResizeMsg(140, 36));
    }

    private static ExplorerNodeInfo Server(KilnModel m, string key) =>
        m.Explorer.Infos.Values.Single(i => i.Kind == ExplorerKind.Server && i.ServerKey == key);

    /// <summary>Answers a server's Databases folder, so its databases are nodes.</summary>
    private static KilnModel WithDatabases(KilnModel m, string key, params string[] names)
    {
        var folder = m.Explorer.Infos.Values.Single(i => i.Kind == ExplorerKind.Databases && i.ServerKey == key);
        return Send(m, new ExplorerLoadedMsg(folder.Id, folder.FromDatabases(names.Select(n => new CatalogDatabase(n, "ONLINE", true, false)))));
    }

    private static ExplorerNodeInfo Database(KilnModel m, string key, string name) =>
        m.Explorer.Infos.Values.Single(i => i.Kind == ExplorerKind.Database && i.ServerKey == key && i.Name == name);

    private static KilnModel Selected(KilnModel m, ExplorerNodeInfo node) =>
        m with { Explorer = m.Explorer with { Nav = m.Explorer.Nav.Reveal(node.Id, m.Explorer.Shown) }, Focus = Pane.Explorer };

    private static IReadOnlyList<string> Labels(KilnModel m) => m.Explorer.Servers.Select(s => s.Label).ToList();

    // ── Roots ────────────────────────────────────────────────────────────────

    [Fact]
    public void One_connection_has_one_root_and_a_buffer_on_the_same_server_adds_none()
    {
        var m = NewBuffer(Started());
        m = Send(m, new WindowResizeMsg(140, 36));
        Assert.Equal(["localhost"], Labels(m));
        // Nothing is marked while there is nothing to tell apart.
        Assert.Null(m.Explorer.Roots.Single().Detail);
    }

    [Fact]
    public void A_buffer_on_another_server_adds_a_root_and_asks_that_server_for_its_databases()
    {
        var (m, cmd) = OnTwoServers(Started());

        Assert.Equal(["localhost", "127.0.0.1"], Labels(m));
        Assert.NotNull(cmd);
        Assert.Equal(2, m.Explorer.Roots.Count);
        // The new root's Databases folder is open and waiting on its answer; the first server's is not asked again.
        Assert.True(m.Explorer.Nav.IsLoading(m.Explorer.Infos.Values.Single(i => i.Kind == ExplorerKind.Databases && i.ServerKey == LoopKey).Id));
    }

    [Fact]
    public void The_root_of_the_active_buffers_server_is_marked_and_the_mark_follows_the_buffer()
    {
        var (m, _) = OnTwoServers(Started());
        string? Active(KilnModel x) => x.Explorer.Roots.SingleOrDefault(r => r.Detail == "active") is { } r ? x.Explorer.Info(r.Id)!.ServerKey : null;

        Assert.Equal(LoopKey, Active(m));
        Assert.Equal(LocalKey, Active(Send(m, new SwitchBufferMsg(0))));
        Assert.Equal(LoopKey, Active(Send(Send(m, new SwitchBufferMsg(0)), new SwitchBufferMsg(1))));
    }

    [Fact]
    public void Only_the_active_servers_database_is_the_one_in_use_even_when_names_repeat()
    {
        var (m, _) = OnTwoServers(Started());
        m = WithDatabases(WithDatabases(m, LocalKey, "Sales", "Hr"), LoopKey, "Sales", "Hr");

        string? Style(string key, string name) => m.Explorer.Roots.SelectMany(Flatten).Single(n => n.Id == Database(m, key, name).Id).Style is null ? "plain" : "accent";
        // Buffer 2 (127.0.0.1) is in Hr.
        Assert.Equal("accent", Style(LoopKey, "Hr"));
        Assert.Equal("plain", Style(LoopKey, "Sales"));
        Assert.Equal("plain", Style(LocalKey, "Hr"));
        Assert.Equal("plain", Style(LocalKey, "Sales"));

        var back = Send(m, new SwitchBufferMsg(0));
        string? Style2(string key, string name) => back.Explorer.Roots.SelectMany(Flatten).Single(n => n.Id == Database(back, key, name).Id).Style is null ? "plain" : "accent";
        Assert.Equal("accent", Style2(LocalKey, "Sales"));
        Assert.Equal("plain", Style2(LoopKey, "Hr"));
    }

    private static IEnumerable<ConsoleForge.Core.TreeNode> Flatten(ConsoleForge.Core.TreeNode n) =>
        new[] { n }.Concat(n.Children?.SelectMany(Flatten) ?? []);

    [Fact]
    public void A_server_loses_its_root_when_no_buffer_uses_it_any_more()
    {
        var (m, _) = OnTwoServers(Started());
        m = WithDatabases(m, LoopKey, "Hr");
        Assert.Equal(2, m.Explorer.Roots.Count);

        // Closing the buffer on 127.0.0.1 (the one in front).
        var closed = Send(m, new CloseBufferMsg());
        Assert.Equal(["localhost"], Labels(closed));
        Assert.DoesNotContain(closed.Explorer.Infos.Values, i => i.ServerKey == LoopKey);
        Assert.Equal(LocalKey, closed.Explorer.Info(closed.Explorer.Nav.SelectedId!)!.ServerKey);
    }

    [Fact]
    public void Pointing_the_only_buffer_at_another_server_swaps_the_root()
    {
        var m = Started();
        var (connecting, _) = Step(m, new ConnectBufferMsg(new ConnectionTarget("loop", Loopback)));
        var done = Send(connecting, new BufferSwitchedMsg(m.ActiveId, connecting.Switching!.Token, Unopened(), new SessionInfo("127.0.0.1", "master", 70), LoopOpener, new CatalogClient(Loopback)));

        Assert.Equal(["127.0.0.1"], Labels(done));
        Assert.DoesNotContain(done.Explorer.Infos.Values, i => i.ServerKey == LocalKey);
    }

    [Fact]
    public void The_same_host_signed_in_as_two_users_is_two_roots_told_apart_by_user()
    {
        var m = Started();
        var other = new SessionOpener("Server=localhost;User Id=alice;Password=never-used;TrustServerCertificate=true", "alice");
        var two = Step(NewBuffer(m) with { Opener = other, Catalog = new CatalogClient(Loopback) }, new WindowResizeMsg(140, 36)).Model;
        Assert.Equal(["localhost (sa)", "localhost (alice)"], Labels(two));
    }

    [Fact]
    public void An_explorer_that_was_never_shown_builds_every_root_when_it_first_is()
    {
        var m = NewBuffer(Connected(database: "Sales") with { Width = 80, Height = 36, StoredSettings = new Kiln.Settings.KilnSettings { Autocomplete = false } }) with
        {
            Opener = LoopOpener,
            Catalog = new CatalogClient(Loopback),
            Info = new SessionInfo("127.0.0.1", "Hr", 56),
        };
        Assert.False(m.Explorer.Started);
        var shown = Send(m, new ToggleExplorerMsg());
        Assert.Equal(["localhost", "127.0.0.1"], Labels(shown));
    }

    // ── Actions use the node's server ────────────────────────────────────────

    [Fact]
    public void The_catalog_a_node_is_read_with_is_the_one_of_its_server()
    {
        var (m, _) = OnTwoServers(Started());
        Assert.Same(m.AllBuffers[1].Catalog, m.CatalogFor(LoopKey));
        Assert.Same(m.AllBuffers[0].Catalog, m.CatalogFor(LocalKey));
        Assert.NotSame(m.CatalogFor(LocalKey), m.CatalogFor(LoopKey));
    }

    private static (KilnModel Model, ExplorerNodeInfo Table) WithTableOn(KilnModel m, string key, string database)
    {
        m = WithDatabases(m, key, database);
        var db = Database(m, key, database);
        m = m with { Explorer = m.Explorer.Open(db.Id).State };
        var tables = m.Explorer.Infos.Values.Single(i => i.Kind == ExplorerKind.Tables && i.ServerKey == key && i.Database == database);
        m = m with { Explorer = m.Explorer.Open(tables.Id).State };
        m = Send(m, new ExplorerLoadedMsg(tables.Id, tables.FromObjects([new CatalogObject(7, "Sales", "Order", ObjectKind.Table, 3)])));
        var table = m.Explorer.Infos.Values.Single(i => i.Kind == ExplorerKind.Table && i.ServerKey == key);
        return (Selected(m, table), table);
    }

    [Fact]
    public void Select_top_on_a_table_of_another_server_opens_a_buffer_there_not_in_the_one_in_front()
    {
        var (m, _) = OnTwoServers(Started());
        m = Send(m, new SwitchBufferMsg(0)); // in front: localhost / Sales
        var (withTable, _) = WithTableOn(m, LoopKey, "Hr");

        var after = Send(withTable, new ExplorerSelectMsg(false));
        Assert.Equal(3, after.Buffers.Count);
        Assert.Equal(2, after.ActiveIndex);
        Assert.Equal(LoopKey, after.Opener!.Key);
        Assert.Equal("Hr", after.Info!.Database);
        Assert.Equal(0, after.Info.Spid);
        Assert.Equal("SELECT TOP 1000 * FROM [Sales].[Order];", after.Editor.FullText);
        Assert.Equal("", after.AllBuffers[0].Editor.FullText);
    }

    [Fact]
    public void Select_and_run_on_another_servers_table_connects_that_buffer_to_it_first()
    {
        var (m, _) = OnTwoServers(Started());
        m = Send(m, new SwitchBufferMsg(0));
        var (withTable, _) = WithTableOn(m, LoopKey, "Hr");

        var (running, cmd) = Step(withTable, new ExplorerSelectMsg(true));
        Assert.NotNull(cmd);
        Assert.Equal("Connecting this buffer…", running.Notice);
        Assert.NotNull(running.PendingRun);
        Assert.Equal(LoopKey, running.Opener!.Key);
    }

    [Fact]
    public void Select_top_on_a_table_of_the_servers_own_buffer_stays_in_the_editor()
    {
        var (m, _) = OnTwoServers(Started());
        m = Send(m, new SwitchBufferMsg(0));
        var (withTable, _) = WithTableOn(m, LocalKey, "Sales");
        var after = Send(withTable, new ExplorerSelectMsg(false));
        Assert.Equal(2, after.Buffers.Count);
        Assert.Contains("SELECT TOP 1000", after.Editor.FullText, StringComparison.Ordinal);
    }

    [Fact]
    public void N_opens_an_empty_buffer_on_the_nodes_server_and_database()
    {
        var (m, _) = OnTwoServers(Started());
        m = Send(m, new SwitchBufferMsg(0));
        m = WithDatabases(m, LoopKey, "Hr", "Archive");
        m = Selected(m, Database(m, LoopKey, "Archive"));

        var after = Send(m, Char('n'));
        Assert.Equal(3, after.Buffers.Count);
        Assert.Equal(LoopKey, after.Opener!.Key);
        Assert.Equal("Archive", after.Info!.Database);
        Assert.Equal("", after.Editor.FullText);
        Assert.Equal(Pane.Editor, after.Focus);
    }

    [Fact]
    public void N_on_a_server_root_opens_a_buffer_on_that_server()
    {
        var (m, _) = OnTwoServers(Started());
        m = Send(m, new SwitchBufferMsg(0));
        var after = Send(Selected(m, Server(m, LoopKey)), Char('n'));
        Assert.Equal(LoopKey, after.Opener!.Key);
    }

    [Fact]
    public void A_definition_from_another_server_opens_there_with_no_use_line()
    {
        var (m, _) = OnTwoServers(Started());
        m = Send(m, new SwitchBufferMsg(0));
        var (withTable, table) = WithTableOn(m, LoopKey, "Hr");

        var after = Send(withTable, new ScriptReadyMsg(table, "CREATE TABLE [Sales].[Order] (id int)"));
        Assert.Equal(3, after.Buffers.Count);
        Assert.Equal(LoopKey, after.Opener!.Key);
        Assert.Equal("Hr", after.Info!.Database);
        Assert.DoesNotContain("USE", after.Editor.FullText, StringComparison.Ordinal);
        Assert.Contains("CREATE TABLE", after.Editor.FullText, StringComparison.Ordinal);
    }

    [Fact]
    public void Inserting_a_name_or_using_a_database_of_another_server_is_refused_with_the_way_out()
    {
        var (m, _) = OnTwoServers(Started());
        m = Send(m, new SwitchBufferMsg(0));
        m = WithDatabases(m, LoopKey, "Hr");
        m = Selected(m, Database(m, LoopKey, "Hr"));

        foreach (var key in new[] { 'i', 'u' })
        {
            var refused = Send(m, Char(key));
            Assert.True(refused.NoticeIsError);
            Assert.Contains("127.0.0.1", refused.Notice, StringComparison.Ordinal);
            Assert.Contains("n opens a query there", refused.Notice, StringComparison.Ordinal);
            Assert.Equal("", refused.Editor.FullText);
            Assert.Equal(2, refused.Buffers.Count);
        }
    }

    private static KeyMsg Char(char c) => new(ConsoleKey.A, c);
}
