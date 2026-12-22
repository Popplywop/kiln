using System.Diagnostics;
using System.Text;

using Kiln.Data.Completion;

namespace Kiln.Tests.Completion;

/// <summary>
/// Completion runs on the update loop on every keystroke, so on a long script it must lex only what is
/// around the cursor. Ceilings, not equalities, with room for a busy CI machine: the numbers they guard are
/// a tenth of these (about 1 ms and 120 kB with semicolons), where lexing the whole script is 40 ms and 9 MB.
/// </summary>
public class CompleterPerformanceTests
{
    private static string Script(bool semicolons)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < 600; i++)
        {
            sb.Append($"SELECT soh.SalesOrderID, soh.OrderDate, c.CustomerID -- comment {i}\nFROM Sales.SalesOrderHeader soh\n");
            sb.Append($"JOIN Sales.Customer c ON c.CustomerID = soh.CustomerID\nWHERE soh.OrderDate > '2020-01-01' AND soh.TotalDue > {i}{(semicolons ? ";" : "")}\n\n");
        }
        return sb.ToString();
    }

    private static (long Bytes, double Millis) Measure(string script, int at)
    {
        for (var i = 0; i < 3; i++) SqlCompleter.Complete(script, at, TestSchema.Snapshot);
        const int Rounds = 20;
        var before = GC.GetAllocatedBytesForCurrentThread();
        var clock = Stopwatch.StartNew();
        for (var i = 0; i < Rounds; i++) SqlCompleter.Complete(script, at, TestSchema.Snapshot);
        return ((GC.GetAllocatedBytesForCurrentThread() - before) / Rounds, clock.Elapsed.TotalMilliseconds / Rounds);
    }

    [Fact]
    public void A_3000_line_script_with_semicolons_is_completed_in_a_fraction_of_a_frame()
    {
        var script = Script(semicolons: true);
        Assert.Equal(3000, script.Count(c => c == '\n'));
        var at = script.IndexOf("soh.", script.Length / 2, StringComparison.Ordinal) + 4;

        var (bytes, millis) = Measure(script, at);

        Assert.True(bytes < 600_000, $"allocated {bytes:N0} bytes per completion");
        Assert.True(millis < 20, $"took {millis:F1} ms per completion");
    }

    [Fact]
    public void A_3000_line_script_without_semicolons_is_cut_to_the_lines_around_the_cursor()
    {
        var script = Script(semicolons: false);
        var at = script.IndexOf("soh.", script.Length / 2, StringComparison.Ordinal) + 4;

        var (bytes, millis) = Measure(script, at);

        Assert.True(bytes < 2_500_000, $"allocated {bytes:N0} bytes per completion");
        Assert.True(millis < 40, $"took {millis:F1} ms per completion");
    }

    [Fact]
    public void Far_from_the_cursor_nothing_is_lexed_so_what_is_there_cannot_cost()
    {
        // The window is cut at a line start outside any comment, so the part of the statement that is cut off is never seen.
        var script = Script(semicolons: false);
        var at = script.IndexOf("soh.", script.Length / 2, StringComparison.Ordinal) + 4;
        var probe = SqlScanner.Probe(script, at);

        Assert.True(probe.WindowEnd - probe.WindowStart < script.Length / 5, $"window of {probe.WindowEnd - probe.WindowStart} of {script.Length} characters");
        Assert.True(probe.WindowStart <= at && probe.WindowEnd >= at);
    }
}
