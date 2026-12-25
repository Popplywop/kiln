using ConsoleForge.Layout;
using ConsoleForge.Styling;
using ConsoleForge.Widgets;

using Kiln.Editor;
using Kiln.Keys;

namespace Kiln.Views;

/// <summary>The find bar under the editor: one row to search, a second to replace.</summary>
internal static class FindBar
{
    /// <summary>The bar's rows, as many as <paramref name="rows"/> allows.</summary>
    public static IReadOnlyList<IWidget> Render(KilnModel m, FindState f, EditorState editor, bool focused, int rows)
    {
        var summary = f.Summary(editor.Text) + (f.Wrapped && f.Matches.Count > 0 ? " ↻" : "");
        var find = new Container(Axis.Horizontal,
        [
            new TextBlock(" Find ", Theming.Muted) { Wrap = false, Width = SizeConstraint.Fixed(6) },
            new TextInput(f.Query, "search") { HasFocus = focused && f.Field == FindField.Find },
            new TextBlock($" {summary} ", Theming.Muted) { Wrap = false, Width = SizeConstraint.Auto },
            Toggle("Aa", f.Options.MatchCase),
            Toggle("W", f.Options.WholeWord),
        ])
        { Height = SizeConstraint.Fixed(1) };
        if (rows < 2) return [find];

        var replace = new Container(Axis.Horizontal,
        [
            new TextBlock(" With ", Theming.Muted) { Wrap = false, Width = SizeConstraint.Fixed(6) },
            new TextInput(f.Replacement, "replace with") { HasFocus = focused && f.Field == FindField.Replace },
            new TextBlock($" {m.KeyLine(KeySurface.Window, (null, "enter replace"), (KeyCommands.ReplaceAll, "all"))} ", Theming.Muted) { Wrap = false, Width = SizeConstraint.Auto },
        ])
        { Height = SizeConstraint.Fixed(1) };
        return [find, replace];
    }

    private static IWidget Toggle(string label, bool on) =>
        new TextBlock($" [{label}]", on ? Theming.Accent : Theming.Muted) { Wrap = false, Width = SizeConstraint.Auto };
}
