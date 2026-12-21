using Kiln.Data.Connections;

namespace Kiln.Tests.Connections;

public sealed class ProfileStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "kiln-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private ProfileStore Store() => new(Path.Combine(_dir, "nested", "connections.json"));

    private static readonly ConnectionProfile[] Sample =
    [
        new("dev", "localhost", "master", AuthenticationKind.SqlLogin, "sa", TrustServerCertificate: true),
        new("prod", "db.example.com,1444", null, AuthenticationKind.EntraInteractive, "me@example.com", Encrypt: EncryptMode.Strict, ApplicationName: "Kiln-prod"),
        new("win", "SQL01\\INST", "Sales", AuthenticationKind.WindowsIntegrated),
        new("ci", "x", Authentication: AuthenticationKind.EntraDefault, Encrypt: EncryptMode.Optional),
    ];

    [Fact]
    public void MissingFileIsEmpty() => Assert.Empty(Store().Load());

    [Fact]
    public void RoundTrips()
    {
        var store = Store();
        store.Save(Sample);
        Assert.Equal(Sample, store.Load());
    }

    [Fact]
    public void SaveReplacesPreviousContents()
    {
        var store = Store();
        store.Save(Sample);
        store.Save(Sample.Take(1));
        Assert.Single(store.Load());
        Assert.False(File.Exists(store.Path + ".tmp"));
    }

    [Fact]
    public void FileNeverHoldsAPassword()
    {
        var store = Store();
        var secret = "S3cr3t!pw-" + Guid.NewGuid();
        var profile = Sample[0];
        // The only place a password goes is the connection string, built at connect time.
        Assert.Contains(secret, profile.ToConnectionString(secret));
        store.Save([profile]);
        var text = File.ReadAllText(store.Path);
        Assert.DoesNotContain(secret, text);
        Assert.DoesNotContain("password", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EnumsAreWrittenAsReadableNames()
    {
        var store = Store();
        store.Save(Sample);
        var text = File.ReadAllText(store.Path);
        Assert.Contains("\"entraInteractive\"", text);
        Assert.Contains("\"strict\"", text);
    }

    [Fact]
    public void CorruptFileIsReportedNotSwallowed()
    {
        var store = Store();
        Directory.CreateDirectory(Path.GetDirectoryName(store.Path)!);
        File.WriteAllText(store.Path, "{ not json");
        Assert.Throws<InvalidDataException>(store.Load);
    }

    [Fact]
    public void FileIsOwnerOnlyOnUnix()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file modes only");
        if (OperatingSystem.IsWindows()) return;
        var store = Store();
        store.Save(Sample);
        store.Save(Sample); // second save goes through the rename path too
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(store.Path));
        Assert.Equal(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
            File.GetUnixFileMode(Path.GetDirectoryName(store.Path)!));
    }
}
