using ConsoleForge.Core;

using Kiln.Data.Execution;
using Kiln.Editor;
using Kiln.Files;

namespace Kiln.Tests;

public class OpenFileTests
{
    private static KilnModel InMain(string text = "", string? path = null) =>
        (KilnModel.Start(new Connection.ConnectState(), EditorState.Open(path, text)) with
        {
            Screen = Screen.Main,
            Info = new SessionInfo("srv", "master", 55),
            WorkingDirectory = "/work",
            HomeDirectory = "/home/u",
        }).Relayout();

    private static KilnModel Send(KilnModel m, IMsg msg) => (KilnModel)m.Update(msg).Model;

    private static (KilnModel Model, ICmd? Cmd) Step(KilnModel m, IMsg msg)
    {
        var (model, cmd) = m.Update(msg);
        return ((KilnModel)model, cmd);
    }

    private static KeyMsg Key(ConsoleKey key, char? c = null, bool ctrl = false) => new(key, c, false, false, ctrl);

    private static KilnModel Type(KilnModel m, string text) =>
        text.Aggregate(m, (acc, ch) => Send(acc, Key(ConsoleKey.A, ch)));

    private static OpenFileOverlay Prompt(KilnModel m) => Assert.IsType<OpenFileOverlay>(m.Overlay);

    private static readonly DirEntry[] Listing =
    [
        new("sub", true), new("a.sql", false), new("abc.sql", false), new("b.sql", false),
    ];

    private static KilnModel Opened(KilnModel m, string dir = "/work") =>
        Send(Send(m, new OpenFileMsg()), new DirectoryListedMsg(dir, Listing, null));

    // ── The prompt ───────────────────────────────────────────────────────────

    [Fact]
    public void Ctrl_O_opens_the_prompt_and_lists_the_working_directory_when_the_buffer_has_no_file()
    {
        var (m, cmd) = Step(InMain(), Key(ConsoleKey.O, 'o', ctrl: true));
        Assert.NotNull(cmd);
        Assert.Equal("/work", Prompt(m).BaseDirectory);
        Assert.Equal("/work", Prompt(m).Requested);
    }

    [Fact]
    public void Relative_paths_start_at_the_directory_of_the_current_file()
    {
        var m = Send(InMain("x", "/proj/sql/a.sql"), new OpenFileMsg());
        Assert.Equal("/proj/sql", Prompt(m).BaseDirectory);
        m = Send(m, new DirectoryListedMsg("/proj/sql", Listing, null));
        var (reading, cmd) = Step(Type(m, "b.sql"), Key(ConsoleKey.Enter, '\r'));
        Assert.Equal("/proj/sql/b.sql", Prompt(reading).Reading);
        Assert.NotNull(cmd);
    }

    [Fact]
    public void A_listing_fills_the_matches_and_typing_narrows_them()
    {
        var m = Opened(InMain());
        Assert.Equal(["sub", "a.sql", "abc.sql", "b.sql"], Prompt(m).Matches.Select(e => e.Name));
        m = Type(m, "a");
        Assert.Equal(["a.sql", "abc.sql"], Prompt(m).Matches.Select(e => e.Name));
    }

    [Fact]
    public void Typing_into_another_directory_asks_for_its_listing_and_ignores_a_stale_reply()
    {
        var m = Opened(InMain());
        var (typed, cmd) = Step(Type(m, "su"), Key(ConsoleKey.B, 'b'));
        Assert.Null(Prompt(typed).Requested); // still the same directory: nothing to ask
        (typed, cmd) = Step(typed, Key(ConsoleKey.Oem2, '/'));
        Assert.NotNull(cmd);
        Assert.Equal("/work/sub", Prompt(typed).Requested);

        // The reply for the directory typed away from earlier changes nothing.
        var stale = Send(typed, new DirectoryListedMsg("/work", [new("zzz", false)], null));
        Assert.Equal("/work/sub", Prompt(stale).Requested);
        Assert.Equal(Listing, Prompt(stale).Entries);

        var fresh = Send(typed, new DirectoryListedMsg("/work/sub", [new("inner.sql", false)], null));
        Assert.Null(Prompt(fresh).Requested);
        Assert.Equal(["inner.sql"], Prompt(fresh).Matches.Select(e => e.Name));
    }

    [Fact]
    public void Tab_completes_to_the_common_prefix_then_to_the_highlighted_entry()
    {
        var sales = Send(Send(InMain(), new OpenFileMsg()), new DirectoryListedMsg("/work", [new("sales_a.sql", false), new("sales_b.sql", false)], null));
        var m = Send(Type(sales, "sa"), Key(ConsoleKey.Tab));
        Assert.Equal("sales_", Prompt(m).Path.Value);
        m = Send(m, Key(ConsoleKey.Tab));
        Assert.Equal("sales_a.sql", Prompt(m).Path.Value); // no more to add: takes the highlighted one

        var dir = Send(Type(Opened(InMain()), "su"), Key(ConsoleKey.Tab));
        Assert.Equal("sub/", Prompt(dir).Path.Value);
    }

    [Fact]
    public void Arrow_keys_pick_an_entry_and_enter_opens_it_or_descends_into_a_directory()
    {
        var m = Opened(InMain());
        Assert.False(Prompt(m).Picked);
        Assert.Equal(-1, Prompt(m).Selection!.SelectedIndex);
        m = Send(m, Key(ConsoleKey.DownArrow)); // the first Down marks the first entry
        Assert.True(Prompt(m).Picked);
        Assert.Equal("sub", Prompt(m).Highlighted?.Name);
        m = Send(m, Key(ConsoleKey.DownArrow));
        Assert.Equal("a.sql", Prompt(m).Highlighted?.Name);

        var (reading, cmd) = Step(m, Key(ConsoleKey.Enter, '\r'));
        Assert.Equal("/work/a.sql", Prompt(reading).Reading);
        Assert.NotNull(cmd);

        var up = Send(Send(Opened(InMain()), Key(ConsoleKey.DownArrow)), Key(ConsoleKey.DownArrow));
        up = Send(up, Key(ConsoleKey.UpArrow)); // back on "sub"
        var (entered, listing) = Step(up, Key(ConsoleKey.Enter, '\r'));
        Assert.Equal("sub/", Prompt(entered).Path.Value);
        Assert.Null(Prompt(entered).Reading);
        Assert.NotNull(listing);
    }

    [Fact]
    public void Enter_on_nothing_or_a_directory_path_opens_nothing()
    {
        Assert.Null(Prompt(Send(Opened(InMain()), Key(ConsoleKey.Enter, '\r'))).Reading);
        var dir = Send(Type(Opened(InMain()), "sub/"), Key(ConsoleKey.Enter, '\r'));
        Assert.Null(Prompt(dir).Reading);
    }

    [Fact]
    public void Home_is_expanded()
    {
        var m = Send(Type(Opened(InMain()), "~/q.sql"), Key(ConsoleKey.Enter, '\r'));
        Assert.Equal("/home/u/q.sql", Prompt(m).Reading);
    }

    [Fact]
    public void Escape_closes_the_prompt_and_a_late_read_is_ignored()
    {
        var reading = Send(Type(Opened(InMain("keep")), "a.sql"), Key(ConsoleKey.Enter, '\r'));
        var closed = Send(reading, Key(ConsoleKey.Escape));
        Assert.Null(closed.Overlay);
        var late = Send(closed, new FileReadMsg("/work/a.sql", "other"));
        Assert.Equal("keep", late.Editor.FullText);
    }

    // ── Opening ──────────────────────────────────────────────────────────────

    private static KilnModel Reading(KilnModel m, string name = "a.sql") =>
        Send(Type(Opened(m), name), Key(ConsoleKey.Enter, '\r'));

    // What `:e` asks for: the file goes into the buffer in front instead of a new one.
    private static KilnModel ReadingInPlace(KilnModel m, string name = "a.sql")
    {
        m = Reading(m, name);
        return m with { Overlay = Prompt(m) with { InPlace = true } };
    }

    [Fact]
    public void An_in_place_read_replaces_the_buffer_and_resets_what_belonged_to_the_old_one()
    {
        var m = InMain("old\ntext", "/work/old.sql");
        m = Send(Send(m, Key(ConsoleKey.A, 'x')), new SavedMsg("/work/old.sql", 1)); // typed once, then saved
        m = Send(m, Key(ConsoleKey.A, 'y')); // so there is undo history
        m = m with
        {
            Editor = m.Editor.WithErrors([new Data.Scripting.ScriptError(1, 1, 1, "bad")]).WithHighlight(m.Editor.Version, [new(["old"])]),
            Results = m.Results.Apply(new QueryError { BatchIndex = 0, Message = "kept", Severity = 16 }),
        };
        Assert.True(m.Editor.CanUndo);

        // Dirty (the "y"): ask first, then discard.
        var asked = Send(ReadingInPlace(m), new FileReadMsg("/work/a.sql", "select 1\nfrom t"));
        Assert.IsType<ConfirmUnsavedOverlay>(asked.Overlay);
        Assert.Equal("old\ntext", m.Editor.FullText.Replace("xy", ""));

        var (done, cmd) = Step(asked, Key(ConsoleKey.D, 'd'));
        Assert.Null(done.Overlay);
        Assert.NotNull(cmd); // a highlight is due
        Assert.Equal("select 1\nfrom t", done.Editor.FullText);
        Assert.Equal("/work/a.sql", done.Editor.Path);
        Assert.False(done.Editor.IsDirty);
        Assert.False(done.Editor.CanUndo);
        Assert.Null(done.Editor.Highlight);
        Assert.Empty(done.Editor.Errors);
        Assert.Empty(done.Editor.ErrorLines);
        Assert.Equal((0, 0), (done.Editor.Text.CursorRow, done.Editor.Text.CursorCol));
        Assert.Equal(0, done.Editor.ScrollRow);
        Assert.Equal(m.Results.Log.Count, done.Results.Log.Count); // results stay
        Assert.NotEmpty(done.Results.Log);
        // A new buffer keeps the pane it is in: the region is not reported again if the pane did not move.
        Assert.Equal(m.Editor.Viewport, done.Editor.Viewport);
    }

    [Fact]
    public void With_in_place_a_clean_buffer_is_replaced_without_asking()
    {
        var m = Send(ReadingInPlace(InMain("x", "/work/old.sql")), new FileReadMsg("/work/a.sql", "select 1"));
        Assert.Null(m.Overlay);
        Assert.Equal("select 1", m.Editor.FullText);
        Assert.Equal("a.sql", m.Editor.DisplayName);
    }

    [Fact]
    public void A_highlight_still_in_flight_for_the_old_text_is_dropped()
    {
        var m = Send(InMain("old", "/work/old.sql"), Key(ConsoleKey.A, 'x'));
        var oldVersion = m.Editor.Version;
        m = Send(Send(ReadingInPlace(m), new FileReadMsg("/work/a.sql", "new")), Key(ConsoleKey.D, 'd'));
        m = Send(m, new HighlightedMsg(oldVersion, [new(["old"])]));
        Assert.Null(m.Editor.Highlight);
        m = Send(m, new HighlightedMsg(m.Editor.Version, [new(["new"])]));
        Assert.NotNull(m.Editor.Highlight);
    }

    [Fact]
    public void Cancelling_the_confirmation_keeps_the_buffer()
    {
        var m = Send(Send(ReadingInPlace(Send(InMain("old", "/work/old.sql"), Key(ConsoleKey.A, 'x'))), new FileReadMsg("/work/a.sql", "new")), Key(ConsoleKey.C, 'c'));
        Assert.Null(m.Overlay);
        Assert.Equal("xold", m.Editor.FullText);
    }

    [Fact]
    public void Saving_first_writes_the_old_buffer_then_opens_the_file()
    {
        var m = Send(ReadingInPlace(Send(InMain("old", "/work/old.sql"), Key(ConsoleKey.A, 'x'))), new FileReadMsg("/work/a.sql", "new"));
        var (saving, save) = Step(m, Key(ConsoleKey.S, 's'));
        Assert.NotNull(save);
        Assert.Equal("xold", saving.Editor.FullText); // not replaced yet
        var done = Send(saving, new SavedMsg("/work/old.sql", saving.Editor.Version));
        Assert.Equal("new", done.Editor.FullText);
        Assert.Equal("/work/a.sql", done.Editor.Path);
        Assert.Null(done.AfterSave);
    }

    [Fact]
    public void A_buffer_with_no_file_asks_for_a_path_before_opening_and_a_failed_save_opens_nothing()
    {
        var m = Send(ReadingInPlace(Send(InMain("old"), Key(ConsoleKey.A, 'x'))), new FileReadMsg("/work/a.sql", "new"));
        var ask = Send(m, Key(ConsoleKey.S, 's'));
        Assert.IsType<OpenFileAction>(Assert.IsType<SaveAsOverlay>(ask.Overlay).Then);

        var (saving, _) = Step(Type(ask, "/work/n.sql"), Key(ConsoleKey.Enter, '\r'));
        Assert.IsType<OpenFileAction>(saving.AfterSave);
        var failed = Send(saving, new SaveFailedMsg("disk full"));
        Assert.Null(failed.AfterSave);
        Assert.Equal("xold", failed.Editor.FullText);
    }

    [Fact]
    public void A_file_that_cannot_be_read_keeps_the_prompt_open_and_reports_in_the_prompt_and_status_bar()
    {
        var m = Send(Reading(InMain("keep"), "gone.sql"), new FileReadFailedMsg("/work/gone.sql", "File not found: /work/gone.sql"));
        Assert.Equal("File not found: /work/gone.sql", Prompt(m).Error);
        Assert.Null(Prompt(m).Reading);
        Assert.True(m.NoticeIsError);
        Assert.Contains("File not found", Kiln.Views.StatusBar.Left(m));
        Assert.Equal("keep", m.Editor.FullText);

        // Editing the path clears the error.
        Assert.Null(Prompt(Send(m, Key(ConsoleKey.Backspace, '\b'))).Error);
    }

    // ── New buffer ───────────────────────────────────────────────────────────

    [Fact]
    public void New_opens_an_empty_buffer_beside_the_current_one_whether_it_is_clean_or_dirty()
    {
        var clean = Send(InMain("select 1", "/work/a.sql"), Key(ConsoleKey.N, 'n', ctrl: true));
        Assert.Null(clean.Overlay);
        Assert.Equal("", clean.Editor.FullText);
        Assert.Null(clean.Editor.Path);
        Assert.False(clean.Editor.IsDirty);
        Assert.Equal("[No Name]", clean.Editor.DisplayName);
        Assert.Equal(2, clean.Buffers.Count);
        Assert.Equal("select 1", clean.Buffers[0].Editor.FullText);

        // A dirty buffer needs no question: it stays open, unsaved, in its own tab.
        var dirty = Send(Send(InMain("select 1", "/work/a.sql"), Key(ConsoleKey.A, 'x')), Key(ConsoleKey.N, 'n', ctrl: true));
        Assert.Null(dirty.Overlay);
        Assert.Equal("", dirty.Editor.FullText);
        Assert.True(dirty.AllBuffers[0].Editor.IsDirty);
        Assert.Equal("xselect 1", dirty.AllBuffers[0].Editor.FullText);
    }

    [Fact]
    public void Open_and_new_are_in_the_palette()
    {
        var entries = Assert.IsType<PaletteOverlay>(Send(InMain(), new OpenPaletteMsg()).Overlay).State.Entries;
        Assert.Contains(entries, e => e.Key == "ctrl+o" && e.Description == "open file");
        Assert.Contains(entries, e => e.Key == "ctrl+n/ctrl+t" && e.Description == "new buffer");
    }
}
