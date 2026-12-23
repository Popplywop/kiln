using ConsoleForge.Widgets;

using Kiln.Editor;
using Kiln.Keys;
using Kiln.Settings;
using Kiln.Views;

using static Kiln.Tests.Buffers.BufferTests;

namespace Kiln.Tests.Views;

/// <summary>The <c>cursorLine</c> setting: Vim's cursorline, from settings.json, <c>:set</c> and the palette.</summary>
public class CursorLineTests
{
    private static KilnModel Editing(bool cursorLine = true) =>
        (InMain("select 1\nfrom t\nwhere x = 1") with
        {
            StoredSettings = new KilnSettings { Autocomplete = false, CursorLine = cursorLine },
            // A file of its own, so another test saving settings meanwhile cannot change what this one reads back.
            SettingsPath = Path.Combine(IsolatedHome.Path, "cursorline-" + Guid.NewGuid().ToString("N"), "settings.json"),
            Width = 80,
            Height = 24,
        }).Relayout();

    private static KilnModel Ex(KilnModel m, string command) =>
        Send(Type(Send(m with { Editor = m.Editor.WithVim(true) }, Key(ConsoleKey.Oem1, ':')), command[1..]), Key(ConsoleKey.Enter, '\r'));

    private static TextArea Area(KilnModel m) => Frame.Focusable<TextArea>(m.View()).Single();

    [Fact]
    public void It_is_on_unless_the_file_says_otherwise()
    {
        Assert.True(new KilnSettings().CursorLine);
        var path = Path.Combine(Path.GetTempPath(), "kiln-tests-" + Guid.NewGuid().ToString("N"), "settings.json");
        try
        {
            var store = new SettingsStore(path);
            Assert.True(store.Load(out _).CursorLine);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "{\"vim\": true}");
            Assert.True(store.Load(out _).CursorLine);
            File.WriteAllText(path, "{\"cursorLine\": false}");
            Assert.False(store.Load(out _).CursorLine);
            store.Save(new KilnSettings { CursorLine = false });
            Assert.Contains("\"cursorLine\": false", File.ReadAllText(path));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    [Fact]
    public void The_setting_is_passed_to_the_text_area()
    {
        Assert.True(Area(Editing(true)).HighlightCursorLine);
        Assert.False(Area(Editing(false)).HighlightCursorLine);
    }

    [Fact]
    public void The_cursors_row_and_its_number_are_tinted_while_the_editor_has_the_keys()
    {
        var m = Editing();
        m = m with { Editor = m.Editor.With(m.Editor.Text with { CursorRow = 1, CursorCol = 0 }, out _) };
        var tint = Theming.Theme.CursorLineStyle.Bg;

        var focused = TextScreen.Paint((m with { Focus = Pane.Editor }).View(), m.Width, m.Height, Theming.Theme);
        // Row 2 of the screen is line 2: the border, then the lines. The text, past its end, and the line number are tinted.
        Assert.Equal(tint, focused.StyleAt(4, 2).Bg);
        Assert.Equal(tint, focused.StyleAt(30, 2).Bg);
        Assert.Equal(tint, focused.StyleAt(2, 2).Bg);
        Assert.NotEqual(tint, focused.StyleAt(4, 1).Bg);
        Assert.NotEqual(tint, focused.StyleAt(4, 3).Bg);
        Assert.False(TextScreen.IsReverse(focused.StyleAt(4, 2)));

        var idle = TextScreen.Paint((m with { Focus = Pane.Results }).View(), m.Width, m.Height, Theming.Theme);
        Assert.NotEqual(tint, idle.StyleAt(4, 2).Bg);

        var off = TextScreen.Paint((m with { StoredSettings = m.StoredSettings with { CursorLine = false } }).View(), m.Width, m.Height, Theming.Theme);
        Assert.NotEqual(tint, off.StyleAt(4, 2).Bg);
    }

    [Theory]
    [InlineData(":set nocursorline", true, false)]
    [InlineData(":set nocul", true, false)]
    [InlineData(":set cursorline", false, true)]
    [InlineData(":set cul", false, true)]
    [InlineData(":set cursorline!", true, false)]
    [InlineData(":set invcul", false, true)]
    public async Task Set_turns_it_on_or_off_and_remembers_it(string line, bool before, bool expected)
    {
        var start = Editing(before);
        var (after, cmd) = Step(Type(Send(start with { Editor = start.Editor.WithVim(true) }, Key(ConsoleKey.Oem1, ':')), line[1..]), Key(ConsoleKey.Enter, '\r'));
        Assert.Equal(expected, after.StoredSettings.CursorLine);
        Assert.Equal(expected ? "Cursor line on" : "Cursor line off", after.Notice);
        Assert.Equal(expected, Area(after).HighlightCursorLine);
        Assert.IsType<SettingsSavedMsg>(await cmd!());
        Assert.Equal(expected, new SettingsStore(after.SettingsPath).Load(out _).CursorLine);
    }

    [Fact]
    public void Set_with_a_question_mark_says_the_value_in_force()
    {
        Assert.Equal("cursorline", Ex(Editing(true), ":set cursorline?").Notice);
        Assert.Equal("nocursorline", Ex(Editing(false), ":set cul?").Notice);
        Assert.True(Ex(Editing(true), ":set cursorline?").StoredSettings.CursorLine);
    }

    [Fact]
    public void The_palette_lists_the_toggle_and_it_flips_the_setting()
    {
        var entries = Assert.IsType<PaletteOverlay>(Send(Editing(), new OpenPaletteMsg()).Overlay).State.Entries;
        Assert.Contains(entries, e => e.Description == "toggle cursor line");

        var off = Send(Editing(true), new ToggleCursorLineMsg());
        Assert.False(off.StoredSettings.CursorLine);
        Assert.True(Send(off, new ToggleCursorLineMsg()).StoredSettings.CursorLine);
    }
}
