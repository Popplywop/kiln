using ConsoleForge.Core;

using Kiln.Editor;
using Kiln.Keys;

namespace Kiln;

internal sealed partial record KilnModel
{
    /// <summary>
    /// Starts formatting the selection (<paramref name="selection"/> and one is made), or the whole
    /// script. The work is a command; <see cref="OnFormatted"/> applies what it finds.
    /// </summary>
    internal Step Format(bool selection)
    {
        if (Focus != Pane.Editor) return this;
        if (NotAScript() is { } refused) return refused;
        if (Debugging) return Say(ReadOnlyWhileDebugging);
        if (string.IsNullOrWhiteSpace(Editor.FullText)) return Say("Nothing to format.");
        return (this, Formatting.Run(PlanFormat(selection), ActiveId));
    }

    /// <summary>What a format command would format: the selection if <paramref name="selection"/> and there is one, else everything.</summary>
    internal FormatRequest PlanFormat(bool selection)
    {
        var t = Editor.Text;
        int? from = null, to = null;
        if (selection && t.HasSelection)
        {
            from = Editor.OffsetOf(t.SelectionStart.Row, t.SelectionStart.Col);
            to = Editor.OffsetOf(t.SelectionEnd.Row, t.SelectionEnd.Col);
        }
        return new FormatRequest(Editor.Version, Editor.FullText, from, to, StoredSettings.Format.ToOptions());
    }

    /// <summary>
    /// Puts a formatter's answer into the buffer as one undo step, or says why not. An answer for text
    /// the buffer no longer holds is dropped; one for a script with syntax errors changes nothing.
    /// </summary>
    private Step OnFormatted(FormattedMsg done)
    {
        if (done.Version != Editor.Version) return Say("Format dropped: the text changed while it was being formatted.");
        // A format asked for before the session started lands after it: the text the debugger compiled stays.
        if (Debugging) return Say(ReadOnlyWhileDebugging);
        if (done.Problem is { } problem) return Say(problem);
        var result = done.Result!;

        if (result.Errors.Count > 0)
        {
            var first = result.Errors[0];
            // Positions are in the formatted span; the first line of a span that starts mid-line is shifted by its column.
            var line = done.StartLine + first.Line - 1;
            var column = first.Line == 1 ? done.StartColumn + first.Column - 1 : first.Column;
            var more = result.Errors.Count > 1 ? $" (and {result.Errors.Count - 1} more)" : "";
            return Say($"Cannot format: line {line}, column {column}: {first.Message}{more}", error: true);
        }

        var skipped = result.Skipped.Count == 0 ? "" : " " + SkippedNote(done, result);
        if (!result.Changed) return Say("Already formatted." + skipped, error: false);

        var old = Editor.FullText;
        var text = string.Concat(old.AsSpan(0, done.Start), result.Text, old.AsSpan(done.End));
        var cursor = Editor.CursorOffset;
        var mapped = cursor < done.Start ? cursor
            : cursor >= done.End ? cursor + (result.Text.Length - (done.End - done.Start))
            : done.Start + result.MapOffset(cursor - done.Start);

        var next = Editor.Apply(t => Replaced(t, text), out var changed);
        if (!changed) return Say("Already formatted." + skipped);
        next = next.WithCursorAt(mapped);
        var (model, cmd) = EditedWith(next, true);
        return (model.Say("Formatted." + skipped), cmd);
    }

    private static string SkippedNote(FormattedMsg done, Data.Scripting.FormatResult result)
    {
        var lines = result.Skipped.Select(n => (done.StartLine + n.Line - 1).ToString()).Distinct().ToList();
        return "Left as they were (see line" + (lines.Count == 1 ? " " : "s ") + string.Join(", ", lines.Take(4)) + (lines.Count > 4 ? ", ..." : "") + "): " + result.Skipped[0].Message;
    }

    // The smallest run of lines that differs, replaced in one edit: the lines above and below the change keep
    // their identity (so the highlight, error gutter and undo diff stay small) and the cursor row is not lost.
    internal static TextAreaState Replaced(TextAreaState t, string text)
    {
        var after = EditorState.WithNewlines(text).Split('\n');
        var before = t.Lines;
        var top = 0;
        while (top < before.Count && top < after.Length && string.Equals(before[top], after[top], StringComparison.Ordinal)) top++;
        if (top == before.Count && top == after.Length) return t;

        var bottom = 0;
        while (bottom < before.Count - top && bottom < after.Length - top
            && string.Equals(before[before.Count - 1 - bottom], after[after.Length - 1 - bottom], StringComparison.Ordinal)) bottom++;

        var replacement = after[top..(after.Length - bottom)];
        if (before.Count - bottom - top == 0)
        {
            // Pure insertion: ReplaceLines needs a line to replace, so take the one above (or below) along.
            return top > 0
                ? t.ReplaceLines(top - 1, top - 1, [before[top - 1], .. replacement])
                : t.ReplaceLines(0, 0, [.. replacement, before[0]]);
        }
        return t.ReplaceLines(top, before.Count - bottom - 1, replacement);
    }
}
