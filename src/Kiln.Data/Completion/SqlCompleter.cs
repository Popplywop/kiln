using Kiln.Data.Scripting;

namespace Kiln.Data.Completion;

/// <summary>
/// T-SQL completion as a pure function: the script, where the cursor is and what is known of the
/// database in, a span to replace and ranked candidates out. Nothing here touches a server or keeps
/// state, so it is called on the update loop on each keystroke; on a 3000-line script it lexes only the
/// statement around the cursor (see <see cref="SqlScanner"/>).
/// <para>
/// Context comes from the tokens: after <c>FROM</c> or <c>JOIN</c> the objects, after <c>x.</c> the columns of
/// whatever <c>x</c> names in that statement (an alias, a table, a CTE, a derived table) or the objects of the
/// schema <c>x</c>, in a SELECT list or WHERE the columns in scope, after <c>EXEC</c> the procedures, and
/// elsewhere keywords. Scripts being typed do not parse, so nothing here needs them to: only tokens, parentheses
/// and the words that begin clauses are read. Comments and string literals complete nothing.
/// </para>
/// </summary>
public static class SqlCompleter
{
    /// <summary>Completes at the 0-based <paramref name="row"/> and <paramref name="col"/> of <paramref name="script"/>.</summary>
    public static CompletionResult Complete(string script, int row, int col, SchemaSnapshot? schema = null, CompletionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(script);
        var offset = 0;
        for (var line = 0; line < row && offset < script.Length; line++)
        {
            var nl = script.IndexOf('\n', offset);
            if (nl < 0) { offset = script.Length; break; }
            offset = nl + 1;
        }
        return Complete(script, Math.Min(script.Length, offset + Math.Max(0, col)), schema, options);
    }

    /// <summary>
    /// Completes at the 0-based <paramref name="cursor"/> offset of <paramref name="script"/>. Without a
    /// <paramref name="schema"/> (not loaded yet) only keywords, functions and what the script itself defines are offered.
    /// </summary>
    public static CompletionResult Complete(string script, int cursor, SchemaSnapshot? schema = null, CompletionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(script);
        cursor = Math.Clamp(cursor, 0, script.Length);
        return new Run(script, cursor, schema ?? SchemaSnapshot.Empty, options ?? new CompletionOptions()).Execute();
    }

    private enum Ctx { Start, Keywords, Expression, Table, Procedure, InsertColumns, Types, AfterTable, Parameters, Hints, None }

    private enum TableKinds { All, TablesAndViews, Tables, Views }

    private sealed class Run
    {
        private readonly string _text;
        private readonly int _cursor;
        private readonly SchemaSnapshot _schema;
        private readonly CompletionOptions _options;
        private readonly KeywordCase _case;

        private ScanProbe _probe;
        private SqlWindow _w = null!;
        private ScopeBuilder _builder = null!;
        private Scope _root = null!;
        private Scope _scope = null!;
        private int _stmtFrom;
        private int _stmtTo;
        private int _wordStart;
        private bool _bracketed;
        private TableKinds _tableKinds = TableKinds.All;
        private Dictionary<string, IReadOnlyList<SchemaColumn>>? _temps;
        private readonly RemoteAccess _remote;

        public Run(string text, int cursor, SchemaSnapshot schema, CompletionOptions options)
        {
            _text = text;
            _cursor = cursor;
            _schema = schema;
            _options = options;
            _case = options.KeywordCase;
            _remote = new RemoteAccess(options.Remote, schema);
        }

        public CompletionResult Execute()
        {
            _probe = SqlScanner.Probe(_text, _cursor);
            if (_probe.Blocked) return CompletionResult.None(_cursor);

            _bracketed = _probe.BracketStart >= 0;
            _wordStart = _bracketed ? _probe.BracketStart : WordStartBefore(_cursor);
            var prefix = _text[(_bracketed ? _wordStart + 1 : _wordStart).._cursor];
            if (prefix.Length > 0 && char.IsDigit(prefix[0])) return CompletionResult.None(_cursor);
            var end = _bracketed && _cursor < _text.Length && _text[_cursor] == ']' ? _cursor + 1 : _cursor;

            _w = SqlWindow.Lex(_text, _probe.WindowStart, _probe.WindowEnd, _probe.BracketStart, _cursor);
            _builder = new ScopeBuilder(_w, _schema, TempColumns, _remote);
            var p = _w.LastEndingBy(_wordStart);

            var starts = _builder.StatementStarts();
            _stmtFrom = 0;
            _stmtTo = _w.Count;
            if (p >= 0)
            {
                var k = starts.FindLastIndex(s => s <= p);
                _stmtFrom = starts[Math.Max(0, k)];
                _stmtTo = k + 1 < starts.Count ? starts[k + 1] : _w.Count;
            }
            _root = _builder.Statement(_stmtFrom, _stmtTo);
            _scope = ScopeBuilder.Innermost(_root, p + 1);

            var items = Candidates(p, prefix);
            var ranked = Ranked(items, prefix);
            return new CompletionResult(_wordStart, end, prefix, ranked) { Requests = _remote.Requests, Needs = _remote.Needs };
        }

        // Nothing but blanks between the start of the line and the word being typed.
        private bool FirstOnLine()
        {
            for (var i = _wordStart - 1; i >= 0 && _text[i] != '\n'; i--)
            {
                if (_text[i] is not (' ' or '\t')) return false;
            }
            return true;
        }

        private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '@' or '#' or '$';

        private int WordStartBefore(int at)
        {
            var i = at;
            while (i > 0 && IsWordChar(_text[i - 1])) i--;
            return i;
        }

        // ── Ranking ──────────────────────────────────────────────────────────

        private List<CompletionItem> Ranked(IEnumerable<CompletionItem> items, string prefix)
        {
            var scored = new List<(CompletionItem Item, int Score)>();
            var seen = new HashSet<(string, CompletionKind, string)>();
            var statuses = new List<CompletionItem>();
            foreach (var item in items)
            {
                // What a list says about itself ("loading…") is not matched against what was typed, and comes last.
                if (item.Kind == CompletionKind.Status)
                {
                    if (!statuses.Contains(item)) statuses.Add(item);
                    continue;
                }
                var score = NameMatcher.Score(item.Filter ?? item.Label, prefix);
                if (score < 0) continue;
                // A prefix that is the whole of a keyword is no suggestion: what is typed is already what would be inserted.
                if (item.Kind is CompletionKind.Keyword && string.Equals(item.InsertText, prefix, StringComparison.Ordinal)) continue;
                if (!seen.Add((item.InsertText, item.Kind, item.Detail ?? ""))) continue;
                scored.Add((item, score));
            }
            return [.. scored
                .OrderBy(s => s.Score)
                .ThenBy(s => s.Item.Rank)
                .ThenBy(s => s.Item.Order)
                .ThenBy(s => s.Item.Label, StringComparer.OrdinalIgnoreCase)
                .ThenBy(s => s.Item.Detail, StringComparer.OrdinalIgnoreCase)
                .Take(_options.MaxItems)
                .Select(s => s.Item)
                .Concat(statuses)];
        }

        // ── What goes here ───────────────────────────────────────────────────

        private IEnumerable<CompletionItem> Candidates(int p, string prefix)
        {
            if (p >= _stmtFrom && _w.IsPunct(p, '.')) return Qualified(p);
            var ctx = Decide(p, prefix, out _);
            // A name that starts with @ is a variable, or a parameter of the procedure being executed.
            if (prefix.StartsWith('@'))
            {
                var variables = VariableItems(ctx, p, prefix.StartsWith("@@", StringComparison.Ordinal));
                return ctx == Ctx.Parameters ? ParameterItems().Concat(variables) : variables;
            }
            // A script need not end its statements with semicolons, so what follows a finished one on a new line looks like the
            // middle of it (after a table, or where a keyword could go). A word that starts its line there is taken as a new
            // statement for the sake of snippets; names in the middle of a statement rarely start a line in those two places.
            var snippets = ctx == Ctx.Start || (ctx is Ctx.Keywords or Ctx.AfterTable && FirstOnLine())
                ? SqlKeywords.SnippetItems(_options.Snippets)
                : [];
            return ctx switch
            {
                Ctx.Start => SqlKeywords.StatementStart(_case).Concat(snippets),
                Ctx.Keywords => SqlKeywords.AnyWords(_case).Concat(snippets),
                Ctx.Expression => ExpressionItems().Concat(VariableItems(ctx, p, system: false)),
                Ctx.Table => TableItems().Concat(VariableItems(ctx, p, system: false)),
                Ctx.Procedure => ProcedureItems(),
                Ctx.InsertColumns => InsertColumnItems(),
                Ctx.Types => SqlKeywords.TypeWords(_case),
                Ctx.AfterTable => SqlKeywords.AfterTableWords(_case).Concat(snippets),
                Ctx.Parameters => ParameterItems().Concat(VariableItems(ctx, p, system: false)),
                _ => [],
            };
        }

        // Where the position after token p is, by what came before it.
        private Ctx Decide(int p, string prefix, out bool enclosed)
        {
            enclosed = false;
            _tableKinds = TableKinds.All;
            if (p < _stmtFrom || p < 0) return Ctx.Start;

            var kind = _w[p].Kind;
            if (kind == Tk.Word)
            {
                var kw = _w.Upper(p);
                var before = p - 1 >= _stmtFrom ? _w.Upper(p - 1) : "";
                switch (kw)
                {
                    case "FROM" or "JOIN" or "USING" or "APPLY":
                        return Ctx.Table;
                    case "INTO":
                        // A SELECT ... INTO makes a table: its name is the user's to invent.
                        if (_w.IsWord(_root.Body, "SELECT") || _w.IsWord(_scope.Body, "SELECT")) return Ctx.None;
                        _tableKinds = TableKinds.TablesAndViews;
                        return Ctx.Table;
                    case "UPDATE" when before is not ("FOR" or "ON"):
                    case "MERGE":
                        _tableKinds = TableKinds.TablesAndViews;
                        return Ctx.Table;
                    case "TABLE" when before is "DROP" or "ALTER" or "TRUNCATE":
                        _tableKinds = TableKinds.Tables;
                        return Ctx.Table;
                    case "VIEW" when before is "DROP" or "ALTER":
                        _tableKinds = TableKinds.Views;
                        return Ctx.Table;
                    case "PROC" or "PROCEDURE" when before is "DROP" or "ALTER":
                    case "EXEC" or "EXECUTE":
                        return Ctx.Procedure;
                    case "TABLE" or "VIEW" or "PROC" or "PROCEDURE" or "INDEX":
                        return Ctx.None;
                    case "EXISTS" when before == "IF" && p - 2 >= _stmtFrom && _w.IsWord(p - 2, "TABLE"):
                        _tableKinds = TableKinds.Tables;
                        return Ctx.Table;
                    case "AS":
                        return AfterAs(p, out enclosed);
                    case "TOP" or "DISTINCT":
                        return Ctx.Expression;
                    case "ALL" when before == "UNION":
                        return Ctx.Start;
                }
            }
            if (kind == Tk.Var && (_w.IsWord(p - 1, "DECLARE") || (_w.IsPunct(p - 1, ',') && DeclaresVariables(p))))
                return Ctx.Types;
            // EXEC @result = proc
            if (_w.IsPunct(p, '=') && _w.KindAt(p - 1) == Tk.Var && (_w.IsWord(p - 2, "EXEC") || _w.IsWord(p - 2, "EXECUTE"))) return Ctx.Procedure;
            if (kind == Tk.Punct && !_w.IsPunct(p, ')') && !_w.IsPunct(p, '(') && !_w.IsPunct(p, ','))
                return Ctx.Expression;
            if (_w.IsPunct(p, '(')) return OpenParen(p);
            if (CreateTableColumn(p) is { } createCtx) return createCtx;
            return ClauseScan(p, comma: _w.IsPunct(p, ','), out enclosed);
        }

        private bool DeclaresVariables(int p)
        {
            for (var i = p; i >= _stmtFrom; i--)
            {
                if (_w.IsWord(i, "DECLARE")) return true;
                if (_w.Upper(i) is "SELECT" or "SET" or "WHERE") return false;
            }
            return false;
        }

        // CREATE TABLE t (a int, b |: the word after a column's name is its type; after the comma or the parenthesis, a new name.
        private Ctx? CreateTableColumn(int p)
        {
            if (!(_w.IsWord(_stmtFrom, "CREATE") && _w.IsWord(_stmtFrom + 1, "TABLE"))) return null;
            if (_w.IsPunct(p, ',') || _w.IsPunct(p, '(')) return p > _stmtFrom + 3 ? Ctx.None : null;
            if (_w.IsName(p) && p - 1 > _stmtFrom + 2 && (_w.IsPunct(p - 1, ',') || _w.IsPunct(p - 1, '('))) return Ctx.Types;
            return null;
        }

        private Ctx AfterAs(int p, out bool enclosed)
        {
            enclosed = false;
            var scan = p - 1 >= _stmtFrom ? ClauseScan(p - 1, comma: false, out enclosed) : Ctx.Start;
            // CAST(x AS |: a type. A select-list or table alias is a name of the user's own. After CREATE VIEW v AS: a query.
            if (enclosed) return Ctx.Types;
            return scan switch
            {
                Ctx.Expression or Ctx.AfterTable or Ctx.Table => Ctx.None,
                _ => Ctx.Keywords,
            };
        }

        private Ctx OpenParen(int open)
        {
            if (_scope.IntoColumns is { } cols && cols.From == open + 1) return Ctx.InsertColumns;
            if (open - 1 >= _stmtFrom)
            {
                var prev = _w.Upper(open - 1);
                if (prev is "FROM" or "JOIN" or "USING" or "APPLY") return Ctx.Start;
                if (prev == "WITH") return Ctx.Hints;
                if (_w.IsName(open - 1) && open - 2 >= _stmtFrom && _w.IsWord(open - 2, "INTO") && _w.IsWord(_stmtFrom, "INSERT")) return Ctx.InsertColumns;
            }
            return Ctx.Expression;
        }

        // The nearest word that begins a clause, looking back across balanced parentheses.
        private Ctx ClauseScan(int from, bool comma, out bool enclosed)
        {
            enclosed = false;
            var depth = 0;
            for (var j = from; j >= _stmtFrom; j--)
            {
                if (_w.IsPunct(j, ')')) { depth++; continue; }
                if (_w.IsPunct(j, '('))
                {
                    if (depth > 0) { depth--; continue; }
                    enclosed = true;
                    return OpenParen(j);
                }
                if (depth > 0 || _w[j].Kind != Tk.Word) continue;
                switch (_w.Upper(j))
                {
                    case "FROM" or "JOIN" or "USING" or "APPLY":
                        if (comma && _w.Upper(j) == "FROM") return Ctx.Table;
                        return Ctx.AfterTable;
                    case "SELECT" or "WHERE" or "HAVING" or "ON" or "WHEN" or "BY" or "VALUES" or "OUTPUT" or "SET" or "IF" or "WHILE"
                        or "RETURN" or "PRINT" or "CASE" or "THEN" or "ELSE" or "TOP" or "DISTINCT":
                        return Ctx.Expression;
                    case "INTO" or "UPDATE":
                        return Ctx.AfterTable;
                    case "EXEC" or "EXECUTE":
                        return Ctx.Parameters;
                    case "DECLARE":
                        return Ctx.Types;
                }
            }
            return Ctx.Keywords;
        }

        // ── Qualified names ──────────────────────────────────────────────────

        private IEnumerable<CompletionItem> Qualified(int dot)
        {
            // x.y. : the names before the dot, read backwards. Two dots in a row (db..t) leave the schema out: an empty part.
            var parts = new List<string>();
            var i = dot;
            while (_w.IsPunct(i, '.') && i >= _stmtFrom)
            {
                if (_w.IsName(i - 1) && i - 1 >= _stmtFrom)
                {
                    parts.Insert(0, _w.Name(i - 1));
                    i -= 2;
                }
                else if (_w.IsPunct(i - 1, '.') && i - 1 >= _stmtFrom)
                {
                    parts.Insert(0, "");
                    i -= 1;
                }
                else break;
            }
            if (parts.Count == 0 || parts[0].Length == 0 || parts.Count > 4) return [];
            // What the chain stands in the place of tells which kind of object is wanted after it.
            var around = Decide(i, "", out _);

            var tableLike = around is Ctx.Table;
            var objects = around is Ctx.Table or Ctx.Procedure;
            switch (parts.Count)
            {
                case 1:
                    {
                        var q = parts[0];
                        if (!tableLike && around != Ctx.Procedure && ColumnsOfSource(q) is { } viaSource) return viaSource;
                        // OUTPUT inserted.x, deleted.x
                        if (IsChangedRows(q) && TargetColumns(dot) is { } target) return Columns(target, null);
                        if (_schema.HasSchema(q)) return InSchema(_schema, q, around);
                        // A name that is no schema here may be a database (its schemas) or a linked server (its databases).
                        if (objects && _remote.IsDatabase(q)) return InDatabase(q, s => SchemaItems(SchemasWith(s, around)));
                        if (tableLike && _remote.IsLinked(q)) return CatalogsOf(q);
                        if (around == Ctx.Table && SourceNamed(q) is { } cte) return Columns(cte.Columns, null);
                        if (_schema.FindObject(null, q) is { } bare) return Columns(bare.Columns, null);
                        return [];
                    }
                case 2:
                    {
                        var (first, second) = (parts[0], parts[1]);
                        if (_schema.FindObject(first, second) is { } obj) return Columns(obj.Columns, null);
                        if (objects && _remote.IsLinked(first)) return SchemasOfLinked(first, second);
                        // db.schema. and db.. (the schema left out, which is dbo for most)
                        if (objects && _remote.IsDatabase(first)) return InDatabase(first, s => InSchema(s, second.Length == 0 ? SchemaSnapshot.DefaultSchema : second, around));
                        if (_schema.HasSchema(second)) return InSchema(_schema, second, around);
                        return [];
                    }
                case 3:
                    {
                        var (first, second, third) = (parts[0], parts[1], parts[2]);
                        // linked.db.schema. : what is in the schema, over there
                        if (_remote.IsLinked(first)) return objects ? TablesOfLinked(first, second, third) : [];
                        // db.schema.table. : its columns, wherever the database is
                        if (_remote.IsDatabase(first))
                            return InDatabase(first, s => s.FindObject(second.Length == 0 ? null : second, third) is { } t ? Columns(t.Columns, null) : []);
                        return LocalColumns(second, third, around);
                    }
                default:
                    {
                        // linked.db.schema.table. : its columns, over there
                        if (_remote.IsLinked(parts[0])) return ColumnsOfLinked(parts[0], parts[1], parts[2], parts[3]);
                        return LocalColumns(parts[2], parts[3], around);
                    }
            }
        }

        // The old reading of a name with more parts than it was ever looked into: by its last two, in the connected database.
        private IEnumerable<CompletionItem> LocalColumns(string owner, string table, Ctx around)
        {
            if (_schema.FindObject(owner, table) is { } obj) return Columns(obj.Columns, null);
            if (_schema.HasSchema(table)) return InSchema(_schema, table, around);
            return [];
        }

        // ── Other databases and linked servers ───────────────────────────────

        private static CompletionItem LoadingRow() => new("loading…", CompletionKind.Status, "") { Rank = 9 };

        private static CompletionItem ErrorRow(string? error)
        {
            var line = (error ?? "").Split('\n', 2)[0].Trim();
            return new CompletionItem(line.Length == 0 ? "could not read" : "could not read: " + line, CompletionKind.Status, "") { Rank = 9 };
        }

        // What to show for an answer that is not here: that it is coming, or why it will not.
        private static IEnumerable<CompletionItem> NotReady(RemoteStatus status, string? error) =>
            [status == RemoteStatus.Failed ? ErrorRow(error) : LoadingRow()];

        // `from` over the names of database <db>: the connected one is already here, any other is read once when it is first wanted.
        private IEnumerable<CompletionItem> InDatabase(string db, Func<SchemaSnapshot, IEnumerable<CompletionItem>> from)
        {
            if (_remote.IsCurrent(db)) return from(_schema);
            var answer = _remote.Database(db);
            return answer.Status == RemoteStatus.Ready ? from(answer.Value!) : NotReady(answer.Status, answer.Error);
        }

        private IEnumerable<CompletionItem> CatalogsOf(string linked)
        {
            var answer = _remote.Catalogs(linked);
            if (answer.Status != RemoteStatus.Ready) return NotReady(answer.Status, answer.Error);
            return answer.Value!.Select(d => new CompletionItem(d, CompletionKind.Database, Quote(d) + ".", "database") { Rank = 0 });
        }

        private IEnumerable<CompletionItem> SchemasOfLinked(string linked, string catalog)
        {
            var answer = _remote.Tables(linked, catalog);
            if (answer.Status != RemoteStatus.Ready) return NotReady(answer.Status, answer.Error);
            return SchemaItems(answer.Value!.Select(t => t.Schema).Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase));
        }

        private IEnumerable<CompletionItem> TablesOfLinked(string linked, string catalog, string schema)
        {
            var answer = _remote.Tables(linked, catalog);
            if (answer.Status != RemoteStatus.Ready) return NotReady(answer.Status, answer.Error);
            var want = schema.Length == 0 ? SchemaSnapshot.DefaultSchema : schema;
            return Objects(answer.Value!.Where(t => string.Equals(t.Schema, want, StringComparison.OrdinalIgnoreCase))
                .Select(t => new SchemaObject(t.Schema, t.Name, t.Kind, [])), qualify: false);
        }

        private IEnumerable<CompletionItem> ColumnsOfLinked(string linked, string catalog, string schema, string table)
        {
            var answer = _remote.Columns(linked, catalog, schema.Length == 0 ? SchemaSnapshot.DefaultSchema : schema, table);
            return answer.Status == RemoteStatus.Ready ? Columns(answer.Value!, null) : NotReady(answer.Status, answer.Error);
        }

        private Source? SourceNamed(string qualifier)
        {
            for (var s = _scope; s is not null; s = s.Parent)
            {
                if (s.Ctes.TryGetValue(qualifier, out var cte)) return cte;
                // UPDATE d ... FROM t d names d twice; the one that has columns is the one meant.
                var named = s.Sources.Where(x => string.Equals(x.Qualifier, qualifier, StringComparison.OrdinalIgnoreCase)).ToList();
                if (named.Count > 0) return named.FirstOrDefault(x => x.Columns.Count > 0) ?? named[0];
            }
            return null;
        }

        private IEnumerable<CompletionItem>? ColumnsOfSource(string qualifier)
        {
            var source = SourceNamed(qualifier);
            if (source is null) return null;
            if (source.Status != RemoteStatus.Ready) return NotReady(source.Status, source.Error);
            // A table named without a schema whose columns are unknown here may still be in the snapshot.
            var columns = source.Columns.Count > 0 || source.Table is not null || source.Remote ? source.Columns : (_schema.FindObject(null, qualifier)?.Columns ?? []);
            return Columns(columns, null);
        }

        private IEnumerable<CompletionItem> Columns(IReadOnlyList<SchemaColumn> columns, string? qualifier) =>
            columns.Select(c => new CompletionItem(c.Name, CompletionKind.Column, Quote(c.Name), c.Type.Length == 0 ? qualifier : qualifier is null ? c.Type : qualifier + " · " + c.Type) { Rank = 0 });

        private IEnumerable<CompletionItem> InSchema(SchemaSnapshot snapshot, string schema, Ctx around)
        {
            var objects = snapshot.Objects.Where(o => string.Equals(o.Schema, schema, StringComparison.OrdinalIgnoreCase));
            var routines = snapshot.Routines.Where(r => string.Equals(r.Schema, schema, StringComparison.OrdinalIgnoreCase));
            return around switch
            {
                Ctx.Table => Objects(objects, qualify: false).Concat(Routines(routines.Where(r => r.Kind == RoutineKind.TableFunction), qualify: false)),
                Ctx.Procedure => Routines(routines.Where(r => r.Kind == RoutineKind.Procedure), qualify: false),
                Ctx.Expression => Routines(routines.Where(r => r.Kind == RoutineKind.ScalarFunction), qualify: false),
                _ => Objects(objects, qualify: false).Concat(Routines(routines, qualify: false)),
            };
        }

        // ── Lists ────────────────────────────────────────────────────────────

        private string Quote(string name) => SqlKeywords.Written(name, _bracketed);

        private IEnumerable<CompletionItem> Objects(IEnumerable<SchemaObject> objects, bool qualify)
        {
            foreach (var o in objects)
            {
                var show = _tableKinds switch
                {
                    TableKinds.Tables => o.Kind == SchemaObjectKind.Table,
                    TableKinds.Views => o.Kind == SchemaObjectKind.View,
                    _ => true,
                };
                if (!show) continue;
                var text = qualify ? Quote(o.Schema) + "." + Quote(o.Name) : Quote(o.Name);
                var kind = o.Kind == SchemaObjectKind.Table ? CompletionKind.Table : CompletionKind.View;
                yield return new CompletionItem(o.Name, kind, text, qualify ? $"{o.Schema} · {(o.Kind == SchemaObjectKind.Table ? "table" : "view")}" : o.Kind == SchemaObjectKind.Table ? "table" : "view") { Rank = 1 };
            }
        }

        private IEnumerable<CompletionItem> Routines(IEnumerable<SchemaRoutine> routines, bool qualify)
        {
            foreach (var r in routines)
            {
                var text = qualify ? Quote(r.Schema) + "." + Quote(r.Name) : Quote(r.Name);
                var what = r.Kind switch { RoutineKind.Procedure => "procedure", RoutineKind.ScalarFunction => "function", _ => "table function" };
                var kind = r.Kind == RoutineKind.Procedure ? CompletionKind.Procedure : CompletionKind.Function;
                yield return new CompletionItem(r.Name, kind, text, qualify ? $"{r.Schema} · {what}" : what) { Rank = r.Kind == RoutineKind.Procedure ? 1 : 2 };
            }
        }

        private IEnumerable<CompletionItem> SchemaItems(IEnumerable<string> schemas) =>
            schemas.Select(s => new CompletionItem(s, CompletionKind.Schema, Quote(s) + ".", "schema") { Rank = 0 });

        private IEnumerable<CompletionItem> TableItems()
        {
            foreach (var s in SchemaItems(SchemasWith(_schema, Ctx.Table)))
                yield return s;
            foreach (var o in Objects(_schema.Objects, qualify: true)) yield return o;
            if (_tableKinds == TableKinds.All)
            {
                foreach (var r in Routines(_schema.Routines.Where(r => r.Kind == RoutineKind.TableFunction), qualify: true)) yield return r;
            }
            // What the statement and script define for themselves come before the catalog's.
            for (var s = _scope; s is not null; s = s.Parent)
            {
                foreach (var (name, cte) in s.Ctes) yield return new CompletionItem(name, CompletionKind.Table, Quote(name), "CTE") { Rank = 0 };
            }
            foreach (var name in Temps().Keys.Where(n => n.StartsWith('#')))
                yield return new CompletionItem(name, CompletionKind.Table, name, "temp table") { Rank = 0 };
            // db.schema.table and linked.db.schema.table start with these.
            foreach (var d in DatabaseItems()) yield return d;
            foreach (var l in _schema.LinkedServers.Where(l => !_schema.HasDatabase(l)))
                yield return new CompletionItem(l, CompletionKind.LinkedServer, Quote(l) + ".", "linked server") { Rank = 0 };
        }

        private IEnumerable<CompletionItem> DatabaseItems() =>
            _schema.Databases.Select(d => new CompletionItem(d, CompletionKind.Database, Quote(d) + ".", "database") { Rank = 0 });

        // The schemas of <snapshot> that hold what a table (or a procedure) is wanted: the ones worth offering after FROM (or EXEC).
        private static IEnumerable<string> SchemasWith(SchemaSnapshot snapshot, Ctx around) => around == Ctx.Procedure
            ? snapshot.Schemas.Where(s => snapshot.Routines.Any(r => r.Kind == RoutineKind.Procedure && string.Equals(r.Schema, s, StringComparison.OrdinalIgnoreCase)))
            : snapshot.Schemas.Where(s => snapshot.Objects.Any(o => string.Equals(o.Schema, s, StringComparison.OrdinalIgnoreCase)) || snapshot.Routines.Any(r => r.Kind == RoutineKind.TableFunction && string.Equals(r.Schema, s, StringComparison.OrdinalIgnoreCase)));

        private IEnumerable<CompletionItem> ProcedureItems()
        {
            foreach (var s in SchemaItems(SchemasWith(_schema, Ctx.Procedure)))
                yield return s;
            foreach (var r in Routines(_schema.Routines.Where(r => r.Kind == RoutineKind.Procedure), qualify: true)) yield return r;
            foreach (var d in DatabaseItems()) yield return d;
        }

        private IEnumerable<CompletionItem> InsertColumnItems()
        {
            var parts = _scope.IntoTarget;
            if (parts is null) return [];
            if (parts.Count >= 3 && _builder.ResolveFar(parts) is { } far)
                return far.Status == RemoteStatus.Ready ? Columns(far.Columns, null) : NotReady(far.Status, far.Error);
            var found = _schema.FindObject(parts.Count >= 2 ? parts[^2] : null, parts[^1])?.Columns
                ?? (Temps().TryGetValue(parts[^1], out var t) ? t : []);
            return Columns(found, null);
        }

        private IEnumerable<CompletionItem> ExpressionItems()
        {
            var chain = new List<Source>();
            for (var s = _scope; s is not null; s = s.Parent) chain.AddRange(s.Sources);

            // A column that two sources have needs its qualifier to mean anything, so it is inserted with one.
            var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var source in chain)
            {
                foreach (var c in source.Columns) seen[c.Name] = seen.GetValueOrDefault(c.Name) + 1;
            }
            var many = chain.Count(s => s.Columns.Count > 0) > 1;
            foreach (var source in chain)
            {
                foreach (var c in source.Columns)
                {
                    var qualified = seen[c.Name] > 1 && source.Qualifier is not null;
                    var text = qualified ? Quote(source.Qualifier!) + "." + Quote(c.Name) : Quote(c.Name);
                    var detail = many && source.Qualifier is not null ? (c.Type.Length > 0 ? source.Qualifier + " · " + c.Type : source.Qualifier) : c.Type.Length > 0 ? c.Type : null;
                    yield return new CompletionItem(c.Name, CompletionKind.Column, text, detail) { Rank = 0 };
                }
            }
            foreach (var made in NamesToOrderBy().Where(c => !seen.ContainsKey(c.Name)))
                yield return new CompletionItem(made.Name, CompletionKind.Column, Quote(made.Name), "in the select list") { Rank = 0 };
            if (InOutput())
            {
                foreach (var rows in new[] { "inserted", "deleted" }) yield return new CompletionItem(rows, CompletionKind.Alias, rows, "rows of the statement") { Rank = 0 };
            }
            foreach (var source in chain.Where(s => s.Qualifier is not null))
                yield return new CompletionItem(source.Qualifier!, CompletionKind.Alias, Quote(source.Qualifier!), source.Display) { Rank = 1 };

            // A table from another database or server whose columns have not come yet.
            foreach (var source in chain.Where(s => s.Status != RemoteStatus.Ready))
                foreach (var row in NotReady(source.Status, source.Error)) yield return row;

            foreach (var f in SqlKeywords.FunctionWords(_case)) yield return f;
            foreach (var r in Routines(_schema.Routines.Where(r => r.Kind == RoutineKind.ScalarFunction), qualify: true)) yield return r;
            foreach (var s in SchemaItems(_schema.Schemas.Where(s => _schema.Routines.Any(r => r.Kind == RoutineKind.ScalarFunction && string.Equals(r.Schema, s, StringComparison.OrdinalIgnoreCase))))) yield return s with { Rank = 4 };
            foreach (var k in SqlKeywords.ExpressionWords(_case)) yield return k;
        }

        // The nearest word that begins a clause of the query the cursor is in, not looking into or out of parentheses; -1 for none.
        private int ClauseBefore(params ReadOnlySpan<string> words)
        {
            var depth = 0;
            for (var j = _w.LastEndingBy(_wordStart); j >= _stmtFrom; j--)
            {
                if (_w.IsPunct(j, ')')) depth++;
                else if (_w.IsPunct(j, '(') && --depth < 0) return -1;
                if (depth > 0 || _w.KindAt(j) != Tk.Word) continue;
                foreach (var word in words) if (_w.IsWord(j, word)) return j;
            }
            return -1;
        }

        // ORDER BY can use the names the select list makes up; of a UNION, those of its first query.
        private IReadOnlyList<SchemaColumn> NamesToOrderBy()
        {
            var by = ClauseBefore("BY", "SELECT", "FROM", "WHERE", "HAVING", "OUTPUT");
            if (by < 0 || !_w.IsWord(by, "BY") || !_w.IsWord(by - 1, "ORDER")) return [];
            // OVER (ORDER BY …) and WITHIN GROUP (ORDER BY …) are worked out before the select list has names.
            if (ClauseEnclosed(by)) return [];
            return _builder.OutputColumns(_scope.Parent?.First ?? _scope);
        }

        // Whether token <at> is in parentheses that opened inside its own query: OVER (PARTITION BY a ORDER BY b).
        private bool ClauseEnclosed(int at)
        {
            var depth = 0;
            for (var j = at; j >= _scope.Body; j--)
            {
                if (_w.IsPunct(j, ')')) depth++;
                else if (_w.IsPunct(j, '(') && --depth < 0) return true;
            }
            return false;
        }

        private bool InOutput()
        {
            var at = ClauseBefore("OUTPUT", "SELECT", "FROM", "WHERE", "SET", "VALUES", "INTO", "ON", "EXEC", "EXECUTE");
            return at >= 0 && _w.IsWord(at, "OUTPUT");
        }

        private static bool IsChangedRows(string name) =>
            name.Equals("inserted", StringComparison.OrdinalIgnoreCase) || name.Equals("deleted", StringComparison.OrdinalIgnoreCase);

        // The columns of the table the INSERT, UPDATE, DELETE or MERGE around token <at> writes to, or null when it is none.
        private IReadOnlyList<SchemaColumn>? TargetColumns(int at)
        {
            for (var j = at; j >= _stmtFrom; j--)
            {
                // WHEN MATCHED THEN UPDATE is MERGE's.
                if (_w.Upper(j) is not ("INSERT" or "UPDATE" or "DELETE" or "MERGE") || _w.IsWord(j - 1, "THEN")) continue;
                var k = j + 1;
                if (_w.IsWord(k, "TOP")) k = _w.IsPunct(k + 1, '(') ? _w.MatchClose(k + 1, _w.Count) + 1 : k + 2;
                if (_w.IsWord(k, "INTO") || _w.IsWord(k, "FROM")) k++;
                var parts = new List<string>();
                while (_w.IsName(k) || _w.KindAt(k) == Tk.Var)
                {
                    parts.Add(_w.Name(k++));
                    if (!_w.IsPunct(k, '.')) break;
                    k++;
                }
                if (parts.Count == 0) return null;
                // UPDATE o … FROM dbo.Orders o
                if (parts.Count == 1 && SourceNamed(parts[0]) is { Columns.Count: > 0 } aliased) return aliased.Columns;
                return _builder.ColumnsOf(parts, _scope);
            }
            return null;
        }

        // EXEC proc @a = 1, @|: what the procedure takes, less what has been given.
        private IEnumerable<CompletionItem> ParameterItems()
        {
            var exec = -1;
            for (var i = _stmtFrom; i < _stmtTo && i <= _w.LastEndingBy(_wordStart); i++)
            {
                if (_w.IsWord(i, "EXEC") || _w.IsWord(i, "EXECUTE")) { exec = i; break; }
            }
            if (exec < 0) return [];
            var i2 = exec + 1;
            if (_w.KindAt(i2) == Tk.Var && _w.IsPunct(i2 + 1, '=')) i2 += 2;
            var parts = new List<string>();
            while (_w.IsName(i2))
            {
                parts.Add(_w.Name(i2++));
                if (_w.IsPunct(i2, '.')) i2++;
                else break;
            }
            if (parts.Count == 0) return [];
            var routine = _schema.FindRoutine(parts.Count >= 2 ? parts[^2] : null, parts[^1]);
            if (routine is null) return [];

            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var last = _w.LastEndingBy(_wordStart);
            for (var i = i2; i <= last; i++)
            {
                if (_w.KindAt(i) == Tk.Var) used.Add(_w.Span(i).ToString());
            }
            return routine.Parameters.Where(p => !used.Contains(p.Name)).Select(p =>
                new CompletionItem(p.Name, CompletionKind.Procedure, p.Name + " = ", p.Output ? p.Type + " output" : p.Type) { Rank = 0 });
        }

        // ── Variables ────────────────────────────────────────────────────────

        // The variables declared before the word being typed that can stand there. In a list of other things they come after
        // the columns and aliases that match as well.
        private IEnumerable<CompletionItem> VariableItems(Ctx ctx, int p, bool system)
        {
            // Names of the user's own, types and hints.
            if (ctx is Ctx.None or Ctx.Types or Ctx.Hints or Ctx.InsertColumns) return [];
            var declared = VariableFinder.Find(_text, _probe.BatchStart, _wordStart, out var naming);
            if (naming) return [];
            // FETCH NEXT FROM @cursor INTO @name: not a table, whatever FROM and INTO say.
            var tables = ctx == Ctx.Table && !Fetches(p);
            if (system) return tables ? [] : SqlKeywords.SystemVariables();
            return declared
                .Where(v => tables ? v.IsTable : ctx != Ctx.Expression || !v.IsTable)
                .Select((v, i) => new CompletionItem(v.Name, CompletionKind.Variable, v.Name, v.IsTable ? "table variable" : v.Type.Length == 0 ? null : v.Type) { Rank = 1, Order = i });
        }

        private bool Fetches(int p)
        {
            for (var i = p; i >= 0 && i > p - 8; i--)
            {
                if (_w.IsWord(i, "FETCH")) return true;
                if (_w.Upper(i) is "SELECT" or "INSERT" or "UPDATE" or "DELETE" or "MERGE" || _w.IsPunct(i, ';')) return false;
            }
            return false;
        }

        // ── Temp tables and table variables ──────────────────────────────────

        private IReadOnlyList<SchemaColumn>? TempColumns(string name) => Temps().TryGetValue(name, out var c) ? c : null;

        // Found by lexing the script before the cursor (a temp table outlives its batch), which only happens when one is in play.
        private Dictionary<string, IReadOnlyList<SchemaColumn>> Temps()
        {
            if (_temps is not null) return _temps;
            _temps = new(StringComparer.OrdinalIgnoreCase);
            var from = Math.Max(0, _probe.WindowStart - 60_000);
            var to = _probe.WindowEnd;
            if (!_text.AsSpan(from, to - from).Contains('#') && !_text.AsSpan(from, to - from).Contains("TABLE", StringComparison.OrdinalIgnoreCase)) return _temps;
            var region = SqlWindow.Lex(_text, from, to, _probe.BracketStart, _cursor);
            TempTableFinder.Find(region, _schema, _temps);
            return _temps;
        }
    }
}
