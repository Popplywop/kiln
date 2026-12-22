using ConsoleForge.Core;
using ConsoleForge.Layout;
using ConsoleForge.Styling;
using ConsoleForge.Widgets;

using Kiln.Data.Connections;

namespace Kiln.Views;

/// <summary>The two questions of the safety features: a transaction left open, and a statement that destroys data.</summary>
internal static class SafetyView
{
    private const int Shown = 8;

    private static string Verb(PendingAction then) => then switch
    {
        QuitAction => "quit",
        CloseBufferAction => "close",
        SwitchConnectionAction => "switch",
        _ => "go on",
    };

    /// <summary>"A transaction is open": which buffers, and what each answer does.</summary>
    public static IWidget Transactions(KilnModel m, ConfirmTransactionOverlay o)
    {
        var verb = Verb(o.Then);
        var all = m.AllBuffers;
        var open = all.Select((b, i) => (Buffer: b, Number: i + 1)).Where(x => o.BufferIds.Contains(x.Buffer.Id)).ToList();
        var lines = new List<IWidget>();
        if (open is [var one])
        {
            lines.Add(new TextBlock($"{one.Buffer.Editor.DisplayName} has an open transaction (TRAN {one.Buffer.OpenTransactions}).") { Wrap = false });
        }
        else
        {
            lines.Add(new TextBlock($"{open.Count} buffers have an open transaction:") { Wrap = false });
            lines.AddRange(open.Take(Shown).Select(x => (IWidget)new TextBlock($" {x.Number}  {x.Buffer.Editor.DisplayName}  TRAN {x.Buffer.OpenTransactions}", Theming.Warning) { Wrap = false }));
            if (open.Count > Shown) lines.Add(new TextBlock($" … and {open.Count - Shown} more", Theming.Muted) { Wrap = false });
        }
        lines.Add(new TextBlock($"[c] commit and {verb}   [r] roll back and {verb}", Theming.Muted) { Wrap = false });
        lines.Add(new TextBlock($"[a] {verb} anyway (rolls back)   [esc] cancel", Theming.Muted) { Wrap = false });
        return OverlayView.Dialog(m, "Open transaction", new Container(Axis.Vertical, [.. lines]), 66, lines.Count + 2, dim: true);
    }

    /// <summary>"These statements can destroy data": each with its line, and the two answers.</summary>
    public static IWidget Dangerous(KilnModel m, ConfirmDangerousOverlay o)
    {
        var where = m.Env == ConnectionEnvironment.None ? "" : $" on {m.Env.Label()}";
        var lines = new List<IWidget>
        {
            new TextBlock($"{(o.Statements.Count == 1 ? "This statement" : $"These {o.Statements.Count} statements")} can destroy data{where}:") { Wrap = false },
        };
        foreach (var d in o.Statements.Take(Shown))
        {
            lines.Add(new TextBlock(new StyledText(
            [
                new StyledSpan($" {d.Line,5}  {d.Description}", Theming.Warning),
                new StyledSpan("  " + d.Text, Style.Default),
            ])) { Wrap = false });
        }
        if (o.Statements.Count > Shown) lines.Add(new TextBlock($" … and {o.Statements.Count - Shown} more", Theming.Muted) { Wrap = false });
        lines.Add(new TextBlock("[r] run anyway   [c] cancel", Theming.Muted) { Wrap = false });
        return OverlayView.Dialog(m, "Dangerous statements", new Container(Axis.Vertical, [.. lines]), 90, lines.Count + 2, dim: true);
    }
}
