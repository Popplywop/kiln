using System.Diagnostics;

using Kiln.Data.Execution;
using Kiln.Results;

namespace Kiln.Tests.Results;

[Collection(TimingCollection.Name)]
public class GridViewTests
{
    private static readonly ColumnInfo[] Columns =
    [
        new(0, "id", "int", 4, 10, 0, false),
        new(1, "name", "nvarchar", 20, null, null, true),
        new(2, "amount", "decimal", 9, 18, 2, true),
    ];

    private static RowStore Store(params object?[][] rows) => RowStore.Empty.Append(rows);

    private static int[] Sorted(RowStore rows, int column, bool descending, string filter = "") =>
        GridView.Build(rows, Columns, column, descending, filter).Order!;

    private static readonly object?[][] Sample =
    [
        [1, "pear", 10m],
        [2, "Apple", null],
        [3, "fig", 10m],
        [4, null, 5m],
        [5, "apple", 7.5m],
    ];

    [Fact]
    public void No_sort_and_no_filter_is_the_source_order_with_no_index_at_all()
    {
        var v = GridView.Build(Store(Sample), Columns, -1, false, "");
        Assert.False(v.Active);
        Assert.Null(v.Order);
    }

    [Fact]
    public void Ascending_puts_nulls_first_and_descending_puts_them_last()
    {
        var rows = Store(Sample);
        Assert.Equal([1, 3, 4, 0, 2], Sorted(rows, 2, descending: false));   // NULL, 5, 7.5, 10, 10 (ties in source order)
        Assert.Equal([0, 2, 4, 3, 1], Sorted(rows, 2, descending: true));
    }

    [Fact]
    public void Equal_keys_keep_the_order_the_server_sent_in_both_directions()
    {
        var rows = Store(Sample);
        // pear (0) and fig (2) both have 10.
        Assert.Equal(new[] { 0, 2 }, Sorted(rows, 2, false).Where(i => i is 0 or 2));
        Assert.Equal(new[] { 0, 2 }, Sorted(rows, 2, true).Where(i => i is 0 or 2));
    }

    [Fact]
    public void Text_sorts_ignoring_case_and_stays_stable_for_apple_and_Apple()
    {
        // NULL, Apple (1), apple (4), fig, pear
        Assert.Equal([3, 1, 4, 2, 0], Sorted(Store(Sample), 1, false));
    }

    [Fact]
    public void A_filter_alone_keeps_the_matching_rows_in_source_order()
    {
        Assert.Equal([1, 4], Sorted(Store(Sample), -1, false, "apple"));
        Assert.Equal([0, 2], Sorted(Store(Sample), -1, false, "amount=10"));
    }

    [Fact]
    public void Filter_and_sort_combine()
    {
        Assert.Equal([4, 1], Sorted(Store(Sample), 0, true, "apple"));
    }

    [Fact]
    public void A_filter_that_matches_nothing_is_an_empty_view_not_the_whole_set()
    {
        var v = GridView.Build(Store(Sample), Columns, -1, false, "zzz");
        Assert.True(v.Active);
        Assert.Empty(v.Order!);
    }

    [Fact]
    public void An_unfinished_filter_filters_nothing_but_is_remembered()
    {
        var v = GridView.Build(Store(Sample), Columns, -1, false, "name=");
        Assert.False(v.Active);
        Assert.Equal("name=", v.FilterText);
    }

    [Fact]
    public void Rows_arriving_later_are_sorted_into_place_as_if_they_had_been_there()
    {
        var rng = new Random(7);
        var all = Enumerable.Range(0, 5000).Select(i => new object?[] { i, "n" + rng.Next(50), rng.Next(3) == 0 ? null : (decimal?)rng.Next(100) }).ToArray();
        foreach (var (column, desc, filter) in new[] { (2, false, ""), (2, true, ""), (1, false, "n1"), (-1, false, "name:n2"), (0, true, "amount!=5") })
        {
            var live = GridView.Build(RowStore.Empty, Columns, column, desc, filter);
            var store = RowStore.Empty;
            for (var at = 0; at < all.Length; at += 700)
            {
                var batch = all[at..Math.Min(all.Length, at + 700)];
                store = store.Append(batch);
                live = live.Extend(batch, Columns);
                // After every batch the view is what a fresh build of everything so far gives.
                Assert.Equal(GridView.Build(store, Columns, column, desc, filter).Order, live.Order);
            }
        }
    }

    [Fact]
    public void Extending_an_inactive_view_does_nothing()
    {
        Assert.Same(GridView.None, GridView.None.Extend([[1, "a", 1m]], Columns));
    }

    [Fact]
    public void A_row_shorter_than_the_sort_column_sorts_as_null()
    {
        var order = Sorted(Store([1], [2, "b", 1m]), 2, false);
        Assert.Equal([0, 1], order);
    }

    // ── The cost of it, for the 121,317 rows of Sales.SalesOrderDetail ───────────

    private static RowStore BigStore(int n)
    {
        var rng = new Random(1);
        var store = RowStore.Empty;
        for (var at = 0; at < n; at += 1000)
        {
            var batch = new List<object?[]>(1000);
            for (var i = at; i < Math.Min(n, at + 1000); i++) batch.Add([i, "Product " + rng.Next(5000), (decimal)rng.Next(1_000_000) / 100m]);
            store = store.Append(batch);
        }
        return store;
    }

    [Fact]
    public void Sorting_121k_rows_is_well_under_a_second_and_allocates_the_index_and_keys_only()
    {
        var rows = BigStore(121_317);
        _ = GridView.Build(rows, Columns, 2, true, "");   // warm the JIT

        GC.Collect();
        var before = GC.GetAllocatedBytesForCurrentThread();
        var clock = Stopwatch.StartNew();
        var view = GridView.Build(rows, Columns, 2, true, "");
        clock.Stop();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        // Tests run in parallel, so one timing can be mostly other tests' work; the fastest of a few is the sort's own.
        var fastest = clock.ElapsedMilliseconds;
        for (var i = 0; i < 2; i++)
        {
            clock.Restart();
            _ = GridView.Build(rows, Columns, 2, true, "");
            fastest = Math.Min(fastest, clock.ElapsedMilliseconds);
        }

        Assert.Equal(121_317, view.Order!.Length);
        // A ceiling, not a measurement: it is a few tens of ms here. The point is that a row is never copied: the cost is
        // an int index (4 bytes a row), a key reference (8) and the list the index is gathered in, a couple of MB.
        Assert.True(fastest < 1500, $"took {fastest} ms");
        Assert.True(allocated < 4L * 1024 * 1024, $"allocated {allocated:N0} bytes");
        Assert.True(Enumerable.Range(1, view.Order.Length - 1).All(i => (decimal)rows[view.Order[i - 1]][2]! >= (decimal)rows[view.Order[i]][2]!));
    }

    [Fact]
    public void Filtering_121k_rows_on_a_column_costs_a_pass_and_a_small_index()
    {
        var rows = BigStore(121_317);
        _ = GridView.Build(rows, Columns, -1, false, "name=Product 7");

        var clock = Stopwatch.StartNew();
        var view = GridView.Build(rows, Columns, -1, false, "name=Product 7");
        var fastest = clock.ElapsedMilliseconds;
        // Tests run in parallel, so one timing can be mostly other tests' work; the fastest of a few is the filter's own.
        for (var i = 0; i < 2; i++)
        {
            clock.Restart();
            _ = GridView.Build(rows, Columns, -1, false, "name=Product 7");
            fastest = Math.Min(fastest, clock.ElapsedMilliseconds);
        }

        Assert.InRange(view.Order!.Length, 1, 2000);
        Assert.True(fastest < 1500, $"took {fastest} ms");
    }

    [Fact]
    // About a second unloaded (121 merges of a growing index); the ceiling is loose because the suite runs in parallel.
    public void Streaming_121k_rows_into_a_sorted_view_batch_by_batch_stays_cheap()
    {
        var rows = BigStore(121_317);
        var view = GridView.Build(RowStore.Empty, Columns, 2, false, "");
        var clock = Stopwatch.StartNew();
        foreach (var batch in rows.Chunk(1000)) view = view.Extend(batch, Columns);
        clock.Stop();

        Assert.Equal(121_317, view.Order!.Length);
        Assert.True(clock.ElapsedMilliseconds < 10_000, $"took {clock.ElapsedMilliseconds} ms");
    }
}
