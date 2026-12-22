using System.Runtime.CompilerServices;

namespace Kiln.Tests;

/// <summary>
/// Points HOME at a fresh directory before any test runs. The stores' default paths (settings, connections,
/// history) are computed once from the user profile, and a test that plays a run through the model would
/// otherwise append it to the developer's real <c>~/.config/kiln/history.jsonl</c>.
/// </summary>
internal static class IsolatedHome
{
    public static string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "kiln-tests-" + Environment.ProcessId);

    [ModuleInitializer]
    internal static void Initialize()
    {
        Directory.CreateDirectory(Path);
        Environment.SetEnvironmentVariable("HOME", Path);
        Environment.SetEnvironmentVariable("USERPROFILE", Path);
    }
}

public class IsolatedHomeTests
{
    [Fact]
    public void The_stores_default_paths_are_under_the_test_home()
    {
        Assert.StartsWith(IsolatedHome.Path, Kiln.Data.Connections.ProfileStore.DefaultPath, StringComparison.Ordinal);
        Assert.StartsWith(IsolatedHome.Path, Kiln.Settings.SettingsStore.DefaultPath, StringComparison.Ordinal);
        Assert.StartsWith(IsolatedHome.Path, Kiln.History.HistoryStore.DefaultPath, StringComparison.Ordinal);
    }
}
