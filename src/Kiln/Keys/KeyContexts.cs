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

    /// <summary>Those of <see cref="All"/> there are with Vim's keys on, or with them off.</summary>
    public static IReadOnlyList<KeyContext> With(bool vim) => vim ? WithVim : WithoutVim;

    private static readonly IReadOnlyList<KeyContext> WithVim = [.. All.Where(c => c.Vim is not null)];
    private static readonly IReadOnlyList<KeyContext> WithoutVim = [.. All.Where(c => c.Vim is null)];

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

            // The other panes read Vim's keys alike in all of its modes.
            foreach (var other in new[] { c, c with { Vim = VimMode.Normal } })
            {
                var results = other with { Focus = Pane.Results };
                yield return results with { OnGrid = true, GridFiltered = true };
                yield return results with { OnPlan = true, MissingIndex = true };
                yield return results with { OnReferences = true, Searching = true };
                yield return results with { OnReferences = true, ReferenceSelected = true, Searching = true };
                yield return results with { ErrorSelected = true };
                yield return results with { OnWatch = true };
                yield return results with { OnCallStack = true };

                var explorer = other with { Focus = Pane.Explorer };
                foreach (var kind in Enum.GetValues<ExplorerKind>())
                {
                    yield return explorer with { Node = kind, ExplorerFiltered = true };
                    yield return explorer with { Node = kind, NodeOffDatabase = true };
                }
                yield return explorer with { ExplorerFiltering = true, ExplorerFiltered = true };

                // A dialog opens over any pane, and over an editor in any of Vim's modes, none of which is anything to its keys.
                foreach (var surface in Enum.GetValues<KeySurface>().Where(s => s != KeySurface.Window))
                {
                    yield return results with { Surface = surface, OnWatch = surface == KeySurface.WatchRows };
                    yield return other with { Surface = surface };
                }
            }
            foreach (var surface in Enum.GetValues<KeySurface>().Where(s => s != KeySurface.Window))
                yield return c with { Surface = surface, Vim = VimMode.Insert, VimBusy = true };
        }
    }
}
