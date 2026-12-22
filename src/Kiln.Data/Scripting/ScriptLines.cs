namespace Kiln.Data.Scripting;

/// <summary>
/// Where an error the server reports is in the editor. The server counts lines from the top of the batch it was sent, and
/// a batch is a piece of a script that may itself be a selection or statement cut out of a larger buffer, so two offsets
/// apply. Kept apart from the runner so the arithmetic is tested without a server.
/// </summary>
public static class ScriptLines
{
    /// <summary>
    /// The 1-based line of the editor on which a batch starts.
    /// </summary>
    /// <param name="runStartLine">Line of the editor the script that was run starts on: 1 for the whole buffer, the first line of a selection or of the statement F8 ran.</param>
    /// <param name="batchStartLine">Line within the run's script on which the batch starts (<see cref="ScriptBatch.StartLine"/>).</param>
    public static int BatchStart(int runStartLine, int batchStartLine) => runStartLine - 1 + batchStartLine;

    /// <summary>
    /// The 1-based editor line of an error the server put on line <paramref name="lineInBatch"/> of the batch, or null when
    /// it gave none (0), or was raised inside a procedure, function or trigger, whose line numbers are the object's own.
    /// </summary>
    public static int? OfError(int batchStartLine, int lineInBatch, bool insideProcedure) =>
        !insideProcedure && lineInBatch > 0 ? batchStartLine + lineInBatch - 1 : null;
}
