using ConsoleForge.Layout;
using ConsoleForge.Styling;

namespace Kiln.Tests.Views;

/// <summary>
/// An <see cref="IRenderContext"/> that collects what a widget tree writes into rows of text, so a
/// view test can read the screen. Writes outside the region are an error, as a real frame would clip them.
/// </summary>
internal sealed class TextScreen : IRenderContext
{
    private readonly char[][] _cells;
    private readonly Style[][] _styles;

    public TextScreen(int width, int height, Theme? theme = null, ResolvedLayout? layout = null, ColorProfile profile = ColorProfile.TrueColor)
    {
        ColorProfile = profile;
        Layout = layout ?? new ResolvedLayout();
        Theme = theme ?? Theme.Default;
        Region = new Region(0, 0, width, height);
        _cells = [.. Enumerable.Range(0, height).Select(_ => Enumerable.Repeat(' ', width).ToArray())];
        _styles = [.. Enumerable.Range(0, height).Select(_ => new Style[width])];
    }

    public Region Region { get; }
    public Theme Theme { get; }
    public ColorProfile ColorProfile { get; }
    public ResolvedLayout Layout { get; }
    public CursorDescriptor? Cursor { get; private set; }

    public void Write(int col, int row, string text, Style style)
    {
        if (row < 0 || row >= _cells.Length) return;
        for (var i = 0; i < text.Length; i++)
        {
            var c = col + i;
            if (c >= 0 && c < _cells[row].Length)
            {
                _cells[row][c] = text[i];
                _styles[row][c] = style;
            }
        }
    }

    public void WriteRawEscape(Region region, IRawEscapePayload payload) { }
    public void SetCursorDescriptor(CursorDescriptor cursor) => Cursor = cursor;

    /// <summary>The style last written to a cell.</summary>
    public Style StyleAt(int col, int row) => _styles[row][col];

    /// <summary>Whether any cell was written in reverse video.</summary>
    public bool AnyReverse => _styles.Any(row => row.Any(IsReverse));

    /// <summary>
    /// Whether <paramref name="style"/> draws in reverse video. <c>Style</c> has no public read-back for it, so this reads
    /// the SGR codes it renders with (attributes only), where 7 is reverse.
    /// </summary>
    public static bool IsReverse(Style style)
    {
        var sgr = style.Render("x", ColorProfile.NoColor);
        for (var at = sgr.IndexOf("\e[", StringComparison.Ordinal); at >= 0; at = sgr.IndexOf("\e[", at + 2, StringComparison.Ordinal))
        {
            var end = sgr.IndexOf('m', at);
            if (end > at && sgr[(at + 2)..end].Split(';').Contains("7")) return true;
        }
        return false;
    }

    public string[] Lines => [.. _cells.Select(r => new string(r).TrimEnd())];

    /// <summary>Draws <paramref name="widget"/> and also returns where it put the terminal cursor, if it did.</summary>
    public static (string[] Lines, CursorDescriptor? Cursor) DrawWithCursor(IWidget widget, int width, int height)
    {
        var screen = new TextScreen(width, height);
        widget.Render(screen);
        return (screen.Lines, screen.Cursor);
    }

    /// <summary>Draws <paramref name="widget"/> and returns the screen itself, for tests that look at styles.</summary>
    public static TextScreen Paint(IWidget widget, int width, int height, Theme? theme = null, ColorProfile profile = ColorProfile.TrueColor)
    {
        var screen = new TextScreen(width, height, theme, profile: profile);
        widget.Render(screen);
        return screen;
    }

    public static string[] Draw(IWidget widget, int width, int height)
    {
        var screen = new TextScreen(width, height);
        widget.Render(screen);
        return screen.Lines;
    }

    /// <summary>
    /// Like <see cref="Paint"/> but with the layout resolved first, which a widget anchored to another
    /// by key (a Popup) needs to know where to go.
    /// </summary>
    public static TextScreen PaintLaidOut(IWidget widget, int width, int height, Theme? theme = null)
    {
        var screen = new TextScreen(width, height, theme, LayoutEngine.Resolve(widget, width, height));
        widget.Render(screen);
        return screen;
    }

    /// <summary>The rows of <see cref="PaintLaidOut"/>.</summary>
    public static string[] DrawLaidOut(IWidget widget, int width, int height) => PaintLaidOut(widget, width, height).Lines;
}
