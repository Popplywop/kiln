using Kiln.Data.Scripting;
using Kiln.Settings;

namespace Kiln.Tests.Settings;

/// <summary>What the text of settings.json says, and the text after one setting is changed.</summary>
public class SettingsTextTests
{
    private static (int Line, string Message, bool Warning)[] Marks(string text) => [.. SettingsText.Read(text).Errors.Select(e => (e.Line, e.Message, e.IsWarning))];

    private static string Set(string text, string path, string raw)
    {
        var next = SettingsText.Set(text, path.Split('.'), raw, out var fault);
        Assert.Null(fault);
        return next!;
    }

    // ── Reading ──────────────────────────────────────────────────────────────

    [Fact]
    public void The_default_file_reads_as_the_defaults_without_problems()
    {
        var reading = SettingsText.Read(SettingsText.Default);
        Assert.Empty(reading.Errors);
        var defaults = new KilnSettings();
        Assert.Equal(defaults, reading.Settings with { Snippets = defaults.Snippets });
        Assert.Empty(reading.Settings.Snippets);
    }

    [Fact]
    public void Comments_and_trailing_commas_are_allowed()
    {
        var reading = SettingsText.Read("""
            // mine
            {
              "vim": true, /* yes */
              "explorer": { "width": 30, }, // narrow
            }
            """);
        Assert.Empty(reading.Errors);
        Assert.True(reading.Settings.Vim);
        Assert.Equal(30, reading.Settings.Explorer.Width);
    }

    [Fact]
    public void Each_bad_value_costs_only_itself_and_is_reported_on_its_line()
    {
        const string text = """
            {
              "vmi": true,
              "maxRows": "x",
              "confirmDangerous": "sometimes",
              "mouse": false,
              "format": {
                "indent": 2,
                "predicatePerLine": 1,
                "keywordcase": "lower"
              },
              "explorer": 5,
              "snippets": { "a": { "body": 5, "description": "d" }, "b": { "body": ["x", "y"] }, "c": null },
              "history": null,
              "queryTimeoutSeconds": 1.5
            }
            """;
        var s = SettingsText.Read(text).Settings;
        Assert.False(s.Vim);
        Assert.Equal(0, s.MaxRows);
        Assert.False(s.Mouse);
        Assert.Equal(2, s.Format.Indent);
        Assert.True(s.Format.PredicatePerLine);
        Assert.Equal(new ExplorerSettings(), s.Explorer);
        Assert.Equal(("", "d"), (s.Snippets["a"]!.Body, s.Snippets["a"]!.Description));
        Assert.Equal("x\ny", s.Snippets["b"]!.Body);
        Assert.True(s.History);
        Assert.Equal(
        [
            (2, "\"vmi\" is not a setting; did you mean \"vim\"?", false),
            (3, "\"maxRows\" is a whole number, not \"x\"; the default, 0, is used.", false),
            (4, "\"confirmDangerous\" is \"prod\", \"always\" or \"never\", not \"sometimes\"; the default, \"prod\", is used.", false),
            (8, "\"predicatePerLine\" is true or false, not 1; the default, true, is used.", false),
            (9, "\"keywordcase\" is not a setting; did you mean \"keywordCase\"?", false),
            (11, "\"explorer\" is an object: { }, not 5; it is ignored.", false),
            (12, "\"body\" is a text or a list of lines, not 5; it is ignored.", false),
            (13, "\"history\" is true or false, not null; the default, true, is used.", false),
            (14, "\"queryTimeoutSeconds\" is a whole number, not 1.5; the default, 0, is used.", false),
        ], Marks(text));
    }

    [Fact]
    public void A_group_that_is_null_is_its_defaults_and_not_a_missing_object()
    {
        var reading = SettingsText.Read("""{ "explorer": null, "format": null, "snippets": null }""");
        Assert.Equal(3, reading.Problems.Count);
        Assert.Equal((new ExplorerSettings(), new FormatSettings()), (reading.Settings.Explorer, reading.Settings.Format));
        Assert.Empty(reading.Settings.Snippets);
    }

    [Fact]
    public void Values_out_of_range_and_names_written_twice_are_warnings()
    {
        Assert.Equal(
        [
            (2, "\"width\" is 18 or more; 18 is used.", true),
            (3, "\"maxRows\" is 0 or more; there is no limit now.", true),
            (5, "\"vim\" is there more than once; this one, the last, counts.", true),
            (6, "\"indent\" is 1 to 8; 8 is used.", true),
        ], Marks("{\n\"explorer\": { \"width\": 3 },\n\"maxRows\": -1,\n\"vim\": false,\n\"vim\": true,\n\"format\": { \"indent\": 99 }\n}"));
    }

    [Fact]
    public void A_schema_reference_is_not_an_unknown_name() =>
        Assert.Empty(SettingsText.Read("""{ "$schema": "x", "vim": true }""").Errors);

    [Theory]
    [InlineData("{\n  \"vim\": true\n  \"mouse\": false\n}", 3)]
    [InlineData("{\r\n  \"vim\": tru\r\n}", 2)]
    [InlineData("{\n  \"vim\": true\n", 3)]
    [InlineData("{ } x", 1)]
    [InlineData("\n[]", 2)]
    [InlineData("", 1)]
    [InlineData("// only this", 1)]
    [InlineData("{ /* open", 1)]
    public void A_text_that_is_not_an_object_has_one_error_at_its_line_and_gives_the_defaults(string text, int line)
    {
        var reading = SettingsText.Read(text);
        Assert.NotNull(reading.Fault);
        var error = Assert.Single(reading.Errors);
        Assert.Equal(line, error.Line);
        Assert.DoesNotContain("LineNumber", error.Message);
        Assert.False(reading.Settings.Vim);
    }

    [Theory]
    [InlineData("""{ "\ud800": 1, "vim": true }""")]
    [InlineData("""{ "snippets": { "a": { "body": "\ud800" } }, "vim": true }""")]
    public void Half_a_character_written_as_an_escape_does_not_lose_the_rest(string text)
    {
        var reading = SettingsText.Read(text);
        Assert.True(reading.Settings.Vim);
        Assert.Single(reading.Problems);
    }

    [Theory]
    [InlineData("autocompletion", "autocomplete")]
    [InlineData("Vim", "vim")]
    [InlineData("curserLine", "cursorLine")]
    [InlineData("abc", null)]
    [InlineData("theme", null)]
    public void The_closest_name_is_suggested_only_when_it_is_close(string typed, string? expected) =>
        Assert.Equal(expected, ClosestName.To(typed, ["vim", "vimClipboard", "autocomplete", "history", "mouse", "cursorLine"]));

    // ── Changing one setting ─────────────────────────────────────────────────

    [Fact]
    public void Only_the_value_changes()
    {
        const string text = "// mine\r\n{\r\n\t\"mouse\" : false ,\r\n\t\"vim\"  :  false, // é keys\r\n\t\"other\": [1,\r\n 2],\r\n}\r\n";
        Assert.Equal(text.Replace("\"vim\"  :  false", "\"vim\"  :  true"), Set(text, "vim", "true"));
        Assert.Equal(text, Set(text, "vim", "false"));
    }

    [Theory]
    // After the last setting, indented like it, the comma put where it belongs.
    [InlineData("{\n    \"vim\": true\n}\n", "{\n    \"vim\": true,\n    \"mouse\": false\n}\n")]
    // A trailing comma is this file's way, so the new one has it too.
    [InlineData("{\n  \"vim\": true,\n}", "{\n  \"vim\": true,\n  \"mouse\": false,\n}")]
    // The comment at the end of the line stays with its setting, and the one below stays below.
    [InlineData("{\n  \"vim\": true // yes, \"really\"\n  // the end\n}", "{\n  \"vim\": true, // yes, \"really\"\n  \"mouse\": false\n  // the end\n}")]
    [InlineData("{\n  \"vim\": true, // yes\n}", "{\n  \"vim\": true, // yes\n  \"mouse\": false,\n}")]
    [InlineData("{\n  \"vim\": true /* a */ , /* b */\n}", "{\n  \"vim\": true /* a */ , /* b */\n  \"mouse\": false,\n}")]
    [InlineData("{\r\n\t\"vim\": true\r\n}\r\n", "{\r\n\t\"vim\": true,\r\n\t\"mouse\": false\r\n}\r\n")]
    [InlineData("{ \"vim\": true }", "{ \"vim\": true, \"mouse\": false }")]
    [InlineData("{ \"vim\": true, }", "{ \"vim\": true, \"mouse\": false, }")]
    [InlineData("{ \"vim\": true,\n  \"history\": true }", "{ \"vim\": true,\n  \"history\": true,\n  \"mouse\": false }")]
    [InlineData("{}\n", "{\n  \"mouse\": false\n}\n")]
    [InlineData("{\n}\n", "{\n  \"mouse\": false\n}\n")]
    [InlineData("{ // nothing yet\n}", "{ // nothing yet\n  \"mouse\": false\n}")]
    [InlineData("{ /* nothing */ }", "{ /* nothing */\n  \"mouse\": false\n }")]
    [InlineData("{\n  // \"mouse\": true\n}", "{\n  \"mouse\": false\n  // \"mouse\": true\n}")]
    public void A_missing_setting_is_added_in_the_files_own_layout(string text, string expected) =>
        Assert.Equal(expected.ReplaceLineEndings(), Set(text, "mouse", "false").ReplaceLineEndings());

    [Theory]
    [InlineData("{\n  \"vim\": true\n}", "{\n  \"vim\": true,\n  \"explorer\": { \"width\": 42 }\n}")]
    [InlineData("{ \"explorer\": {} }", "{ \"explorer\": { \"width\": 42 } }")]
    [InlineData("{ \"explorer\": null }", "{ \"explorer\": { \"width\": 42 } }")]
    [InlineData("{ \"explorer\": { \"visible\": true } }", "{ \"explorer\": { \"visible\": true, \"width\": 42 } }")]
    [InlineData("{\n\t\"explorer\": {\n\t\t\"visible\": true\n\t}\n}", "{\n\t\"explorer\": {\n\t\t\"visible\": true,\n\t\t\"width\": 42\n\t}\n}")]
    // The last of a repeated name is the one that counts, so it is the one to change.
    [InlineData("{ \"explorer\": { \"width\": 1 }, \"explorer\": { \"width\": 2 } }", "{ \"explorer\": { \"width\": 1 }, \"explorer\": { \"width\": 42 } }")]
    public void A_setting_in_a_group_goes_into_the_group(string text, string expected) => Assert.Equal(expected, Set(text, "explorer.width", "42"));

    [Theory]
    [InlineData("{ \"vim\": true")]
    [InlineData("[]")]
    [InlineData("nonsense")]
    public void A_text_that_does_not_read_is_not_changed(string text)
    {
        Assert.Null(SettingsText.Set(text, ["vim"], "true", out var fault));
        Assert.NotNull(fault);
    }

    [Fact]
    public void An_empty_file_has_nothing_to_lose() => Assert.True(SettingsText.Read(Set("", "vim", "true")).Settings.Vim);

    [Fact]
    public void Text_outside_ascii_does_not_shift_the_place() =>
        Assert.Equal("{ \"å😀\": \"日本\", \"vim\": true, \"x\": \"é\" }", Set("{ \"å😀\": \"日本\", \"vim\": false, \"x\": \"é\" }", "vim", "true"));

    [Fact]
    public void A_setting_is_written_as_the_file_has_it()
    {
        var s = new KilnSettings { ConfirmDangerous = DangerGuard.Always, Explorer = new() { Width = 33 }, Format = new() { KeywordCase = KeywordCase.Lower } };
        Assert.Equal(("\"always\"", "33", "null", "\"lower\""),
            (SettingsText.Raw(s, ["confirmDangerous"]), SettingsText.Raw(s, ["explorer", "width"]), SettingsText.Raw(s, ["explorer", "visible"]), SettingsText.Raw(s, ["format", "keywordCase"])));
    }
}
