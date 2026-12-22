using System.Diagnostics;

using Kiln.Results;

namespace Kiln.Tests.Results;

[Collection(TimingCollection.Name)]
public class RowStoreTests
{
    private static object?[][] Batch(int start, int count) =>
        [.. Enumerable.Range(start, count).Select(i => new object?[] { i })];

    [Fact]
    public void Indexes_across_chunks_of_different_sizes()
    {
        var store = RowStore.Empty.Append(Batch(0, 3)).Append(Batch(3, 1)).Append(Batch(4, 1000)).Append([]);
        Assert.Equal(1004, store.Count);
        Assert.Equal(3, store.ChunkCount);
        foreach (var i in new[] { 0, 2, 3, 4, 5, 1003 }) Assert.Equal(i, store[i][0]);
        Assert.Throws<ArgumentOutOfRangeException>(() => store[1004]);
        Assert.Equal(Enumerable.Range(0, 1004), store.Select(r => (int)r[0]!));
    }

    [Fact]
    public void Appending_leaves_the_earlier_value_unchanged()
    {
        var one = RowStore.Empty.Append(Batch(0, 2));
        var two = one.Append(Batch(2, 2));
        Assert.Equal(2, one.Count);
        Assert.Equal(4, two.Count);
    }

    [Fact]
    public void Appends_do_not_copy_rows_so_cost_does_not_grow_with_size()
    {
        // 1000 batches of 100 rows = 100k rows. Copying the row list per batch would be ~50M element copies.
        var batches = Enumerable.Range(0, 1000).Select(b => Batch(b * 100, 100)).ToArray();
        var store = RowStore.Empty;
        foreach (var b in batches.Take(10)) store = store.Append(b); // warm up

        store = RowStore.Empty;
        var before = GC.GetAllocatedBytesForCurrentThread();
        var clock = Stopwatch.StartNew();
        foreach (var b in batches) store = store.Append(b);
        clock.Stop();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(100_000, store.Count);
        // A tree node and a chunk per append, a few hundred bytes: 100k rows copied would be megabytes.
        Assert.True(allocated < 1_000 * 1_024, $"allocated {allocated} bytes");
        Assert.True(clock.ElapsedMilliseconds < 500, $"took {clock.ElapsedMilliseconds} ms");
        Assert.Equal(99_999, store[99_999][0]);
    }
}
