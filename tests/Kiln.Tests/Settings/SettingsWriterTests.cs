using System.Text;

using Kiln.Settings;

namespace Kiln.Tests.Settings;

/// <summary>Writes to the settings file: which one wins, and what of the file survives.</summary>
public sealed class SettingsWriterTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("kiln-writer-").FullName;

    private string File1 => Path.Combine(_dir, "settings.json");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static SettingChange Change(int number, string path, string raw) => new(number, path.Split('.'), raw);

    [Fact]
    public void Two_changes_both_end_up_in_the_file_whichever_is_written_first()
    {
        File.WriteAllText(File1, "{ \"vim\": false, \"mouse\": true }");
        var writer = new SettingsWriter();
        writer.Write(File1, Change(2, "mouse", "false"), out _);
        writer.Write(File1, Change(1, "vim", "true"), out _);
        Assert.Equal("{ \"vim\": true, \"mouse\": false }", File.ReadAllText(File1));
    }

    [Fact]
    public void Of_two_changes_to_one_setting_the_later_stays_when_the_earlier_arrives_last()
    {
        var writer = new SettingsWriter();
        writer.Write(File1, Change(2, "vim", "false"), out _);
        Assert.False(SettingsText.Read(writer.Write(File1, Change(1, "vim", "true"), out _)!).Settings.Vim);
        Assert.False(new SettingsStore(File1).Load(out _).Vim);
    }

    [Fact]
    public async Task Many_changes_at_once_all_arrive()
    {
        var writer = new SettingsWriter();
        string[] names = ["vim", "mouse", "history", "autocomplete", "cursorLine", "vimClipboard", "restoreSession"];
        await Task.WhenAll(Enumerable.Range(1, 210).Select(i => Task.Run(() =>
            writer.Write(File1, Change(i, names[i % names.Length], i > 203 ? "false" : "true"), out _), TestContext.Current.CancellationToken)));
        var s = new SettingsStore(File1).Load(out var problem);
        Assert.Null(problem);
        Assert.Equal((false, false, false, false, false, false, false), (s.Vim, s.Mouse, s.History, s.Autocomplete, s.CursorLine, s.VimClipboard, s.RestoreSession));
    }

    [Fact]
    public void An_edit_made_outside_is_kept()
    {
        var writer = new SettingsWriter();
        File.WriteAllText(File1, "{ \"vim\": false }");
        writer.Write(File1, Change(1, "vim", "true"), out _);
        File.WriteAllText(File1, "{ \"vim\": true, \"maxRows\": 7 } // theirs");
        Assert.Equal("{ \"vim\": false, \"maxRows\": 7 } // theirs", writer.Write(File1, Change(2, "vim", "false"), out _));
    }

    [Fact]
    public void A_broken_file_is_not_written()
    {
        File.WriteAllText(File1, "{ \"vim\": false\n \"mouse\": 1 }");
        Assert.Null(new SettingsWriter().Write(File1, Change(1, "vim", "true"), out var fault));
        Assert.Equal(2, fault!.Line);
        Assert.Equal("{ \"vim\": false\n \"mouse\": 1 }", File.ReadAllText(File1));
    }

    [Fact]
    public void A_file_that_is_not_text_is_not_written()
    {
        byte[] bytes = [.. "{ \"a\": \""u8, 0xE9, .. "\" }"u8];
        File.WriteAllBytes(File1, bytes);
        Assert.Throws<IOException>(() => new SettingsWriter().Write(File1, Change(1, "vim", "true"), out _));
        Assert.Equal(bytes, File.ReadAllBytes(File1));
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-16")]
    [InlineData("utf-16BE")]
    public void The_byte_order_mark_and_the_line_endings_stay(string name)
    {
        var encoding = Encoding.GetEncoding(name);
        File.WriteAllText(File1, "{\r\n  \"vim\": false\r\n}\r\n", encoding);
        new SettingsWriter().Write(File1, Change(1, "mouse", "false"), out _);
        Assert.Equal([.. encoding.GetPreamble(), .. encoding.GetBytes("{\r\n  \"vim\": false,\r\n  \"mouse\": false\r\n}\r\n")], File.ReadAllBytes(File1));

        new SettingsWriter().Save(File1, "{\r\n}", 0);
        Assert.Equal([.. encoding.GetPreamble(), .. encoding.GetBytes("{\r\n}")], File.ReadAllBytes(File1));
    }

    [Fact]
    public void The_users_text_keeps_a_change_that_was_made_after_it_was_taken()
    {
        var writer = new SettingsWriter();
        File.WriteAllText(File1, "{ \"vim\": false }");
        writer.Write(File1, Change(5, "vim", "true"), out _);
        Assert.Equal("{ \"vim\": true, \"maxRows\": 1 }", writer.Save(File1, "{ \"vim\": false, \"maxRows\": 1 }", upTo: 4));
        // And one it already had, or that the user has since written otherwise, does not come back when its write is late.
        Assert.Equal("{ \"vim\": false }", writer.Save(File1, "{ \"vim\": false }", upTo: 6));
        Assert.Equal("{ \"vim\": false }", writer.Write(File1, Change(6, "vim", "true"), out _));
        Assert.Equal("{ \"vim\": false }", File.ReadAllText(File1));
    }

    [Fact]
    public void A_link_stays_a_link_and_the_file_it_names_keeps_its_permissions()
    {
        if (OperatingSystem.IsWindows()) return; // Making a link needs a privilege there.
        var real = Path.Combine(_dir, "dotfiles", "kiln.json");
        Directory.CreateDirectory(Path.GetDirectoryName(real)!);
        File.WriteAllText(real, "{ \"vim\": false }");
        File.SetUnixFileMode(real, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.CreateSymbolicLink(File1, "dotfiles/kiln.json");

        new SettingsWriter().Write(File1, Change(1, "vim", "true"), out _);
        Assert.Equal("dotfiles/kiln.json", new FileInfo(File1).LinkTarget);
        Assert.Equal("{ \"vim\": true }", File.ReadAllText(real));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(real));
    }

    [Fact]
    public void Paths_are_the_same_through_links_of_files_and_directories()
    {
        if (OperatingSystem.IsWindows()) return; // As above.
        Directory.CreateDirectory(Path.Combine(_dir, "a"));
        var real = Path.Combine(_dir, "a", "s.json");
        File.WriteAllText(real, "{}");
        Directory.CreateSymbolicLink(Path.Combine(_dir, "b"), "a");
        File.CreateSymbolicLink(Path.Combine(_dir, "c"), Path.Combine("b", "s.json"));
        Assert.True(SettingsDisk.Same(Path.Combine(_dir, "b", "s.json"), real));
        Assert.True(SettingsDisk.Same(Path.Combine(_dir, "c"), real));
        Assert.False(SettingsDisk.Same(Path.Combine(_dir, "a", "t.json"), real));
        File.CreateSymbolicLink(Path.Combine(_dir, "loop"), "loop");
        Assert.False(SettingsDisk.Same(Path.Combine(_dir, "loop"), real));
    }

    [Fact]
    public void The_file_is_made_with_the_defaults_once()
    {
        var path = Path.Combine(_dir, "new", "settings.json");
        Assert.True(new SettingsWriter().Create(path));
        Assert.Equal(SettingsText.Default, File.ReadAllText(path));
        File.WriteAllText(path, "{}");
        Assert.False(new SettingsWriter().Create(path));
        Assert.Equal("{}", File.ReadAllText(path));
    }
}
