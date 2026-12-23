using ConsoleForge.Core;

using Kiln.Data.Execution;
using Kiln.Editor;
using Kiln.Files;
using Kiln.Tests.Views;

namespace Kiln.Tests;

/// <summary>The prompt for where to save: the open prompt's completion, and a question before a file is replaced.</summary>
public sealed class SaveAsPromptTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("kiln-save-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private KilnModel Asking(string text = "select 1") => Send(
        (KilnModel.Start(new Connection.ConnectState(), EditorState.Open(null, text)) with
        {
            Screen = Screen.Main,
            Info = new SessionInfo("srv", "master", 55),
            WorkingDirectory = _dir,
            HomeDirectory = _dir,
            Width = 100,
            Height = 30,
        }).Relayout(), new SaveMsg());

    private static KilnModel Send(KilnModel m, IMsg msg) => (KilnModel)m.Update(msg).Model;

    private static KeyMsg Key(ConsoleKey key, char? c = null) => new(key, c);

    private static readonly KeyMsg Enter = Key(ConsoleKey.Enter, '\r');

    private static KilnModel Type(KilnModel m, string text) => text.Aggregate(m, (acc, ch) => Send(acc, Key(ConsoleKey.A, ch)));

    private static SaveAsOverlay Prompt(KilnModel m) => Assert.IsType<SaveAsOverlay>(m.Overlay);

    // The key, then what its command answers, as the loop would.
    private static async Task<KilnModel> Play(KilnModel m, IMsg msg)
    {
        var (model, cmd) = m.Update(msg);
        return cmd is null ? (KilnModel)model : Send((KilnModel)model, (await cmd())!);
    }

    private KilnModel Listed(params DirEntry[] entries) => Send(Asking(), new DirectoryListedMsg(_dir, entries, null));

    private static string Shown(KilnModel m) => string.Join('\n', TextScreen.Draw(m.View(), m.Width, m.Height));

    [Fact]
    public void It_lists_the_directory_and_tab_completes_as_the_open_prompt_does()
    {
        var m = Listed(new("reports", true), new("sales_a.sql", false), new("sales_b.sql", false));
        Assert.Contains("Save as", Shown(m));
        Assert.Contains("reports/", Shown(m));
        Assert.Equal("reports/", Prompt(Send(Type(m, "re"), Key(ConsoleKey.Tab))).Path.Value);
        Assert.Equal("sales_", Prompt(Send(Type(m, "sa"), Key(ConsoleKey.Tab))).Path.Value);
    }

    [Fact]
    public void Completing_into_a_directory_lists_it()
    {
        var m = Send(Type(Listed(new DirEntry("reports", true)), "re"), Key(ConsoleKey.Tab));
        Assert.Equal(Path.Combine(_dir, "reports"), Prompt(m).Requested);
    }

    [Fact]
    public void Enter_on_a_picked_directory_goes_into_it_and_on_no_name_does_nothing()
    {
        var m = Send(Listed(new DirEntry("reports", true)), Key(ConsoleKey.DownArrow));
        m = Send(m, Enter);
        Assert.Equal("reports/", Prompt(m).Path.Value);
        var (still, cmd) = m.Update(Enter);
        Assert.Equal("reports/", Prompt((KilnModel)still).Path.Value);
        Assert.Null(cmd);
    }

    [Fact]
    public void A_new_name_is_no_mistake()
    {
        var m = Type(Listed(new DirEntry("a.sql", false)), "new.sql");
        Assert.DoesNotContain("no matches", Shown(m));
        Assert.Contains("enter saves", Shown(m));
    }

    [Theory]
    [InlineData("q.sql")]
    [InlineData("~/q.sql")]
    public async Task A_new_file_is_written_where_the_path_says(string typed)
    {
        var m = await Play(Type(Asking(), typed), Enter);
        Assert.Null(m.Overlay);
        Assert.Equal(Path.Combine(_dir, "q.sql"), m.Editor.Path);
        Assert.Equal("select 1", File.ReadAllText(Path.Combine(_dir, "q.sql")));
    }

    [Fact]
    public async Task A_file_that_exists_is_replaced_only_after_y()
    {
        var file = Path.Combine(_dir, "a.sql");
        File.WriteAllText(file, "precious");
        var asked = await Play(Send(Send(Asking(), new DirectoryListedMsg(_dir, [new("a.sql", false)], null)), Key(ConsoleKey.DownArrow)), Enter);
        Assert.Equal(file, Prompt(asked).Exists);
        Assert.Contains("a.sql exists", Shown(asked));
        Assert.Null(asked.Editor.Path);

        // Enter, pressed again out of habit, is no answer.
        asked = await Play(asked, Enter);
        Assert.Equal("precious", File.ReadAllText(file));

        var back = Send(asked, Key(ConsoleKey.N, 'n'));
        Assert.Null(Prompt(back).Exists);
        Assert.Equal(file, Prompt(back).Path.Value);

        var replaced = await Play(asked, Key(ConsoleKey.Y, 'y'));
        Assert.Null(replaced.Overlay);
        Assert.Equal(file, replaced.Editor.Path);
        Assert.Equal("select 1", File.ReadAllText(file));
    }

    [Fact]
    public async Task What_was_to_happen_after_the_save_waits_for_the_answer()
    {
        File.WriteAllText(Path.Combine(_dir, "a.sql"), "precious");
        var m = Asking();
        m = m with { Overlay = Prompt(m) with { Then = new QuitAction() } };
        var asked = await Play(Type(m, "a.sql"), Enter);
        Assert.Null(asked.AfterSave);
        Assert.IsType<QuitAction>(Prompt(asked).Then);
        Assert.IsType<QuitAction>(Send(asked, Key(ConsoleKey.Y, 'y')).AfterSave);
    }

    [Fact]
    public async Task Saving_a_buffer_to_its_own_file_does_not_ask()
    {
        var m = await Play(Type(Asking(), "q.sql"), Enter);
        var again = await Play(Type(m, "x"), new SaveMsg());
        Assert.Null(again.Overlay);
        Assert.False(again.Editor.IsDirty);
    }
}
