using Kiln.Files;

namespace Kiln.Tests.Files;

public sealed class FileLoaderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "kiln-tests-" + Guid.NewGuid().ToString("N"));

    public FileLoaderTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Write(string name, byte[] bytes)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public void Reads_utf8_with_and_without_a_byte_order_mark()
    {
        Assert.Equal(("select 'é'", null), FileLoader.Read(Write("a.sql", "select 'é'"u8.ToArray())));
        Assert.Equal(("select 1", null), FileLoader.Read(Write("b.sql", [0xEF, 0xBB, 0xBF, .. "select 1"u8.ToArray()])));
    }

    [Fact]
    public void Reads_utf16_which_ssms_writes()
    {
        var bytes = System.Text.Encoding.Unicode.GetPreamble().Concat(System.Text.Encoding.Unicode.GetBytes("select 1")).ToArray();
        Assert.Equal(("select 1", null), FileLoader.Read(Write("w.sql", bytes)));
    }

    [Fact]
    public void Refuses_binary_files_directories_missing_files_and_big_files()
    {
        Assert.Contains("binary", FileLoader.Read(Write("x.bin", [1, 2, 0, 3])).Error);
        Assert.Contains("is a directory", FileLoader.Read(_dir).Error);
        Assert.Contains("File not found", FileLoader.Read(Path.Combine(_dir, "nope.sql")).Error);

        var big = Write("big.sql", new byte[2048]);
        // An ordinary text file over the limit: the limit is a parameter so no 10 MB file is written.
        File.WriteAllText(big, new string('x', 2048));
        var (text, error) = FileLoader.Read(big, maxBytes: 1024);
        Assert.Null(text);
        Assert.Contains("opens files up to", error);
    }

    [Fact]
    public void The_size_limit_is_ten_megabytes()
    {
        Assert.Equal(10 * 1024 * 1024, FileLoader.MaxBytes);
    }

    [Fact]
    public void Lists_directories_first_then_files_ignoring_case()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "zdir"));
        Write("B.sql", []);
        Write("a.sql", []);
        var (entries, error) = FileLoader.List(_dir);
        Assert.Null(error);
        Assert.Equal(["zdir", "a.sql", "B.sql"], entries.Select(e => e.Name));
        Assert.True(entries[0].IsDirectory);
    }

    [Fact]
    public void A_missing_directory_lists_nothing_and_says_why()
    {
        var (entries, error) = FileLoader.List(Path.Combine(_dir, "nope"));
        Assert.Empty(entries);
        Assert.StartsWith("No such directory", error);
    }
}
