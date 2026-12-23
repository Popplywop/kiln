using ConsoleForge.Layout;
using ConsoleForge.Styling;
using ConsoleForge.Widgets;

namespace Kiln.Views;

/// <summary>
/// Lines of text, one of them drawn as a selected row: a <c>TextBlock</c> for the rows Kiln draws itself (the debugger's
/// tabs, the Messages cursor, a form's choice) that marks its row as <c>List</c> and <c>Table</c> mark theirs.
/// </summary>
/// <remarks>
/// The row's style is resolved while drawing, with <c>Theme.ResolveSelectedRow</c>, because only the render context knows
/// the terminal's colour profile: below 256 colours the theme's subtle row background is reverse video instead, and a row
/// built in <c>View</c> would have to guess. Each span keeps its own colour over the row's background.
/// </remarks>
/// <param name="Lines">The lines, top first.</param>
/// <param name="Selected">Index into <paramref name="Lines"/> of the selected row, or -1 for none.</param>
/// <param name="Active">Whether the pane has the keys: the focused row's background, else the dimmer inactive one.</param>
internal sealed record RowBlock(IReadOnlyList<StyledText> Lines, int Selected, bool Active) : IMeasurable
{
    /// <inheritdoc/>
    public Style Style => Style.Default;

    /// <inheritdoc/>
    public SizeConstraint Width { get; init; } = SizeConstraint.Auto;

    /// <inheritdoc/>
    public SizeConstraint Height { get; init; } = SizeConstraint.Auto;

    /// <inheritdoc/>
    public void Render(IRenderContext ctx) => Block(ctx.Theme.ResolveSelectedRow(Active, ctx.ColorProfile)).Render(ctx);

    /// <inheritdoc/>
    // The row's style changes no width, so the block is measured without it.
    public Size Measure(int availableWidth, int availableHeight) => Block(null).Measure(availableWidth, availableHeight);

    private TextBlock Block(Style? row)
    {
        var spans = new List<StyledSpan>();
        for (var i = 0; i < Lines.Count; i++)
        {
            if (i > 0) spans.Add(new StyledSpan("\n"));
            foreach (var s in Lines[i].Spans)
                spans.Add(row is { } r && i == Selected ? new StyledSpan(s.Text, r.Inherit(s.Style)) : s);
        }
        return new TextBlock(new StyledText(spans)) { Wrap = false, Width = Width, Height = Height };
    }
}
