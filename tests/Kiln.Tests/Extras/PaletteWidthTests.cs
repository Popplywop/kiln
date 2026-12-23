using ConsoleForge.Core;

using Kiln.Editor;
using Kiln.Tests.Views;

using static Kiln.Tests.Buffers.BufferTests;
using static Kiln.Tests.Connections.BufferConnectionTests;
using static Kiln.Tests.Connections.ChangeConnectionTests;

namespace Kiln.Tests.Extras;

/// <summary>The palette on windows of different widths: commands without a key were blank rows on a wide one.</summary>
public class PaletteWidthTests
{
    [Theory]
    [InlineData(100)]
    [InlineData(140)]
    [InlineData(180)]
    [InlineData(240)]
    public void Switching_database_can_be_read_with_vim_keys_which_take_its_key_away(int width)
    {
        var m = WithSession(out _) with { Width = width, Height = 50 };
        m = Send(m with { Editor = m.Editor.WithVim(true) }, new OpenPaletteMsg());
        var palette = Assert.IsType<PaletteOverlay>(m.Overlay);
        Assert.Contains(palette.State.Entries, e => e is { Description: "switch database…", Key: "" });

        m = Type(m, "switch");
        Assert.Contains("switch database…", string.Join('\n', TextScreen.Draw(m.View(), m.Width, m.Height)));
    }
}
