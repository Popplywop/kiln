using Kiln.Settings;

namespace Kiln.Tests.Settings;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "kiln-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private SettingsStore Store() => new(Path.Combine(_dir, "nested", "settings.json"));

    [Fact]
    public void A_missing_file_gives_the_defaults_without_complaint()
    {
        var settings = Store().Load(out var problem);
        Assert.False(settings.Vim);
        Assert.Null(problem);
    }

    [Fact]
    public void Settings_round_trip_and_the_directory_is_created()
    {
        var store = Store();
        store.Save(new KilnSettings { Vim = true });
        Assert.True(store.Load(out var problem).Vim);
        Assert.Null(problem);
        Assert.False(File.Exists(store.Path + ".tmp"));

        store.Save(new KilnSettings { Vim = false });
        Assert.False(store.Load(out _).Vim);
    }

    [Fact]
    public void The_explorer_is_automatic_and_40_wide_unless_the_file_says_otherwise()
    {
        var defaults = Store().Load(out _).Explorer;
        Assert.Null(defaults.Visible);
        Assert.Equal(40, defaults.Width);
    }

    [Fact]
    public void The_explorers_choice_and_width_round_trip()
    {
        var store = Store();
        store.Save(new KilnSettings { Explorer = new ExplorerSettings { Visible = false, Width = 42 } });

        var back = store.Load(out _).Explorer;
        Assert.False(back.Visible);
        Assert.Equal(42, back.Width);
        Assert.Contains("\"explorer\"", File.ReadAllText(store.Path));
    }

    [Fact]
    public void The_clipboard_setting_is_on_unless_the_file_says_otherwise()
    {
        Assert.True(Store().Load(out _).VimClipboard);

        var store = Store();
        Directory.CreateDirectory(Path.GetDirectoryName(store.Path)!);
        File.WriteAllText(store.Path, "{\"vim\": true}");
        Assert.True(store.Load(out _).VimClipboard);

        File.WriteAllText(store.Path, "{\"vimClipboard\": false}");
        Assert.False(store.Load(out _).VimClipboard);
    }

    [Fact]
    public void The_clipboard_setting_round_trips_beside_vim()
    {
        var store = Store();
        store.Save(new KilnSettings { Vim = true, VimClipboard = false });
        var back = store.Load(out var problem);
        Assert.Null(problem);
        Assert.True(back.Vim);
        Assert.False(back.VimClipboard);
        Assert.Contains("\"vimClipboard\": false", File.ReadAllText(store.Path));

        store.Save(new KilnSettings());
        Assert.True(store.Load(out _).VimClipboard);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("[]")]
    [InlineData("{\"vim\": \"yes\"}")]
    [InlineData("")]
    public void A_corrupt_file_gives_the_defaults_and_says_why(string content)
    {
        var store = Store();
        Directory.CreateDirectory(Path.GetDirectoryName(store.Path)!);
        File.WriteAllText(store.Path, content);

        var settings = store.Load(out var problem);
        Assert.False(settings.Vim);
        Assert.NotNull(problem);
        Assert.Contains("settings.json", problem);
    }

    [Fact]
    public void Unknown_keys_are_ignored_and_reported()
    {
        var store = Store();
        Directory.CreateDirectory(Path.GetDirectoryName(store.Path)!);
        File.WriteAllText(store.Path, "{\"vim\": true, \"somethingNew\": 3}");
        Assert.True(store.Load(out var problem).Vim);
        Assert.Equal("settings.json, line 1: \"somethingNew\" is not a setting; it is ignored.", problem);
    }

    [Fact]
    public void The_default_path_is_beside_the_saved_connections()
    {
        Assert.Equal(Path.GetDirectoryName(Kiln.Data.Connections.ProfileStore.DefaultPath), Path.GetDirectoryName(SettingsStore.DefaultPath));
        Assert.Equal("settings.json", Path.GetFileName(SettingsStore.DefaultPath));
    }

    [Fact]
    public void Format_choices_default_when_left_out()
    {
        var store = Store();
        Directory.CreateDirectory(Path.GetDirectoryName(store.Path)!);
        File.WriteAllText(store.Path, "{\"vim\": true}");
        var options = store.Load(out var problem).Format.ToOptions();
        Assert.Null(problem);
        Assert.Equal(new Kiln.Data.Scripting.FormatOptions(), options);
        Assert.Equal(Kiln.Data.Scripting.KeywordCase.Upper, options.KeywordCase);
        Assert.Equal(4, options.IndentSize);
        Assert.False(options.AlignClauseBodies);
        Assert.True(options.PredicatePerLine);
    }

    [Fact]
    public void Format_choices_round_trip_as_words()
    {
        var store = Store();
        store.Save(new KilnSettings { Format = new FormatSettings { KeywordCase = Kiln.Data.Scripting.KeywordCase.Lower, Indent = 2, AlignClauseBodies = true, PredicatePerLine = false } });
        var text = File.ReadAllText(store.Path);
        Assert.Contains("\"keywordCase\": \"lower\"", text);
        Assert.Contains("\"indent\": 2", text);

        var back = store.Load(out var problem).Format;
        Assert.Null(problem);
        Assert.Equal(Kiln.Data.Scripting.KeywordCase.Lower, back.KeywordCase);
        Assert.Equal(2, back.Indent);
        Assert.True(back.AlignClauseBodies);
        Assert.False(back.PredicatePerLine);
    }

    [Fact]
    public void An_unknown_keyword_case_does_not_cost_the_rest_of_the_file()
    {
        var store = Store();
        Directory.CreateDirectory(Path.GetDirectoryName(store.Path)!);
        File.WriteAllText(store.Path, "{\"vim\": true, \"format\": {\"keywordCase\": \"shout\", \"indent\": 99}}");
        var settings = store.Load(out var problem);
        Assert.Contains("\"upper\", \"lower\" or \"pascal\", not \"shout\"", problem);
        Assert.True(settings.Vim);
        Assert.Equal(Kiln.Data.Scripting.KeywordCase.Upper, settings.Format.KeywordCase);
        Assert.Equal(8, settings.Format.ToOptions().EffectiveIndentSize);
    }

    // The generated JSON reader ignores the initializer of an init-only property the file leaves out, so a setting added
    // with init would load as false, 0 or null. Every level that has settings is here, empty.
    [Fact]
    public void Everything_the_file_leaves_out_loads_as_its_default()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("kiln-settings-").FullName, "settings.json");
        File.WriteAllText(path, """{ "explorer": {}, "format": {}, "snippets": { "x": {} } }""");
        var loaded = new SettingsStore(path).Load(out var problem);
        Assert.Null(problem);
        Assert.Equal(new SnippetSetting(), Assert.Single(loaded.Snippets).Value);
        var defaults = new KilnSettings();
        Assert.Equal(defaults, loaded with { Snippets = defaults.Snippets });
    }

    [Theory]
    [InlineData("{ \"history\": false, \"restoreSession\": true, \"vim\" true }", false, true)]
    [InlineData("{ \"history\": true, \"restoreSession\": true, \"vim\" true }", true, true)]
    // After the mistake, twice, hidden by a comment that is not closed, spelled otherwise, or not there: that is not certain.
    [InlineData("{ \"vim\" true, \"history\": true, \"restoreSession\": true }", false, false)]
    [InlineData("{ \"history\": true, \"vim\" true, \"history\": false }", false, false)]
    [InlineData("{ \"history\": true, /* \"history\": false }", false, false)]
    [InlineData("{ \"history\": true, \"vim\" true, \"hist\\u006fry\": false }", false, false)]
    [InlineData("{ \"explorer\": { \"history\": true }, \"vim\" true }", false, false)]
    [InlineData("{ \"history\": \"true\", \"vim\" true }", false, false)]
    [InlineData("{ \"histor", false, false)]
    [InlineData("", false, false)]
    [InlineData("[]", false, false)]
    public void A_file_that_cannot_be_read_turns_nothing_on_that_writes_scripts_to_disk(string text, bool history, bool session)
    {
        var store = Store();
        Directory.CreateDirectory(Path.GetDirectoryName(store.Path)!);
        File.WriteAllText(store.Path, text);
        var settings = store.Load(out var problem, out var unread);
        Assert.True(unread);
        Assert.Equal((history, session), (settings.History, settings.RestoreSession));
        Assert.Equal(!history, problem!.Contains("history", StringComparison.Ordinal));
        Assert.Equal(!session, problem.Contains("session", StringComparison.Ordinal));
        Assert.True(settings.Mouse);
    }

    [Fact]
    public void A_file_that_reads_or_is_not_there_has_history_and_the_session_as_it_says()
    {
        var store = Store();
        Assert.Equal((true, true), (store.Load(out _, out var unread).History, store.Load(out _).RestoreSession));
        Assert.False(unread);
        Directory.CreateDirectory(Path.GetDirectoryName(store.Path)!);
        File.WriteAllText(store.Path, "{ \"histroy\": false }");
        Assert.True(store.Load(out _, out unread).History);
        Assert.False(unread);
    }
}
