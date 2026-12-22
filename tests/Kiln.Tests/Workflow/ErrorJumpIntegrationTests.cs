using ConsoleForge.Core;

using Kiln.Connection;
using Kiln.Data.Execution;
using Kiln.Editor;
using Kiln.Keys;
using Kiln.Results;
using Kiln.Tests.Execution;

namespace Kiln.Tests.Workflow;

/// <summary>Running a script with an error against a real server and going to it. Skipped without <c>KILN_TEST_CONNECTION</c>.</summary>
public class ErrorJumpIntegrationTests
{
    // Two batches; the error is on line 6 of the script, which is line 4 of the second batch.
    private const string Script = "select 1 as a;\ngo\nselect 2 as b;\n\n-- the next line fails\nselect * from dbo.kiln_no_such_table_7;\nselect 3 as c;";
    private const string FailingLine = "select * from dbo.kiln_no_such_table_7;";

    private static async Task<KilnModel> ConnectedAsync(string script)
    {
        var session = await TestServer.OpenAsync();
        return (KilnModel.Start(new ConnectState(), EditorState.Open(null, script)) with
        {
            Screen = Screen.Main,
            Session = session,
            Info = new SessionInfo(session.Server, session.Database, session.Spid),
            Width = 120,
            Height = 40,
        }).Relayout();
    }

    private static async Task<KilnModel> PlayAsync(KilnModel model)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var (_, sub) = Assert.Single(model.Subscriptions(), s => s.Key.StartsWith("kiln/run/", StringComparison.Ordinal));
        await foreach (var msg in sub(timeout.Token)) model = (KilnModel)model.Update(msg).Model;
        Assert.Null(model.Run);
        return model;
    }

    private static int LineOf(string script, string needle) => script[..script.IndexOf(needle, StringComparison.Ordinal)].Count(c => c == '\n') + 1;

    private static string ErrorHeader(KilnModel m) => m.Results.Log.First(l => l.IsHeader).Text;

    [Fact]
    public async Task An_error_in_the_second_batch_is_reported_at_its_line_of_the_script_and_enter_goes_there()
    {
        var m = await ConnectedAsync(Script);
        var line = LineOf(Script, FailingLine);
        Assert.Equal(6, line);

        m = (KilnModel)m.Update(new RunScriptMsg()).Model;
        m = await PlayAsync(m);
        Assert.Contains($"Line {line}", ErrorHeader(m));
        Assert.Contains(line, m.Editor.RunErrorLines);

        // To the Messages tab and Enter on the error.
        m = (KilnModel)m.Update(new FocusPaneMsg(Pane.Results)).Model;
        m = (KilnModel)m.Update(new ToggleResultsTabMsg()).Model;
        m = m with { Results = m.Results with { LogScroll = m.Results.LogScroll.MoveTo(m.Results.ErrorTargets[0]) } };
        Assert.Equal(ResultsTab.Messages, m.Results.Tab);
        m = (KilnModel)m.Update(new KeyMsg(ConsoleKey.Enter, '\r')).Model;

        Assert.Equal(Pane.Editor, m.Focus);
        Assert.Equal(line - 1, m.Editor.Text.CursorRow);
        Assert.StartsWith("select * from dbo.kiln_no_such_table_7", m.Editor.Text.CurrentLine[m.Editor.Text.CursorCol..]);
    }

    [Fact]
    public async Task A_selection_that_starts_lower_in_the_buffer_reports_the_editors_line_not_the_selections()
    {
        var m = await ConnectedAsync(Script);
        // Select from the "-- the next line fails" line to the end: the error is the selection's line 2.
        var selected = m.Editor.Text with { CursorRow = 4, CursorCol = 0, SelectionAnchor = (6, Script.Split('\n')[6].Length) };
        m = m with { Editor = m.Editor.With(selected, out _) };
        Assert.True(m.Editor.Text.HasSelection);
        Assert.Equal(4, m.Editor.Text.SelectionStart.Row);

        m = (KilnModel)m.Update(new RunScriptMsg()).Model;
        Assert.Equal(5, m.Run!.StartLine);
        m = await PlayAsync(m);
        Assert.Contains("Line 6", ErrorHeader(m));
    }

    [Fact]
    public async Task F8_on_the_failing_statement_reports_its_line_in_the_buffer()
    {
        var m = await ConnectedAsync(Script);
        m = m with { Editor = m.Editor.With(m.Editor.Text with { CursorRow = 5, CursorCol = 3 }, out _) };
        m = (KilnModel)m.Update(new RunStatementMsg()).Model;
        Assert.Equal(6, m.Run!.StartLine);
        m = await PlayAsync(m);
        Assert.Contains("Line 6", ErrorHeader(m));
        Assert.Equal([6], m.Editor.RunErrorLines);
    }

    [Fact]
    public async Task Several_errors_are_visited_in_order_and_a_new_run_clears_the_marks()
    {
        const string script = "select * from dbo.kiln_missing_a;\ngo\nselect 1;\nselect * from dbo.kiln_missing_b;";
        var m = await ConnectedAsync(script);
        m = (KilnModel)m.Update(new RunScriptMsg()).Model;
        m = await PlayAsync(m);
        Assert.Equal([1, 4], m.Editor.RunErrorLines.Order());

        m = (KilnModel)m.Update(new StepErrorMsg(1)).Model;
        Assert.Equal(0, m.Editor.Text.CursorRow);
        m = (KilnModel)m.Update(new StepErrorMsg(1)).Model;
        Assert.Equal(3, m.Editor.Text.CursorRow);

        m = (KilnModel)m.Update(new RunStatementMsg()).Model; // statement under the cursor fails again, alone
        Assert.Empty(m.Editor.RunErrorLines);
        m = await PlayAsync(m);
        Assert.Equal([4], m.Editor.RunErrorLines);
    }
}
