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
    public void Unknown_keys_are_ignored()
    {
        var store = Store();
        Directory.CreateDirectory(Path.GetDirectoryName(store.Path)!);
        File.WriteAllText(store.Path, "{\"vim\": true, \"somethingNew\": 3}");
        Assert.True(store.Load(out var problem).Vim);
        Assert.Null(problem);
    }

    [Fact]
    public void The_default_path_is_beside_the_saved_connections()
    {
        Assert.Equal(Path.GetDirectoryName(Kiln.Data.Connections.ProfileStore.DefaultPath), Path.GetDirectoryName(SettingsStore.DefaultPath));
        Assert.Equal("settings.json", Path.GetFileName(SettingsStore.DefaultPath));
    }
}
