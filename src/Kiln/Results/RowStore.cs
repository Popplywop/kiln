using System.Collections;
using System.Collections.Immutable;

namespace Kiln.Results;

/// <summary>
/// The rows of one result set, as an immutable value that grows cheaply.
/// <para>
/// A run delivers rows in batches (<c>RowsReceived</c>, up to 1000 rows each). Copying the whole
/// row list per batch would be quadratic: 100k rows is 100 batches and ~5M element copies, 1M rows
/// is 500M. Instead each batch is kept as one chunk, exactly as it arrived (the row arrays are
/// never copied), in an <see cref="ImmutableList{T}"/> (a balanced tree), so <see cref="Append"/> is
/// O(log chunks) and shares everything before it with the previous value. Reading row <c>i</c> is a
/// binary search over the chunks' start offsets, O(log² chunks) for the tree's indexer and
/// irrelevant next to rendering a screen of ~30 rows.
/// </para>
/// <para>
/// Chosen over an <see cref="ImmutableArray{T}"/> builder snapshot because a snapshot copies the array
/// per batch (the quadratic again, just with a smaller constant), and over a persistent vector
/// because the chunk sizes are already the runner's batches, so a hand-rolled radix tree would add
/// code for no gain.
/// </para>
/// </summary>
internal sealed class RowStore : IReadOnlyList<object?[]>
{
    private readonly record struct Chunk(int Start, IReadOnlyList<object?[]> Rows);

    private readonly ImmutableList<Chunk> _chunks;

    private RowStore(ImmutableList<Chunk> chunks, int count)
    {
        _chunks = chunks;
        Count = count;
    }

    /// <summary>No rows.</summary>
    public static RowStore Empty { get; } = new(ImmutableList<Chunk>.Empty, 0);

    /// <summary>Total rows.</summary>
    public int Count { get; }

    /// <summary>Number of batches held; exposed for tests.</summary>
    public int ChunkCount => _chunks.Count;

    /// <summary>A store holding these rows after the existing ones. The rows are not copied: do not mutate them.</summary>
    public RowStore Append(IReadOnlyList<object?[]> rows)
    {
        if (rows.Count == 0) return this;
        return new RowStore(_chunks.Add(new Chunk(Count, rows)), Count + rows.Count);
    }

    /// <summary>Row <paramref name="index"/>.</summary>
    public object?[] this[int index]
    {
        get
        {
            if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
            // Last chunk whose Start is at or before index.
            int lo = 0, hi = _chunks.Count - 1;
            while (lo < hi)
            {
                var mid = (lo + hi + 1) >>> 1;
                if (_chunks[mid].Start <= index) lo = mid; else hi = mid - 1;
            }
            var chunk = _chunks[lo];
            return chunk.Rows[index - chunk.Start];
        }
    }

    /// <inheritdoc/>
    public IEnumerator<object?[]> GetEnumerator()
    {
        foreach (var chunk in _chunks)
            foreach (var row in chunk.Rows)
                yield return row;
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
