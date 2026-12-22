using Kiln.Files;

namespace Kiln.Tests.Files;

public class PathPromptTests
{
    private static readonly DirEntry[] Entries =
    [
        new("scripts", true), new("sales", true), new(".git", true),
        new("Sales.sql", false), new("setup.sql", false), new("schema.sql", false), new("notes.txt", false),
    ];

    [Fact]
    public void Splits_the_typed_text_into_directory_and_name()
    {
        Assert.Equal("a/b/", PathPrompt.DirPart("a/b/c.sql"));
        Assert.Equal("c.sql", PathPrompt.NamePart("a/b/c.sql"));
        Assert.Equal("", PathPrompt.DirPart("c.sql"));
        Assert.Equal("/", PathPrompt.DirPart("/x"));
        Assert.Equal("", PathPrompt.NamePart("a/"));
    }

    [Fact]
    public void Relative_paths_start_at_the_current_files_directory_else_the_working_directory()
    {
        Assert.Equal("/proj/sql", PathPrompt.BaseDirectory("/proj/sql/a.sql", "/work"));
        Assert.Equal("/work", PathPrompt.BaseDirectory(null, "/work"));
        Assert.Equal("/work", PathPrompt.BaseDirectory("a.sql", "/work")); // a bare name lives in the working directory

        Assert.Equal("/proj/sql/b.sql", PathPrompt.Resolve("b.sql", "/proj/sql", "/home/u"));
        Assert.Equal("/proj/c.sql", PathPrompt.Resolve("../c.sql", "/proj/sql", "/home/u"));
        Assert.Equal("/etc/x.sql", PathPrompt.Resolve("/etc/x.sql", "/proj/sql", "/home/u"));
        Assert.Equal("/home/u/q.sql", PathPrompt.Resolve("~/q.sql", "/proj/sql", "/home/u"));
        Assert.Equal("/home/u", PathPrompt.Resolve("~", "/proj/sql", "/home/u"));
    }

    [Fact]
    public void The_listed_directory_follows_the_typed_directory_part()
    {
        Assert.Equal("/base", PathPrompt.ListedDirectory("", "/base", "/home/u"));
        Assert.Equal("/base", PathPrompt.ListedDirectory("sa", "/base", "/home/u"));
        Assert.Equal("/base/scripts", PathPrompt.ListedDirectory("scripts/x", "/base", "/home/u"));
        Assert.Equal("/home/u", PathPrompt.ListedDirectory("~/", "/base", "/home/u"));
        Assert.Equal("/home/u", PathPrompt.ListedDirectory("~", "/base", "/home/u"));
    }

    [Fact]
    public void Matches_ignore_case_and_hide_dot_files_until_asked()
    {
        Assert.Equal(["sales", "Sales.sql"], PathPrompt.Matches(Entries, "sal").Select(e => e.Name));
        Assert.DoesNotContain(PathPrompt.Matches(Entries, ""), e => e.Name == ".git");
        Assert.Contains(PathPrompt.Matches(Entries, "."), e => e.Name == ".git");
        Assert.Empty(PathPrompt.Matches(Entries, "zzz"));
        Assert.Equal(["scripts"], PathPrompt.Matches(Entries, "x/scr").Select(e => e.Name)); // only the name part matters
    }

    [Fact]
    public void Tab_completes_the_common_prefix_or_the_single_match()
    {
        Assert.Equal("notes.txt", PathPrompt.Complete("no", PathPrompt.Matches(Entries, "no")));
        Assert.Equal("scripts/", PathPrompt.Complete("scr", PathPrompt.Matches(Entries, "scr"))); // directories get a separator
        Assert.Equal("dir/s", PathPrompt.Complete("dir/", [new("s1.sql", false), new("s2.sql", false)]));
        Assert.Null(PathPrompt.Complete("s", PathPrompt.Matches(Entries, "s"))); // scripts, sales, Sales.sql, setup, schema share only "s"
        Assert.Null(PathPrompt.Complete("zzz", []));
    }
}
