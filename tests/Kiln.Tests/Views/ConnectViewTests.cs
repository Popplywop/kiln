using ConsoleForge.Core;

using Kiln.Connection;
using Kiln.Data.Connections;
using Kiln.Editor;

namespace Kiln.Tests.Views;

/// <summary>The connect screen's card.</summary>
public class ConnectViewTests
{
    private static readonly ConnectionProfile[] Saved = [new("dev", "localhost", "master", AuthenticationKind.SqlLogin, "sa", true), new("prod", "db", UserName: "app")];

    private static KilnModel OnConnect(int width, int height, params ConnectionProfile[] profiles) =>
        (KilnModel.Start(ConnectState.Choose(profiles), new EditorState()) with { Width = width, Height = height }).Relayout();

    private static string[] Draw(KilnModel m) => TextScreen.Draw(m.View(), m.Width, m.Height);

    [Fact]
    public void The_card_is_centred_with_the_profile_list_in_a_box_of_its_own()
    {
        var m = OnConnect(100, 30, Saved);
        var screen = Draw(m);
        var top = Array.FindIndex(screen, l => l.Contains("╭─ Kiln "));

        Assert.True(top > 0);
        Assert.Equal(11, screen[top].IndexOf('╭')); // (100 - 78) / 2
        Assert.Equal(11 + 77, screen[top].IndexOf('╮'));
        Assert.Contains("╭─ Saved connections ", screen[top + 1]);
        Assert.Contains("dev", screen[top + 2]);
        Assert.Contains("prod", screen[top + 3]);
        // Both boxes close, and the card has no more rows than it needs; the help bar is the last row.
        Assert.StartsWith("           ╰", screen[top + 5]);
        Assert.Contains("enter connect", screen[^1]);
    }

    [Fact]
    public void The_form_is_a_box_in_the_card()
    {
        var m = (KilnModel)OnConnect(80, 24, Saved).Update(new KeyMsg(ConsoleKey.N, 'n')).Model;
        var screen = Draw(m);
        Assert.Contains(screen, l => l.Contains("╭─ New connection "));
        Assert.Contains(screen, l => l.Contains("Server"));
        Assert.Contains("enter save", screen[^1]);
    }

    [Fact]
    public void A_narrow_window_shrinks_the_card_to_fit()
    {
        var m = OnConnect(50, 24, Saved);
        var screen = Draw(m);
        var top = Array.FindIndex(screen, l => l.Contains("╭─ Kiln "));
        Assert.Equal(1, screen[top].IndexOf('╭'));
        Assert.Equal(48, screen[top].IndexOf('╮'));
        Assert.Contains("dev", string.Join('\n', screen));
    }

    [Fact]
    public void A_short_window_keeps_the_help_bar()
    {
        var screen = Draw(OnConnect(80, 8, Saved));
        Assert.Contains("ctrl+q quit", screen[^1]);
    }
}
