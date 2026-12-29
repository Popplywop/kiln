using ConsoleForge.Layout;
using ConsoleForge.Styling;

using Kiln.Data.Connections;

namespace Kiln.Views;

/// <summary>
/// The row of buffer tabs drawn in the editor box's top edge, like SSMS's: each a block with its name, a star for
/// unsaved changes and a triangle for a running query, the one in front in the accent colour. The position Alt+digit goes by is
/// not shown: beside "Query 1" it reads as part of the name. When the tabs do not
/// fit, a window of them around the active one is shown with the count of the hidden ones at each end.
/// </summary>
internal static class BufferStrip
{
    /// <summary>Longest name shown whole; longer ones end in an ellipsis.</summary>
    public const int MaxName = 18;

    // The blocks are told apart by their background; the gap is the same everywhere, so no tab moves when another comes to the front.
    private const string Gap = " ";

    private readonly record struct Piece(string Text, Style Style, int Width, int Tab = -1);

    /// <summary>
    /// Columns the strip may take in the editor box's top edge, and what is shown at its right-hand end (empty when
    /// there is no room for it): the buffer's server and database, or the database alone when that is all that fits.
    /// Between the corners, a border cell each side; it keeps a cell of its own and gives way when tabs need the room.
    /// </summary>
    public static (int Budget, StyledText Right) Budget(KilnModel m)
    {
        var room = m.Width - (m.ExplorerShown ? m.ExplorerWidth : 0) - 4;
        var right = RightTitle(m, room, Math.Min(room, 24));
        var width = right.PlainText.Length;
        return (room - (width > 0 ? width + 1 : 0), right);
    }

    /// <summary>
    /// The buffer's <c>server · database</c> for the right-hand end of the editor's top edge, or just the database,
    /// or nothing, whichever leaves at least <paramref name="keep"/> of the <paramref name="room"/> to what is on the left.
    /// A tagged connection puts its label first, as a chip in the tag's colour, and gives up the server and database before
    /// the label: it is the part that must not be missed.
    /// </summary>
    public static StyledText RightTitle(KilnModel m, int room, int keep)
    {
        var env = m.Env;
        var chip = env == ConnectionEnvironment.None ? "" : $" {env.Label()} ";
        var info = m.Info is { Database.Length: > 0 } i ? i : null;
        var rests = info is null ? new List<string>() : [$" {info.Server} · {info.Database} ", $" {info.Database} "];
        foreach (var rest in rests)
        {
            if (room - chip.Length - rest.Length - 1 >= keep) return Compose(chip, rest, env);
        }
        // The tag alone is shown even where nothing else would be.
        return chip.Length > 0 && room - chip.Length - 1 >= 0 ? Compose(chip, "", env) : new StyledText([]);
    }

    private static StyledText Compose(string chip, string rest, ConnectionEnvironment env) =>
        new([.. (chip.Length > 0 ? [new StyledSpan(chip, Theming.EnvChip(env))] : Array.Empty<StyledSpan>()), .. (rest.Length > 0 ? [new StyledSpan(rest, Style.Default)] : Array.Empty<StyledSpan>())]);

    /// <summary>The strip for <paramref name="tabs"/> in at most <paramref name="width"/> columns.</summary>
    public static StyledText Build(IReadOnlyList<BufferTab> tabs, int width)
    {
        if (Layout(tabs, width) is not var (lo, hi, squeeze, counts)) return new StyledText([]);
        return Compose(tabs, lo, hi, squeeze, counts);
    }

    /// <summary>
    /// The index (0-based, in <paramref name="tabs"/>) of the tab drawn at column <paramref name="x"/> of the strip built
    /// for <paramref name="width"/>, or -1 when that column is a gap, a count of hidden tabs or past the end.
    /// </summary>
    public static int TabAt(IReadOnlyList<BufferTab> tabs, int width, int x)
    {
        if (Layout(tabs, width) is not var (lo, hi, squeeze, counts)) return -1;
        var col = 0;
        foreach (var piece in Pieces(tabs, lo, hi, squeeze, counts))
        {
            if (x < col + piece.Width) return piece.Tab;
            col += piece.Width;
        }
        return -1;
    }

    // Which tabs are shown, how far names are cut, and whether the counts of hidden tabs fit.
    private static (int Lo, int Hi, int Squeeze, bool Counts)? Layout(IReadOnlyList<BufferTab> tabs, int width)
    {
        if (tabs.Count == 0 || width <= 0) return null;
        var active = Math.Max(0, tabs.ToList().FindIndex(t => t.Active));

        // As many tabs as fit, growing from the active one: right first, then left, so what comes next is in view.
        int lo = active, hi = active;
        while (true)
        {
            var grew = false;
            if (hi + 1 < tabs.Count && Cost(tabs, lo, hi + 1) <= width) { hi++; grew = true; }
            if (lo > 0 && Cost(tabs, lo - 1, hi) <= width) { lo--; grew = true; }
            if (!grew) break;
        }

        // Not even the active tab fits: cut its name until it does, and past that give up the counts of
        // the hidden ones, which are only a courtesy.
        var squeeze = 0;
        while (Cost(tabs, lo, hi, squeeze) > width && squeeze < MaxName) squeeze++;
        if (Cost(tabs, lo, hi, squeeze) > width) return (active, active, squeeze, false);
        return (lo, hi, squeeze, true);
    }

    /// <summary>The strip as plain text, for tests and for sizing.</summary>
    public static string Plain(IReadOnlyList<BufferTab> tabs, int width) => Build(tabs, width).PlainText;

    private static int Cost(IReadOnlyList<BufferTab> tabs, int lo, int hi, int squeeze = 0) =>
        Pieces(tabs, lo, hi, squeeze, counts: true).Sum(p => p.Width);

    private static StyledText Compose(IReadOnlyList<BufferTab> tabs, int lo, int hi, int squeeze, bool counts = true) =>
        new([.. Pieces(tabs, lo, hi, squeeze, counts).Select(p => new StyledSpan(p.Text, p.Style))]);

    private static IEnumerable<Piece> Pieces(IReadOnlyList<BufferTab> tabs, int lo, int hi, int squeeze, bool counts)
    {
        if (counts && lo > 0) yield return Of($"‹{lo} ", Theming.Muted);
        for (var i = lo; i <= hi; i++)
        {
            var tab = tabs[i];
            if (i > lo) yield return Of(Gap, Style.Default);

            var chip = tab.Active ? Theming.Chip(Theming.Accent) : Theming.IdleTab;
            yield return Of(" " + Shorten(tab.Name, squeeze), chip, i);
            if (tab.Dirty) yield return Of("*", tab.Active ? chip : Theming.OnIdleTab(Theming.Warning), i);
            // A buffer on another server than the one in front says which, so a query is never run against the wrong one by a glance.
            if (tab.OtherServer is { } server) yield return Of(" @" + ShortServer(server), chip, i);
            // The tag and an open transaction ride on the tab itself: a buffer behind must not be a surprise.
            if (tab.Env != ConnectionEnvironment.None) yield return Of(" " + tab.Env.Label(), tab.Active ? Theming.EnvChip(tab.Env) : Theming.OnIdleTab(Theming.Env(tab.Env).Bold()), i);
            if (tab.Transactions > 0) yield return Of($" TRAN {tab.Transactions}", tab.Active ? Theming.Chip(Theming.Warning.Bold()) : Theming.OnIdleTab(Theming.Warning.Bold()), i);
            if (tab.Running) yield return Of(" ▶", tab.Active ? chip : Theming.OnIdleTab(Theming.Success), i);
            yield return Of(" ", chip, i);
        }
        if (counts && hi < tabs.Count - 1) yield return Of($" {tabs.Count - 1 - hi}›", Theming.Muted);
    }

    private static Piece Of(string text, Style style, int tab = -1) => new(text, style, TextUtils.VisualWidth(text), tab);

    /// <summary>Longest server name shown in a tab; longer ones end in an ellipsis.</summary>
    public const int MaxServer = 12;

    private static string ShortServer(string server) => server.Length <= MaxServer ? server : server[..(MaxServer - 1)] + "…";

    private static string Shorten(string name, int squeeze)
    {
        var max = MaxName - squeeze;
        if (max < 1) max = 1;
        return name.Length <= max ? name : name[..(max - 1)] + "…";
    }
}
