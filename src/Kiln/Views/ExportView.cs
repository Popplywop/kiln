using ConsoleForge.Core;
using ConsoleForge.Layout;
using ConsoleForge.Styling;
using ConsoleForge.Widgets;

using Kiln.Data.Export;

namespace Kiln.Views;

/// <summary>The export file prompt.</summary>
internal static class ExportView
{
    /// <summary>The dialog for <paramref name="o"/>.</summary>
    public static IWidget Render(KilnModel m, ExportPathOverlay o)
    {
        var label = ResultExporter.Label(o.Format);
        var path = o.Path.Value;
        IWidget status = o switch
        {
            { ConfirmOverwrite: true } => new TextBlock($" {System.IO.Path.GetFileName(path)} exists. Overwrite? [y]es · [n]o", Theming.Warning) { Wrap = false },
            { Writing: true } => new TextBlock(" writing… (esc leaves it running)", Theming.Muted) { Wrap = false },
            { Error: { } error } => new TextBlock(" " + error, Theming.Error) { Wrap = false },
            _ => new TextBlock(" Never overwrites without asking. UTF-8, no BOM.", Theming.Muted) { Wrap = false },
        };
        return OverlayView.Dialog(m, $"Export {label} to file",
            new Container(Axis.Vertical,
            [
                new TextInput(o.Path, "path/to/results" + ResultExporter.Extension(o.Format)) { HasFocus = !o.Writing && !o.ConfirmOverwrite },
                status,
                new TextBlock("enter to write · esc to cancel", Theming.Muted),
            ]),
            78, 6);
    }
}
