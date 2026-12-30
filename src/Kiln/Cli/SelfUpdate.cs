using System.ComponentModel;
using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Kiln.Cli;

/// <summary>
/// <c>kiln --update</c>: replaces the running program with a release from GitHub. It does what the install scripts do, but in
/// the program itself, so it needs no PowerShell, curl or tar, and updates the copy that was started wherever that is.
/// Nothing is replaced until the download matches its checksum and has been seen to run.
/// </summary>
/// <param name="http">Follows redirects, which is how GitHub names the latest release.</param>
/// <param name="program">The program to replace.</param>
/// <param name="current">The version it has.</param>
/// <param name="windows">Which release to install, and whether a file in use has to be moved out of the way first.</param>
/// <param name="readVersion">Runs a program with <c>--version</c> and returns what it prints.</param>
internal sealed class SelfUpdate(HttpClient http, string program, string current, bool windows, Func<string, CancellationToken, Task<string>> readVersion)
{
    private const string Releases = "https://github.com/Popplywop/kiln/releases";

    // Files that were in use when they were replaced. The ending is Kiln's own, so that clearing them up touches nothing else.
    private const string ReplacedSuffix = ".kiln-old";

    private const string SniLibrary = "Microsoft.Data.SqlClient.SNI.dll";

    private const string StagingPrefix = ".kiln-update-";

    private readonly string _directory = Path.GetDirectoryName(program)!;

    /// <summary>How long a download may bring nothing before it is given up.</summary>
    public TimeSpan StallLimit { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Updates this program to <paramref name="version"/>, or to the latest release when it is null; returns the process exit code.
    /// </summary>
    public static async Task<int> RunAsync(string? version, TextWriter output, TextWriter error)
    {
        // The dotnet tool and a build from source are more than one file, and something else keeps track of them.
        if (RuntimeFeature.IsDynamicCodeSupported)
        {
            await error.WriteLineAsync("--update is for the downloaded program. This Kiln is a dotnet tool or was built from source: update it the same way.");
            return 1;
        }
        if (!(OperatingSystem.IsWindows() || OperatingSystem.IsLinux()) || RuntimeInformation.ProcessArchitecture != Architecture.X64
            || Environment.ProcessPath is not { } path)
        {
            await error.WriteLineAsync($"There is no Kiln release for this system ({RuntimeInformation.RuntimeIdentifier}).");
            return 1;
        }

        using var cancel = new CancellationTokenSource();
        // Ctrl+C has to go through the cleanup instead of ending the process.
        ConsoleCancelEventHandler onCancel = (_, e) => { e.Cancel = true; cancel.Cancel(); };
        Console.CancelKeyPress += onCancel;
        try
        {
            using var http = new HttpClient();
            await new SelfUpdate(http, Resolved(path), ArgumentParser.Version, OperatingSystem.IsWindows(), ReadVersionAsync).UpdateAsync(version, output, cancel.Token);
            return 0;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            await error.WriteLineAsync("Stopped; nothing was changed.");
            return 1;
        }
        catch (Exception e) when (e is UpdateException or HttpRequestException or OperationCanceledException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync($"Could not update Kiln: {e.Message}");
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    /// <summary>
    /// Deletes what an update had to leave behind: Windows does not delete a program that is running, so the next start does.
    /// Files still in use stay for the start after that.
    /// </summary>
    /// <param name="program">The program that was started, or a link to it.</param>
    public static void RemoveReplaced(string? program)
    {
        if (program is null) return;
        try
        {
            foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(Resolved(program))!, "*" + ReplacedSuffix)) TryDelete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Loads SqlClient's network library now instead of at the first connection. A window that has not connected yet would
    /// otherwise load the one an update has put there meanwhile, which belongs to another version.
    /// </summary>
    public static void HoldLibrary() => NativeLibrary.TryLoad(Path.Combine(AppContext.BaseDirectory, SniLibrary), out _);

    // Replacing a link would leave the program it points to as it was, and the files of an update are beside that one.
    private static string Resolved(string path) => File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path;

    /// <summary>Installs <paramref name="version"/> (older ones too), or the latest release if that is newer.</summary>
    /// <exception cref="UpdateException">It cannot be done; the program is as it was unless the message says otherwise.</exception>
    public async Task UpdateAsync(string? version, TextWriter output, CancellationToken ct)
    {
        var wanted = version ?? await LatestAsync(ct);
        if (wanted == current || (version is null && Version.Parse(wanted) < Version.Parse(current)))
        {
            await output.WriteLineAsync(version is null ? $"Kiln {current} is up to date." : $"Kiln {current} is already installed.");
            return;
        }

        // Beside the program: the same disk, so the files can be moved into place, and a directory that cannot be written to
        // is found out before anything is downloaded.
        var staging = Path.Combine(_directory, $"{StagingPrefix}{Guid.NewGuid():N}");
        try
        {
            try { Directory.CreateDirectory(staging); }
            catch (UnauthorizedAccessException) { throw new UpdateException($"{_directory} cannot be written to by this user."); }
            RemoveAbandoned();

            await output.WriteLineAsync($"Downloading Kiln {wanted}");
            var unpacked = await DownloadAsync(wanted, staging, ct);
            await CheckRunsAsync(Path.Combine(unpacked, windows ? "kiln.exe" : "kiln"), wanted, ct);
            ct.ThrowIfCancellationRequested();
            Replace(unpacked);
        }
        finally
        {
            try { Directory.Delete(staging, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        await output.WriteLineAsync($"Updated Kiln {current} to {wanted}.");
    }

    // Downloads of updates that were killed before they could clean up. A day old: a newer one may belong to an update that is running.
    private void RemoveAbandoned()
    {
        try
        {
            foreach (var directory in new DirectoryInfo(_directory).EnumerateDirectories(StagingPrefix + "*"))
            {
                if (directory.LastWriteTimeUtc > DateTime.UtcNow.AddDays(-1)) continue;
                try { directory.Delete(recursive: true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // The page of the latest release redirects to the one of its tag. The API would say it too, but limits requests per address.
    private async Task<string> LatestAsync(CancellationToken ct)
    {
        using var response = await http.GetAsync($"{Releases}/latest", HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        var tag = response.RequestMessage?.RequestUri?.Segments[^1];
        return ArgumentParser.ReleaseVersion(tag) ?? throw new UpdateException("GitHub did not say which release is the latest.");
    }

    private async Task<string> DownloadAsync(string version, string staging, CancellationToken ct)
    {
        var name = windows ? "kiln-win-x64" : "kiln-linux-x64";
        var archive = name + (windows ? ".zip" : ".tar.gz");
        var url = $"{Releases}/download/v{version}";

        // First, and small: this is what is not there when there is no such release.
        using var sums = new MemoryStream();
        await FetchAsync($"{url}/SHA256SUMS", version, sums, ct);
        var expected = Encoding.ASCII.GetString(sums.ToArray()).Split('\n')
            .Select(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .FirstOrDefault(parts => parts.Length == 2 && parts[1].TrimStart('*') == archive)?[0]
            ?? throw new UpdateException("the release has no checksum for this file; nothing was changed.");

        var path = Path.Combine(staging, archive);
        await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite))
        {
            await FetchAsync($"{url}/{archive}", version, file, ct);
            file.Position = 0;
            var actual = Convert.ToHexString(await SHA256.HashDataAsync(file, ct));
            if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new UpdateException("the download does not match its checksum; nothing was changed.");
        }

        if (windows)
        {
            ZipFile.ExtractToDirectory(path, staging);
        }
        else
        {
            await using var file = File.OpenRead(path);
            await using var tar = new GZipStream(file, CompressionMode.Decompress);
            await TarFile.ExtractToDirectoryAsync(tar, staging, overwriteFiles: false, ct);
        }
        return Path.Combine(staging, name);
    }

    private async Task FetchAsync(string url, string version, Stream to, CancellationToken ct)
    {
        using var response = await GetAsync(url, version, ct);
        // The client's own time limit ends with the headers, so a connection that goes quiet after them would be waited for forever.
        using var stalled = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            stalled.CancelAfter(StallLimit);
            await using var body = await response.Content.ReadAsStreamAsync(stalled.Token);
            var buffer = new byte[81920];
            int read;
            while ((read = await body.ReadAsync(buffer, stalled.Token)) > 0)
            {
                await to.WriteAsync(buffer.AsMemory(0, read), ct);
                stalled.CancelAfter(StallLimit);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new UpdateException($"the download stopped: nothing arrived for {StallLimit.TotalSeconds:0} seconds. Nothing was changed.");
        }
    }

    private async Task<HttpResponseMessage> GetAsync(string url, string version, CancellationToken ct)
    {
        // Headers only, so that the client's time limit is for an answer and not for the whole download.
        var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.IsSuccessStatusCode) return response;
        using (response)
        {
            throw new UpdateException(response.StatusCode == HttpStatusCode.NotFound
                ? $"there is no release {version} for this system. The releases are at {Releases}"
                : $"{url} answered {(int)response.StatusCode} {response.ReasonPhrase}.");
        }
    }

    private async Task CheckRunsAsync(string path, string version, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, (UnixFileMode)Convert.ToInt32("755", 8));

        string? printed = null;
        try { printed = (await readVersion(path, ct)).Trim(); }
        catch (Win32Exception) { }
        if (printed != $"kiln {version}")
        {
            throw new UpdateException($"Kiln {version} does not run here; nothing was changed. " + (windows
                ? "An antivirus or a company policy may be blocking it, since it is not signed."
                : "It needs glibc 2.35 or newer, ICU (libicu) and OpenSSL."));
        }
    }

    // All of the files or none: the program does not start with another version's SNI library.
    private void Replace(string unpacked)
    {
        // The program last, so that it is only new when everything it needs is. On Linux it is the only file, as in install.sh.
        (string From, string To)[] files = windows
            ? [.. new[] { SniLibrary, "LICENSE", "THIRD-PARTY-NOTICES.md" }.Select(f => (f, Path.Combine(_directory, f))), ("kiln.exe", program)]
            : [("kiln", program)];

        var aside = new List<(string Old, string Path)>();
        var placed = new List<string>();
        try
        {
            foreach (var (from, to) in files)
            {
                // Windows lets a file in use be renamed but not overwritten. Linux does both, and there is never a moment without a program.
                if (windows && File.Exists(to))
                {
                    var old = $"{to}.{Guid.NewGuid():N}{ReplacedSuffix}";
                    File.Move(to, old);
                    aside.Add((old, to));
                }
                File.Move(Path.Combine(unpacked, from), to, overwrite: !windows);
                placed.Add(to);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try
            {
                if (windows) placed.ForEach(File.Delete);
                foreach (var (old, path) in aside) File.Move(old, path);
            }
            catch (Exception undo) when (undo is IOException or UnauthorizedAccessException)
            {
                throw new UpdateException($"{e.Message} The old version could not be put back either ({undo.Message}): install Kiln again.");
            }
            throw new UpdateException($"{e.Message} Nothing was changed.");
        }
        foreach (var (old, _) in aside) TryDelete(old);
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static async Task<string> ReadVersionAsync(string path, CancellationToken ct)
    {
        // What it says on standard error, such as a library that is missing, is for the user to see.
        using var process = Process.Start(new ProcessStartInfo(path, "--version") { UseShellExecute = false, RedirectStandardOutput = true })!;
        var printed = await process.StandardOutput.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        return printed;
    }
}

/// <summary>An update that cannot be done; the message is for the user.</summary>
internal sealed class UpdateException(string message) : Exception(message);
