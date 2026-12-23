namespace Kiln.Data.Completion;

/// <summary>Something a query reads from: a table, a view, a CTE, a derived table, a function.</summary>
internal sealed class Source
{
    /// <summary>What a column of it is qualified with (<c>x.</c>): its alias, or its own name when it has none; null for a derived table without one.</summary>
    public string? Qualifier { get; init; }

    /// <summary>What it is, for the dimmed detail: <c>Sales.Customer</c>, <c>CTE</c>, <c>subquery</c>.</summary>
    public string Display { get; init; } = "";

    /// <summary>The name the script gave it, for a CTE, a temp table or a table variable; null for anything else.</summary>
    public string? MadeAs { get; init; }

    /// <summary>Its schema, when written or found.</summary>
    public string? Schema { get; init; }

    /// <summary>The table or view itself, when it is one the server has.</summary>
    public SchemaObject? Table { get; init; }

    /// <summary>The columns it has, as far as they can be known; empty for what cannot be looked into.</summary>
    public IReadOnlyList<SchemaColumn> Columns { get; init; } = [];

    /// <summary>Whether it was looked for in another database or on a linked server: its columns are then what that answered, and the connected database is not asked.</summary>
    public bool Remote { get; init; }

    /// <summary>The database a name with a database in front pointed at (the connected one too, when it was named); null for a name with none.</summary>
    public string? Database { get; init; }

    /// <summary>The linked server of a four-part name.</summary>
    public string? Linked { get; init; }

    /// <summary>Anything but <see cref="RemoteStatus.Ready"/> means the columns have not arrived (or could not be read).</summary>
    public RemoteStatus Status { get; init; } = RemoteStatus.Ready;

    /// <summary>Why the columns could not be read, when <see cref="Status"/> is <see cref="RemoteStatus.Failed"/>.</summary>
    public string? Error { get; init; }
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

    /// <summary>Index of the first token after its CTEs.</summary>
    public int Body { get; set; }

    /// <summary>
    /// The first query of a <c>UNION</c>, <c>EXCEPT</c> or <c>INTERSECT</c>, which names the columns of the whole; null when there is only
    /// one. Each query is a child scope: they do not see each other's tables.
    /// </summary>
    public Scope? First { get; set; }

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
    private readonly RemoteAccess _remote;

    /// <summary>
    /// A builder over <paramref name="window"/>; <paramref name="temp"/> finds the columns of a <c>#temp</c> table by name,
    /// <paramref name="remote"/> those of a table named with a database or a linked server in front.
    /// </summary>
    public ScopeBuilder(SqlWindow window, SchemaSnapshot schema, Func<string, IReadOnlyList<SchemaColumn>?>? temp, RemoteAccess remote)
    {
        _w = window;
        _schema = schema;
        _temp = temp;
        _remote = remote;
    }

    /// <summary>Token indexes where a statement starts.</summary>
    public List<int> StatementStarts() => _w.StatementStarts();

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

    // `firstDone` hears of the first query of a set operation before the rest is read: a recursive CTE's rest reads from it.
    private Scope Parse(int from, int to, Scope? parent, Action<Scope>? firstDone = null)
    {
        var scope = new Scope(from, to, parent);
        parent?.Children.Add(scope);
        var i = from;
        if (_w.IsWord(i, "WITH") && !_w.IsPunct(i + 1, '(')) i = Ctes(i + 1, to, scope);
        scope.Body = i;

        var next = NextSetOperator(i, to);
        if (next >= to) return Query(i, to, scope);
        while (true)
        {
            var query = new Scope(i, next, scope) { Body = i };
            scope.Children.Add(query);
            Query(i, next, query);
            if (scope.First is null)
            {
                scope.First = query;
                firstDone?.Invoke(query);
            }
            if (next >= to) return scope;
            i = next + (_w.IsWord(next + 1, "ALL") ? 2 : 1);
            next = NextSetOperator(i, to);
        }
    }

    private int NextSetOperator(int i, int to)
    {
        for (; i < to; i++)
        {
            if (_w.IsPunct(i, '(')) i = _w.MatchClose(i, to);
            else if (_w.IsWord(i, "UNION") || _w.IsWord(i, "EXCEPT") || _w.IsWord(i, "INTERSECT")) return i;
        }
        return to;
    }

    // What one query, or one INSERT, UPDATE, DELETE or MERGE, reads from.
    private Scope Query(int i, int to, Scope scope)
    {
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
        // WITH XMLNAMESPACES (…), name AS (…)
        if (_w.IsWord(i, "XMLNAMESPACES") && _w.IsPunct(i + 1, '('))
        {
            i = Math.Min(_w.MatchClose(i + 1, to) + 1, to);
            if (_w.IsPunct(i, ',')) i++;
        }
        while (i < to && _w.IsName(i))
        {
            var name = _w.Name(i++);
            var (explicitColumns, next) = ColumnList(i, to);
            i = next;
            if (!_w.IsWord(i, "AS") || !_w.IsPunct(i + 1, '(')) break;
            var close = _w.MatchClose(i + 1, to);
            void Define(Scope query) => scope.Ctes[name] = new Source { Qualifier = name, MadeAs = name, Display = "CTE", Columns = explicitColumns ?? OutputColumns(query) };
            Define(Parse(i + 2, close, scope, firstDone: Define));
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
            var rest = Math.Min(close + 1, to);
            if (_w.IsWord(i + 1, "SELECT") || _w.IsWord(i + 1, "WITH"))
                return Derived(rest, to, scope, OutputColumns(Parse(i + 1, close, scope)));
            if (_w.IsWord(i + 1, "VALUES")) return Derived(rest, to, scope, []);

            // FROM (a JOIN b ON …) and FROM ((SELECT …)) x: what is inside is read from as if the parentheses were not there.
            var before = scope.Sources.Count;
            Group(i + 1, close, scope);
            if (scope.Sources.Count != before + 1 || scope.Sources[before] is not { Qualifier: null } only) return rest;
            scope.Sources.RemoveAt(before);
            return Derived(rest, to, scope, only.Columns);
        }

        if (!_w.IsName(i) && _w.KindAt(i) != Tk.Var) return i;
        var parts = new List<string>();
        var k = i;
        // db..table leaves the schema out: that part is kept, empty, so the others stay where they are.
        var afterDot = false;
        while (true)
        {
            if (_w.IsName(k) || _w.KindAt(k) == Tk.Var) { parts.Add(_w.Name(k)); afterDot = false; }
            else if (_w.IsPunct(k, '.'))
            {
                if (afterDot) parts.Add("");
                afterDot = true;
                k++;
                continue;
            }
            else break;
            k++;
            if (!_w.IsPunct(k, '.')) break;
        }
        if (parts.Count == 0) return Math.Max(i + 1, k);

        if (_w.IsPunct(k, '('))
        {
            var close = _w.MatchClose(k, to);
            var j = Math.Min(close + 1, to);
            var made = FunctionColumns(parts);
            // OPENJSON (…) WITH (name type 'path', …)
            if (_w.IsWord(j, "WITH") && _w.IsPunct(j + 1, '('))
            {
                var end = _w.MatchClose(j + 1, to);
                made = Definitions(j + 2, end);
                j = Math.Min(end + 1, to);
            }
            j = Alias(j, to, out var fnAlias);
            var (fnColumns, afterFn) = ColumnList(j, to);
            scope.Sources.Add(new Source { Qualifier = fnAlias, Display = string.Join('.', parts), Columns = fnColumns ?? made });
            return afterFn;
        }

        var next = Alias(k, to, out var tableAlias);
        next = SkipHints(next, to);
        var source = Resolve(parts, scope);
        // PIVOT and UNPIVOT make a new table out of this one.
        if (IsPivot(next)) return Pivot(next, to, scope, source.Columns);
        scope.Sources.Add(new Source
        {
            Qualifier = tableAlias ?? parts[^1],
            Display = source.Display,
            MadeAs = source.Display is "CTE" or "temp table" or "table variable" ? parts[^1] : null,
            Schema = source.Schema,
            Table = source.Table,
            Columns = source.Columns,
            Remote = source.Remote,
            Database = source.Database,
            Linked = source.Linked,
            Status = source.Status,
            Error = source.Error,
        });
        return next;
    }

    // What follows a subquery in FROM: a PIVOT, its alias, and names for its columns.
    private int Derived(int i, int to, Scope scope, IReadOnlyList<SchemaColumn> columns)
    {
        i = Alias(i, to, out var alias);
        var (named, after) = ColumnList(i, to);
        if (IsPivot(after)) return Pivot(after, to, scope, named ?? columns);
        scope.Sources.Add(new Source { Qualifier = alias, Display = "subquery", Columns = named ?? columns });
        return after;
    }

    // Tables and joins between parentheses.
    private void Group(int i, int to, Scope scope)
    {
        i = RefList(i, to, scope);
        while (i < to)
        {
            if (_w.IsWord(i, "JOIN") || _w.IsWord(i, "APPLY")) i = Ref(i + 1, to, scope);
            else if (_w.IsPunct(i, '(') && (_w.IsWord(i + 1, "SELECT") || _w.IsWord(i + 1, "WITH")))
            {
                var close = _w.MatchClose(i, to);
                Parse(i + 1, close, scope);
                i = close + 1;
            }
            else i++;
        }
    }

    private bool IsPivot(int i) => (_w.IsWord(i, "PIVOT") || _w.IsWord(i, "UNPIVOT")) && _w.IsPunct(i + 1, '(');

    // PIVOT (SUM(amount) FOR month IN ([1], [2])) p has a column per value, in place of amount and month;
    // UNPIVOT (amount FOR month IN ([1], [2])) u is the way back.
    private int Pivot(int i, int to, Scope scope, IReadOnlyList<SchemaColumn> columns)
    {
        var unpivot = _w.IsWord(i, "UNPIVOT");
        var open = i + 1;
        var close = _w.MatchClose(open, to);
        var next = Alias(Math.Min(close + 1, to), to, out var alias);

        var spread = open + 1;
        while (spread < close && !_w.IsWord(spread, "FOR")) spread++;
        var measures = new List<string>();
        for (var k = open + 1; k < spread; k++)
        {
            // A name that is not the aggregate's own (SUM before its parenthesis).
            if (_w.IsName(k) && !_w.IsPunct(k + 1, '(')) measures.Add(_w.Name(k));
        }
        var over = _w.IsName(spread + 1) ? _w.Name(spread + 1) : null;
        var values = new List<string>();
        for (var k = spread + 2; k < close; k++)
        {
            if (_w.IsName(k) && !_w.IsWord(k, "IN")) values.Add(_w.Name(k));
        }

        List<string> gone = unpivot ? values : [.. measures, .. over is null ? [] : new[] { over }];
        List<string> made = unpivot ? [.. measures, .. over is null ? [] : new[] { over }] : values;
        IReadOnlyList<SchemaColumn> result =
        [
            .. columns.Where(c => !gone.Contains(c.Name, StringComparer.OrdinalIgnoreCase)),
            .. made.Select(n => new SchemaColumn(n, "", true)),
        ];
        scope.Sources.Add(new Source { Qualifier = alias, Display = unpivot ? "unpivot" : "pivot", Columns = result });
        return next;
    }

    private static SchemaColumn Made(string name, string type) => new(name, type, true);

    private IReadOnlyList<SchemaColumn> FunctionColumns(List<string> parts)
    {
        if (parts.Count == 1)
        {
            switch (parts[0].ToUpperInvariant())
            {
                case "STRING_SPLIT": return [Made("value", "nvarchar"), Made("ordinal", "bigint")];
                case "OPENJSON": return [Made("key", "nvarchar(4000)"), Made("value", "nvarchar(max)"), Made("type", "int")];
                case "GENERATE_SERIES": return [Made("value", "int")];
            }
        }
        return _schema.FindRoutine(parts.Count >= 2 ? parts[^2] : null, parts[^1])?.Columns ?? [];
    }

    // name type ['path'] [AS JSON], …
    private List<SchemaColumn> Definitions(int i, int to)
    {
        var columns = new List<SchemaColumn>();
        while (i < to)
        {
            var name = _w.IsName(i) ? _w.Name(i) : null;
            var type = "";
            for (i++; i < to && !_w.IsPunct(i, ',') && _w.KindAt(i) != Tk.Str && !_w.IsWord(i, "AS"); i++)
            {
                if (_w.IsPunct(i, '('))
                {
                    var close = _w.MatchClose(i, to);
                    for (; i < close; i++) type += _w.Span(i).ToString();
                    if (i < to) type += ")";
                }
                else type += _w.Span(i).ToString();
            }
            while (i < to && !_w.IsPunct(i, ',')) i++;
            i++;
            if (name is not null) columns.Add(Made(name, type));
        }
        return columns;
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
            if (!_w.IsPunct(k, '.')) break;
            k++;
            // db..table
            if (_w.IsPunct(k, '.')) { parts.Add(""); k++; }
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

    private readonly record struct Resolution(string Display, string? Schema, SchemaObject? Table, IReadOnlyList<SchemaColumn> Columns,
        bool Remote = false, RemoteStatus Status = RemoteStatus.Ready, string? Error = null, string? Database = null, string? Linked = null);

    private Resolution Resolve(List<string> parts, Scope scope)
    {
        if (parts.Count >= 3 && ResolveRemote(parts) is { } far) return far;
        var name = parts[^1];
        var schema = parts.Count >= 2 ? parts[^2] : null;
        if (schema is null)
        {
            for (var s = scope; s is not null; s = s.Parent)
            {
                if (s.Ctes.TryGetValue(name, out var cte)) return new Resolution("CTE", null, null, cte.Columns);
            }
            if (name.StartsWith('#'))
                return new Resolution("temp table", null, null, _temp?.Invoke(name) ?? []);
            if (name.StartsWith('@')) return new Resolution("table variable", null, null, _temp?.Invoke(name) ?? []);
        }
        var table = _schema.FindObject(schema, name);
        return table is null
            ? new Resolution(string.Join('.', parts), schema, null, [])
            : new Resolution($"{table.Schema}.{table.Name}", table.Schema, table, table.Columns);
    }

    /// <summary>
    /// A table written with three or four parts: <c>db.schema.table</c> (a database of this server) or
    /// <c>linked.db.schema.table</c>. Null for a name this does not recognise as either, which is then read as it always was,
    /// by its last two parts in the connected database. An empty schema (<c>db..table</c>) is looked for as written, without one.
    /// </summary>
    private Resolution? ResolveRemote(List<string> parts)
    {
        var display = string.Join('.', parts);
        if (parts.Count == 3 && _remote.IsDatabase(parts[0]))
        {
            var schema = parts[1].Length == 0 ? null : parts[1];
            if (_remote.IsCurrent(parts[0]))
            {
                var here = _schema.FindObject(schema, parts[2]);
                return here is null ? new Resolution(display, schema, null, [], Remote: true, Database: parts[0]) : new Resolution($"{here.Schema}.{here.Name}", here.Schema, here, here.Columns, Remote: true, Database: parts[0]);
            }
            var answer = _remote.Database(parts[0]);
            if (answer.Status != RemoteStatus.Ready) return new Resolution(display, schema, null, [], true, answer.Status, answer.Error, parts[0]);
            var there = answer.Value!.FindObject(schema, parts[2]);
            return there is null ? new Resolution(display, schema, null, [], Remote: true, Database: parts[0]) : new Resolution(display, there.Schema, there, there.Columns, Remote: true, Database: parts[0]);
        }
        if (parts.Count == 4 && _remote.IsLinked(parts[0]))
        {
            var answer = _remote.Columns(parts[0], parts[1], parts[2].Length == 0 ? SchemaSnapshot.DefaultSchema : parts[2], parts[3]);
            return new Resolution(display, parts[2], null, answer.Status == RemoteStatus.Ready ? answer.Value! : [], true, answer.Status, answer.Error, parts[1], parts[0]);
        }
        return null;
    }

    /// <summary>The columns of a table named with three or four parts, as <see cref="Resolve"/> finds them; null when the name is not one.</summary>
    public Source? ResolveFar(List<string> parts) =>
        ResolveRemote(parts) is { } r
            ? new Source { Display = r.Display, Schema = r.Schema, Table = r.Table, Columns = r.Columns, Remote = true, Status = r.Status, Error = r.Error, Database = r.Database, Linked = r.Linked }
            : null;

    /// <summary>The columns of the table written as <paramref name="parts"/>, seen from <paramref name="scope"/>.</summary>
    public IReadOnlyList<SchemaColumn> ColumnsOf(List<string> parts, Scope scope) => Resolve(parts, scope).Columns;

    /// <summary>
    /// The columns a query produces, from its select list: the name after <c>AS</c>, <c>name = expr</c>,
    /// a bare trailing alias, or a plain column's own name; <c>*</c> and <c>x.*</c> stand for the columns of
    /// what it reads. Expressions with no name are left out.
    /// </summary>
    public IReadOnlyList<SchemaColumn> OutputColumns(Scope scope)
    {
        if (scope.First is { } first) return OutputColumns(first);
        var i = scope.Body;
        // (SELECT …) UNION (SELECT …): the query is in the parentheses.
        if (_w.IsPunct(i, '(') && scope.Children.Count > 0) return OutputColumns(scope.Children[0]);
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
        if (b - a >= 3 && _w.IsWord(last - 1, "AS") && _w.KindAt(last) == Tk.Str) { columns.Add(new SchemaColumn(Unquoted(_w.Span(last)), "", true)); return; }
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

    // AS 'name', AS N'name'
    private static string Unquoted(ReadOnlySpan<char> literal)
    {
        var open = literal.IndexOf('\'');
        return literal[(open + 1)..].TrimEnd('\'').ToString().Replace("''", "'", StringComparison.Ordinal);
    }
}
