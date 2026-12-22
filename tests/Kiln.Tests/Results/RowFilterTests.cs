using Kiln.Data.Execution;
using Kiln.Results;

namespace Kiln.Tests.Results;

public class RowFilterTests
{
    private static readonly ColumnInfo[] Columns =
    [
        new(0, "ProductID", "int", 4, 10, 0, false),
        new(1, "ProductNumber", "nvarchar", 25, null, null, false),
        new(2, "Order ID", "int", 4, 10, 0, false),
        new(3, "Name", "nvarchar", 50, null, null, true),
        new(4, "Price", "decimal", 9, 18, 2, true),
        new(5, "At", "datetime", 8, null, null, true),
    ];

    private static readonly object?[] Row = [707, "HL-U509-R", 12, "Sport Helmet", 34.50m, new DateTime(2024, 3, 9, 12, 30, 0)];

    private static bool Match(string filter, object?[]? row = null) =>
        RowFilter.Parse(filter, Columns)!.Matches(row ?? Row, Columns);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ProductID=")]
    [InlineData("name:")]
    [InlineData("name: ")]
    public void Nothing_to_filter_by_is_no_filter(string text) => Assert.Null(RowFilter.Parse(text, Columns));

    [Fact]
    public void Plain_text_matches_any_cell_ignoring_case()
    {
        Assert.True(Match("helmet"));
        Assert.True(Match("HL-U"));
        Assert.True(Match("707"));
        Assert.True(Match("34.50"));
        Assert.True(Match("2024-03-09"));
        Assert.False(Match("bottle"));
    }

    [Fact]
    public void Colon_limits_to_a_column_and_means_contains()
    {
        Assert.True(Match("Name:port"));
        Assert.False(Match("Name:707"));
        Assert.True(Match("name:SPORT HEL"));
    }

    [Fact]
    public void Equals_means_the_whole_value_and_compares_numbers_as_numbers()
    {
        Assert.True(Match("ProductID=707"));
        Assert.False(Match("ProductID=70"));
        Assert.True(Match("Price=34.5"));
        Assert.True(Match("Price=34.50"));
        Assert.True(Match("Name=sport helmet"));
        Assert.False(Match("Name=Sport"));
    }

    [Fact]
    public void Not_equals_is_the_opposite()
    {
        Assert.False(Match("ProductID!=707"));
        Assert.True(Match("ProductID!=708"));
    }

    [Fact]
    public void Null_matches_as_NULL_the_way_the_grid_shows_it()
    {
        object?[] row = [1, "x", 1, null, null, null];
        Assert.True(Match("Name=NULL", row));
        Assert.False(Match("Name=NULL"));
        Assert.True(Match("Name!=NULL"));
    }

    [Fact]
    public void A_column_is_found_by_a_prefix_only_when_one_column_has_it()
    {
        Assert.True(Match("nam=Sport Helmet"));
        // "Product" starts two columns: not a column, so the whole line is plain text, which nothing contains.
        var filter = RowFilter.Parse("Product=707", Columns)!;
        Assert.Equal(-1, filter.Column);
        Assert.False(filter.Matches(Row, Columns));
    }

    [Fact]
    public void A_name_with_spaces_goes_in_brackets()
    {
        Assert.True(Match("[Order ID]=12"));
        Assert.False(Match("[Order ID]=13"));
    }

    [Fact]
    public void When_the_part_before_the_colon_is_not_a_column_it_is_text_to_find()
    {
        var filter = RowFilter.Parse("12:30", Columns)!;
        Assert.Equal(-1, filter.Column);
        Assert.Equal("12:30", filter.Needle);
        Assert.True(filter.Matches(Row, Columns));
    }

    [Fact]
    public void Quotes_keep_the_spaces_of_a_value()
    {
        object?[] row = [1, "x", 1, " pad ", null, null];
        Assert.True(Match("Name=\" pad \"", row));
        Assert.False(Match("Name=pad", row));
    }

    [Fact]
    public void A_short_row_does_not_throw()
    {
        Assert.False(Match("Name=x", [1]));
        Assert.False(Match("zzz", [1]));
    }
}
