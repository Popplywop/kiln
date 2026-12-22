using ConsoleForge.Core;

using Kiln.Connection;
using Kiln.Data.Scripting;
using Kiln.Editor;
using Kiln.Keys;
using Kiln.Settings;

namespace Kiln.Tests;

public class KilnModelFormatTests
{
    private const string Messy = "select a,b from t where x=1 -- keep\n\nselect  *   from   u";

    private static KilnModel InMain(string text, bool vim = false) =>
        (KilnModel.Start(new ConnectState(), EditorState.Open(null, text).WithVim(vim)) with
        {
            Screen = Screen.Main,
            Info = new SessionInfo("srv", "master", 55),
            SettingsPath = Path.Combine(Path.GetTempPath(), "kiln-format-tests-never-written.json"),
        }).Relayout();

    private static KilnModel Send(KilnModel m, IMsg msg) => (KilnModel)m.Update(msg).Model;

    private static (KilnModel Model, ICmd? Cmd) Step(KilnModel m, IMsg msg)
    {
        var (model, cmd) = m.Update(msg);
        return ((KilnModel)model, cmd);
    }

    // The command's work, run in place: what the thread pool would hand back.
    private static FormattedMsg Format(KilnModel m, bool selection = true) => Formatting.Compute(m.PlanFormat(selection));

    private static KilnModel Formatted(KilnModel m, bool selection = true) => Send(m, Format(m, selection));

    private static KeyMsg ShiftAltF => new(ConsoleKey.F, 'F', Shift: true, Alt: true);

    private static KilnModel Select(KilnModel m, int fromRow, int fromCol, int toRow, int toCol) =>
        m with { Editor = m.Editor.With(m.Editor.Text with { CursorRow = toRow, CursorCol = toCol, SelectionAnchor = (fromRow, fromCol) }, out _) };

    // ── Keys ─────────────────────────────────────────────────────────────────

    [Fact]
    public void Shift_Alt_F_and_F4_start_the_formatter()
    {
        var (a, byChord) = Step(InMain(Messy), ShiftAltF);
        var (b, byFunctionKey) = Step(InMain(Messy), new KeyMsg(ConsoleKey.F4, null));
        Assert.NotNull(byChord);
        Assert.NotNull(byFunctionKey);
        // Nothing is typed into the buffer by either.
        Assert.Equal(Messy, a.Editor.FullText);
        Assert.Equal(Messy, b.Editor.FullText);
    }

    [Fact]
    public void Alt_F4_and_plain_shift_F_are_not_the_formatter()
    {
        Assert.Null(Step(InMain(Messy), new KeyMsg(ConsoleKey.F4, null, Alt: true)).Cmd);
        Assert.Equal("F" + Messy, Send(InMain(Messy), new KeyMsg(ConsoleKey.F, 'F', Shift: true)).Editor.FullText);
    }

    [Fact]
    public void The_keys_work_with_Vim_keys_on_in_every_mode()
    {
        Assert.NotNull(Step(InMain(Messy, vim: true), ShiftAltF).Cmd);
        var insert = Send(InMain(Messy, vim: true), new KeyMsg(ConsoleKey.I, 'i'));
        Assert.Equal(ConsoleForge.Core.VimMode.Insert, insert.Editor.Vim!.Mode);
        Assert.NotNull(Step(insert, new KeyMsg(ConsoleKey.F4, null)).Cmd);
    }

    [Fact]
    public void The_results_pane_has_no_formatter()
    {
        Assert.Null(Step(InMain(Messy) with { Focus = Pane.Results }, ShiftAltF).Cmd);
    }

    [Fact]
    public void Palette_offers_format_document_and_with_a_selection_format_selection_too()
    {
        var plain = KilnKeys.For(InMain(Messy).KeyContext);
        Assert.Contains(CommandPaletteState.From(plain).Entries, e => e.Description == "format document" && e.Key == "shift+alt+f/F4");
        Assert.DoesNotContain(CommandPaletteState.From(plain).Entries, e => e.Description == "format selection");

        var selecting = Select(InMain(Messy), 0, 0, 0, 5);
        var entries = CommandPaletteState.From(KilnKeys.For(selecting.KeyContext)).Entries;
        Assert.Contains(entries, e => e.Description == "format selection" && e.Key == "shift+alt+f/F4");
        Assert.Contains(entries, e => e.Description == "format document" && e.Key == "");
    }

    [Fact]
    public void Choosing_format_document_in_the_palette_starts_it()
    {
        var m = Send(InMain(Messy), new KeyMsg(ConsoleKey.P, 'p', Ctrl: true));
        var palette = Assert.IsType<PaletteOverlay>(m.Overlay).State;
        var (closed, cmd) = Step(m with { Overlay = new PaletteOverlay(palette.WithQuery("format document")) }, new KeyMsg(ConsoleKey.Enter, '\r'));
        Assert.Null(closed.Overlay);
        Assert.NotNull(cmd);
    }

    [Theory]
    [InlineData("fmt")]
    [InlineData("format")]
    [InlineData("Format")]
    public void Vim_colon_fmt_starts_the_formatter(string name)
    {
        var m = InMain(Messy, vim: true);
        foreach (var c in ":" + name) m = Send(m, new KeyMsg(ConsoleKey.A, c));
        var (_, cmd) = Step(m, new KeyMsg(ConsoleKey.Enter, '\r'));
        Assert.NotNull(cmd);
    }

    [Fact]
    public void An_empty_buffer_has_nothing_to_format()
    {
        var (m, cmd) = Step(InMain("  \n"), ShiftAltF);
        Assert.Null(cmd);
        Assert.Equal("Nothing to format.", m.Notice);
    }

    // ── Applying the answer ──────────────────────────────────────────────────

    [Fact]
    public void The_answer_replaces_the_text_marks_it_dirty_and_schedules_a_highlight()
    {
        var m = InMain(Messy);
        Assert.False(m.Editor.IsDirty);
        var (done, cmd) = Step(m, Format(m));
        Assert.Equal("SELECT a,\n       b\nFROM t\nWHERE x = 1 -- keep\n\nSELECT *\nFROM u", done.Editor.FullText);
        Assert.True(done.Editor.IsDirty);
        Assert.Equal(m.Editor.Version + 1, done.Editor.Version);
        Assert.NotNull(cmd);
        Assert.Equal("Formatted.", done.Notice);
        Assert.False(done.NoticeIsError);
    }

    [Fact]
    public void One_undo_takes_the_whole_format_back_and_redo_does_it_again()
    {
        var m = Formatted(InMain(Messy));
        var undone = Send(m, new KeyMsg(ConsoleKey.Z, 'z', Ctrl: true));
        Assert.Equal(Messy, undone.Editor.FullText);
        Assert.False(undone.Editor.CanUndo);
        Assert.False(undone.Editor.IsDirty);

        var redone = Send(undone, new KeyMsg(ConsoleKey.Y, 'y', Ctrl: true));
        Assert.Equal(m.Editor.FullText, redone.Editor.FullText);
    }

    [Fact]
    public void Only_the_lines_that_change_are_replaced()
    {
        var m = InMain("select 1\n\nselect a,b from t\n\nSELECT 3");
        var done = Formatted(m);
        Assert.Equal("SELECT 1\n\nSELECT a,\n       b\nFROM t\n\nSELECT 3", done.Editor.FullText);
        var lines = done.Editor.Text.Lines;
        Assert.Equal("SELECT 1", lines[0]);
        Assert.Equal("SELECT 3", lines[^1]);
    }

    [Fact]
    public void The_cursor_stays_on_the_same_word()
    {
        var m = InMain(Messy);
        m = m with { Editor = m.Editor.With(m.Editor.Text with { CursorRow = 0, CursorCol = Messy.IndexOf("where", StringComparison.Ordinal) }, out _) };
        var done = Formatted(m);
        var line = done.Editor.Text.CurrentLine;
        Assert.StartsWith("WHERE", line[done.Editor.Text.CursorCol..]);

        // Below the formatted text it moves with the text.
        var below = m with { Editor = m.Editor.With(m.Editor.Text with { CursorRow = 2, CursorCol = 4 }, out _) };
        var after = Formatted(below);
        Assert.Equal("SELECT *", after.Editor.Text.Lines[after.Editor.Text.CursorRow]);
    }

    [Fact]
    public void A_selection_formats_only_the_statements_it_touches()
    {
        var m = InMain("select  1\n\nselect  2 ;select  3\n\nselect  4");
        // From inside the second statement to inside the third: both, whole; the first and last are left alone.
        var selecting = Select(m, 2, 4, 2, 15);
        var done = Formatted(selecting);
        Assert.Equal("select  1\n\nSELECT 2;\nSELECT 3\n\nselect  4", done.Editor.FullText);
    }

    [Fact]
    public void Format_document_ignores_a_selection()
    {
        var m = Select(InMain("select  1\n\nselect  2"), 0, 0, 0, 3);
        Assert.Equal("SELECT 1\n\nSELECT 2", Formatted(m, selection: false).Editor.FullText);
    }

    [Fact]
    public void A_selection_ending_at_the_start_of_a_line_leaves_that_line_alone()
    {
        var m = Select(InMain("select  1\nselect  2"), 0, 0, 1, 0);
        Assert.Equal("SELECT 1\nselect  2", Formatted(m).Editor.FullText);
    }

    [Fact]
    public void A_selection_with_nothing_to_format_says_so()
    {
        var m = Select(InMain("select 1\n\n-- c\n"), 1, 0, 1, 0);
        // An empty selection is no selection: it formats the whole thing.
        Assert.Null(Format(m).Problem);
        var done = Select(InMain("-- only\n-- comments\n"), 0, 0, 1, 5);
        Assert.NotNull(Format(done).Problem);
        Assert.Equal("No statement in the selection.", Send(done, Format(done)).Notice);
    }

    [Fact]
    public void An_answer_for_text_that_has_changed_is_dropped()
    {
        var m = InMain(Messy);
        var answer = Format(m);
        var typed = Send(m, new KeyMsg(ConsoleKey.X, 'x'));
        var (after, cmd) = Step(typed, answer);
        Assert.Equal(typed.Editor.FullText, after.Editor.FullText);
        Assert.Equal(typed.Editor.Version, after.Editor.Version);
        Assert.Null(cmd);
        Assert.Contains("dropped", after.Notice);
    }

    [Fact]
    public void A_syntax_error_changes_nothing_and_names_the_line()
    {
        var m = InMain("select 1\n\nselect from where\n");
        var done = Formatted(m);
        Assert.Equal(m.Editor.FullText, done.Editor.FullText);
        Assert.False(done.Editor.IsDirty);
        Assert.False(done.Editor.CanUndo);
        Assert.True(done.NoticeIsError);
        Assert.StartsWith("Cannot format: line 3, column ", done.Notice);
    }

    [Fact]
    public void An_error_inside_a_selection_is_named_by_its_line_in_the_script()
    {
        var m = InMain("select 1\n\nselect 2;\nselect from where\n");
        var done = Formatted(Select(m, 3, 0, 3, 5));
        Assert.StartsWith("Cannot format: line 4, column 8", done.Notice);
    }

    [Fact]
    public void Already_formatted_text_is_not_an_edit()
    {
        var once = Formatted(InMain(Messy));
        var twice = Formatted(once);
        Assert.Equal(once.Editor.Version, twice.Editor.Version);
        Assert.Equal("Already formatted.", twice.Notice);
    }

    [Fact]
    public void A_statement_the_formatter_leaves_alone_is_reported_with_its_line()
    {
        // A comment inside a multi-line string cannot be placed, so nothing may be guessed about it.
        var m = InMain("select  1\n\nselect 'a\nb' + (\n-- x\n1)");
        var done = Formatted(m);
        Assert.StartsWith("SELECT 1", done.Editor.FullText);
        Assert.Contains("'a\nb'", done.Editor.FullText);
        Assert.Contains("-- x", done.Editor.FullText);
        Assert.Contains("Left as they were (see line 3)", done.Notice);
    }

    [Fact]
    public void The_options_come_from_the_settings()
    {
        var m = InMain("select a from t") with
        {
            StoredSettings = new KilnSettings { Format = new FormatSettings { KeywordCase = KeywordCase.Lower } },
        };
        Assert.Equal("select a\nfrom t", Formatted(m).Editor.FullText);
    }

    [Fact]
    public void Formatting_works_for_a_buffer_with_Vim_keys_and_Vim_undo_takes_it_back()
    {
        var m = Formatted(InMain(Messy, vim: true));
        Assert.StartsWith("SELECT a,", m.Editor.FullText);
        var undone = Send(m, new KeyMsg(ConsoleKey.U, 'u'));
        Assert.Equal(Messy, undone.Editor.FullText);
    }

    [Fact]
    public void It_survives_a_script_in_a_buffer_with_a_crlf_file()
    {
        var m = InMain("select a,b from t\r\nGO\r\nselect 2");
        Assert.Equal("\r\n", m.Editor.Newline);
        var done = Formatted(m);
        Assert.Equal("SELECT a,\n       b\nFROM t\nGO\nSELECT 2", done.Editor.FullText);
        Assert.Equal("\r\n", done.Editor.Newline);
    }

    [Theory]
    [InlineData("a\nb", "a\nx\nb")]
    [InlineData("a\nb", "x\na\nb")]
    [InlineData("a\nb", "a\nb\nx")]
    [InlineData("a\nx\nb", "a\nb")]
    [InlineData("a", "a\nb")]
    [InlineData("a\nb\nc", "c")]
    [InlineData("a", "b")]
    [InlineData("a\nb", "a\nb")]
    public void Any_two_texts_are_joined_by_one_undoable_replacement(string before, string after)
    {
        var t = new TextAreaState(before.Split('\n'));
        var next = KilnModel.Replaced(t, after);
        Assert.Equal(after, next.Text());
        if (before != after)
        {
            Assert.Equal(1, next.UndoDepth);
            Assert.Equal(before, next.Undo().Text());
        }
    }
}
