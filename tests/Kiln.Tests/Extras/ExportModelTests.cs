using ConsoleForge.Core;

using Kiln.Data.Export;
using Kiln.Results;

using static Kiln.Tests.Extras.Models;

namespace Kiln.Tests.Extras;

public sealed class ExportModelTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "kiln-tests-" + Guid.NewGuid().ToString("N"));

    public ExportModelTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static KilnModel Choose(KilnModel m, string filter)
    {
        m = Send(m, Key(ConsoleKey.E, 'e', alt: true));
        m = Type(m, filter);
        var (after, cmd) = Step(m, Key(ConsoleKey.Enter));
        // The picker's choice comes back as a message.
        return Send(after, cmd!().GetAwaiter().GetResult()!);
    }

    // ── The picker ───────────────────────────────────────────────────────────

    [Fact]
    public void Alt_E_opens_a_picker_of_formats_and_destinations_and_says_how_many_rows()
    {
        var m = Send(WithResults(), Key(ConsoleKey.E, 'e', alt: true));
        var picker = Assert.IsType<PickerOverlay>(m.Overlay);
        Assert.Equal("Export 3 rows", picker.Title);
        Assert.Equal(8, picker.State.Entries.Count);
        Assert.Contains(picker.State.Entries, e => e.Description == "SQL INSERT to file…" && e.Key == ".sql");
        Assert.Contains(picker.State.Entries, e => e.Description == "CSV to clipboard" && e.Key == "clipboard");
    }

    [Fact]
    public void Nothing_to_export_without_a_result_set()
    {
        var empty = Send(Models.WithResults(rows: []), new ExportMsg());
        // A set with no rows is still a set: a header-only file is what the query returned.
        Assert.IsType<PickerOverlay>(empty.Overlay);

        var none = Send(WithResults() with { Results = new ResultsState() }, new ExportMsg());
        Assert.Null(none.Overlay);
        Assert.Contains("No result set", none.Notice);
    }

    [Fact]
    public void Export_is_in_the_palette_only_when_there_are_rows()
    {
        Assert.Contains(Palette(WithResults()), e => e == "export results…");
        Assert.DoesNotContain(Palette(WithResults(rows: [])), e => e == "export results…");
    }

    private static IEnumerable<string> Palette(KilnModel m) =>
        Assert.IsType<PaletteOverlay>(Send(m, new OpenPaletteMsg()).Overlay).State.Entries.Select(e => e.Description);

    // ── The clipboard ────────────────────────────────────────────────────────

    [Fact]
    public void Csv_to_the_clipboard_quotes_what_needs_it_and_says_how_much_was_copied()
    {
        var (after, cmd) = Step(WithResults(), new ExportChosenMsg(ExportFormat.Csv, ToFile: false));

        Assert.Equal("id,name,note\r\n1,Ann,\"likes, commas\"\r\n2,\"Bob \"\"B\"\"\",\r\n3,Cy,\"two\nlines\"\r\n", ClipboardOf(cmd));
        Assert.Equal("Copied 3 rows as CSV", after.Notice);
    }

    [Fact]
    public void Picking_a_choice_by_typing_runs_it()
    {
        var m = Choose(WithResults(), "json clip");
        Assert.Null(m.Overlay);
        Assert.Contains("as JSON", m.Notice);
    }

    [Fact]
    public void A_set_too_big_for_the_clipboard_is_cut_with_a_message()
    {
        var rows = Enumerable.Range(0, 20_000).Select(i => new object?[] { i, new string('x', 40), "n" }).ToArray();
        var (after, cmd) = Step(WithResults(rows: rows), new ExportChosenMsg(ExportFormat.Tsv, ToFile: false));
        var text = ClipboardOf(cmd)!;

        Assert.InRange(text.Length, 1, KilnModel.ClipboardLimit + 200);
        Assert.Contains("of 20,000 rows", after.Notice);
        Assert.Contains("export to a file", after.Notice);
        Assert.False(after.NoticeIsError);
    }

    // ── To a file ────────────────────────────────────────────────────────────

    [Fact]
    public void The_default_path_is_next_to_the_script_and_named_after_it()
    {
        var m = WithResults(path: "/proj/sql/report.sql");
        Assert.Equal("/proj/sql/report.csv", m.DefaultExportPath(ExportFormat.Csv));
        Assert.Equal("/proj/sql/report.json", m.DefaultExportPath(ExportFormat.Json));
        Assert.Equal("/work/results.tsv", WithResults().DefaultExportPath(ExportFormat.Tsv));
    }

    [Fact]
    public void Choosing_a_file_asks_for_the_path_with_the_default_filled_in()
    {
        var m = Send(WithResults(path: "/proj/r.sql"), new ExportChosenMsg(ExportFormat.SqlInsert, ToFile: true));
        var prompt = Assert.IsType<ExportPathOverlay>(m.Overlay);
        Assert.Equal(ExportFormat.SqlInsert, prompt.Format);
        Assert.Equal("/proj/r.sql", prompt.Path.Value);
    }

    [Fact]
    public void Enter_starts_the_write_and_done_closes_the_prompt_with_a_notice()
    {
        var m = Send(WithResults(), new ExportChosenMsg(ExportFormat.Csv, ToFile: true));
        var (writing, cmd) = Step(m, Key(ConsoleKey.Enter));
        Assert.NotNull(cmd);
        Assert.True(Assert.IsType<ExportPathOverlay>(writing.Overlay).Writing);

        var done = Send(writing, new ExportDoneMsg("/work/results.csv", 3));
        Assert.Null(done.Overlay);
        Assert.Equal("Exported 3 rows to /work/results.csv", done.Notice);
    }

    [Fact]
    public void An_existing_file_is_asked_about_and_y_overwrites_while_n_goes_back()
    {
        var m = Send(WithResults(), new ExportChosenMsg(ExportFormat.Csv, ToFile: true));
        m = Send(Send(m, Key(ConsoleKey.Enter)), new ExportExistsMsg("/work/results.csv"));
        Assert.True(Assert.IsType<ExportPathOverlay>(m.Overlay).ConfirmOverwrite);

        // Anything but y or n does nothing.
        Assert.True(Assert.IsType<ExportPathOverlay>(Send(m, Char('x')).Overlay).ConfirmOverwrite);

        var (yes, cmd) = Step(m, Char('y'));
        Assert.NotNull(cmd);
        var overlay = Assert.IsType<ExportPathOverlay>(yes.Overlay);
        Assert.True(overlay.Writing);
        Assert.False(overlay.ConfirmOverwrite);

        var no = Send(m, Char('n'));
        Assert.False(Assert.IsType<ExportPathOverlay>(no.Overlay).ConfirmOverwrite);
        Assert.Null(Send(no, Key(ConsoleKey.Escape)).Overlay);
    }

    [Fact]
    public void A_failed_write_shows_why_in_the_prompt_so_the_path_can_be_fixed()
    {
        var m = Send(WithResults(), new ExportChosenMsg(ExportFormat.Csv, ToFile: true));
        m = Send(Send(m, Key(ConsoleKey.Enter)), new ExportFailedMsg("no such directory"));
        var overlay = Assert.IsType<ExportPathOverlay>(m.Overlay);
        Assert.Equal("no such directory", overlay.Error);
        Assert.False(overlay.Writing);
        // Typing clears the complaint.
        Assert.Null(Assert.IsType<ExportPathOverlay>(Send(m, Char('x')).Overlay).Error);
    }

    [Fact]
    public void An_empty_path_does_nothing_and_a_late_reply_after_esc_is_a_notice()
    {
        var m = Send(WithResults(), new ExportChosenMsg(ExportFormat.Csv, ToFile: true));
        var blank = m with { Overlay = ((ExportPathOverlay)m.Overlay!) with { Path = new TextInputState("  ") } };
        var (same, cmd) = Step(blank, Key(ConsoleKey.Enter));
        Assert.Null(cmd);
        Assert.False(((ExportPathOverlay)same.Overlay!).Writing);

        var left = Send(Send(m, Key(ConsoleKey.Enter)), Key(ConsoleKey.Escape));
        Assert.Null(left.Overlay);
        Assert.Contains("Exported 3 rows", Send(left, new ExportDoneMsg("/x.csv", 3)).Notice);
        Assert.True(Send(left, new ExportFailedMsg("disk full")).NoticeIsError);
    }

    // ── The write ────────────────────────────────────────────────────────────

    private IMsg Write(string name, bool overwrite, ExportFormat format = ExportFormat.Csv) =>
        ExportCommands.Write(Path.Combine(_dir, name), format, Columns, Rows, overwrite);

    [Fact]
    public void The_file_holds_the_export_in_utf8_without_a_bom_and_no_temp_file_is_left()
    {
        var done = Assert.IsType<ExportDoneMsg>(Write("out.csv", overwrite: false));
        Assert.Equal(3, done.Rows);
        Assert.Equal(Path.Combine(_dir, "out.csv"), done.Path);
        var bytes = File.ReadAllBytes(done.Path);
        Assert.NotEqual(0xEF, bytes[0]);
        Assert.StartsWith("id,name,note\r\n1,Ann,", System.Text.Encoding.UTF8.GetString(bytes));
        Assert.Equal(["out.csv"], Directory.GetFiles(_dir).Select(Path.GetFileName));
    }

    [Fact]
    public void An_existing_file_is_never_overwritten_without_being_asked()
    {
        File.WriteAllText(Path.Combine(_dir, "keep.csv"), "precious");
        var exists = Assert.IsType<ExportExistsMsg>(Write("keep.csv", overwrite: false));
        Assert.Equal(Path.Combine(_dir, "keep.csv"), exists.Path);
        Assert.Equal("precious", File.ReadAllText(exists.Path));
        Assert.Single(Directory.GetFiles(_dir));

        Assert.IsType<ExportDoneMsg>(Write("keep.csv", overwrite: true));
        Assert.StartsWith("id,name", File.ReadAllText(exists.Path));
        Assert.Single(Directory.GetFiles(_dir));
    }

    [Fact]
    public void A_missing_directory_or_a_directory_as_the_target_is_a_failure_not_a_crash()
    {
        Assert.IsType<ExportFailedMsg>(Write(Path.Combine("nope", "out.csv"), overwrite: false));
        Directory.CreateDirectory(Path.Combine(_dir, "adir"));
        var failed = Assert.IsType<ExportFailedMsg>(Write("adir", overwrite: true));
        Assert.Contains("directory", failed.Error);
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public void Every_format_writes_to_a_file()
    {
        foreach (var format in new[] { ExportFormat.Tsv, ExportFormat.Json, ExportFormat.SqlInsert })
        {
            var name = "out" + ResultExporter.Extension(format);
            Assert.IsType<ExportDoneMsg>(Write(name, overwrite: false, format));
            Assert.True(new FileInfo(Path.Combine(_dir, name)).Length > 20);
        }
        Assert.StartsWith("[", File.ReadAllText(Path.Combine(_dir, "out.json")));
    }
}
