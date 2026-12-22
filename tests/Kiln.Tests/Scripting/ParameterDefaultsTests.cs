using Kiln.Data.Scripting;

namespace Kiln.Tests.Scripting;

public class ParameterDefaultsTests
{
    [Fact]
    public void Defaults_are_read_as_written_and_parameters_without_one_are_left_out()
    {
        var defaults = ParameterDefaults.Parse(
            "CREATE PROCEDURE dbo.p @a int, @b int = 5, @c nvarchar(10) = N'x y', @d datetime = '2020-01-01', @e int = NULL OUTPUT AS SELECT 1");

        Assert.False(defaults.ContainsKey("@a"));
        Assert.Equal("5", defaults["@b"]);
        Assert.Equal("N'x y'", defaults["@c"]);
        Assert.Equal("'2020-01-01'", defaults["@d"]);
        Assert.Equal("NULL", defaults["@e"]);
    }

    [Fact]
    public void A_function_s_defaults_are_read_too()
    {
        var defaults = ParameterDefaults.Parse("CREATE FUNCTION dbo.f (@x int = 7) RETURNS int AS BEGIN RETURN @x END");

        Assert.Equal("7", defaults["@x"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not sql at all (((")]
    [InlineData("CREATE VIEW v AS SELECT 1 a")]
    public void Nothing_to_read_is_an_empty_answer(string text) => Assert.Empty(ParameterDefaults.Parse(text));
}
