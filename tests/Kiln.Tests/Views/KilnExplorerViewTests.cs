using ConsoleForge.Core;
using ConsoleForge.Styling;

using Kiln.Data.Catalog;
using Kiln.Explorer;
using Kiln.Keys;
using Kiln.Settings;
using Kiln.Tests.Explorer;
using Kiln.Views;

namespace Kiln.Tests.Views;

/// <summary>The explorer as drawn: its box, the focus colour, the tree's rows, and the window sizes it gives way in.</summary>
public class KilnExplorerViewTests
{
    private static string[] Draw(KilnModel m) => TextScreen.Draw(m.View(), m.Width, m.Height);

    private static KilnModel Started(int width = 140, bool? visible = null)
    {
        var m = KilnModelExplorerTests.Model(width, visible: visible);
        (m, _) = m.StartedExplorer();
        var dbs = m.Explorer.Infos.Values.Single(i => i.Kind == ExplorerKind.Databases);
        return KilnModelExplorerTests.Send(m, new ExplorerLoadedMsg(dbs.Id, dbs.FromDatabases([new("AdventureWorks", "ONLINE", true, false), new("master", "ONLINE", true, true)])));
    }

    [Fact]
    public void AWideWindowShowsTheExplorerBoxBesideTheEditorBox()
    {
        var m = Started();
        var screen = Draw(m);

        Assert.StartsWith("╭─ Explorer ", screen[0]);
        Assert.Equal('╮', screen[0][m.ExplorerWidth - 1]);
        Assert.Equal('╭', screen[0][m.ExplorerWidth]);
        Assert.Contains(" demo.sql ", screen[0][m.ExplorerWidth..]);
        // Full height beside editor and results, the bars still under everything.
        Assert.StartsWith("╰", screen[m.Height - 3]);
        Assert.Equal('╯', screen[m.Height - 3][m.ExplorerWidth - 1]);
        Assert.Contains("srv", screen[m.Height - 2]);
    }

    [Fact]
    public void TheTreeShowsTheServerAndItsDatabases()
    {
        var screen = Draw(Started());

        Assert.Contains("▣ srv", screen[1]);
        Assert.Contains("Databases", screen[2]);
        Assert.Contains("◉ AdventureWorks", screen[3]);
        Assert.Contains("◉ master", screen[4]);
        // The folder says how many it holds.
        Assert.Contains(" 2", screen[2][..Started().ExplorerWidth]);
    }

    [Fact]
    public void ANarrowWindowFallsBackToTheTwoPaneLayout()
    {
        var screen = Draw(KilnModelExplorerTests.Model(80));

        Assert.DoesNotContain(screen, l => l.Contains("Explorer"));
        Assert.StartsWith("╭─ demo.sql ", screen[0]);
    }

    [Fact]
    public void ForcingItOnInAnEightyColumnWindowSplitsTheWidth()
    {
        var m = KilnModelExplorerTests.Model(80, visible: true);
        var screen = Draw(m);

        Assert.StartsWith("╭─ Explorer ", screen[0]);
        Assert.Equal(80, screen[0].Length);
        Assert.Equal('╭', screen[0][m.ExplorerWidth]);
    }

    [Fact]
    public void BelowTheBoxedMinimumItIsNeverDrawn()
    {
        var screen = Draw(KilnModelExplorerTests.Model(59, visible: true));

        Assert.DoesNotContain(screen, l => l.Contains("Explorer"));
    }

    [Fact]
    public void TheWidthSettingSizesTheBox()
    {
        var m = Started() with { StoredSettings = new KilnSettings { Explorer = new() { Width = 40 } } };

        var screen = Draw(m);

        Assert.Equal('╮', screen[0][39]);
        Assert.Equal('╭', screen[0][40]);
    }

    [Fact]
    public void TheFocusedPaneHasTheAccentBorderAndTheOthersTheIdleOne()
    {
        var m = Started();
        TextScreen Paint(KilnModel model) => TextScreen.Paint(model.View(), model.Width, model.Height, Theme.Dark);
        var width = m.ExplorerWidth;

        var explorerFocus = Paint(m with { Focus = Pane.Explorer });
        var editorFocus = Paint(m with { Focus = Pane.Editor });

        Assert.NotEqual(explorerFocus.StyleAt(0, 0), explorerFocus.StyleAt(width, 0));
        Assert.Equal(explorerFocus.StyleAt(width, 0), editorFocus.StyleAt(0, 0));
        Assert.Equal(explorerFocus.StyleAt(0, 0), editorFocus.StyleAt(width, 0));
    }

    [Fact]
    public void TheCursorRowIsMarkedInTheThemesRowBackgroundAndDimsWhenTheEditorHasTheKeys()
    {
        var m = Started();
        var focused = TextScreen.Paint((m with { Focus = Pane.Explorer }).View(), m.Width, m.Height, Theming.Theme);
        var idle = TextScreen.Paint((m with { Focus = Pane.Editor }).View(), m.Width, m.Height, Theming.Theme);

        // The server row (row 1) is selected; the row under it is not.
        Assert.Equal(Theming.Theme.SelectedRowStyle.Bg, focused.StyleAt(3, 1).Bg);
        Assert.Equal(Theming.Theme.SelectedRowInactiveStyle.Bg, idle.StyleAt(3, 1).Bg);
        Assert.Null(focused.StyleAt(3, 3).Bg);
        // The node keeps its own colour on the row.
        Assert.NotNull(focused.StyleAt(3, 1).Fg);
        Assert.False(focused.AnyReverse);
        Assert.False(idle.AnyReverse);
        Assert.Equal(KilnView.ExplorerKey, Frame.Focusable<ConsoleForge.Widgets.Tree>((m with { Focus = Pane.Editor }).View()).Single().FocusKey);
    }

    [Fact]
    public void ColumnsShowTheirTypeAtTheRightEdgeAndKeysAreMarked()
    {
        // Deep rows need room: widen the box so the type is not cut.
        var m = KilnModelExplorerTests.WithTable() with { StoredSettings = new KilnSettings { Explorer = new() { Width = 60 } } };
        for (var i = 0; i < 3; i++) m = KilnModelExplorerTests.Send(m, new KeyMsg(ConsoleKey.RightArrow, null));
        var columns = m.Explorer.Selected!;
        m = KilnModelExplorerTests.Send(m, new ExplorerLoadedMsg(columns.Id, columns.FromColumns(
            [new CatalogColumn("SalesOrderID", "int", false, true), new CatalogColumn("Comment", "nvarchar(128)", true, false)])));

        var screen = Draw(m);
        var key = screen.Single(l => l.Contains("SalesOrderID"));
        var comment = screen.Single(l => l.Contains("Comment"));

        Assert.Contains("◆ SalesOrderID", key[..m.ExplorerWidth]);
        Assert.EndsWith("int", key[..m.ExplorerWidth].TrimEnd('│', ' '));
        Assert.Contains("nvarchar(128)?", comment[..m.ExplorerWidth]);
    }

    [Fact]
    public void ALoadingNodeShowsLoadingUnderIt()
    {
        var m = KilnModelExplorerTests.Model();
        (m, _) = m.StartedExplorer();

        Assert.Contains(Draw(m), l => l.Contains("loading…"));
    }

    [Fact]
    public void WithoutAServerTheBoxSaysSo()
    {
        var m = KilnModelExplorerTests.Model() with { Catalog = null };

        Assert.Contains(Draw(m), l => l.Contains("Not connected."));
    }

    [Fact]
    public void ATypedFilterShowsInTheTitleAndTheLineReplacesTheHelpBar()
    {
        var m = Started() with { Focus = Pane.Explorer };
        m = KilnModelExplorerTests.Send(m, new ExplorerFilterMsg());
        foreach (var c in "adv") m = KilnModelExplorerTests.Send(m, new KeyMsg(ConsoleKey.A, c));

        var screen = Draw(m);

        Assert.StartsWith("╭─ Explorer /adv ", screen[0]);
        Assert.StartsWith("/adv", screen[^1]);
        Assert.Contains("◉ AdventureWorks", screen[3]);
        Assert.DoesNotContain(screen, l => l.Contains("◉ master"));
    }

    [Fact]
    public void TheHelpBarListsTheExplorersKeysWhileItHasTheKeys()
    {
        var m = Started() with { Focus = Pane.Explorer };

        Assert.Contains("F6 pane", Draw(m)[^1]);
        Assert.DoesNotContain("run", Draw(m)[^1]);
    }

    [Fact]
    public void AMaximizedEditorKeepsTheExplorer()
    {
        var m = Started() with { Maximized = Pane.Editor };

        var screen = Draw(m);

        Assert.StartsWith("╭─ Explorer ", screen[0]);
        Assert.Contains(" demo.sql ", screen[0]);
    }
}
