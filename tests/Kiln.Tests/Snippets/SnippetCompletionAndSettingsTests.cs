using Kiln.Data.Completion;
using Kiln.Data.Snippets;
using Kiln.Settings;

using static Kiln.Tests.Completion.TestSchema;

namespace Kiln.Tests.Snippets;

/// <summary>Where the engine offers snippets, and how the user's come in from settings.json.</summary>
public sealed class SnippetCompletionAndSettingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "kiln-snippet-settings-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private KilnSettings Load(string json)
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "settings.json");
        File.WriteAllText(path, json);
        var settings = new SettingsStore(path).Load(out var problem);
        Assert.Null(problem);
        return settings;
    }

    private static string[] SnippetNames(string script, CompletionOptions? options = null)
    {
        var offset = script.IndexOf('|', StringComparison.Ordinal);
        var result = SqlCompleter.Complete(script.Remove(offset, 1), offset, Snapshot, options);
        return [.. result.Items.Where(i => i.Kind == CompletionKind.Snippet).Select(i => i.SnippetName!)];
    }

    // ── The list ─────────────────────────────────────────────────────────────

    [Fact]
    public void A_snippet_is_offered_by_the_letters_its_name_starts_with_where_a_statement_starts()
    {
        Assert.Equal(["sel", "selc"], SnippetNames("sel|"));
        Assert.Equal(["del", "decl"], SnippetNames("de|").Order(StringComparer.Ordinal).Reverse());
        Assert.Contains("tran", SnippetNames("|"));
        Assert.Contains("tran", SnippetNames("SELECT 1;\ntr|"));
    }

    [Fact]
    public void A_snippet_is_not_offered_in_the_middle_of_a_statement()
    {
        Assert.Empty(SnippetNames("SELECT * FROM Sales.Customer WHERE sel|"));
        Assert.Empty(SnippetNames("SELECT sel|"));
        Assert.Empty(SnippetNames("SELECT * FROM sel|"));
        Assert.Empty(SnippetNames("EXEC sel|"));
    }

    [Fact]
    public void A_word_that_starts_a_line_after_a_finished_statement_is_a_new_statement_for_snippets()
    {
        // No semicolon: the engine reads the line as more of the statement above, but snippets are wanted here.
        Assert.Contains("sel", SnippetNames("SELECT * FROM Sales.Customer\nsel|"));
        Assert.Contains("sel", SnippetNames("BEGIN\n    sel|"));
        // Not when it is only a word in the middle of a line.
        Assert.Empty(SnippetNames("SELECT * FROM Sales.Customer c sel|"));
    }

    [Fact]
    public void The_options_decide_which_snippets_there_are()
    {
        var options = new CompletionOptions { Snippets = [new Snippet("zap", "ZAP", "z")] };
        Assert.Equal(["zap"], SnippetNames("za|", options));
        Assert.Empty(SnippetNames("sel|", options));
    }

    [Fact]
    public void A_snippet_shows_its_description_and_names_what_to_expand()
    {
        var item = SqlCompleter.Complete("selc", 4, Snapshot).Items.Single(i => i.Kind == CompletionKind.Snippet);
        Assert.Equal("SELECT COUNT(*) FROM", item.Detail);
        Assert.Equal("selc", item.SnippetName);
    }

    [Fact]
    public void A_keyword_typed_in_full_is_still_first_when_a_snippet_has_the_same_name()
    {
        var items = SqlCompleter.Complete("SEL", 3, Snapshot).Items;
        Assert.Equal("SELECT", items[0].Label);
        Assert.Contains(items, i => i.SnippetName == "sel");
    }

    // ── settings.json ────────────────────────────────────────────────────────

    [Fact]
    public void Without_a_snippets_object_there_are_none_of_the_users()
    {
        Assert.Empty(Load("{}").Snippets);
    }

    [Fact]
    public void A_snippet_has_a_body_and_an_optional_description()
    {
        var snippets = Load("""{ "snippets": { "inv": { "body": "SELECT * FROM ${1:t}", "description": "my inventory" }, "x": { "body": "y" } } }""").Snippets;
        Assert.Equal("SELECT * FROM ${1:t}", snippets["inv"]!.Body);
        Assert.Equal("my inventory", snippets["inv"]!.Description);
        Assert.Null(snippets["x"]!.Description);
    }

    [Fact]
    public void A_body_may_be_an_array_of_lines()
    {
        var snippets = Load("""{ "snippets": { "two": { "body": ["SELECT 1", "FROM t"] } } }""").Snippets;
        Assert.Equal("SELECT 1\nFROM t", snippets["two"]!.Body);
    }

    [Fact]
    public void A_null_or_empty_entry_removes_a_built_in_snippet()
    {
        var settings = Load("""{ "snippets": { "sel": null, "ins": { "body": "" } } }""");
        var library = SnippetLibrary.Merge(BuiltInSnippets.All, settings.Snippets.Select(s => new Snippet(s.Key, s.Value?.Body ?? "", s.Value?.Description)));
        Assert.Null(SnippetLibrary.Find(library, "sel"));
        Assert.Null(SnippetLibrary.Find(library, "ins"));
        Assert.NotNull(SnippetLibrary.Find(library, "upd"));
    }

    [Fact]
    public void A_body_that_is_not_text_is_reported_and_costs_only_itself()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "settings.json");
        File.WriteAllText(path, """{ "vim": true, "snippets": { "a": { "body": 5 } } }""");
        var settings = new SettingsStore(path).Load(out var problem);
        Assert.True(settings.Vim);
        Assert.Equal("", settings.Snippets["a"]!.Body);
        Assert.Equal("settings.json, line 1: \"body\" is a text or a list of lines, not 5; it is ignored.", problem);
    }

    [Fact]
    public void Snippets_survive_the_file_being_written_again_for_another_setting()
    {
        var settings = Load("""{ "snippets": { "inv": { "body": "SELECT 1" } } }""") with { Vim = true };
        var store = new SettingsStore(Path.Combine(_dir, "again.json"));
        store.Save(settings);
        var back = store.Load(out _);
        Assert.True(back.Vim);
        Assert.Equal("SELECT 1", back.Snippets["inv"]!.Body);
    }

    [Fact]
    public void The_run_limits_default_to_none_and_come_from_the_file()
    {
        var none = Load("{}");
        Assert.Equal((0, 0), (none.QueryTimeoutSeconds, none.MaxRows));
        var set = Load("""{ "queryTimeoutSeconds": 30, "maxRows": 100000 }""");
        Assert.Equal((30, 100000), (set.QueryTimeoutSeconds, set.MaxRows));
    }
}
