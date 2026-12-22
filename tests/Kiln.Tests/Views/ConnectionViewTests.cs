using Kiln.Connection;
using Kiln.Data.Catalog;
using Kiln.Explorer;
using Kiln.Keys;
using Kiln.Views;

using static Kiln.Tests.Buffers.BufferTests;
using static Kiln.Tests.Connections.BufferConnectionTests;
using static Kiln.Tests.Connections.ChangeConnectionTests;

namespace Kiln.Tests.Views;

/// <summary>Where each buffer is connected, as the window shows it: the editor's title, the tabs, the status bar, the explorer.</summary>
public class ConnectionViewTests
{
    private static string[] Draw(KilnModel m) => TextScreen.Draw(m.View(), m.Width, m.Height);

    private static KilnModel Window(int width = 140) =>
        Connected(database: "Sales") with { Width = width, Height = 36, Info = new SessionInfo("localhost", "Sales", 55) };

    private static KilnModel Elsewhere(KilnModel m, string database = "Hr") =>
        NewBuffer(m) with
        {
            Opener = new SessionOpener(Loopback, "loop"),
            Catalog = new CatalogClient(Loopback),
            Info = new SessionInfo("127.0.0.1", database, 0),
        };

    // ── Editor title ─────────────────────────────────────────────────────────

    [Fact]
    public void The_editor_title_names_the_server_and_database_even_with_one_buffer()
    {
        var top = Draw(Window())[0];
        Assert.EndsWith("─ localhost · Sales ─╮", top.TrimEnd());
    }

    [Fact]
    public void A_title_too_wide_for_server_and_database_keeps_the_database_and_then_nothing()
    {
        var host = new string('h', 50) + ".example.com";
        var narrow = Draw(Window(width: 70) with { Info = new SessionInfo(host, "Sales", 55) })[0];
        Assert.DoesNotContain("hhhhh", narrow, StringComparison.Ordinal);
        Assert.EndsWith("─ Sales ─╮", narrow.TrimEnd());

        // A file name that takes the whole edge leaves no room for either.
        var long_ = Window(width: 70) with { Editor = Window().Editor with { Path = "/work/" + new string('n', 55) + ".sql" } };
        var top = Draw(long_)[0];
        Assert.DoesNotContain("Sales", top, StringComparison.Ordinal);
    }

    [Fact]
    public void The_title_follows_the_buffer_to_its_own_server()
    {
        var m = Elsewhere(Window());
        Assert.EndsWith("─ 127.0.0.1 · Hr ─╮", Draw(m)[0].TrimEnd());
        Assert.EndsWith("─ localhost · Sales ─╮", Draw(Send(m, new Kiln.SwitchBufferMsg(0)))[0].TrimEnd());
    }

    // ── Tabs ─────────────────────────────────────────────────────────────────

    [Fact]
    public void A_tab_on_another_server_than_the_one_in_front_says_which()
    {
        var m = Elsewhere(Window());
        var top = Draw(m)[0];
        Assert.Contains(" 1 [No Name] @localhost ", top);
        Assert.DoesNotContain("2 [No Name] @", top, StringComparison.Ordinal);

        var back = Draw(Send(m, new Kiln.SwitchBufferMsg(0)))[0];
        Assert.Contains(" 2 [No Name] @127.0.0.1 ", back);
        Assert.DoesNotContain("1 [No Name] @", back, StringComparison.Ordinal);
    }

    [Fact]
    public void Buffers_on_one_server_carry_no_mark()
    {
        var top = Draw(NewBuffer(Window()))[0];
        Assert.DoesNotContain("@", top, StringComparison.Ordinal);
    }

    [Fact]
    public void A_long_server_name_is_cut_in_the_tab()
    {
        var m = NewBuffer(Window()) with { Opener = new SessionOpener("Server=a-rather-long-host-name.example.com;User Id=u;Password=never-used", "far"), Info = new SessionInfo("a-rather-long-host-name.example.com", "Hr", 0) };
        Assert.Contains(" @a-rather-lo… ", Draw(Send(m, new Kiln.SwitchBufferMsg(0)))[0]);
    }

    // ── Status bar ───────────────────────────────────────────────────────────

    [Fact]
    public void The_status_bar_shows_the_front_buffers_server_and_database()
    {
        var m = Elsewhere(Window());
        Assert.Contains("127.0.0.1 · Hr · connects on run", StatusBar.Left(m));
        Assert.Contains("localhost · Sales · spid 55", StatusBar.Left(Send(m, new Kiln.SwitchBufferMsg(0))));
    }

    [Fact]
    public void The_status_bar_says_a_connection_is_being_opened_and_how_to_give_up()
    {
        var (connecting, _) = Step(Window(), new ConnectBufferMsg(new ConnectionTarget("loop", Loopback)));
        // The notice is gone after the next key; what stays is the state.
        var afterKey = Send(connecting, Key(ConsoleKey.RightArrow));
        Assert.Contains("connecting to loop… (esc cancels)", StatusBar.Left(afterKey));
        Assert.Contains("Cancel", string.Join(' ', KilnKeys.Help(afterKey.KeyContext).Select(b => b.HelpDescription)), StringComparison.OrdinalIgnoreCase);
    }

    // ── Explorer ─────────────────────────────────────────────────────────────

    [Fact]
    public void The_explorer_draws_a_root_for_each_server_and_marks_the_one_in_front()
    {
        var m = Elsewhere(Window());
        (m, _) = m.StartedExplorer();
        m = Send(m, new ConsoleForge.Core.WindowResizeMsg(140, 36));
        var screen = Draw(m);

        var rows = screen.Take(8).Select(l => l[..m.ExplorerWidth]).ToList();
        Assert.Contains(rows, l => l.Contains("▣ localhost", StringComparison.Ordinal) && !l.Contains("active", StringComparison.Ordinal));
        Assert.Contains(rows, l => l.Contains("▣ 127.0.0.1", StringComparison.Ordinal) && l.Contains("active", StringComparison.Ordinal));
    }

    // ── Help ─────────────────────────────────────────────────────────────────

    [Fact]
    public void The_help_bar_says_how_to_show_the_explorer_when_it_is_hidden()
    {
        var hidden = Window(width: 90);
        Assert.False(hidden.ExplorerShown);
        Assert.True(hidden.KeyContext.ExplorerAvailable);
        Assert.Contains("F2 explorer", Draw(hidden)[^1]);

        var shown = Window(width: 140);
        Assert.Contains("F2 hide explorer", Draw(shown)[^1]);
    }

    [Fact]
    public void The_help_bar_leaves_the_explorer_out_where_it_cannot_be_shown_and_in_vim_says_F2()
    {
        Assert.DoesNotContain("explorer", Draw(Window(width: 50))[^1], StringComparison.Ordinal);
        var vim = Window(width: 90) with { Editor = Window().Editor.WithVim(true) };
        Assert.Contains("F2 explorer", Draw(vim)[^1]);
    }

    [Fact]
    public void The_palette_lists_the_explorer_toggle_with_its_keys()
    {
        var palette = Assert.IsType<PaletteOverlay>(Send(Window(), new Kiln.OpenPaletteMsg()).Overlay);
        Assert.Equal("ctrl+b/F2", palette.State.Entries.Single(e => e.Description == "toggle object explorer").Key);
    }
}
