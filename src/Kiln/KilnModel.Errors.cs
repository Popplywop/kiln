using ConsoleForge.Core;

using Kiln.Data.Execution;
using Kiln.Keys;
using Kiln.Results;

namespace Kiln;

// Going from an error in the Messages tab to the line of the script it points at. The runner already works the
// line out (the batch's start line plus the server's line within the batch, offset by where a selection or F8
// statement began, QueryError.ScriptLine), so this only moves the editor, and keeps a quickfix-style "current error"
// for next and previous to step on from.
internal sealed partial record KilnModel
{
    /// <summary>The model's answer to <paramref name="msg"/> when it is one of the workflow features', or null.</summary>
    private Step? UpdateWorkflow(IMsg msg)
    {
        switch (msg)
        {
            case JumpToErrorMsg:
                return JumpToError();
            case StepErrorMsg step:
                return StepError(step.Delta);
            case GoToErrorMsg to:
                return GoToError(to.Number);
            case ToggleRestoreSessionMsg:
                return ToggleRestoreSession();
        }
        return UpdateSession(msg);
    }

    private Step JumpToError()
    {
        // With the cursor on an error of the Messages tab, that one; otherwise the next, as the palette's "go to error" means.
        if (Focus == Pane.Results && Results.Tab == ResultsTab.Messages && Results.SelectedErrorLine is not null)
            return GoToLogLine(Results.LogScroll.SelectedIndex);
        return StepError(1);
    }

    private Step StepError(int delta)
    {
        var results = Results.StepError(delta, out var line);
        return line is { } l ? WentToError(results, l) : Say("No errors with a line to go to.");
    }

    private Step GoToError(int number)
    {
        var results = Results.NthError(number, out var line);
        return line is { } l ? WentToError(results, l) : Say(Results.JumpableErrors == 0 ? "No errors with a line to go to." : $"No error {number}; the run had {Results.JumpableErrors}.", error: Results.JumpableErrors > 0);
    }

    private Step GoToLogLine(int index)
    {
        var results = Results.WithErrorAt(index, out var line);
        return line is { } l ? WentToError(results, l) : this;
    }

    // The editor takes the cursor and the keys; the results pane keeps its cursor on the error's header.
    private Step WentToError(ResultsState results, int line)
    {
        var targets = results.ErrorTargets;
        var number = results.ErrorCursor is { } at ? targets.IndexOf(at) + 1 : 0;
        var model = this with
        {
            Results = results,
            Editor = Editor.GoToLineText(line),
            Focus = Pane.Editor,
            Maximized = Maximized == Pane.Results ? null : Maximized,
            // The bar would keep the keyboard; going to a line is leaving it.
            Find = null,
        };
        return model.Relayout().Say(number > 0 ? $"Error {number} of {targets.Count}: line {line}" : $"Line {line}");
    }

    /// <summary>The lines of the run's errors, marked in the gutter until the next edit or run.</summary>
    private KilnModel WithRunErrorMark(QueryError error) =>
        error.ScriptLine is { } line ? this with { Editor = Editor with { RunErrorLines = Editor.RunErrorLines.Add(line) } } : this;
}
