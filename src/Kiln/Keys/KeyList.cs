using System.Text;

using Kiln.Settings;

namespace Kiln.Keys;

/// <summary>Every command with its keys and what it does, as text: <c>kiln --keys</c>, <c>:keys</c> and the palette's "list every key".</summary>
internal static class KeyList
{
    /// <summary>The areas in the order the list has them, which is the order of the documentation, with their titles.</summary>
    public static IReadOnlyList<(string Area, string Title)> Areas { get; } =
    [
        ("run", "Run"), ("edit", "Edit"), ("find", "Find and replace"), ("error", "Errors"), ("file", "Files"), ("buffer", "Buffers"), ("connection", "Connections"),
        ("transaction", "Transactions"), ("pane", "Panes"), ("results", "Results"), ("grid", "Results grid"), ("cellViewer", "Cell viewer"), ("plan", "Execution plan"), ("stats", "Statistics"), ("references", "References"),
        ("explorer", "Object explorer"), ("debug", "Debugger"), ("activity", "Activity monitor"), ("history", "Query history"), ("settings", "Settings"), ("palette", "Command palette"), ("help", "Help"), ("app", "Kiln"),
    ];

    /// <summary>The list with the keys <paramref name="settings"/> leave in use, a <c>*</c> at those they change, and what is wrong in them.</summary>
    /// <param name="settings">The settings.</param>
    /// <param name="path">Where they are, to say where to change a key.</param>
    public static string Text(KilnSettings settings, string path)
    {
        var table = settings.Keys.Table;
        var text = new StringBuilder();
        text.Append("Every command, its keys and what it does. Change them under \"keys\" in ").Append(path).Append(":\n\n");
        text.Append("  \"keys\": { \"run.script\": [\"f5\", \"ctrl+e\"], \"app.quit\": [] }\n");

        var problems = KeySettings.Problems(settings);
        if (problems.Count > 0)
        {
            text.Append("\nTo look at in the settings\n");
            foreach (var problem in problems) text.Append("  ").Append(string.Join('.', problem.Path.Skip(1).DefaultIfEmpty(KeySettings.Property))).Append(": ").Append(problem.Message).Append('\n');
        }

        var rows = KeyCommands.All.Select(c => (Command: c, Keys: string.Join(", ", table.InUse(c, settings.Vim).Select(KeyText.Setting)))).ToList();
        var nameWidth = rows.Max(r => r.Command.Name.Length);
        var keyWidth = Math.Min(36, rows.Max(r => r.Keys.Length));
        foreach (var (area, title) in Areas)
        {
            text.Append('\n').Append(title).Append('\n');
            foreach (var (command, keys) in rows.Where(r => r.Command.Area == area))
                text.Append(table.IsSet(command) ? "* " : "  ").Append(command.Name.PadRight(nameWidth)).Append("  ").Append(keys.PadRight(keyWidth)).Append("  ").Append(command.About).Append('\n');
        }
        if (table.IsCustom) text.Append("\n* changed in the settings\n");
        return text.ToString();
    }
}
