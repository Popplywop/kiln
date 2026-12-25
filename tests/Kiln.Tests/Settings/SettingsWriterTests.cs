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
        Assert.Equal("{ \"vim\": true, \"maxRows\": 1 }", writer.Save(File1, "{ \"vim\": false, \"maxRows\": 1 }", upTo: 4).Text);
        // And one it already had, or that the user has since written otherwise, does not come back when its write is late.
        Assert.Equal("{ \"vim\": false }", writer.Save(File1, "{ \"vim\": false }", upTo: 6).Text);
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
        Assert.True(new SettingsWriter().Create(path, SettingsText.Default));
        Assert.Equal(SettingsText.Default, File.ReadAllText(path));
        File.WriteAllText(path, "{}");
        Assert.False(new SettingsWriter().Create(path, SettingsText.Default));
        Assert.Equal("{}", File.ReadAllText(path));
    }

    // ── Other windows and other programs ─────────────────────────────────────

    [Fact]
    public async Task A_write_waits_for_another_window_and_then_starts_from_what_that_one_left()
    {
        File.WriteAllText(File1, "{ \"vim\": false }");
        var writer = new SettingsWriter { Patience = TimeSpan.FromMinutes(1) };
        Task<string?> write;
        using (SettingsLock.Hold(File1, TimeSpan.Zero)!)
        {
            write = Task.Run(() => writer.Write(File1, Change(1, "vim", "true"), out _), TestContext.Current.CancellationToken);
            await Task.Delay(50, TestContext.Current.CancellationToken);
            Assert.False(write.IsCompleted);
            File.WriteAllText(File1, "{ \"vim\": false, \"maxRows\": 3 }");
        }
        Assert.Equal("{ \"vim\": true, \"maxRows\": 3 }", await write);
    }

    [Fact]
    public void A_window_that_does_not_let_go_does_not_stop_this_one_for_good()
    {
        using var held = SettingsLock.Hold(File1, TimeSpan.Zero);
        Assert.NotNull(held);
        Assert.Null(SettingsLock.Hold(File1, TimeSpan.FromMilliseconds(30)));
        Assert.NotNull(new SettingsWriter { Patience = TimeSpan.FromMilliseconds(30) }.Write(File1, Change(1, "vim", "true"), out _));
        Assert.True(new SettingsStore(File1).Load(out _).Vim);
    }

    [Fact]
    public void Where_there_can_be_no_lock_nobody_waits_for_one()
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();
        Assert.Null(SettingsLock.Hold(Path.Combine(_dir, "nowhere", "settings.json"), TimeSpan.FromMinutes(10)));
        Assert.True(waited.Elapsed < TimeSpan.FromMinutes(5));
    }

    [Fact]
    public void A_file_seen_half_written_is_looked_at_again()
    {
        File.WriteAllText(File1, "");
        var pauses = 0;
        var bytes = SettingsDisk.ReadSettled(File1, _ => File.WriteAllText(File1, ++pauses == 1 ? "{ \"vi" : "{ \"vim\": true }"));
        Assert.Equal((2, "{ \"vim\": true }"), (pauses, Encoding.UTF8.GetString(bytes!)));

        // One that stays like that is what it is, and one that has been like that for a while is not waited for.
        File.WriteAllText(File1, "{ \"vi");
        Assert.Equal(5, SettingsDisk.ReadSettled(File1, _ => pauses++)!.Length);
        Assert.InRange(pauses, 3, 20);
        File.SetLastWriteTimeUtc(File1, DateTime.UtcNow.AddMinutes(-1));
        Assert.Equal(5, SettingsDisk.ReadSettled(File1, _ => Assert.Fail("waited"))!.Length);
        Assert.Null(SettingsDisk.ReadSettled(Path.Combine(_dir, "none")));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \n")]
    public void A_file_that_is_gone_or_empty_starts_from_what_it_was(string? left)
    {
        if (left is not null) File.WriteAllText(File1, left);
        var file = new SettingsWriter().Write(File1, [Change(1, "vim", "true")], () => "// mine\n{ \"vim\": false }", out _);
        Assert.Equal("// mine\n{ \"vim\": true }", file!.Text);
        Assert.Equal(file.Text, File.ReadAllText(File1));
    }

    [Fact]
    public void A_file_changed_since_it_was_read_is_not_replaced()
    {
        File.WriteAllText(File1, "theirs");
        Assert.False(SettingsDisk.Replace(File1, "ours", SettingsDisk.Utf8, new("before"u8.ToArray())));
        Assert.False(SettingsDisk.Replace(File1, "ours", SettingsDisk.Utf8, new(null)));
        Assert.Equal("theirs", File.ReadAllText(File1));
        Assert.True(SettingsDisk.Replace(File1, "ours", SettingsDisk.Utf8, new("theirs"u8.ToArray())));
        Assert.Equal([File1], Directory.GetFiles(_dir));
    }

    [Fact]
    public void A_read_only_file_is_refused_by_name_and_nothing_is_left_behind()
    {
        File.WriteAllText(File1, "{ \"vim\": false }");
        File.SetAttributes(File1, FileAttributes.ReadOnly);
        try
        {
            Assert.Equal("settings.json is read-only.", Assert.Throws<UnauthorizedAccessException>(() => new SettingsWriter().Write(File1, Change(1, "vim", "true"), out _)).Message);
            Assert.Throws<UnauthorizedAccessException>(() => new SettingsWriter().Save(File1, "{ }", 0));
            Assert.Equal("{ \"vim\": false }", File.ReadAllText(File1));
            Assert.DoesNotContain(Directory.GetFiles(_dir), f => f.EndsWith(".tmp", StringComparison.Ordinal));
        }
        finally { File.SetAttributes(File1, FileAttributes.Normal); }
    }

    [Fact]
    public void A_text_the_user_saves_also_goes_into_a_file_whose_folder_cannot_be_written()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess) return; // A folder's permissions stop neither.
        File.WriteAllText(File1, "{ }");
        File.SetUnixFileMode(_dir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            new SettingsWriter().Save(File1, "{ \"vim\": true }", 0);
            Assert.Equal("{ \"vim\": true }", File.ReadAllText(File1));
        }
        finally { File.SetUnixFileMode(_dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
    }

    [Fact]
    public void An_older_text_of_the_same_buffer_does_not_replace_a_newer_one()
    {
        var writer = new SettingsWriter();
        writer.Save(File1, "{ \"maxRows\": 2 }", 0, bufferId: 1, version: 5);
        var late = writer.Save(File1, "{ \"maxRows\": 1 }", 0, bufferId: 1, version: 4);
        Assert.Equal(("{ \"maxRows\": 2 }", 5), (late.Text, late.Version));
        Assert.Equal("{ \"maxRows\": 2 }", File.ReadAllText(File1));
        Assert.Equal("{ }", writer.Save(File1, "{ }", 0, bufferId: 2, version: 1).Text);
    }
}
