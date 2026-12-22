namespace Kiln.Data.Completion;

/// <summary>
/// Finds the tables a script makes for itself: <c>CREATE TABLE #t (…)</c>, <c>DECLARE @t TABLE (…)</c> and
/// <c>SELECT … INTO #t</c>, with the columns each is given, so a later statement can complete them.
/// </summary>
internal static class TempTableFinder
{
    private static readonly HashSet<string> NotTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "NOT", "NULL", "PRIMARY", "IDENTITY", "DEFAULT", "CONSTRAINT", "UNIQUE", "CHECK", "REFERENCES", "COLLATE", "FOREIGN", "SPARSE", "ROWGUIDCOL", "AS",
    };

    private static readonly HashSet<string> TableConstraints = new(StringComparer.OrdinalIgnoreCase) { "CONSTRAINT", "PRIMARY", "UNIQUE", "CHECK", "FOREIGN", "INDEX" };

    /// <summary>Adds what <paramref name="w"/> defines to <paramref name="found"/>, later definitions replacing earlier ones.</summary>
    public static void Find(SqlWindow w, SchemaSnapshot schema, Dictionary<string, IReadOnlyList<SchemaColumn>> found)
    {
        for (var i = 0; i + 3 < w.Count; i++)
        {
            if (w.IsWord(i, "CREATE") && w.IsWord(i + 1, "TABLE") && IsLocal(w, i + 2) && w.IsPunct(i + 3, '('))
                found[w.Name(i + 2)] = Definition(w, i + 4);
            else if (w.IsWord(i, "DECLARE") && w.KindAt(i + 1) == Tk.Var && w.IsWord(i + 2, "TABLE") && w.IsPunct(i + 3, '('))
                found[w.Name(i + 1)] = Definition(w, i + 4);
        }

        // SELECT ... INTO #t: the columns of the select list.
        var builder = new ScopeBuilder(w, schema, null, new RemoteAccess(null, schema));
        var starts = builder.StatementStarts();
        for (var s = 0; s < starts.Count; s++)
        {
            var (from, to) = (starts[s], s + 1 < starts.Count ? starts[s + 1] : w.Count);
            if (!w.IsWord(from, "SELECT") && !w.IsWord(from, "WITH")) continue;
            var into = -1;
            for (var i = from; i < to - 1; i++)
            {
                if (w.IsWord(i, "INTO") && IsLocal(w, i + 1)) { into = i + 1; break; }
            }
            if (into < 0) continue;
            found[w.Name(into)] = builder.OutputColumns(builder.Statement(from, to));
        }
    }

    private static bool IsLocal(SqlWindow w, int i) => w.IsName(i) && w.Span(i).Length > 0 && w.Span(i)[0] == '#';

    // Column definitions from just inside the parenthesis: name type [options], separated by commas.
    private static IReadOnlyList<SchemaColumn> Definition(SqlWindow w, int i)
    {
        var columns = new List<SchemaColumn>();
        var depth = 0;
        var itemStart = i;
        for (; i <= w.Count; i++)
        {
            var end = i >= w.Count;
            if (!end)
            {
                if (w.IsPunct(i, '(')) { depth++; continue; }
                if (w.IsPunct(i, ')')) { if (depth == 0) { Column(w, itemStart, i, columns); return columns; } depth--; continue; }
            }
            if (end) { Column(w, itemStart, i, columns); break; }
            if (depth == 0 && w.IsPunct(i, ',')) { Column(w, itemStart, i, columns); itemStart = i + 1; }
        }
        return columns;
    }

    private static void Column(SqlWindow w, int a, int b, List<SchemaColumn> columns)
    {
        if (b <= a || !w.IsName(a) || (w.KindAt(a) == Tk.Word && TableConstraints.Contains(w.Span(a).ToString()))) return;
        var typeEnd = a + 1;
        while (typeEnd < b && !(w.KindAt(typeEnd) == Tk.Word && NotTypes.Contains(w.Span(typeEnd).ToString()))) typeEnd++;
        var type = typeEnd > a + 1 ? string.Concat(Enumerable.Range(a + 1, typeEnd - a - 1).Select(k => w.Span(k).ToString())).Replace(",", ", ", StringComparison.Ordinal) : "";
        columns.Add(new SchemaColumn(w.Name(a), type, true));
    }
}
