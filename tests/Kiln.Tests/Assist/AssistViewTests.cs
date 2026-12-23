using ConsoleForge.Core;

using Kiln.Assist;
using Kiln.Connection;
using Kiln.Data.Catalog;
using Kiln.Data.Completion;
using Kiln.Settings;
using Kiln.Tests.Completion;
using Kiln.Tests.Views;

using static Kiln.Tests.Buffers.BufferTests;

namespace Kiln.Tests.Assist;

/// <summary>Where the hover box, the signature help and the peek are drawn.</summary>
public class AssistViewTests
{
    private static KilnModel Typed(string text, int width = 120, int height = 30)
    {
        var opener = new SessionOpener("Server=nowhere;User Id=u;Password=p;TrustServerCertificate=true", "dev");
        var m = InMain() with
        {
            Opener = opener,
            Catalog = new CatalogClient("Server=nowhere;User Id=u;Password=p;TrustServerCertificate=true"),
            Width = width,
            Height = height,
            StoredSettings = new KilnSettings { Autocomplete = true, Explorer = new ExplorerSettings { Visible = false } },
            SettingsPath = Path.Combine(Path.GetTempPath(), "kiln-assist-view-" + Guid.NewGuid().ToString("N") + ".json"),
        };
        m = Frame.Settle(m.Relayout());
        m = Send(m, new SchemaLoadedMsg(opener.Key, "master", TestSchema.Snapshot, m.ActiveId));
        return Frame.Settle(Type(m, text));
    }

    private static string[] Draw(KilnModel m) => TextScreen.DrawLaidOut(m.View(), m.Width, m.Height);

    [Fact]
    public void The_hover_box_hangs_under_the_word_with_its_facts()
    {
        var m = Typed("SELECT p.Name FROM Production.Product p");
        m = Frame.Settle(Send(m with { Editor = m.Editor.WithCursorAt(10) }, Key(ConsoleKey.K, alt: true)));
        Assert.NotNull(m.ActiveHover);

        var screen = Draw(m);
        var title = Array.FindIndex(screen, l => l.Contains("column"));
        Assert.True(title >= 0, string.Join('\n', screen));
        Assert.Equal('│', screen[title].Trim()[0]);
        Assert.Contains(screen, l => l.Contains("nvarchar(50) NOT NULL"));
        Assert.Contains(screen, l => l.Contains("Production.Product"));
    }

    [Theory]
    [InlineData(120)]
    [InlineData(70)]
    [InlineData(40)]
    public void A_long_list_of_columns_wraps_inside_the_box_and_never_touches_its_border(int width)
    {
        var columns = string.Join(", ", Enumerable.Range(1, 60).Select(i => $"{i} AS some_column_{i}"));
        var m = Typed($"WITH c AS (SELECT {columns}) SELECT * FROM c", width);
        m = Frame.Settle(Send(m with { Editor = m.Editor.WithCursorAt(m.Editor.FullText.Length) }, Key(ConsoleKey.K, alt: true)));

        var screen = Draw(m);
        var top = Array.FindIndex(screen, l => l.Contains("60 columns")) - 2;
        Assert.True(top >= 0, string.Join('\n', screen));
        var left = screen[top].LastIndexOf('╭');
        var right = screen[top].IndexOf('╮', left);
        var rows = screen.Skip(top + 1).TakeWhile(l => l.Length <= left || l[left] != '╰').ToList();
        Assert.All(rows, l => Assert.Equal("│ ", l[left..(left + 2)]));
        Assert.All(rows, l => Assert.Equal(" │", l[(right - 1)..(right + 1)]));
        Assert.Contains(rows, l => l.Contains("some_column_1,"));
        Assert.Contains("…", rows[^1]);
        // The title, the count, and at most six rows of names.
        Assert.InRange(rows.Count, 3, 8);
    }

    [Fact]
    public void A_fact_is_broken_between_words()
    {
        Assert.Equal(["short"], Kiln.Views.AssistView.Wrapped("short", 10));
        Assert.Equal(["aaa, bbb,", "ccc"], Kiln.Views.AssistView.Wrapped("aaa, bbb, ccc", 10));
        Assert.Equal(["aaaaaaaaaa", "aaa"], Kiln.Views.AssistView.Wrapped("aaaaaaaaaaaaa", 10));
        Assert.All(Kiln.Views.AssistView.Wrapped(string.Join(' ', Enumerable.Repeat("word", 200)), 20), r => Assert.InRange(r.Length, 1, 20));
    }

    [Fact]
    public void The_hover_box_is_gone_after_the_next_key()
    {
        var m = Typed("SELECT p.Name FROM Production.Product p");
        m = Frame.Settle(Send(Send(m with { Editor = m.Editor.WithCursorAt(10) }, Key(ConsoleKey.K, alt: true)), Key(ConsoleKey.RightArrow)));
        Assert.DoesNotContain(Draw(m), l => l.Contains("nvarchar(50) NOT NULL"));
    }

    [Fact]
    public void The_signature_hangs_above_the_line_with_the_current_parameter_marked()
    {
        var m = Typed("\n\n\nEXEC dbo.uspGetBillOfMaterials 1, ");
        var help = Assert.IsType<SignatureState>(m.ActiveSignature);
        Assert.Equal(1, help.Help!.Active);

        var screen = Draw(m);
        var row = Array.FindIndex(screen, l => l.Contains("@StartProductID int"));
        var text = Array.FindIndex(screen, l => l.Contains("EXEC dbo.uspGetBillOfMaterials 1,"));
        Assert.True(row >= 0 && text >= 0, string.Join('\n', screen));
        // The box (border, text, border) ends on the row above the line being typed.
        Assert.Equal(text - 2, row);
        Assert.Contains("@CheckDate datetime", screen[row]);
        Assert.Contains("@Total int OUTPUT", screen[row]);
    }

    [Fact]
    public void The_current_parameter_is_the_only_one_with_a_different_style()
    {
        var m = Typed("\n\n\nEXEC dbo.uspGetBillOfMaterials 1, ");
        var screen = TextScreen.PaintLaidOut(m.View(), m.Width, m.Height, ConsoleForge.Styling.Theme.Dark);
        var row = Array.FindIndex(screen.Lines, l => l.Contains("@StartProductID int"));
        var first = screen.Lines[row].IndexOf("@StartProductID", StringComparison.Ordinal);
        var second = screen.Lines[row].IndexOf("@CheckDate", StringComparison.Ordinal);
        var third = screen.Lines[row].IndexOf("@Total", StringComparison.Ordinal);
        Assert.NotEqual(screen.StyleAt(first, row), screen.StyleAt(second, row));
        Assert.Equal(screen.StyleAt(first, row), screen.StyleAt(third, row));
    }

    [Fact]
    public void A_call_with_many_parameters_lists_them_one_to_a_row()
    {
        var many = Enumerable.Range(1, 6).Select(i => new SchemaParameter($"@LongParameterName{i}", "nvarchar(100)", false)).ToList();
        var snapshot = new SchemaSnapshot([], [new SchemaRoutine("dbo", "uspMany", RoutineKind.Procedure, many)]);
        var m = Typed("");
        m = Send(m, new SchemaLoadedMsg(m.ServerKey!, "master", snapshot, m.ActiveId));
        m = Frame.Settle(Type(m, "\n\n\n\n\nEXEC dbo.uspMany 1, "));

        var screen = Draw(m);
        Assert.Contains(screen, l => l.Contains("▸ @LongParameterName2"));
        Assert.Contains(screen, l => l.Contains("  @LongParameterName1"));
    }

    [Fact]
    public void The_signature_help_is_not_drawn_while_the_completion_list_is_open()
    {
        var m = Typed("EXEC dbo.uspGetBillOfMaterials ");
        Assert.Contains(Draw(m), l => l.Contains("@CheckDate datetime"));

        var listed = Frame.Settle(Send(m, Key(ConsoleKey.Spacebar, ' ', ctrl: true)));
        Assert.DoesNotContain(Draw(listed), l => l.Contains("@CheckDate datetime"));
    }

    [Fact]
    public void The_peek_shows_the_definition_in_a_dialog_and_a_hint()
    {
        var m = Typed("EXEC dbo.uspGetBillOfMaterials");
        m = Send(m, Key(ConsoleKey.F12, alt: true));
        var id = ((PeekOverlay)m.Overlay!).RequestId;
        Assert.Contains(Draw(Frame.Settle(m)), l => l.Contains("reading…"));

        var definition = new ObjectDefinition("AdventureWorks2022", "dbo", "uspGetBillOfMaterials", "P", "CREATE OR ALTER PROCEDURE dbo.uspGetBillOfMaterials\nAS\nSELECT 1;");
        var lines = Kiln.Editor.Highlighting.Compute(definition.Text);
        m = Frame.Settle(Send(m, new DefinitionReadMsg(id, DefinitionMode.Peek, m.ServerKey, m.ActiveId, definition, lines)));

        var screen = Draw(m);
        Assert.Contains(screen, l => l.Contains("procedure dbo.uspGetBillOfMaterials · AdventureWorks2022"));
        Assert.Contains(screen, l => l.Contains("CREATE OR ALTER PROCEDURE dbo.uspGetBillOfMaterials"));
        Assert.Contains(screen, l => l.Contains("enter opens in a new buffer"));
    }

    [Fact]
    public void A_failed_peek_says_why()
    {
        var m = Typed("EXEC dbo.uspGetBillOfMaterials");
        m = Send(m, Key(ConsoleKey.F12, alt: true));
        m = Frame.Settle(Send(m, new DefinitionFailedMsg(m.AssistRequestId, DefinitionMode.Peek, "No procedure called dbo.nope")));
        Assert.Contains(Draw(m), l => l.Contains("No procedure called dbo.nope"));
    }
}
