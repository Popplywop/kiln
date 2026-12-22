using Kiln.Data.Scripting;

namespace Kiln.Tests.Workflow;

/// <summary>Where a server's line number lands in the editor, without a server.</summary>
public class ScriptLinesTests
{
    private const string TwoBatches = "select 1\nselect 2\ngo\n\nselect 3\nselect 4\nselect 5 from nope\nselect 6";

    [Fact]
    public void An_error_in_the_second_batch_is_counted_from_where_that_batch_starts()
    {
        var batches = BatchSplitter.Split(TwoBatches);
        Assert.Equal(2, batches.Count);

        // Whole buffer: the run starts on line 1.
        var start = ScriptLines.BatchStart(1, batches[1].StartLine);
        Assert.Equal(batches[1].StartLine, start);
        // The batch is "\nselect 3 ...": the server counts the empty first line, so 'nope' is its line 4 and line 7 of the script.
        Assert.Equal(7, ScriptLines.OfError(start, 4, insideProcedure: false));
    }

    [Fact]
    public void The_first_batch_of_a_whole_script_maps_to_itself()
    {
        var start = ScriptLines.BatchStart(1, BatchSplitter.Split(TwoBatches)[0].StartLine);
        Assert.Equal(1, start);
        Assert.Equal(2, ScriptLines.OfError(start, 2, false));
    }

    [Fact]
    public void A_selection_or_statement_starting_lower_in_the_buffer_shifts_every_line()
    {
        // The selection began on line 10 of the buffer and holds a GO: its second batch starts on its line 4.
        var second = ScriptLines.BatchStart(10, 4);
        Assert.Equal(13, second);
        Assert.Equal(15, ScriptLines.OfError(second, 3, false));

        // F8 ran the statement that starts on line 20: line 1 of the statement is line 20.
        Assert.Equal(20, ScriptLines.OfError(ScriptLines.BatchStart(20, 1), 1, false));
    }

    [Fact]
    public void An_error_without_a_line_or_inside_a_procedure_has_none()
    {
        Assert.Null(ScriptLines.OfError(5, 0, false));
        Assert.Null(ScriptLines.OfError(5, 12, insideProcedure: true));
    }

    [Fact]
    public void The_statement_f8_runs_starts_on_its_own_line()
    {
        var script = "select 1;\n\nselect *\nfrom nope;\nselect 3;";
        var cursor = script.IndexOf("from", StringComparison.Ordinal);
        var span = StatementLocator.Find(script, cursor);
        Assert.NotNull(span);
        Assert.Equal(3, span!.Value.StartLine);
        // 'from nope' is the statement's line 2, so the script's line 4.
        Assert.Equal(4, ScriptLines.OfError(ScriptLines.BatchStart(span.Value.StartLine, 1), 2, false));
    }
}
