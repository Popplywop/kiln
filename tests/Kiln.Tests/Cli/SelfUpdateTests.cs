using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;

using Kiln.Cli;

namespace Kiln.Tests.Cli;

public sealed class SelfUpdateTests : IDisposable
{
    private const string Releases = "https://github.com/Popplywop/kiln/releases";
    private const string Sni = "Microsoft.Data.SqlClient.SNI.dll";

    private readonly string _directory = Directory.CreateTempSubdirectory("kiln-update-test-").FullName;
    private readonly GitHub _gitHub = new();
    private readonly StringWriter _output = new();

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string At(string file) => Path.Combine(_directory, file);

    private string[] Files() => [.. Directory.EnumerateFileSystemEntries(_directory).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal)];

    // The program's file holds its version, which is what running it would print.
    private Task UpdateAsync(string? version, bool windows, string name = "kiln") =>
        new SelfUpdate(new HttpClient(_gitHub), At(name), "1.0.0", windows, async (path, ct) => "kiln " + await File.ReadAllTextAsync(path, ct) + "\n") { StallLimit = _gitHub.Quiet ? TimeSpan.FromMilliseconds(100) : TimeSpan.FromSeconds(30) }
            .UpdateAsync(version, _output, TestContext.Current.CancellationToken);

    private void InstallWindows()
    {
        foreach (var file in new[] { "kiln.exe", Sni, "LICENSE", "THIRD-PARTY-NOTICES.md" }) File.WriteAllText(At(file), "1.0.0");
    }

    [Fact]
    public async Task Linux_replaces_the_program_and_adds_nothing_beside_it()
    {
        File.WriteAllText(At("kiln"), "1.0.0");
        _gitHub.Release("1.1.0");
        await UpdateAsync(null, windows: false);
        Assert.Equal("1.1.0", File.ReadAllText(At("kiln")));
        Assert.Equal(["kiln"], Files());
        if (!OperatingSystem.IsWindows()) Assert.True(File.GetUnixFileMode(At("kiln")).HasFlag(UnixFileMode.UserExecute));
        Assert.Contains("Updated Kiln 1.0.0 to 1.1.0.", _output.ToString());
    }

    [Fact]
    public async Task Windows_replaces_the_program_and_the_library_it_needs()
    {
        InstallWindows();
        _gitHub.Release("1.1.0");
        await UpdateAsync(null, windows: true, "kiln.exe");
        Assert.Equal("1.1.0", File.ReadAllText(At("kiln.exe")));
        Assert.Equal("1.1.0", File.ReadAllText(At(Sni)));
        Assert.Equal(4, Files().Length);
    }

    [Fact]
    public async Task A_program_with_another_name_keeps_it()
    {
        File.WriteAllText(At("kiln-sql"), "1.0.0");
        _gitHub.Release("1.1.0");
        await UpdateAsync(null, windows: false, "kiln-sql");
        Assert.Equal("1.1.0", File.ReadAllText(At("kiln-sql")));
        Assert.Equal(["kiln-sql"], Files());
    }

    [Fact]
    public async Task A_file_in_use_is_left_for_the_next_start()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows keeps a file in use from being deleted.");
        InstallWindows();
        _gitHub.Release("1.1.0");
        // A running program can be renamed and not deleted. FileShare.Delete would allow both, so a program really runs.
        File.Copy(Path.Combine(Environment.SystemDirectory, "PING.EXE"), At("kiln.exe"), overwrite: true);
        using (var running = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(At("kiln.exe"), "-n 60 127.0.0.1") { RedirectStandardOutput = true })!)
        {
            await UpdateAsync(null, windows: true, "kiln.exe");
            Assert.Equal("1.1.0", File.ReadAllText(At("kiln.exe")));
            SelfUpdate.RemoveReplaced(At("kiln.exe"));
            Assert.Single(Files(), f => f.EndsWith(".kiln-old", StringComparison.Ordinal));
            running.Kill();
            await running.WaitForExitAsync(TestContext.Current.CancellationToken);
        }
        SelfUpdate.RemoveReplaced(At("kiln.exe"));
        Assert.Equal(4, Files().Length);
    }

    [Fact]
    public void Replaced_files_are_found_when_the_program_is_started_through_a_link()
    {
        var links = Directory.CreateDirectory(At("links")).FullName;
        File.WriteAllText(At("kiln.exe"), "1.0.0");
        File.WriteAllText(At("kiln.exe.0.kiln-old"), "0.9.0");
        try { File.CreateSymbolicLink(Path.Combine(links, "kiln.exe"), At("kiln.exe")); }
        catch (IOException) when (OperatingSystem.IsWindows()) { Assert.Skip("Windows only lets some users make links."); }
        SelfUpdate.RemoveReplaced(Path.Combine(links, "kiln.exe"));
        Assert.Equal(["kiln.exe", "links"], Files());
    }

    [Fact]
    public async Task A_download_left_by_an_update_that_was_killed_is_removed_but_not_a_recent_one()
    {
        File.WriteAllText(At("kiln"), "1.0.0");
        foreach (var name in new[] { ".kiln-update-old", ".kiln-update-recent" }) Directory.CreateDirectory(At(name));
        File.WriteAllText(Path.Combine(At(".kiln-update-old"), "kiln"), "half");
        Directory.SetLastWriteTimeUtc(At(".kiln-update-old"), DateTime.UtcNow.AddDays(-2));
        _gitHub.Release("1.1.0");
        await UpdateAsync(null, windows: false);
        Assert.Equal([".kiln-update-recent", "kiln"], Files());
    }

    [Fact]
    public async Task A_download_that_goes_quiet_is_given_up()
    {
        File.WriteAllText(At("kiln"), "1.0.0");
        _gitHub.Release("1.1.0");
        _gitHub.Quiet = true;
        await RefusedAsync(null, "nothing arrived");
    }

    [Theory]
    [InlineData("1.0.0")]
    [InlineData("0.9.0")]
    public async Task Nothing_newer_downloads_nothing(string latest)
    {
        File.WriteAllText(At("kiln"), "1.0.0");
        _gitHub.Release(latest);
        await UpdateAsync(null, windows: false);
        Assert.Contains("up to date", _output.ToString());
        Assert.Equal([$"{Releases}/latest"], _gitHub.Requests);
    }

    [Fact]
    public async Task A_version_asked_for_can_be_older()
    {
        File.WriteAllText(At("kiln"), "1.0.0");
        _gitHub.Release("0.9.0");
        await UpdateAsync("0.9.0", windows: false);
        Assert.Equal("0.9.0", File.ReadAllText(At("kiln")));
    }

    [Fact]
    public async Task A_version_that_does_not_exist_is_said_to_be_missing()
    {
        File.WriteAllText(At("kiln"), "1.0.0");
        _gitHub.Release("1.1.0");
        await RefusedAsync("9.9.9", "there is no release 9.9.9");
    }

    [Fact]
    public async Task A_download_that_was_changed_is_refused()
    {
        File.WriteAllText(At("kiln"), "1.0.0");
        _gitHub.Release("1.1.0", sum: new string('0', 64));
        await RefusedAsync(null, "does not match its checksum");
    }

    [Fact]
    public async Task A_program_that_does_not_run_is_refused()
    {
        File.WriteAllText(At("kiln"), "1.0.0");
        _gitHub.Release("1.1.0", content: "broken");
        await RefusedAsync(null, "does not run here");
    }

    private async Task RefusedAsync(string? version, string why)
    {
        var e = await Assert.ThrowsAsync<UpdateException>(() => UpdateAsync(version, windows: false));
        Assert.Contains(why, e.Message);
        Assert.Equal("1.0.0", File.ReadAllText(At("kiln")));
        Assert.Equal(["kiln"], Files());
    }

    [Fact]
    public async Task A_file_that_cannot_be_replaced_puts_the_others_back()
    {
        InstallWindows();
        File.Delete(At("THIRD-PARTY-NOTICES.md"));
        Directory.CreateDirectory(At("THIRD-PARTY-NOTICES.md"));
        _gitHub.Release("1.1.0");
        var e = await Assert.ThrowsAsync<UpdateException>(() => UpdateAsync(null, windows: true, "kiln.exe"));
        Assert.Contains("Nothing was changed", e.Message);
        Assert.All(["kiln.exe", Sni, "LICENSE"], f => Assert.Equal("1.0.0", File.ReadAllText(At(f))));
        Assert.Equal(4, Files().Length);
    }

    [Fact]
    public async Task A_build_that_is_not_a_release_is_not_replaced()
    {
        var error = new StringWriter();
        Assert.Equal(1, await SelfUpdate.RunAsync(null, _output, error));
        Assert.Contains("dotnet tool", error.ToString());
    }

    // The releases page: one release, which is also the latest.
    private sealed class GitHub : HttpMessageHandler
    {
        private readonly Dictionary<string, byte[]> _files = [];
        private string _latest = "";

        public List<string> Requests { get; } = [];

        /// <summary>Archives send their headers and then nothing.</summary>
        public bool Quiet { get; set; }

        public void Release(string version, string? content = null, string? sum = null)
        {
            _latest = $"{Releases}/tag/v{version}";
            content ??= version;
            (string Name, byte[] Bytes)[] archives = [("kiln-linux-x64.tar.gz", Tar(content)), ("kiln-win-x64.zip", Zip(content))];
            foreach (var (name, bytes) in archives) _files[$"{Releases}/download/v{version}/{name}"] = bytes;
            _files[$"{Releases}/download/v{version}/SHA256SUMS"] = System.Text.Encoding.ASCII.GetBytes(
                string.Concat(archives.Select(a => $"{sum ?? Convert.ToHexStringLower(SHA256.HashData(a.Bytes))}  {a.Name}\n")));
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            Requests.Add(url);
            // The real handler follows the redirect and says where it ended up.
            if (url == $"{Releases}/latest")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = new HttpRequestMessage(HttpMethod.Get, _latest) });
            return Task.FromResult(_files.TryGetValue(url, out var bytes)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = Quiet && !url.EndsWith("SHA256SUMS", StringComparison.Ordinal) ? new StreamContent(new QuietStream()) : new ByteArrayContent(bytes) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        private sealed class QuietStream : MemoryStream
        {
            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
                return 0;
            }
        }

        private static byte[] Tar(string content)
        {
            using var stream = new MemoryStream();
            using (var tar = new TarWriter(new GZipStream(stream, CompressionLevel.Fastest)))
            {
                tar.WriteEntry(new PaxTarEntry(TarEntryType.Directory, "kiln-linux-x64/") { Mode = (UnixFileMode)0b111_101_101 });
                foreach (var name in new[] { "kiln", "LICENSE", "THIRD-PARTY-NOTICES.md" })
                    tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "kiln-linux-x64/" + name) { DataStream = new MemoryStream(System.Text.Encoding.ASCII.GetBytes(content)) });
            }
            return stream.ToArray();
        }

        private static byte[] Zip(string content)
        {
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                foreach (var name in new[] { "kiln.exe", Sni, "LICENSE", "THIRD-PARTY-NOTICES.md" })
                {
                    using var writer = new StreamWriter(zip.CreateEntry("kiln-win-x64/" + name).Open());
                    writer.Write(content);
                }
            }
            return stream.ToArray();
        }
    }
}
