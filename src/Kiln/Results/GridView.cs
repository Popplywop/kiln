using Kiln.Data.Execution;

namespace Kiln.Results;

/// <summary>
/// How a result set is looked at: sorted by a column, filtered by a line of text, or both. The rows themselves are
/// never touched: this is an index array, view row to source row, built without copying a row, so a 121,000-row set
/// sorts in tens of milliseconds and the grid, copy and export read the rows through it.
/// <para>
/// While a query is still sending rows, <see cref="Extend"/> folds each batch in: new rows are filtered, sorted among
/// themselves and merged into the existing order, so the cost per batch does not depend on a re-sort of everything.
/// </para>
/// </summary>
internal sealed record GridView
{
    /// <summary>No sort, no filter.</summary>
    public static GridView None { get; } = new();

    /// <summary>Data column the rows are sorted by, or -1.</summary>
    public int SortColumn { get; init; } = -1;

    /// <summary>The sort runs from high to low.</summary>
    public bool Descending { get; init; }

    /// <summary>The filter line as typed (it can be set and still filter nothing, see <see cref="RowFilter.Parse"/>).</summary>
    public string FilterText { get; init; } = "";

    /// <summary>The filter, when the text makes one.</summary>
    public RowFilter? Filter { get; init; }

    /// <summary>View row to source row; null while the view is the source order.</summary>
    public int[]? Order { get; init; }

    // The sort column's value of every source row seen, by source row index, so a merge never has to go back into the row store.
    private object?[]? Keys { get; init; }

    // Source rows folded into Order so far.
    private int Seen { get; init; }

    /// <summary>The view changes what the grid shows.</summary>
    public bool Active => SortColumn >= 0 || Filter is not null;

    /// <summary>The view of all of <paramref name="rows"/> for this sort and filter.</summary>
    public static GridView Build(RowStore rows, IReadOnlyList<ColumnInfo> columns, int sortColumn, bool descending, string filterText)
    {
        var filter = RowFilter.Parse(filterText, columns);
        if (sortColumn < 0 && filter is null) return new GridView { FilterText = filterText };

        var sorting = sortColumn >= 0;
        var keys = sorting ? new object?[rows.Count] : null;
        var order = new List<int>(filter is null ? rows.Count : 1024);
        var i = 0;
        foreach (var row in rows)
        {
            if (keys is not null) keys[i] = sortColumn < row.Length ? row[sortColumn] : null;
            if (filter is null || filter.Matches(row, columns)) order.Add(i);
            i++;
        }
        var array = order.ToArray();
        if (sorting) Array.Sort(array, Comparer(keys!, descending));
        return new GridView
        {
            SortColumn = sortColumn, Descending = descending, FilterText = filterText, Filter = filter,
            Order = array, Keys = keys, Seen = rows.Count,
        };
    }

    /// <summary>The view after <paramref name="batch"/> was appended to the rows it looks at.</summary>
    public GridView Extend(IReadOnlyList<object?[]> batch, IReadOnlyList<ColumnInfo> columns)
    {
        if (!Active || Order is null || batch.Count == 0) return this;
        var sorting = SortColumn >= 0;
        var keys = Keys;
        if (sorting)
        {
            keys = new object?[Seen + batch.Count];
            Array.Copy(Keys!, keys, Seen);
        }

        var added = new List<int>(batch.Count);
        for (var i = 0; i < batch.Count; i++)
        {
            var row = batch[i];
            if (keys is not null) keys[Seen + i] = SortColumn < row.Length ? row[SortColumn] : null;
            if (Filter is null || Filter.Matches(row, columns)) added.Add(Seen + i);
        }

        var order = Order;
        if (added.Count > 0)
        {
            var extra = added.ToArray();
            if (!sorting)
            {
                order = [.. Order, .. extra];
            }
            else
            {
                var compare = Comparer(keys!, Descending);
                Array.Sort(extra, compare);
                order = Merge(Order, extra, compare);
            }
        }
        return this with { Order = order, Keys = keys, Seen = Seen + batch.Count };
    }

    // Ties fall back to the source position, in both directions, so equal rows keep the order the server sent them in.
    private static Comparison<int> Comparer(object?[] keys, bool descending) => (a, b) =>
    {
        var c = CellComparer.Compare(keys[a], keys[b]);
        if (descending) c = -c;
        return c != 0 ? c : a.CompareTo(b);
    };

    // Each new row is placed by binary search among the old ones and the stretches between are block-copied: a batch of
    // 1,000 costs about 1,000 x log2(n) comparisons, not n, which is what keeps streaming into a sorted view cheap. The old
    // rows all precede the new ones in the source, so the index tie-break never calls two keys equal.
    private static int[] Merge(int[] left, int[] right, Comparison<int> compare)
    {
        var merged = new int[left.Length + right.Length];
        int taken = 0, o = 0;
        foreach (var item in right)
        {
            int lo = taken, hi = left.Length;
            while (lo < hi)
            {
                var mid = (lo + hi) >>> 1;
                if (compare(left[mid], item) < 0) lo = mid + 1; else hi = mid;
            }
            Array.Copy(left, taken, merged, o, lo - taken);
            o += lo - taken;
            taken = lo;
            merged[o++] = item;
        }
        Array.Copy(left, taken, merged, o, left.Length - taken);
        return merged;
    }
}
