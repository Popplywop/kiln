using System.Collections.Immutable;

using ConsoleForge.Core;

using Kiln.Data.Debugging;
using Kiln.Debugging;
using Kiln.Editor;
using Kiln.Keys;
using Kiln.Results;

namespace Kiln;

// The debugger's frames as the window shows them. A procedure or function stepped into is shown in the buffer's own
// editor area, read-only and titled "dbo.proc (debug)": the debug session, its results and its transaction belong to the
// script's buffer, so the module's text takes the editor's place there (the script's editor is kept on the session) rather
// than opening a buffer of its own. The Call stack tab picks which frame the editor and Locals show; execution stays in the
// top one. Breakpoints in modules are the window's, by server and module, so they outlast the session.
internal sealed partial record KilnModel
{
    /// <summary>Breakpoints set in procedures and functions, by <see cref="ModuleBreakpointKey"/>; kept for the whole run of Kiln.</summary>
    public ImmutableDictionary<string, ImmutableSortedSet<int>> ModuleBreakpoints { get; init; } = ImmutableDictionary<string, ImmutableSortedSet<int>>.Empty;

    // A module is only the same module on the same server.
    private string ModuleBreakpointKey(string module) => (ServerKey ?? "") + "|" + module;

    /// <summary>The breakpoints the interpreter stops at: the buffer's, and those in modules on this buffer's server.</summary>
    internal DebugBreakpoints DebugBreakpointSet
    {
        get
        {
            var prefix = (ServerKey ?? "") + "|";
            var modules = ModuleBreakpoints
                .Where(kv => kv.Key.StartsWith(prefix, StringComparison.Ordinal) && !kv.Value.IsEmpty)
                .ToDictionary(kv => kv.Key[prefix.Length..], kv => (IReadOnlySet<int>)kv.Value);
            return new DebugBreakpoints(Debugger.Breakpoints, modules);
        }
    }

    /// <summary>The breakpoints of the text the editor shows: a module's while it shows one, else the buffer's.</summary>
    internal ImmutableSortedSet<int> ShownBreakpoints =>
        Debugger.Session?.ShownModule is { } module ? ModuleBreakpoints.GetValueOrDefault(ModuleBreakpointKey(module)) ?? [] : Debugger.Breakpoints;

    /// <summary>The frame the editor and the Locals tab show.</summary>
    internal DebugFrame? ShownDebugFrame
    {
        get
        {
            if (Debugger.Session is not { } s) return null;
            var frames = s.State.Frames;
            return frames[s.ShownFrame is { } i && i < frames.Count ? i : frames.Count - 1];
        }
    }

    // The editor shows the text of the frame that is shown: the module's, or the script's own editor back.
    private KilnModel WithFrameShown()
    {
        if (Debugger.Session is not { } s || ShownDebugFrame is not { } frame) return this;
        var module = frame.Program.Module;
        if (module?.Key == s.ShownModule) return this;

        var editors = s.ModuleEditors;
        var script = s.ScriptEditor;
        if (s.ShownModule is { } shown) editors = editors.SetItem(shown, Editor);
        else script = Editor;

        EditorState next;
        if (module is null)
        {
            next = script!;
            script = null;
        }
        else
        {
            next = editors.TryGetValue(module.Key, out var kept) ? kept : ModuleEditor(module);
        }
        return this with
        {
            Editor = next,
            Debugger = Debugger with { Session = s with { ShownModule = module?.Key, ScriptEditor = script, ModuleEditors = editors } },
        };
    }

    // Read-only by the debugger's rule (no edits while debugging) and never saved: it has no path, and Save refuses it.
    // Coloured here rather than by a command, so no late highlight for it can land on the script's editor once that is back.
    private EditorState ModuleEditor(DebugModule module)
    {
        var editor = Editor.Replaced(null, module.Definition) with { Title = module.DisplayName + " (debug)" };
        return editor.WithHighlight(editor.Version, Highlighting.Compute(editor.FullText));
    }

    // When the session ends the buffer gets its own editor back.
    private EditorState ScriptEditorBack(DebugSession s) => s.ScriptEditor ?? Editor;

    /// <summary>What Save says while the editor shows a module.</summary>
    internal const string ModuleNotSaved = "The editor is showing a procedure's text from the server while debugging; it is not saved.";

    /// <summary>Whether the editor is showing a module's text rather than the buffer's.</summary>
    internal bool ShowingModule => Debugger.Session?.ShownModule is not null;

    // ── The Call stack tab ───────────────────────────────────────────────────

    /// <summary>Shows the frame at <paramref name="row"/> of the Call stack tab (0 is the top) in the editor and the Locals tab.</summary>
    private Step ShowFrame(int row)
    {
        if (Debugger.Session is not { } s) return Say("Not debugging.");
        var frames = s.State.Frames;
        if (row < 0 || row >= frames.Count) return this;
        var index = frames.Count - 1 - row;
        var model = (this with
        {
            Debugger = Debugger with { Session = s with { ShownFrame = index == frames.Count - 1 ? null : index }, Locals = new ListState() },
        }).WithFrameShown();
        var frame = frames[index];
        if (frame.Current?.Span is { } span) model = model with { Editor = model.Editor.GoToLine(span.StartLine) };
        return index == frames.Count - 1
            ? model.Say($"Showing {frame.Program.Name}, where execution is.")
            : model.Say($"Showing {frame.Program.Name} at line {frame.Current?.Span?.StartLine}; execution stays in {frames[^1].Program.Name}.");
    }

    private Step CallStackKey(KeyMsg key)
    {
        return this with { Debugger = Debugger with { CallStack = CallStackList.HandleKey(key) } };
    }

    private ListState CallStackList => DebugList(Debugger.CallStack, Debugger.Session?.State.Frames.Count ?? 0);

    private Step ShowSelectedFrame()
    {
        var list = CallStackList;
        return (this with { Debugger = Debugger with { CallStack = list } }).ShowFrame(list.SelectedIndex);
    }

    private Step ShowCallStack()
    {
        if (!Debugging) return Say("Not debugging.");
        return this with { Results = Results.WithTab(ResultsTab.CallStack), Focus = Pane.Results };
    }

    // ── Breakpoints in modules ───────────────────────────────────────────────

    private Step ToggleModuleBreakpoint(string module, int line)
    {
        if (line < 1 || line > Editor.Text.Lines.Count) return Say($"No line {line}.", error: true);
        var key = ModuleBreakpointKey(module);
        var lines = ModuleBreakpoints.GetValueOrDefault(key) ?? [];
        var set = lines.Contains(line) ? lines.Remove(line) : lines.Add(line);
        var name = Debugger.Session?.State.Frames.Select(f => f.Program).FirstOrDefault(p => p.Module?.Key == module)?.Name ?? module;
        return (this with { ModuleBreakpoints = set.IsEmpty ? ModuleBreakpoints.Remove(key) : ModuleBreakpoints.SetItem(key, set) })
            .Say(set.Contains(line) ? $"Breakpoint on line {line} of {name}." : $"Breakpoint on line {line} of {name} removed.");
    }
}
