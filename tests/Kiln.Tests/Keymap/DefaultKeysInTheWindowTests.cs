using System.Security.Cryptography;
using System.Text;

using ConsoleForge.Core;

namespace Kiln.Tests.Keymap;

/// <summary>
/// What every key a terminal can send does to the whole window, where something else than the key map reads it: dialogs, lines
/// of text, tabs and the connect screen. With nothing in the settings it is what <c>DefaultKeysInTheWindow.txt</c> says, which was
/// written by Kiln as it was before keys could be changed (0.1.10). After a deliberate change, write it anew with <c>KILN_WRITE_KEYS=1</c>.
/// </summary>
public class DefaultKeysInTheWindowTests
{
    [Fact]
    public void Without_keys_in_the_settings_every_dialog_reads_its_keys_as_it_did()
    {
        var file = Path.Combine(SourceDirectory(), "DefaultKeysInTheWindow.txt");
        var now = Report();
        if (Environment.GetEnvironmentVariable("KILN_WRITE_KEYS") == "1") File.WriteAllText(file, now);
        Assert.Equal(File.ReadAllText(file).ReplaceLineEndings("\n"), now);
    }

    private static string SourceDirectory([System.Runtime.CompilerServices.CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    private static readonly string[] Names =
    [
        "find", "replace", "find while running", "list open", "buffers", "vim insert", "vim command", "grid", "grid filtering", "grid filtered", "grid filtered, running", "cell", "messages error", "plan",
        "watch", "watch rows", "watch rows filter", "watch rows cell", "call stack", "explorer", "explorer filtering", "explorer filtered", "activity", "activity detail", "activity kill", "history typing",
        "connect empty", "connect list", "connect delete", "connect edit", "connect password", "connect failed", "connecting", "connect from a buffer", "switching",
    ];

    private static string Report()
    {
        var keys = TerminalKeys.Keys();
        var states = WindowStates.All();
        var text = new StringBuilder();
        foreach (var name in Names)
        {
            var state = states[name];
            var before = WindowStates.Digest(state, null);
            var does = new Dictionary<string, List<string>>();
            foreach (var (bytes, key) in keys)
            {
                var (after, cmd) = state.Update(key);
                var what = WindowStates.Digest((KilnModel)after, cmd);
                if (what == before) continue;
                if (!does.TryGetValue(what, out var list)) does[what] = list = [];
                list.Add(Show(bytes));
            }
            text.Append("# ").Append(name).Append(", ").Append(does.Values.Sum(l => l.Count)).Append(" keys do ").Append(does.Count).Append(" things\n");
            // A key that types is one of hundreds: only what a few keys do alike is listed, and a hash of the rest.
            var rest = new StringBuilder();
            foreach (var (what, list) in does)
            {
                if (list.Count is < 4 or > 24) rest.Append(what).Append('<').AppendJoin(' ', list).Append('\n');
                else text.Append(string.Join(' ', list)).Append(" -> ").Append(Difference(before, what)).Append('\n');
            }
            text.Append("rest ").Append(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rest.ToString())))[..16]).Append("\n\n");
        }
        return text.ToString();
    }

    private static string Show(string bytes) => string.Concat(bytes.Select(c => c is < '!' or > '~' ? $"<{(int)c:x2}>" : c.ToString()));

    private static string Difference(string before, string after)
    {
        var (a, b) = (before.Split('\n'), after.Split('\n'));
        return string.Join(", ", b.Where((part, i) => part != a[i]));
    }
}
