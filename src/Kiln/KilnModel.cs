using ConsoleForge.Core;
using ConsoleForge.Layout;

using Kiln.Connection;
using Kiln.Data.Execution;
using Kiln.Editor;
using Kiln.Keys;
using Kiln.References;
using Kiln.Results;
using Kiln.Running;

namespace Kiln;

/// <summary>Which screen is showing.</summary>
internal enum Screen
{
    /// <summary>Choosing and opening a connection.</summary>
    Connect,

    /// <summary>Object explorer, editor and results.</summary>
    Main,
}

/// <summary>
/// The whole application state. Immutable; <c>Update</c> is the only place it changes. I/O (connecting,
/// saving, running queries) happens in the commands and the run subscription it asks for, and
/// comes back as messages. The live <see cref="SqlSession"/> and the run's <see cref="RunHandle"/> are
/// held by reference, as handles to the outside world rather than state. Several script buffers can be
/// open; <see cref="Editor"/>, <see cref="Results"/>, <see cref="Run"/>, <see cref="Session"/> and the like are
/// the active buffer's (see <see cref="Buffers"/>).
/// </summary>
internal sealed partial record KilnModel : Model, IHasSubscriptions
{
    /// <summary>Interval of the clock that moves the elapsed time of a running query.</summary>
    public static readonly TimeSpan ClockInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>Which screen.</summary>
    public Screen Screen { get; init; } = Screen.Connect;

    /// <summary>Connect screen state.</summary>
    public ConnectState Connect { get; init; } = new();

    /// <summary>The open session, once connected.</summary>
    public SqlSession? Session { get; init; }

    /// <summary>Server, database and SPID for the status bar.</summary>
    public SessionInfo? Info { get; init; }

    /// <summary>The script buffer.</summary>
    public EditorState Editor { get; init; } = new();

    /// <summary>Result sets and messages.</summary>
    public ResultsState Results { get; init; } = new();

    /// <summary>The query running now, if any.</summary>
    public RunState? Run { get; init; }

    /// <summary>How the last run ended.</summary>
    public RunSummary? Last { get; init; }

    /// <summary>
    /// Whether runs include their actual execution plan (SSMS's "Include Actual Execution Plan"). One setting
    /// for the window, not for a buffer: it is a mode of working, and a buffer opened later should not
    /// silently run without it.
    /// </summary>
    public bool IncludeActualPlan { get; init; }

    /// <summary>
    /// Whether runs include STATISTICS IO and TIME (the Stats tab). Like <see cref="IncludeActualPlan"/> one setting for
    /// the window: a mode of working, which a buffer opened later should not silently lack.
    /// </summary>
    public bool IncludeStatistics { get; init; }

    /// <summary>The focused pane.</summary>
    public Pane Focus { get; init; } = Pane.Editor;

    /// <summary>The pane filling the screen, or null for the split.</summary>
    public Pane? Maximized { get; init; }

    /// <summary>
    /// The editor's share of the split once the user has resized it, kept for the session; null is the
    /// default proportion. Rows rather than a fraction, since the keys move the divider by rows.
    /// </summary>
    public int? SplitEditorRows { get; init; }

    /// <summary>Window width.</summary>
    public int Width { get; init; } = 80;

    /// <summary>Window height.</summary>
    public int Height { get; init; } = 24;

    /// <summary>The dialog open over the screen, if any.</summary>
    public Overlay? Overlay { get; init; }

    /// <summary>A one-line note for the status bar, cleared by the next key.</summary>
    public string? Notice { get; init; }

    /// <summary>Whether <see cref="Notice"/> reports a problem.</summary>
    public bool NoticeIsError { get; init; }

    /// <summary>Id for the next run.</summary>
    public int NextRunId { get; init; } = 1;

    /// <summary>What to do as soon as the save in flight succeeds: quit, or replace the buffer.</summary>
    public PendingAction? AfterSave { get; init; }

    /// <summary>The file the saved connections live in.</summary>
    public string ProfilesPath { get; init; } = Data.Connections.ProfileStore.DefaultPath;

    /// <summary>The file the settings live in.</summary>
    public string SettingsPath { get; init; } = Settings.SettingsStore.DefaultPath;

    /// <summary>
    /// The settings as the file holds them. Kept whole so that changing one writes the others back as
    /// they were: <c>--vim</c> is for one run and must not reach the file because the clipboard was toggled.
    /// </summary>
    public Settings.KilnSettings StoredSettings { get; init; } = new();

    /// <summary>The directory Kiln was started in; where a relative path starts when the buffer has no file.</summary>
    public string WorkingDirectory { get; init; } = Environment.CurrentDirectory;

    /// <summary>The user's home directory, for <c>~</c> in a typed path.</summary>
    public string HomeDirectory { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>The find bar, or null while it is closed.</summary>
    public FindState? Find { get; init; }

    /// <summary>What the bar last searched for, so the next Ctrl+F or F3 starts from it.</summary>
    public (string Query, SearchOptions Options) LastSearch { get; init; }

    /// <summary>Row and pane sizes for the current window.</summary>
    public PaneLayout Layout => PaneLayout.Compute(Height, Maximized, SplitEditorRows, Boxed);

    /// <summary>Whether the window is big enough to draw the panes in borders.</summary>
    public bool Boxed => PaneLayout.FitsBorders(Width, Height);

    /// <summary>What decides which keys are active.</summary>
    public KeyContext KeyContext => new(
        Focus,
        Run is not null || PendingRun is not null || Switching is not null,
        Editor.Text.HasSelection,
        Results.Tab == ResultsTab.Plan ? Results.Plan.Selected is not null : OnReferences ? Results.References.Selected?.Found is not null : Results.CurrentSet is { Rows.Count: > 0 },
        Editor.CanUndo,
        Editor.CanRedo,
        Finding: Find is not null && Focus == Pane.Editor,
        Replacing: Find is { Replacing: true },
        Vim: Editor.Vim?.Mode,
        VimBusy: Editor.Vim is { } vim && (vim.Mode != ConsoleForge.Core.VimMode.Normal || vim.PendingKeys.Length > 0),
        ExplorerShown: ExplorerShown,
        Node: Explorer.Selected?.Kind,
        NodeOffDatabase: Explorer.Selected is { Database: null },
        ExplorerFiltering: Explorer.Filtering && Focus == Pane.Explorer,
        HasPlan: Results.Plan.HasPlan,
        OnPlan: Results.Tab == ResultsTab.Plan,
        OnReferences: OnReferences,
        ReferenceSelected: OnReferences && Results.References.Selected?.Found is not null,
        Searching: Results.References.Searching,
        MissingIndex: Results.Plan.MissingIndex is not null,
        ActualPlan: IncludeActualPlan,
        Statistics: IncludeStatistics,
        HasStats: Results.Stats.HasData,
        Completing: ActiveCompletion is not null,
        ExplorerAvailable: CanShowExplorer,
        Errors: Results.JumpableErrors > 0,
        ErrorSelected: Focus == Pane.Results && Results.Tab == ResultsTab.Messages && Results.SelectedErrorLine is not null,
        GridFiltered: Results is { Tab: ResultsTab.Results, CurrentSet.View.FilterText.Length: > 0 },
        OnGrid: Results.Tab == ResultsTab.Results,
        Debugging: Debugging,
        ExplorerFiltered: Explorer.FilterText.Length > 0,
        OnWatch: Results.Tab == ResultsTab.Watch,
        OnCallStack: Results.Tab == ResultsTab.CallStack,
        Json: Editor.Language == Kiln.Editor.EditorLanguage.Json);

    /// <summary>
    /// The first model for a launch: connecting at once when the target is known (and needs no
    /// password), the connect screen otherwise.
    /// </summary>
    public static KilnModel Start(ConnectState connect, EditorState editor, string? notice = null) =>
        new KilnModel { Connect = connect, Editor = editor, Notice = notice, NextQueryNumber = QueryNumberAfter([editor]) }.Relayout();

    /// <summary>Rows the find bar takes off the bottom of the editor pane: one, two with the replace row, none while closed or the pane is too small.</summary>
    public int FindBarRows => Find is null ? 0 : Math.Min(Find.Replacing ? 2 : 1, Math.Max(0, Layout.EditorInnerRows - 1));

    /// <summary>
    /// Blank rows between the buffer tabs and the text, so the first line does not sit against the tabs. None without tabs, or in a
    /// pane at its smallest, where the row is worth more as text.
    /// </summary>
    public int TabGapRows => Layout.Boxed && Buffers.Count > 1 && Layout.EditorInnerRows > PaneLayout.MinPaneRows ? 1 : 0;

    /// <summary>The model with every pane's viewport recomputed from the window size and layout.</summary>
    public KilnModel Relayout()
    {
        var layout = Layout;
        return this with
        {
            // The explorer goes when the window gets too small for it; focus must not stay on something that is not there.
            Focus = Focus == Pane.Explorer && !ExplorerShown ? Pane.Editor : Focus,
            // Neither the editor's nor the grid's size is worked out here: each is a keyed widget whose
            // region comes back as a RegionChangedMsg (the find bar's rows included). Only the log, a
            // TextBlock, has no region to report.
            Results = Results.WithLogRows(layout.LogRows),
        };
    }

    /// <inheritdoc/>
    public override ICmd? Init() => Cmd.Batch(
        Connect.Phase == ConnectPhase.Connecting && Connect.Target is { } target
            ? Commands.Connect(PasswordApplied(target), Connect.Attempt)
            : null,
        Editor.FullText.Length > 0 ? Cmd.Msg(new HighlightDueMsg(Editor.Version)) : null,
        RestoredHighlights());

    /// <summary>A query's stream, and a clock for its elapsed time, for as long as the model holds a run.</summary>
    public IReadOnlyList<(string Key, ISub Sub)> Subscriptions()
    {
        // Every buffer's run keeps streaming into it while another buffer is in front: the key is the
        // run's id, which is unique across buffers.
        var subs = new List<(string Key, ISub Sub)>();
        foreach (var buffer in AllBuffers)
        {
            if (buffer.Run is { } run && buffer.Session is { } session)
            {
                var options = new QueryRunOptions(Plan: run.Plan, CommandTimeoutSeconds: run.TimeoutSeconds, MaxRows: run.MaxRows, Statistics: run.Statistics);
                subs.Add((RunSubscription.Key(run.Id), run.Debug is { } work
                    ? Kiln.Debugging.DebugSubscription.Create(session, work, run.Id, run.Handle, options)
                    : RunSubscription.Create(session, run.Script, run.StartLine, run.Id, run.Handle, options)));
            }
        }
        if (subs.Count > 0) subs.Add(("kiln/clock", Sub.Interval(ClockInterval, now => new ClockMsg(now))));
        foreach (var buffer in AllBuffers)
            if (buffer.Results.References is { Catalog: { } catalog } references)
                subs.AddRange(references.Running.Select(search => (ReferenceSubscription.Key(buffer.Id, search.Id), ReferenceSubscription.Create(catalog, buffer.Id, search))));
        // The monitor looks again by itself while it is open, and stops when it closes (the model no longer asks for it).
        if (Overlay is Activity.ActivityOverlay) subs.Add(("kiln/activity", Sub.Interval(ActivityInterval, now => new ActivityTickMsg(now))));
        return subs;
    }

    private ConnectionTarget PasswordApplied(ConnectionTarget target) =>
        target.NeedsPassword ? target.WithPassword(Connect.Password.Value) : target;

    /// <inheritdoc/>
    public override IWidget View() => Views.KilnView.Render(this);
}
