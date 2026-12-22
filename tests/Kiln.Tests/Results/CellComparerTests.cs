using Kiln.Results;

namespace Kiln.Tests.Results;

public class CellComparerTests
{
    private static int Sign(object? a, object? b) => Math.Sign(CellComparer.Compare(a, b));

    [Fact]
    public void Null_is_lowest_and_equal_to_itself()
    {
        Assert.Equal(-1, Sign(null, 1));
        Assert.Equal(1, Sign("a", DBNull.Value));
        Assert.Equal(0, Sign(null, DBNull.Value));
    }

    [Fact]
    public void Numbers_compare_as_numbers_across_types()
    {
        Assert.Equal(-1, Sign(9, 10));                   // not "10" < "9"
        Assert.Equal(-1, Sign((short)5, 6L));
        Assert.Equal(0, Sign(2, 2.0m));
        Assert.Equal(1, Sign(2.5, 2));
        Assert.Equal(-1, Sign(1.25m, 1.5));
        Assert.Equal(-1, Sign(long.MinValue, long.MaxValue));
        Assert.Equal(1, Sign(ulong.MaxValue, long.MaxValue));
        Assert.Equal(-1, Sign(new System.Data.SqlTypes.SqlDecimal(1.5m), 2));
        Assert.Equal(-1, Sign(System.Data.SqlTypes.SqlDecimal.Parse("12345678901234567890123456789.1"), System.Data.SqlTypes.SqlDecimal.Parse("12345678901234567890123456789.2")));
    }

    [Fact]
    public void Decimals_keep_their_precision()
    {
        Assert.Equal(-1, Sign(1.0000000000000000001m, 1.0000000000000000002m));
    }

    [Fact]
    public void Text_ignores_case_and_ignores_the_culture()
    {
        Assert.Equal(0, Sign("Abc", "aBC"));
        Assert.Equal(-1, Sign("apple", "Banana"));
        // Ordinal: "ä" is after "z" whatever the machine's culture says.
        Assert.Equal(1, Sign("ä", "z"));
    }

    [Fact]
    public void Dates_compare_by_the_instant()
    {
        Assert.Equal(-1, Sign(new DateTime(2020, 1, 1), new DateTime(2021, 1, 1)));
        Assert.Equal(0, Sign(new DateTimeOffset(2020, 1, 1, 12, 0, 0, TimeSpan.FromHours(2)), new DateTimeOffset(2020, 1, 1, 10, 0, 0, TimeSpan.Zero)));
        Assert.Equal(-1, Sign(new DateOnly(2020, 1, 1), new DateOnly(2020, 1, 2)));
        Assert.Equal(1, Sign(TimeSpan.FromHours(2), TimeSpan.FromHours(1)));
    }

    [Fact]
    public void Bytes_compare_by_value_then_length_and_bools_and_guids_compare()
    {
        Assert.Equal(-1, Sign(new byte[] { 1, 2 }, new byte[] { 1, 3 }));
        Assert.Equal(-1, Sign(new byte[] { 1 }, new byte[] { 1, 0 }));
        Assert.Equal(-1, Sign(false, true));
        Assert.Equal(-1, Sign(Guid.Empty, Guid.Parse("00000000-0000-0000-0000-000000000001")));
    }

    [Fact]
    public void Values_of_different_kinds_sort_by_kind_instead_of_throwing()
    {
        Assert.Equal(-1, Sign(5, "5"));
        Assert.Equal(1, Sign("x", new DateTime(2020, 1, 1)));
    }

    [Fact]
    public void Nan_sorts_lowest_among_numbers()
    {
        Assert.Equal(-1, Sign(double.NaN, 1.0));
    }
}
