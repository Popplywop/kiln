using Kiln.Data.Scripting;

namespace Kiln.Settings;

/// <summary>What the text of <c>settings.json</c> says.</summary>
/// <param name="Settings">The settings: what the text sets and could be taken, defaults for the rest.</param>
/// <param name="Fault">Why the text could not be read at all, or null. The settings are then all defaults.</param>
/// <param name="Problems">What was not taken as written, or probably not meant.</param>
/// <param name="Root">The text's outermost object, for finding lines.</param>
internal sealed record SettingsReading(KilnSettings Settings, JsonFault? Fault, IReadOnlyList<SettingsProblem> Problems, JsonPart? Root)
{
    /// <summary>The fault or the problems at their lines, as the editor marks a script's errors.</summary>
    public IReadOnlyList<ScriptError> Errors => Fault is { } fault
        ? [new ScriptError(fault.Line, fault.Column, 0, Sentence(fault.Message))]
        : [.. Problems.Select(At).OrderBy(e => e.Line).ThenBy(e => e.IsWarning)];

    /// <summary>The first error with its line and how many more there are, for the status bar; null when all is well.</summary>
    public string? Summary
    {
        get
        {
            var errors = Errors;
            if (errors.Count == 0) return null;
            var first = errors.FirstOrDefault(e => !e.IsWarning) ?? errors[0];
            return $"line {first.Line}: {first.Message}" + (errors.Count > 1 ? $" ({errors.Count - 1} more)" : "");
        }
    }

    // The deepest part of the path that is written in the file: a problem may be about something left out.
    private ScriptError At(SettingsProblem problem)
    {
        var (line, start) = (1, 0);
        var part = Root;
        foreach (var name in problem.Path)
        {
            if (part?.Member(name) is not { } member) break;
            (line, start, part) = (member.Line, member.NameStart, member.Value);
        }
        return new ScriptError(line, 1, start, problem.Message, problem.IsWarning);
    }

    private static string Sentence(string message) => message.Length == 0 ? message : char.ToUpperInvariant(message[0]) + message[1..] + ".";
}
