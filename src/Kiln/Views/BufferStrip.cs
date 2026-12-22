using ConsoleForge.Layout;
using ConsoleForge.Styling;

namespace Kiln.Views;

/// <summary>
/// The row of buffer tabs drawn in the editor box's top edge: number, name, a dot for unsaved changes
/// and a triangle for a running query, with the buffer in front as a reversed chip. When the tabs do not
/// fit, a window of them around the active one is shown with the count of the hidden ones at each end.
/// </summary>
internal static class BufferStrip
{
    /// <summary>Longest name shown whole; longer ones end in an ellipsis.</summary>
    public const int MaxName = 18;

    private const string Separator = "│";

    private readonly record struct Piece(string Text, Style Style, int Width, int Tab = -1);

    /// <summary>
    /// Columns the strip may take in the editor box's top edge, and what is shown at its right-hand end (empty when
    /// there is no room for it): the buffer's server and database, or the database alone when that is all that fits.
    /// Between the corners, a border cell each side; it keeps a cell of its own and gives way when tabs need the room.
    /// </summary>
    public static (int Budget, string Right) Budget(KilnModel m)
    {
        var room = m.Width - (m.ExplorerShown ? m.ExplorerWidth : 0) - 4;
        var right = RightTitle(m, room, Math.Min(room, 24));
        return (room - (right.Length > 0 ? right.Length + 1 : 0), right);
    }

    /// <summary>
    /// The buffer's <c>server · database</c> for the right-hand end of the editor's top edge, or just the database,
    /// or nothing, whichever leaves at least <paramref name="keep"/> of the <paramref name="room"/> to what is on the left.
    /// </summary>
    public static string RightTitle(KilnModel m, int room, int keep)
    {
        if (m.Info is not { Database.Length: > 0 } info) return "";
        foreach (var candidate in new[] { $" {info.Server} · {info.Database} ", $" {info.Database} " })
            if (room - candidate.Length - 1 >= keep) return candidate;
        return "";
    }

    /// <summary>The strip for <paramref name="tabs"/> in at most <paramref name="width"/> columns.</summary>
    public static StyledText Build(IReadOnlyList<BufferTab> tabs, int width)
    {
        if (Layout(tabs, width) is not var (lo, hi, squeeze, counts)) return new StyledText([]);
        return Compose(tabs, lo, hi, squeeze, counts);
    }

    /// <summary>
    /// The index (0-based, in <paramref name="tabs"/>) of the tab drawn at column <paramref name="x"/> of the strip built
    /// for <paramref name="width"/>, or -1 when that column is a separator, a count of hidden tabs or past the end.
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
            // Two plain tabs side by side need a line between them; the chip is its own edge.
            if (i > lo && !tab.Active && !tabs[i - 1].Active) yield return Of(Separator, Theming.Muted);

            var chip = tab.Active ? Theming.Accent.Reverse(true) : Theming.Muted;
            yield return Of($" {tab.Number} {Shorten(tab.Name, squeeze)}", chip, i);
            // A buffer on another server than the one in front says which, so a query is never run against the wrong one by a glance.
            if (tab.OtherServer is { } server) yield return Of(" @" + ShortServer(server), chip, i);
            if (tab.Dirty) yield return Of(" ●", tab.Active ? chip : Theming.Warning, i);
            if (tab.Running) yield return Of(" ▶", tab.Active ? chip : Theming.Success, i);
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
