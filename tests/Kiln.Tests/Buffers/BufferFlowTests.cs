using ConsoleForge.Core;

using Kiln.Files;
using Kiln.Running;

using static Kiln.Tests.Buffers.BufferTests;

namespace Kiln.Tests.Buffers;

/// <summary>Closing, quitting and opening files with several buffers open.</summary>
public class BufferFlowTests
{
    private static KilnModel Clean(string text, string path) => InMain(text, path);

    // A new buffer holding a file, as opening one would leave it.
    private static KilnModel WithFile(KilnModel m, string path, string text) =>
        NewBuffer(m) with { Editor = Kiln.Editor.EditorState.Open(path, text) };

    private static string[] Names(KilnModel m) => [.. m.Tabs.Select(t => t.Name)];

    // ── Names ────────────────────────────────────────────────────────────────

    [Fact]
    public void Buffers_without_a_file_are_numbered_and_keep_their_number()
    {
        var m = NewBuffer(NewBuffer(InMain()));
        Assert.Equal(["[Query 1]", "[Query 2]", "[Query 3]"], Names(m));

        // Drawing, typing and switching read the names over and over.
        m.View();
        m = Type(m, "x").SwitchTo(0);
        m.View();
        Assert.Equal(["[Query 1]", "[Query 2]", "[Query 3]"], Names(m));
    }

    [Fact]
    public void A_buffer_with_a_file_takes_no_number()
    {
        var m = NewBuffer(Clean("a", "/work/a.sql"));
        Assert.Equal(["a.sql", "[Query 1]"], Names(m));
    }

    [Fact]
    public void A_closed_buffers_number_is_not_given_out_again()
    {
        var m = NewBuffer(NewBuffer(InMain()));
        m = Send(m.SwitchTo(1), new CloseBufferMsg());
        Assert.Equal(["[Query 1]", "[Query 3]"], Names(m));
        Assert.Equal(["[Query 1]", "[Query 3]", "[Query 4]"], Names(NewBuffer(m)));

        // The last one closed leaves a new one.
        Assert.Equal(["[Query 2]"], Names(Send(InMain(), new CloseBufferMsg())));
    }

    // ── Closing ──────────────────────────────────────────────────────────────

    [Fact]
    public void Closing_a_clean_buffer_goes_to_its_right_neighbour_or_else_the_left_one()
    {
        var m = WithFile(WithFile(Clean("a", "/work/a.sql"), "/work/b.sql", "b"), "/work/c.sql", "c");
        Assert.Equal(["a.sql", "b.sql", "c.sql"], Names(m));

        var middle = Send(Send(m, new SwitchBufferMsg(1)), new CloseBufferMsg());
        Assert.Equal(["a.sql", "c.sql"], Names(middle));
        Assert.Equal("c.sql", middle.Editor.DisplayName);

        var last = Send(m, new CloseBufferMsg());
        Assert.Equal(["a.sql", "b.sql"], Names(last));
        Assert.Equal("b.sql", last.Editor.DisplayName);
    }

    [Fact]
    public void Closing_a_dirty_buffer_asks_and_discard_closes_it_while_cancel_keeps_it()
    {
        var m = NewBuffer(Clean("a", "/work/a.sql"));
        m = Type(m, "x");
        var asked = Send(m, Key(ConsoleKey.W, 'w', ctrl: true));
        var overlay = Assert.IsType<ConfirmUnsavedOverlay>(asked.Overlay);
        Assert.Equal(new CloseBufferAction(m.ActiveId), overlay.Then);
        Assert.Null(overlay.Dirty);

        var kept = Send(asked, Key(ConsoleKey.C, 'c'));
        Assert.Equal(2, kept.Buffers.Count);
        Assert.Null(kept.Overlay);

        var gone = Send(asked, Key(ConsoleKey.D, 'd'));
        Assert.Single(gone.Buffers);
        Assert.Equal("a.sql", gone.Editor.DisplayName);
    }

    [Fact]
    public async Task Saving_a_dirty_buffer_before_closing_it_closes_it_when_the_write_is_done()
    {
        var m = Type(NewBuffer(Clean("a", "/work/a.sql")), "x");
        var asked = Send(m, new CloseBufferMsg());

        // No file: asks for a path first.
        var (saving, cmd) = Step(asked, Key(ConsoleKey.S, 's'));
        Assert.IsType<SaveAsOverlay>(saving.Overlay);
        Assert.IsType<DirectoryListedMsg>(await cmd!()); // for the completion; nothing is written

        var named = Type(saving, "/work/n.sql");
        var (writing, write) = Step(named, Key(ConsoleKey.Enter, '\r'));
        Assert.NotNull(write);
        Assert.Equal(new CloseBufferAction(m.ActiveId), writing.AfterSave);
        Assert.Equal(2, writing.Buffers.Count);

        var done = Send(writing, new SavedMsg("/work/n.sql", writing.Editor.Version, writing.ActiveId));
        Assert.Single(done.Buffers);
        Assert.Null(done.AfterSave);
    }

    [Fact]
    public void A_failed_save_keeps_the_buffer_open()
    {
        var m = Type(NewBuffer(Clean("a", "/work/a.sql")), "x");
        var (writing, _) = Step(Type(Send(Send(m, new CloseBufferMsg()), Key(ConsoleKey.S, 's')), "/work/n.sql"), Key(ConsoleKey.Enter, '\r'));
        var failed = Send(writing, new SaveFailedMsg("disk full", writing.ActiveId));
        Assert.Null(failed.AfterSave);
        Assert.Equal(2, failed.Buffers.Count);
        Assert.Contains("disk full", failed.Notice);
    }

    [Fact]
    public async Task Closing_a_running_buffer_asks_and_yes_cancels_its_run_and_closes_it()
    {
        var m = WithRun(Clean("a", "/work/a.sql"), id: 1);
        var handle = m.Run!.Handle;
        m = NewBuffer(m);
        m = Send(m, new SwitchBufferMsg(0));

        var asked = Send(m, new CloseBufferMsg());
        Assert.IsType<ConfirmRunningOverlay>(asked.Overlay);

        var kept = Send(asked, Key(ConsoleKey.N, 'n'));
        Assert.Null(kept.Overlay);
        Assert.Equal(2, kept.Buffers.Count);
        Assert.False(handle.IsCancelled);

        var (closed, cmd) = Step(asked, Key(ConsoleKey.Y, 'y'));
        Assert.Single(closed.Buffers);
        Assert.Null(closed.Run);
        await cmd!();
        Assert.True(handle.IsCancelled);
    }

    [Fact]
    public void A_running_dirty_buffer_asks_about_the_run_and_then_about_the_changes()
    {
        var m = Type(WithRun(Clean("a", "/work/a.sql"), id: 1), "x");
        m = NewBuffer(m);
        m = Send(m, new SwitchBufferMsg(0));
        var running = Send(m, new CloseBufferMsg());
        Assert.IsType<ConfirmRunningOverlay>(running.Overlay);
        var dirty = Send(running, Key(ConsoleKey.Y, 'y'));
        Assert.IsType<ConfirmUnsavedOverlay>(dirty.Overlay);
        Assert.Equal(2, dirty.Buffers.Count);
    }

    [Fact]
    public async Task Closing_the_last_buffer_leaves_an_empty_one_on_the_same_connection_and_stops_its_run()
    {
        var m = WithRun(Clean("select 1", "/work/a.sql"), id: 1);
        var handle = m.Run!.Handle;
        var running = Send(m, new CloseBufferMsg());
        var closed = Send(running, Key(ConsoleKey.Y, 'y'));
        Assert.Single(closed.Buffers);
        Assert.Equal("", closed.Editor.FullText);
        Assert.Null(closed.Editor.Path);
        Assert.Null(closed.Run);
        Assert.Equal("master", closed.Info!.Database);
        Assert.NotEqual(m.ActiveId, closed.ActiveId);

        var (_, cancel) = Step(Send(m, new CloseBufferMsg()), Key(ConsoleKey.Y, 'y'));
        await cancel!();
        Assert.True(handle.IsCancelled);
    }

    [Fact]
    public void Ctrl_W_with_the_only_clean_buffer_empties_it_without_asking()
    {
        var m = Send(Clean("select 1", "/work/a.sql"), Key(ConsoleKey.W, 'w', ctrl: true));
        Assert.Null(m.Overlay);
        Assert.Equal("", m.Editor.FullText);
    }

    // ── Quitting ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task Quitting_with_everything_saved_just_quits()
    {
        var (m, cmd) = Step(NewBuffer(Clean("a", "/work/a.sql")), Key(ConsoleKey.Q, 'q', ctrl: true));
        Assert.Null(m.Overlay);
        Assert.IsType<QuitMsg>(await cmd!());
    }

    [Fact]
    public void One_dirty_buffer_in_front_asks_as_before_but_one_behind_is_listed()
    {
        var m = Type(Clean("a", "/work/a.sql"), "x");
        Assert.Null(Assert.IsType<ConfirmUnsavedOverlay>(Send(m, new QuitRequestedMsg()).Overlay).Dirty);

        var behind = NewBuffer(m);
        var asked = Assert.IsType<ConfirmUnsavedOverlay>(Send(behind, new QuitRequestedMsg()).Overlay);
        Assert.Equal([behind.AllBuffers[0].Id], asked.Dirty);
    }

    [Fact]
    public void Several_dirty_buffers_are_one_question_naming_them_all()
    {
        var m = Type(Clean("a", "/work/a.sql"), "x");
        m = Type(NewBuffer(m), "y");
        m = NewBuffer(m);                       // clean, empty
        var asked = Assert.IsType<ConfirmUnsavedOverlay>(Send(m, new QuitRequestedMsg()).Overlay);
        Assert.Equal(2, asked.Dirty!.Count);
        Assert.DoesNotContain(m.ActiveId, asked.Dirty);

        var asking = Send(m, new QuitRequestedMsg());
        var shown = string.Join("\n", Views.TextScreen.Draw(asking.View(), asking.Width, asking.Height));
        Assert.Contains("2 buffers have unsaved changes", shown);
        Assert.Contains("a.sql", shown);
        Assert.Contains("[Query 1]", shown);
        Assert.Contains("[s] save all and quit", shown);
    }

    [Fact]
    public async Task Discard_all_quits_and_cancel_stays()
    {
        var m = Type(NewBuffer(Type(Clean("a", "/work/a.sql"), "x")), "y");
        var asked = Send(m, new QuitRequestedMsg());

        var (quitting, cmd) = Step(asked, Key(ConsoleKey.D, 'd'));
        Assert.Null(quitting.Overlay);
        Assert.IsType<QuitMsg>(await cmd!());

        var stayed = Send(asked, Key(ConsoleKey.C, 'c'));
        Assert.Null(stayed.Overlay);
        Assert.Equal(2, stayed.Buffers.Count);
    }

    [Fact]
    public async Task Save_all_writes_each_buffer_with_a_file_in_turn_then_quits()
    {
        var m = Type(WithFile(Type(Clean("a", "/work/a.sql"), "x"), "/work/b.sql", "b"), "y");
        Assert.All(m.AllBuffers, b => Assert.True(b.Editor.IsDirty));

        var asked = Send(m, new QuitRequestedMsg());
        var (first, write1) = Step(asked, Key(ConsoleKey.S, 's'));
        Assert.NotNull(write1);
        Assert.Equal(0, first.ActiveIndex);
        Assert.IsType<SaveAllAction>(first.AfterSave);

        var second = Send(first, new SavedMsg("/work/a.sql", first.Editor.Version, first.ActiveId));
        Assert.Equal(1, second.ActiveIndex);
        Assert.IsType<SaveAllAction>(second.AfterSave);

        var (finished, quit) = Step(second, new SavedMsg("/work/b.sql", second.Editor.Version, second.ActiveId));
        Assert.Null(finished.AfterSave);
        Assert.IsType<QuitMsg>(await quit!());
    }

    [Fact]
    public void Save_all_asks_for_a_path_for_a_buffer_with_none_and_giving_up_stops_the_quit()
    {
        var m = Type(NewBuffer(Type(Clean("a", "/work/a.sql"), "x")), "y");   // second has no file
        var asked = Send(m, new QuitRequestedMsg());
        var (first, _) = Step(asked, Key(ConsoleKey.S, 's'));
        var next = Send(first, new SavedMsg("/work/a.sql", first.Editor.Version, first.ActiveId));
        var prompt = Assert.IsType<SaveAsOverlay>(next.Overlay);
        Assert.IsType<SaveAllAction>(prompt.Then);
        Assert.Equal(1, next.ActiveIndex);

        var cancelled = Send(next, Key(ConsoleKey.Escape));
        Assert.Null(cancelled.Overlay);
        Assert.Null(cancelled.AfterSave);
    }

    [Fact]
    public void A_failed_write_during_save_all_stops_it()
    {
        var m = Type(NewBuffer(Type(Clean("a", "/work/a.sql"), "x")), "y");
        var (first, _) = Step(Send(m, new QuitRequestedMsg()), Key(ConsoleKey.S, 's'));
        var failed = Send(first, new SaveFailedMsg("disk full", first.ActiveId));
        Assert.Null(failed.AfterSave);
        Assert.Equal(0, failed.ActiveIndex);
    }

    // ── Opening files ────────────────────────────────────────────────────────

    private static KilnModel Reading(KilnModel m, string path) =>
        m with { Overlay = new OpenFileOverlay(new TextInputState(path), "/work", Reading: path) };

    [Fact]
    public void Opening_a_file_puts_it_in_a_new_buffer_even_when_the_current_one_has_unsaved_changes()
    {
        var m = Type(Clean("old", "/work/old.sql"), "x");
        var opened = Send(Reading(m, "/work/new.sql"), new FileReadMsg("/work/new.sql", "select 2"));
        Assert.Null(opened.Overlay);
        Assert.Equal(2, opened.Buffers.Count);
        Assert.Equal("select 2", opened.Editor.FullText);
        Assert.Equal("/work/new.sql", opened.Editor.Path);
        Assert.Equal("xold", opened.AllBuffers[0].Editor.FullText);
        Assert.True(opened.AllBuffers[0].Editor.IsDirty);
    }

    [Fact]
    public void Opening_a_file_into_an_untouched_empty_buffer_uses_that_buffer()
    {
        var opened = Send(Reading(InMain(), "/work/new.sql"), new FileReadMsg("/work/new.sql", "select 2"));
        Assert.Single(opened.Buffers);
        Assert.Equal("select 2", opened.Editor.FullText);
    }

    [Fact]
    public void A_buffer_that_has_run_something_is_not_untouched()
    {
        var m = InMain() with { Last = new RunSummary(TimeSpan.FromSeconds(1), 0, 0, false) };
        Assert.Equal(2, Send(Reading(m, "/work/new.sql"), new FileReadMsg("/work/new.sql", "x")).Buffers.Count);
    }

    [Fact]
    public void A_file_that_is_open_already_is_switched_to_not_opened_again()
    {
        var m = NewBuffer(Clean("a", "/work/a.sql"));
        Assert.Equal(1, m.ActiveIndex);
        var switched = Send(Reading(m, "/work/a.sql"), new FileReadMsg("/work/a.sql", "a"));
        Assert.Null(switched.Overlay);
        Assert.Equal(2, switched.Buffers.Count);
        Assert.Equal(0, switched.ActiveIndex);
        Assert.Contains("Switched to a.sql", switched.Notice);
    }

    [Fact]
    public void The_same_file_by_a_different_spelling_is_still_open()
    {
        var m = NewBuffer(Clean("a", "/work/sub/../a.sql"));
        var switched = Send(Reading(m, "/work/a.sql"), new FileReadMsg("/work/a.sql", "a"));
        Assert.Equal(0, switched.ActiveIndex);
    }

    [Fact]
    public void Opening_the_file_in_front_says_it_is_open_and_changes_nothing()
    {
        var m = Type(Clean("a", "/work/a.sql"), "x");
        var again = Send(Reading(m, "/work/a.sql"), new FileReadMsg("/work/a.sql", "a"));
        Assert.Null(again.Overlay);
        Assert.Equal("xa", again.Editor.FullText);
        Assert.Contains("already open", again.Notice);
    }

    [Fact]
    public void Edit_of_a_file_open_elsewhere_switches_to_it()
    {
        var m = NewBuffer(Clean("a", "/work/a.sql"));
        var edit = m with { Overlay = new OpenFileOverlay(new TextInputState("a.sql"), "/work", Reading: "/work/a.sql", InPlace: true) };
        var switched = Send(edit, new FileReadMsg("/work/a.sql", "a"));
        Assert.Equal(0, switched.ActiveIndex);
        Assert.Equal(2, switched.Buffers.Count);
    }
}
