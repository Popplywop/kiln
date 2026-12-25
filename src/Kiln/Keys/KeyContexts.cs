using ConsoleForge.Core;

using Kiln.Explorer;

namespace Kiln.Keys;

/// <summary>
/// The states the window can be in, as far as they decide which commands work together: what conflicts, and what a typed key could
/// reach, is worked out by asking every command in each of them rather than from a list of pairs somebody keeps.
/// </summary>
internal static class KeyContexts
{
    /// <summary>
    /// The states. Where something only makes a command available and takes none away (a selection, rows, an error to go to), it is
    /// there in all of them, since the question is what can work at the same time.
    /// </summary>
    public static IReadOnlyList<KeyContext> All { get; } = [.. Enumerate()];

    private static IEnumerable<KeyContext> Enumerate()
    {
        bool[] both = [false, true];
        foreach (var running in both)
        foreach (var debugging in both)
        {
            var c = new KeyContext(Pane.Editor, running, HasSelection: true, HasRows: true, CanUndo: true, CanRedo: true, ExplorerShown: true, ExplorerAvailable: true,
                HasPlan: true, ActualPlan: true, Statistics: true, HasStats: true, Errors: true, Debugging: debugging);

            foreach (var (mode, busy) in new (VimMode?, bool)[] { (null, false), (VimMode.Normal, false), (VimMode.Normal, true), (VimMode.Insert, true), (VimMode.Visual, true), (VimMode.VisualLine, true), (VimMode.CommandLine, true), (VimMode.Search, true) })
            {
                var editor = c with { Vim = mode, VimBusy = busy };
                yield return editor;
                yield return editor with { Completing = true };
                yield return editor with { Finding = true };
                yield return editor with { Finding = true, Replacing = true };
            }

            var results = c with { Focus = Pane.Results };
            yield return results with { OnGrid = true, GridFiltered = true };
            yield return results with { OnPlan = true, MissingIndex = true };
            yield return results with { ErrorSelected = true };
            yield return results with { OnWatch = true };
            yield return results with { OnCallStack = true };

            var explorer = c with { Focus = Pane.Explorer };
            foreach (var kind in Enum.GetValues<ExplorerKind>())
            {
                yield return explorer with { Node = kind, ExplorerFiltered = true };
                yield return explorer with { Node = kind, NodeOffDatabase = true };
            }
            yield return explorer with { ExplorerFiltering = true };

            foreach (var surface in Enum.GetValues<KeySurface>())
                if (surface != KeySurface.Window) yield return results with { Surface = surface, OnWatch = surface == KeySurface.WatchRows };
        }
    }
}
