using System.Security.Cryptography;
using System.Text;

using ConsoleForge.Core;

using Kiln.Explorer;
using Kiln.Keys;

namespace Kiln.Tests.Keymap;

/// <summary>
/// What every key does, what the palette lists and what the help bar shows, with nothing in the settings, over thousands of
/// states of the window, against <c>DefaultKeys.txt</c>. The file was written by the key map as it was before keys could be
/// changed (0.1.10), so it proves that leaving <c>keys</c> out changes nothing. After a deliberate change to a default, write it
/// anew with <c>KILN_WRITE_KEYS=1 dotnet test --filter FullyQualifiedName~DefaultKeysTests</c> and read the difference.
/// </summary>
public class DefaultKeysTests
{
    [Fact]
    public void Without_keys_in_the_settings_every_key_does_what_it_did()
    {
        var file = Path.Combine(SourceDirectory(), "DefaultKeys.txt");
        var now = Report();
        if (Environment.GetEnvironmentVariable("KILN_WRITE_KEYS") == "1") File.WriteAllText(file, now);
        Assert.Equal(File.ReadAllText(file).ReplaceLineEndings("\n"), now);
    }

    private static string SourceDirectory([System.Runtime.CompilerServices.CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    private static string Report()
    {
        var text = new StringBuilder();
        foreach (var (name, basic) in Bases())
        {
            var lines = Describe(basic);
            text.Append("# ").Append(name).Append('\n');
            foreach (var line in lines) text.Append(line).Append('\n');
            // One thing changed at a time, as the difference it makes.
            foreach (var (what, changed) in Changes(basic))
            {
                var with = Describe(changed);
                var gone = lines.Except(with).ToList();
                var added = with.Except(lines).ToList();
                if (gone.Count + added.Count == 0) continue;
                text.Append("## ").Append(name).Append(", ").Append(what).Append('\n');
                foreach (var line in gone) text.Append("- ").Append(line).Append('\n');
                foreach (var line in added) text.Append("+ ").Append(line).Append('\n');
            }
            text.Append('\n');
        }

        // The combinations are too many to list, so only a hash of all they do is kept.
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var count = 0;
        foreach (var c in Combinations())
        {
            foreach (var line in Describe(c)) hash.AppendData(Encoding.UTF8.GetBytes(line + "\n"));
            count++;
        }
        return text.Append($"# {count} combinations\n{Convert.ToHexString(hash.GetHashAndReset())}\n").ToString();
    }

    private static List<(string Name, KeyContext Context)> Bases() =>
    [
        ("Editor", new KeyContext(Pane.Editor, false, false, false)),
        ("Editor with Vim", new KeyContext(Pane.Editor, false, false, false, Vim: VimMode.Normal)),
        ("Grid", new KeyContext(Pane.Results, false, false, true, OnGrid: true)),
        ("Plan", new KeyContext(Pane.Results, false, false, true, HasPlan: true, OnPlan: true, MissingIndex: true)),
        ("References", new KeyContext(Pane.Results, false, false, true, OnReferences: true, ReferenceSelected: true)),
        ("Another results tab", new KeyContext(Pane.Results, false, false, true)),
        ("Explorer", new KeyContext(Pane.Explorer, false, false, false, ExplorerShown: true, ExplorerAvailable: true, Node: ExplorerKind.Table)),
    ];

    private static IEnumerable<(string What, KeyContext Context)> Changes(KeyContext c)
    {
        yield return ("running", c with { Running = !c.Running });
        yield return ("selection", c with { HasSelection = !c.HasSelection });
        yield return ("rows", c with { HasRows = !c.HasRows });
        yield return ("can undo", c with { CanUndo = true });
        yield return ("can redo", c with { CanRedo = true });
        yield return ("finding", c with { Finding = true });
        yield return ("replacing", c with { Finding = true, Replacing = true });
        foreach (var mode in c.Focus == Pane.Editor ? Enum.GetValues<VimMode>() : [VimMode.Insert])
        {
            yield return ("vim " + mode, c with { Vim = mode, VimBusy = mode != VimMode.Normal });
            yield return ("vim " + mode + ", running", c with { Vim = mode, VimBusy = mode != VimMode.Normal, Running = true });
        }
        yield return ("vim off", c with { Vim = null });
        yield return ("explorer shown", c with { ExplorerShown = true });
        foreach (var kind in c.Focus == Pane.Explorer ? Enum.GetValues<ExplorerKind>() : [ExplorerKind.Table]) yield return ("on a " + kind, c with { ExplorerShown = true, Node = kind });
        yield return ("on nothing", c with { ExplorerShown = true, Node = null });
        yield return ("in no database", c with { ExplorerShown = true, Node = ExplorerKind.LinkedTable, NodeOffDatabase = true });
        yield return ("filtering the explorer", c with { ExplorerFiltering = true });
        yield return ("has plan", c with { HasPlan = !c.HasPlan });
        yield return ("missing index", c with { MissingIndex = !c.MissingIndex });
        yield return ("actual plan", c with { ActualPlan = true });
        yield return ("completing", c with { Completing = true });
        yield return ("explorer available", c with { ExplorerAvailable = true });
        yield return ("errors", c with { Errors = true });
        yield return ("error selected", c with { Errors = true, ErrorSelected = true });
        yield return ("grid filtered", c with { GridFiltered = true });
        yield return ("statistics", c with { Statistics = true });
        yield return ("has stats", c with { HasStats = true });
        yield return ("searching", c with { Searching = true });
        yield return ("debugging", c with { Debugging = true });
        yield return ("debugging, running", c with { Debugging = true, Running = true });
    }

    // Everything that changes what a key does, crossed; what only one pane looks at only in that pane.
    private static IEnumerable<KeyContext> Combinations()
    {
        bool[] both = [false, true];
        VimMode?[] modes = [null, .. Enum.GetValues<VimMode>().Select(m => (VimMode?)m)];
        foreach (var running in both)
        foreach (var debugging in both)
        foreach (var rich in both)
        foreach (var vim in modes)
        foreach (var busy in vim is null ? [false] : both)
        {
            var c = new KeyContext(Pane.Editor, running, rich, rich, CanUndo: rich, CanRedo: rich, Vim: vim, VimBusy: busy, ExplorerShown: rich, HasPlan: rich,
                ActualPlan: rich, Statistics: rich, HasStats: rich, Errors: rich, ExplorerAvailable: rich, Debugging: debugging);
            foreach (var selection in both)
            foreach (var undo in both)
            foreach (var bar in new[] { 0, 1, 2 })
                yield return c with { HasSelection = selection, CanUndo = undo, CanRedo = !undo, Finding = bar > 0, Replacing = bar > 1, Completing = bar == 0 && rich };
            foreach (var tab in new[] { 0, 1, 2 })
            foreach (var one in both)
            foreach (var two in both)
                yield return c with { Focus = Pane.Results, OnGrid = tab == 0, OnPlan = tab == 1, HasRows = one, GridFiltered = tab == 0 && two, MissingIndex = tab == 1 && two, Errors = rich || two, ErrorSelected = tab == 2 && two };
            if (vim is not (null or VimMode.Normal) || busy) continue;
            foreach (var kind in new ExplorerKind?[] { null }.Concat(Enum.GetValues<ExplorerKind>().Select(k => (ExplorerKind?)k)))
            foreach (var off in both)
            foreach (var filtering in both)
                yield return c with { Focus = Pane.Explorer, ExplorerShown = true, ExplorerAvailable = true, Node = kind, NodeOffDatabase = off, ExplorerFiltering = filtering };
        }
    }

    private static List<string> Describe(KeyContext c)
    {
        var map = KilnKeys.For(c);
        var lines = new List<string>();
        foreach (var does in Presses.Select(p => (p.Name, Message: map.Handle(p.Key))).Where(p => p.Message is not null).GroupBy(p => Text(p.Message!), p => p.Name))
            lines.Add($"{does.Key}: {string.Join(' ', does)}");
        foreach (var action in map.Actions)
            lines.Add($"palette: {action.Binding.HelpKey} | {action.Binding.HelpDescription} | {Text(action.Command()!.GetAwaiter().GetResult())}");
        lines.Add("help: " + string.Join(" · ", KilnKeys.Help(c).Where(b => b.Enabled).Select(b => b.HelpKey + " " + b.HelpDescription)));
        return lines;
    }

    private static string Text(IMsg message) => message.ToString()!;

    // Each key as a terminal delivers it, with every combination of modifiers.
    private static readonly List<(string Name, KeyMsg Key)> Presses = [.. AllPresses()];

    private static IEnumerable<(string, KeyMsg)> AllPresses()
    {
        var keys = new List<(string Name, ConsoleKey Key, char? Plain, char? Shifted)>();
        for (var c = 'a'; c <= 'z'; c++) keys.Add((c.ToString(), ConsoleKey.A + (c - 'a'), c, char.ToUpperInvariant(c)));
        for (var c = '0'; c <= '9'; c++) keys.Add((c.ToString(), ConsoleKey.D0 + (c - '0'), c, c));
        for (var f = 1; f <= 24; f++) keys.Add(("F" + f, ConsoleKey.F1 + (f - 1), null, null));
        keys.AddRange(
        [
            ("enter", ConsoleKey.Enter, '\r', '\r'), ("esc", ConsoleKey.Escape, '\x1b', '\x1b'), ("tab", ConsoleKey.Tab, '\t', '\t'), ("space", ConsoleKey.Spacebar, ' ', ' '),
            ("backspace", ConsoleKey.Backspace, '\b', '\b'), ("delete", ConsoleKey.Delete, null, null), ("insert", ConsoleKey.Insert, null, null),
            ("home", ConsoleKey.Home, null, null), ("end", ConsoleKey.End, null, null), ("pageUp", ConsoleKey.PageUp, null, null), ("pageDown", ConsoleKey.PageDown, null, null),
            ("up", ConsoleKey.UpArrow, null, null), ("down", ConsoleKey.DownArrow, null, null), ("left", ConsoleKey.LeftArrow, null, null), ("right", ConsoleKey.RightArrow, null, null),
            (",", ConsoleKey.OemComma, ',', '<'), (".", ConsoleKey.OemPeriod, '.', '>'), ("/", ConsoleKey.Divide, '/', '?'),
            ("-", ConsoleKey.Subtract, '-', '_'), ("+", ConsoleKey.Add, '+', '+'), ("*", ConsoleKey.Multiply, '*', '*'),
        ]);
        foreach (var c in "[]();:'\"=?!\\") keys.Add((c.ToString(), default, c, c));

        foreach (var (name, key, plain, shifted) in keys)
        {
            for (var mods = 0; mods < 8; mods++)
            {
                var (ctrl, alt, shift) = ((mods & 1) != 0, (mods & 2) != 0, (mods & 4) != 0);
                var c = shift ? shifted : plain;
                // Ctrl with a letter arrives as its control character, with other printable keys as no character at all.
                if (ctrl && c is { } typed && !char.IsControl(typed)) c = char.IsAsciiLetter(typed) ? (char)(char.ToLowerInvariant(typed) - 'a' + 1) : null;
                yield return ((ctrl ? "ctrl+" : "") + (alt ? "alt+" : "") + (shift ? "shift+" : "") + name, new KeyMsg(key, c, shift, alt, ctrl));
            }
        }
    }
}
