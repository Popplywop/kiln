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

    public TextScreen(int width, int height)
    {
        Region = new Region(0, 0, width, height);
        _cells = [.. Enumerable.Range(0, height).Select(_ => Enumerable.Repeat(' ', width).ToArray())];
    }

    public Region Region { get; }
    public Theme Theme => Theme.Default;
    public ColorProfile ColorProfile => ColorProfile.TrueColor;
    public ResolvedLayout Layout { get; } = new();
    public CursorDescriptor? Cursor { get; private set; }

    public void Write(int col, int row, string text, Style style)
    {
        if (row < 0 || row >= _cells.Length) return;
        for (var i = 0; i < text.Length; i++)
        {
            var c = col + i;
            if (c >= 0 && c < _cells[row].Length) _cells[row][c] = text[i];
        }
    }

    public void WriteRawEscape(Region region, IRawEscapePayload payload) { }
    public void SetCursorDescriptor(CursorDescriptor cursor) => Cursor = cursor;

    public string[] Lines => [.. _cells.Select(r => new string(r).TrimEnd())];

    /// <summary>Draws <paramref name="widget"/> and also returns where it put the terminal cursor, if it did.</summary>
    public static (string[] Lines, CursorDescriptor? Cursor) DrawWithCursor(IWidget widget, int width, int height)
    {
        var screen = new TextScreen(width, height);
        widget.Render(screen);
        return (screen.Lines, screen.Cursor);
    }

    public static string[] Draw(IWidget widget, int width, int height)
    {
        var screen = new TextScreen(width, height);
        widget.Render(screen);
        return screen.Lines;
    }
}
