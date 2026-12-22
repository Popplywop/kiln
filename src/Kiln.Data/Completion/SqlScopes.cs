using System.Collections.Frozen;

namespace Kiln.Data.Completion;

/// <summary>Something a query reads from: a table, a view, a CTE, a derived table, a function.</summary>
internal sealed class Source
{
    /// <summary>What a column of it is qualified with (<c>x.</c>): its alias, or its own name when it has none; null for a derived table without one.</summary>
    public string? Qualifier { get; init; }

    /// <summary>What it is, for the dimmed detail: <c>Sales.Customer</c>, <c>CTE</c>, <c>subquery</c>.</summary>
    public string Display { get; init; } = "";

    /// <summary>Its schema, when written or found.</summary>
    public string? Schema { get; init; }

    /// <summary>The table or view itself, when it is one the server has.</summary>
    public SchemaObject? Table { get; init; }

    /// <summary>The columns it has, as far as they can be known; empty for what cannot be looked into.</summary>
    public IReadOnlyList<SchemaColumn> Columns { get; init; } = [];
}

/// <summary>One <c>SELECT</c>'s worth of tokens, with what it reads from. Subqueries are child scopes.</summary>
internal sealed class Scope
{
    public Scope(int from, int to, Scope? parent)
    {
        From = from;
        To = to;
        Parent = parent;
    }

    /// <summary>Index of the first token inside.</summary>
    public int From { get; }

    /// <summary>Index one past the last token inside (the closing parenthesis, or the end of the statement).</summary>
    public int To { get; }

    /// <summary>The scope this one is written inside, or null for the statement itself.</summary>
    public Scope? Parent { get; }

    /// <summary>Scopes written inside this one.</summary>
    public List<Scope> Children { get; } = [];

    /// <summary>What it reads from, in the order written.</summary>
    public List<Source> Sources { get; } = [];

    /// <summary>Common table expressions defined at its start.</summary>
    public Dictionary<string, Source> Ctes { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The table an <c>INSERT INTO</c> writes to, as written.</summary>
    public List<string>? IntoTarget { get; set; }

    /// <summary>The token range between the parentheses after the target of an <c>INSERT INTO</c>: the column list.</summary>
    public (int From, int To)? IntoColumns { get; set; }
}

/// <summary>Finds where statements start and what each one reads from.</summary>
internal sealed class ScopeBuilder
{
    private readonly SqlWindow _w;
    private readonly SchemaSnapshot _schema;
    private readonly Func<string, IReadOnlyList<SchemaColumn>?>? _temp;

    /// <summary>A builder over <paramref name="window"/>; <paramref name="temp"/> finds the columns of a <c>#temp</c> table by name.</summary>
    public ScopeBuilder(SqlWindow window, SchemaSnapshot schema, Func<string, IReadOnlyList<SchemaColumn>?>? temp)
    {
        _w = window;
        _schema = schema;
        _temp = temp;
    }

    // ── Statements ───────────────────────────────────────────────────────────

    // Words that start a statement of their own whatever came before them.
    private static readonly FrozenSet<string> Starters = FrozenSet.ToFrozenSet(
        ["DECLARE", "CREATE", "ALTER", "DROP", "TRUNCATE", "PRINT", "USE", "RETURN", "EXEC", "EXECUTE"], StringComparer.OrdinalIgnoreCase);

    // Words that start a statement unless they follow something that continues one (UNION SELECT, ON DELETE CASCADE).
    private static readonly FrozenSet<string> Dml = FrozenSet.ToFrozenSet(
        ["SELECT", "INSERT", "UPDATE", "DELETE", "MERGE"], StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> Continues = FrozenSet.ToFrozenSet(
        ["UNION", "ALL", "INTERSECT", "EXCEPT", "AS", "FOR", "AFTER", "OF", "THEN", "OR", "AND", "NOT", "IN", "EXISTS", "ANY", "SOME", "WITH", "TO"],
        StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Token indexes where a statement starts. A script need not use semicolons, so a new statement is also
    /// a SELECT, INSERT, UPDATE, DELETE or MERGE that does not continue the one before (not after UNION, an
    /// open parenthesis, a comma, an operator or a closing parenthesis, which is how <c>WITH x AS (…) SELECT</c>
    /// and <c>INSERT t (a) SELECT</c> stay whole), and the words that always begin one.
    /// </summary>
    public List<int> StatementStarts()
    {
        var starts = new List<int> { 0 };
        for (var i = 1; i < _w.Count; i++)
        {
            if (_w[i].Kind != Tk.Word) continue;
            var word = _w.Upper(i);
            var prevIsWord = _w[i - 1].Kind == Tk.Word;
            var prevWord = prevIsWord ? _w.Upper(i - 1) : "";
            if (Dml.Contains(word))
            {
                // After a punctuation mark (a parenthesis, comma or operator) a SELECT is part of the sentence.
                if (_w[i - 1].Kind == Tk.Punct) continue;
                if (prevIsWord && Continues.Contains(prevWord)) continue;
                // CREATE VIEW v AS SELECT, ON UPDATE CASCADE and the like: a keyword that is plainly mid-sentence.
                if (word is "UPDATE" or "DELETE" && prevWord is "ON" or "FOR") continue;
                starts.Add(i);
            }
            else if (Starters.Contains(word))
            {
                if (word is "EXEC" or "EXECUTE" && prevWord is "GRANT" or "DENY" or "REVOKE" or "WITH" or "AS") continue;
                if (word is "CREATE" or "ALTER" or "DROP" or "TRUNCATE" && prevWord is "OR") continue;
                starts.Add(i);
            }
        }
        return starts;
    }

    // ── Scopes ───────────────────────────────────────────────────────────────

    /// <summary>The scope tree of the statement of tokens <paramref name="from"/> to <paramref name="to"/>.</summary>
    public Scope Statement(int from, int to) => Parse(from, to, null);

    /// <summary>The innermost scope holding token position <paramref name="at"/>.</summary>
    public static Scope Innermost(Scope root, int at)
    {
        var scope = root;
        for (var again = true; again;)
        {
            again = false;
            foreach (var child in scope.Children)
            {
                if (at >= child.From && at <= child.To) { scope = child; again = true; break; }
            }
        }
        return scope;
    }

    private Scope Parse(int from, int to, Scope? parent)
    {
        var scope = new Scope(from, to, parent);
        parent?.Children.Add(scope);
        var i = from;
        if (_w.IsWord(i, "WITH") && !_w.IsPunct(i + 1, '(')) i = Ctes(i + 1, to, scope);

        var depth = 0;
        for (; i < to; i++)
        {
            if (_w.IsPunct(i, '('))
            {
                if (_w.IsWord(i + 1, "SELECT") || _w.IsWord(i + 1, "WITH"))
                {
                    var close = _w.MatchClose(i, to);
                    Parse(i + 1, close, scope);
                    i = close;
                }
                else depth++;
                continue;
            }
            if (_w.IsPunct(i, ')')) { if (depth > 0) depth--; continue; }
            if (depth > 0 || _w[i].Kind != Tk.Word) continue;

            switch (_w.Upper(i))
            {
                case "FROM":
                    i = RefList(i + 1, to, scope) - 1;
                    break;
                case "JOIN" or "APPLY" or "USING":
                    i = Ref(i + 1, to, scope) - 1;
                    break;
                case "UPDATE" when !_w.IsWord(i - 1, "FOR") && !_w.IsWord(i - 1, "ON") && _w.IsName(i + 1):
                    i = Ref(i + 1, to, scope) - 1;
                    break;
                case "MERGE":
                    i = Ref(_w.IsWord(i + 1, "INTO") ? i + 2 : i + 1, to, scope) - 1;
                    break;
                case "INTO":
                    i = Into(i + 1, to, scope) - 1;
                    break;
                // INSERT t (a, b) without INTO.
                case "INSERT" when _w.IsName(i + 1) && !_w.IsWord(i + 1, "INTO"):
                    i = Into(i + 1, to, scope) - 1;
                    break;
            }
        }
        return scope;
    }

    // WITH name [(columns)] AS (body) [, ...]
    private int Ctes(int i, int to, Scope scope)
    {
        while (i < to && _w.IsName(i))
        {
            var name = _w.Name(i++);
            var (explicitColumns, next) = ColumnList(i, to);
            i = next;
            if (!_w.IsWord(i, "AS") || !_w.IsPunct(i + 1, '(')) break;
            var close = _w.MatchClose(i + 1, to);
            var body = Parse(i + 2, close, scope);
            scope.Ctes[name] = new Source { Qualifier = name, Display = "CTE", Columns = explicitColumns ?? OutputColumns(body) };
            i = Math.Min(close + 1, to);
            if (_w.IsPunct(i, ',')) i++;
            else break;
        }
        return i;
    }

    private int RefList(int i, int to, Scope scope)
    {
        while (true)
        {
            i = Ref(i, to, scope);
            if (_w.IsPunct(i, ',') && i + 1 < to) i++;
            else return i;
        }
    }

    // One table reference: a name, a function call, or a parenthesized subquery, then its alias and hints.
    private int Ref(int i, int to, Scope scope)
    {
        if (i >= to) return i;

        if (_w.IsPunct(i, '('))
        {
            var close = _w.MatchClose(i, to);
            var child = _w.IsWord(i + 1, "SELECT") || _w.IsWord(i + 1, "WITH") ? Parse(i + 1, close, scope) : null;
            var j = Math.Min(close + 1, to);
            j = Alias(j, to, out var alias);
            var (explicitColumns, after) = ColumnList(j, to);
            scope.Sources.Add(new Source { Qualifier = alias, Display = "subquery", Columns = explicitColumns ?? (child is null ? [] : OutputColumns(child)) });
            return after;
        }

        if (!_w.IsName(i) && _w.KindAt(i) != Tk.Var) return i;
        var parts = new List<string>();
        var k = i;
        while (true)
        {
            if (_w.IsName(k) || _w.KindAt(k) == Tk.Var) parts.Add(_w.Name(k));
            else if (_w.IsPunct(k, '.')) { k++; continue; }
            else break;
            k++;
            if (!_w.IsPunct(k, '.')) break;
        }
        if (parts.Count == 0) return Math.Max(i + 1, k);

        if (_w.IsPunct(k, '('))
        {
            // A function in FROM: its alias is what qualifies its columns, which the catalog snapshot does not list.
            var close = _w.MatchClose(k, to);
            var j = Alias(Math.Min(close + 1, to), to, out var fnAlias);
            var (fnColumns, afterFn) = ColumnList(j, to);
            scope.Sources.Add(new Source { Qualifier = fnAlias, Display = string.Join('.', parts), Columns = fnColumns ?? [] });
            return afterFn;
        }

        var next = Alias(k, to, out var tableAlias);
        next = SkipHints(next, to);
        // PIVOT and UNPIVOT make a new table out of this one, whose columns are not worked out here.
        var pivoted = false;
        if ((_w.IsWord(next, "PIVOT") || _w.IsWord(next, "UNPIVOT")) && _w.IsPunct(next + 1, '('))
        {
            next = Alias(Math.Min(_w.MatchClose(next + 1, to) + 1, to), to, out tableAlias);
            pivoted = true;
        }

        var source = Resolve(parts, scope);
        scope.Sources.Add(new Source
        {
            Qualifier = tableAlias ?? parts[^1],
            Display = source.Display,
            Schema = source.Schema,
            Table = pivoted ? null : source.Table,
            Columns = pivoted ? [] : source.Columns,
        });
        return next;
    }

    private int SkipHints(int i, int to) =>
        _w.IsWord(i, "WITH") && _w.IsPunct(i + 1, '(') ? Math.Min(_w.MatchClose(i + 1, to) + 1, to) : i;

    // [AS] alias, where a bare word only counts if it cannot be the next clause.
    private int Alias(int i, int to, out string? alias)
    {
        alias = null;
        if (i >= to) return i;
        if (_w.IsWord(i, "AS"))
        {
            if (i + 1 < to && _w.IsName(i + 1)) { alias = _w.Name(i + 1); return i + 2; }
            return i + 1;
        }
        if (_w.KindAt(i) == Tk.Quoted) { alias = _w.Name(i); return i + 1; }
        if (_w.KindAt(i) == Tk.Word && SqlKeywords.CanBeAlias(_w.Span(i).ToString()))
        {
            alias = _w.Name(i);
            return i + 1;
        }
        return i;
    }

    // (a, b, c) after an alias: the names the columns are given.
    private (IReadOnlyList<SchemaColumn>? Columns, int Next) ColumnList(int i, int to)
    {
        if (!_w.IsPunct(i, '(')) return (null, i);
        var close = _w.MatchClose(i, to);
        var columns = new List<SchemaColumn>();
        for (var k = i + 1; k < close; k++)
        {
            if (_w.IsName(k)) columns.Add(new SchemaColumn(_w.Name(k), "", true));
        }
        return (columns, Math.Min(close + 1, to));
    }

    // INTO name [(columns)]: the target of an INSERT, or a SELECT INTO's new table. Not a source: it is written, not read.
    private int Into(int i, int to, Scope scope)
    {
        var parts = new List<string>();
        var k = i;
        while (_w.IsName(k) || _w.KindAt(k) == Tk.Var)
        {
            parts.Add(_w.Name(k++));
            if (_w.IsPunct(k, '.')) k++;
            else break;
        }
        if (parts.Count == 0) return Math.Max(i, k);
        scope.IntoTarget = parts;
        if (_w.IsPunct(k, '('))
        {
            var close = _w.MatchClose(k, to);
            scope.IntoColumns = (k + 1, close);
            return Math.Min(close + 1, to);
        }
        return k;
    }

    // ── Names ────────────────────────────────────────────────────────────────

    private (string Display, string? Schema, SchemaObject? Table, IReadOnlyList<SchemaColumn> Columns) Resolve(List<string> parts, Scope scope)
    {
        var name = parts[^1];
        var schema = parts.Count >= 2 ? parts[^2] : null;
        if (schema is null)
        {
            for (var s = scope; s is not null; s = s.Parent)
            {
                if (s.Ctes.TryGetValue(name, out var cte)) return ("CTE", null, null, cte.Columns);
            }
            if (name.StartsWith('#'))
                return ("temp table", null, null, _temp?.Invoke(name) ?? []);
            if (name.StartsWith('@')) return ("table variable", null, null, []);
        }
        var table = _schema.FindObject(schema, name);
        return table is null
            ? (string.Join('.', parts), schema, null, [])
            : ($"{table.Schema}.{table.Name}", table.Schema, table, table.Columns);
    }

    /// <summary>
    /// The columns a query produces, from its select list: the name after <c>AS</c>, <c>name = expr</c>,
    /// a bare trailing alias, or a plain column's own name; <c>*</c> and <c>x.*</c> stand for the columns of
    /// what it reads. Expressions with no name are left out.
    /// </summary>
    public IReadOnlyList<SchemaColumn> OutputColumns(Scope scope)
    {
        var i = scope.From;
        while (i < scope.To && !_w.IsWord(i, "SELECT")) i++;
        if (i >= scope.To) return [];
        i++;
        while (_w.IsWord(i, "ALL") || _w.IsWord(i, "DISTINCT")) i++;
        if (_w.IsWord(i, "TOP"))
        {
            i++;
            i = _w.IsPunct(i, '(') ? Math.Min(_w.MatchClose(i, scope.To) + 1, scope.To) : i + 1;
            if (_w.IsWord(i, "PERCENT")) i++;
            if (_w.IsWord(i, "WITH") && _w.IsWord(i + 1, "TIES")) i += 2;
        }

        var columns = new List<SchemaColumn>();
        var itemStart = i;
        var depth = 0;
        for (; i <= scope.To; i++)
        {
            var end = i >= scope.To;
            if (!end)
            {
                if (_w.IsPunct(i, '(')) { depth++; continue; }
                if (_w.IsPunct(i, ')')) { if (depth > 0) depth--; continue; }
            }
            var boundary = end || (depth == 0 && (_w.IsPunct(i, ',') || (_w[i].Kind == Tk.Word && _w.Upper(i) is "FROM" or "INTO" or "UNION" or "EXCEPT" or "INTERSECT" or "WHERE")));
            if (!boundary) continue;
            Item(itemStart, i, scope, columns);
            if (end || !_w.IsPunct(i, ',')) break;
            itemStart = i + 1;
        }
        return columns;
    }

    private void Item(int a, int b, Scope scope, List<SchemaColumn> columns)
    {
        if (b <= a) return;
        var last = b - 1;
        if (b - a == 1 && _w.IsPunct(a, '*')) { foreach (var s in scope.Sources) columns.AddRange(s.Columns); return; }
        if (b - a == 3 && _w.IsName(a) && _w.IsPunct(a + 1, '.') && _w.IsPunct(a + 2, '*'))
        {
            var q = _w.Name(a);
            foreach (var s in scope.Sources.Where(s => string.Equals(s.Qualifier, q, StringComparison.OrdinalIgnoreCase))) columns.AddRange(s.Columns);
            return;
        }
        if (b - a >= 3 && _w.IsWord(last - 1, "AS") && _w.IsName(last)) { columns.Add(new SchemaColumn(_w.Name(last), "", true)); return; }
        if (b - a >= 3 && _w.IsName(a) && _w.IsPunct(a + 1, '=') && !_w.IsPunct(a + 2, '=')) { columns.Add(new SchemaColumn(_w.Name(a), "", true)); return; }
        if (!_w.IsName(last)) return;
        if (b - a == 1 || _w.IsPunct(last - 1, '.'))
        {
            // A plain column reference keeps the column's name and type.
            var name = _w.Name(last);
            var qualifier = b - a >= 3 && _w.IsName(last - 2) ? _w.Name(last - 2) : null;
            var found = scope.Sources
                .Where(s => qualifier is null || string.Equals(s.Qualifier, qualifier, StringComparison.OrdinalIgnoreCase))
                .SelectMany(s => s.Columns).FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
            columns.Add(found ?? new SchemaColumn(name, "", true));
            return;
        }
        // expr alias: the last word is a name only if what is before it ends an expression.
        var before = _w[last - 1].Kind;
        if (before is Tk.Word or Tk.Quoted or Tk.Num or Tk.Str or Tk.Var || _w.IsPunct(last - 1, ')'))
            columns.Add(new SchemaColumn(_w.Name(last), "", true));
    }
}
