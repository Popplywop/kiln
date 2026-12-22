using ConsoleForge.Core;

using Kiln.Keys;

using static Kiln.Tests.Buffers.BufferTests;

namespace Kiln.Tests.Buffers;

/// <summary>The ex commands about buffers.</summary>
public class BufferVimTests
{
    private static KilnModel Vim(string text = "", string? path = null)
    {
        var m = InMain(text, path);
        return m with { Editor = m.Editor.WithVim(true) };
    }

    // Types a `:` line and presses Enter; the model is in Normal mode already.
    private static (KilnModel Model, ICmd? Cmd) Ex(KilnModel m, string line)
    {
        m = line.Aggregate(Send(m, Key(ConsoleKey.Oem1, ':')), (acc, ch) => Send(acc, Key(ConsoleKey.A, ch)));
        return Step(m, Key(ConsoleKey.Enter, '\r'));
    }

    private static KilnModel Run(KilnModel m, string line) => Ex(m, line).Model;

    // Three buffers a.sql, b.sql, c.sql with the first in front.
    private static KilnModel Three()
    {
        var m = Vim("a", "/work/a.sql");
        m = NewBuffer(m) with { Editor = Kiln.Editor.EditorState.Open("/work/b.sql", "b").WithVim(true) };
        m = NewBuffer(m) with { Editor = Kiln.Editor.EditorState.Open("/work/c.sql", "c").WithVim(true) };
        return Send(m, new SwitchBufferMsg(0));
    }

    [Fact]
    public void Bn_and_bp_move_through_the_buffers_and_wrap()
    {
        var m = Three();
        Assert.Equal(1, Run(m, "bn").ActiveIndex);
        Assert.Equal(1, Run(m, "bnext").ActiveIndex);
        Assert.Equal(2, Run(m, "bp").ActiveIndex);
        Assert.Equal(2, Run(m, "bprevious").ActiveIndex);
        Assert.Equal(2, Run(m, "bN").ActiveIndex);
        Assert.Equal(2, Run(m, "bl").ActiveIndex);
        Assert.Equal(0, Run(Run(m, "bl"), "bf").ActiveIndex);
    }

    [Fact]
    public void B_takes_a_number_a_name_or_a_hash_for_the_one_before()
    {
        var m = Three();
        Assert.Equal(2, Run(m, "b 3").ActiveIndex);
        Assert.Equal(2, Run(m, "b3").ActiveIndex);
        Assert.Equal(1, Run(m, "b b.sql").ActiveIndex);
        Assert.Equal(1, Run(m, "b b").ActiveIndex);

        var there = Run(m, "b 3");
        Assert.Equal(0, Run(there, "b#").ActiveIndex);
    }

    [Fact]
    public void B_says_why_when_it_cannot_choose()
    {
        var m = Three();
        Assert.Contains("No buffer 9", Run(m, "b 9").Notice);
        Assert.Contains("No buffer matches zzz", Run(m, "b zzz").Notice);
        Assert.Contains("More than one", Run(m, "b .sql").Notice);
        Assert.Contains("No alternate buffer", Run(Vim("a"), "b#").Notice);
        Assert.Contains("Buffer 1 of 3", Run(m, "b").Notice);
        Assert.True(Run(m, "b 9").NoticeIsError);
    }

    [Fact]
    public void Ls_opens_the_list_and_enew_opens_a_buffer()
    {
        Assert.IsType<BuffersOverlay>(Run(Three(), "ls").Overlay);
        Assert.IsType<BuffersOverlay>(Run(Three(), "buffers").Overlay);
        var m = Run(Three(), "enew");
        Assert.Equal(4, m.Buffers.Count);
        Assert.Equal(3, m.ActiveIndex);
    }

    // ── Closing ──────────────────────────────────────────────────────────────

    [Fact]
    public void Bd_closes_the_buffer_in_front_and_asks_when_it_has_changes_but_bd_bang_does_not()
    {
        var clean = Run(Three(), "bd");
        Assert.Equal(["b.sql", "c.sql"], clean.Tabs.Select(t => t.Name));

        var dirty = Send(Three(), Key(ConsoleKey.X, 'x'));
        Assert.True(dirty.Editor.IsDirty);
        var asks = Run(dirty, "bd");
        Assert.IsType<ConfirmUnsavedOverlay>(asks.Overlay);
        Assert.Equal(3, asks.Buffers.Count);

        var forced = Run(dirty, "bd!");
        Assert.Equal(2, forced.Buffers.Count);
        Assert.Null(forced.Overlay);
    }

    [Fact]
    public void Bd_with_a_number_closes_that_buffer_unless_it_has_changes()
    {
        var m = Three();
        var closed = Run(m, "bd 2");
        Assert.Equal(["a.sql", "c.sql"], closed.Tabs.Select(t => t.Name));
        Assert.Equal(0, closed.ActiveIndex);

        // Closing one before the active buffer keeps the active one active.
        var inFront = Run(Send(m, new SwitchBufferMsg(2)), "bd 1");
        Assert.Equal("c.sql", inFront.Editor.DisplayName);
        Assert.Equal(1, inFront.ActiveIndex);

        var dirty = Send(Send(m, new SwitchBufferMsg(1)), Key(ConsoleKey.X, 'x'));
        dirty = Send(dirty, new SwitchBufferMsg(0));
        var refused = Run(dirty, "bd 2");
        Assert.Equal(3, refused.Buffers.Count);
        Assert.Contains("unsaved changes", refused.Notice);
        Assert.Equal(2, Run(dirty, "bd! 2").Buffers.Count);
    }

    [Fact]
    public async Task Q_closes_the_buffer_when_there_are_several_and_quits_on_the_last()
    {
        var closed = Run(Three(), "q");
        Assert.Equal(2, closed.Buffers.Count);

        var (last, cmd) = Ex(Vim("x", "/work/a.sql"), "q");
        Assert.IsType<QuitMsg>(await cmd!());
        Assert.Null(last.Overlay);
    }

    [Fact]
    public void Q_asks_about_a_dirty_buffer_and_q_bang_closes_it_anyway()
    {
        var dirty = Send(Three(), Key(ConsoleKey.X, 'x'));
        Assert.IsType<ConfirmUnsavedOverlay>(Run(dirty, "q").Overlay);
        Assert.Equal(2, Run(dirty, "q!").Buffers.Count);
    }

    [Fact]
    public async Task Qa_leaves_with_one_question_for_every_unsaved_buffer_and_qa_bang_leaves_at_once()
    {
        var m = Send(Three(), Key(ConsoleKey.X, 'x'));
        m = Send(Send(m, new SwitchBufferMsg(2)), Key(ConsoleKey.X, 'x'));
        var asked = Assert.IsType<ConfirmUnsavedOverlay>(Run(m, "qa").Overlay);
        Assert.Equal(2, asked.Dirty!.Count);

        var (_, cmd) = Ex(m, "qa!");
        Assert.IsType<QuitMsg>(await cmd!());
        var (_, clean) = Ex(Three(), "qa");
        Assert.IsType<QuitMsg>(await clean!());
    }

    [Fact]
    public void Wq_saves_then_closes_the_buffer_when_there_are_several()
    {
        var m = Send(Three(), Key(ConsoleKey.X, 'x'));
        var (saving, cmd) = Ex(m, "wq");
        Assert.NotNull(cmd);
        Assert.Equal(new CloseBufferAction(m.ActiveId), saving.AfterSave);
        var done = Send(saving, new SavedMsg("/work/a.sql", saving.Editor.Version, saving.ActiveId));
        Assert.Equal(2, done.Buffers.Count);

        // Nothing to save: closes at once.
        Assert.Equal(2, Run(Three(), "wq").Buffers.Count);
        Assert.Equal(2, Run(Three(), "x").Buffers.Count);
    }

    [Fact]
    public async Task Wa_saves_every_buffer_with_changes_and_wqa_then_quits()
    {
        var m = Send(Three(), Key(ConsoleKey.X, 'x'));
        m = Send(Send(m, new SwitchBufferMsg(1)), Key(ConsoleKey.X, 'x'));

        var (first, write) = Ex(m, "wa");
        Assert.NotNull(write);
        Assert.IsType<SaveAllAction>(first.AfterSave);
        var second = Send(first, new SavedMsg("/work/a.sql", first.Editor.Version, first.ActiveId));
        Assert.IsType<SaveAllAction>(second.AfterSave);
        var finished = Send(second, new SavedMsg("/work/b.sql", second.Editor.Version, second.ActiveId));
        Assert.Null(finished.AfterSave);
        Assert.Contains("All buffers are saved", finished.Notice);

        var (quitting, _) = Ex(m, "wqa");
        var one = Send(quitting, new SavedMsg("/work/a.sql", quitting.Editor.Version, quitting.ActiveId));
        var (_, quit) = Step(one, new SavedMsg("/work/b.sql", one.Editor.Version, one.ActiveId));
        Assert.IsType<QuitMsg>(await quit!());
    }

    // ── :e ───────────────────────────────────────────────────────────────────

    [Fact]
    public void E_reads_the_file_and_puts_it_in_the_buffer_in_front()
    {
        var (m, cmd) = Ex(Three(), "e /work/x.sql");
        Assert.NotNull(cmd);
        var overlay = Assert.IsType<OpenFileOverlay>(m.Overlay);
        Assert.True(overlay.InPlace);
        Assert.Equal("/work/x.sql", overlay.Reading);

        var done = Send(m, new FileReadMsg("/work/x.sql", "select 9"));
        Assert.Equal(3, done.Buffers.Count);
        Assert.Equal("select 9", done.Editor.FullText);
        Assert.Equal(0, done.ActiveIndex);
    }

    [Fact]
    public void E_of_a_file_open_in_another_buffer_switches_to_it()
    {
        var (m, _) = Ex(Three(), "e /work/c.sql");
        var done = Send(m, new FileReadMsg("/work/c.sql", "c"));
        Assert.Equal(2, done.ActiveIndex);
        Assert.Equal(3, done.Buffers.Count);
    }
}
