using ConsoleForge.Core;

using Kiln.Data.Execution;
using Kiln.Keys;
using Kiln.Results;

namespace Kiln;

// Execution plans: asking for them, and what to do with one once it is in the Plan tab. The plan itself
// is folded into ResultsState as the run's events arrive (plan result sets never reach the grid).
internal sealed partial record KilnModel
{
    // F7 goes round the tabs there are: Plan and Stats only once a run has brought them.
    private ResultsTab NextTab()
    {
        var order = Views.ResultTabs.Order(Results);
        return order[(Views.ResultTabs.ActiveIndex(Results) + 1) % order.Count];
    }

    private Step EstimatedPlan(bool statement)
    {
        if (NotAScript() is { } refused) return refused;
        if (statement)
            return PlanStatement() is { } p ? StartRun(p.Script, p.StartLine, p.LastLine, PlanMode.Estimated) : Say("No statement under the cursor.");
        var all = PlanScript();
        return StartRun(all.Script, all.StartLine, all.LastLine, PlanMode.Estimated);
    }

    private Step ToggleActualPlan()
    {
        var on = !IncludeActualPlan;
        return (this with { IncludeActualPlan = on }).Say(on
            ? "Runs now include the actual execution plan (it shows in the Plan tab)."
            : "Runs no longer include the actual execution plan.");
    }

    private Step ShowPlan()
    {
        if (!Results.Plan.HasPlan) return Say($"No plan yet: {Press(KeyCommands.EstimatedPlan)} shows the estimated plan.");
        return (this with { Results = Results.WithTab(ResultsTab.Plan), Focus = Pane.Results, Maximized = Maximized == Pane.Editor ? null : Maximized }).Relayout();
    }

    private Step CopyPlanXml() =>
        Results.Plan.SelectedXml is { } xml ? (Say("Copied the plan XML"), Cmd.SetClipboard(xml)) : Say("No plan to copy.");

    private Step SavePlan()
    {
        if (Results.Plan.SelectedXml is not { } xml) return Say("No plan to save.");
        var directory = Editor.Path is { } path ? Path.GetDirectoryName(Path.GetFullPath(path))! : WorkingDirectory; // a full path always has a directory
        var name = Editor.Path is null ? "plan" : Path.GetFileNameWithoutExtension(Editor.Path);
        return (this, Commands.SavePlan(directory, name, xml, ActiveId));
    }

    // The same geometry the view draws with, so the scroll stops where the text does.
    private Step ScrollPlanDetails(int direction)
    {
        if (Results.Tab != ResultsTab.Plan || Results.Plan.Selected is not { } node) return this;
        var paneWidth = Width - (ExplorerShown ? ExplorerWidth : 0) - (Boxed ? 2 : 0);
        var geometry = Views.PlanView.Geometry(paneWidth, Layout.ResultsRows - Layout.Chrome - PaneLayout.TabBarRows);
        if (geometry.InnerRows == 0) return this;
        var lines = Views.PlanView.DetailLines(node, geometry.InnerWidth, MissingIndexHint).Count;
        var step = Math.Max(1, geometry.InnerRows / 2);
        return this with { Results = Results with { Plan = Results.Plan.ScrolledDetails(direction * step, lines, geometry.InnerRows) } };
    }

    private Step MissingIndexScript()
    {
        if (Results.Plan.MissingIndex is not { } found) return Say("No missing index suggestion for this statement.");
        var database = found.Index.Database;
        var script = (database.Length > 0 ? $"USE {database}\nGO\n\n" : "") + found.Index.CreateStatement + "\nGO\n";
        return NewBuffer(text: script, notice: "Missing index script in a new buffer");
    }
}
