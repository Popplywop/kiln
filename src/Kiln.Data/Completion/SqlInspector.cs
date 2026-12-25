using System.Globalization;
using System.Text;

namespace Kiln.Data.Completion;

/// <summary>The result of <see cref="SqlInspector.Signature"/>: the help, or nothing and what it waits for.</summary>
/// <param name="Help">The parameter list to show, or null when the cursor is not in a call of a routine that is known.</param>
public sealed record SignatureResult(SignatureHelp? Help)
{
    /// <summary>Answers from other databases that were not there and nobody has asked for yet.</summary>
    public IReadOnlyList<RemoteKey> Requests { get; init; } = [];

    /// <summary>Every answer it waits for.</summary>
    public IReadOnlyList<RemoteKey> Needs { get; init; } = [];
}

/// <summary>
/// What an editor can say about a position in a T-SQL script, as pure functions of the script, the cursor and what is known of the
/// database: which object the name under the cursor is (go to definition, hover), what a <c>*</c> in a select list stands for, and
/// which procedure or function is being called with which parameter next. All of it reads the script the way
/// <see cref="SqlCompleter"/> does (see <see cref="SqlContext"/>), so an alias, a CTE or a name with a database in front means here
/// what it means in a completion list.
/// </summary>
public static class SqlInspector
{
    // ── Which name ───────────────────────────────────────────────────────────

    /// <summary>
    /// The thing the name at <paramref name="cursor"/> stands for. A column reached through an alias is the column; an alias is its table;
    /// <c>db.schema.proc</c> is looked for in <c>db</c>; a name that is none of those is <see cref="TargetKind.Object"/>, left for the server to say.
    /// </summary>
    public static TargetResult Resolve(string script, int cursor, SchemaSnapshot? schema, AssistOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(script);
        var ctx = SqlContext.Create(script, cursor, schema ?? SchemaSnapshot.Empty, options?.Remote);
        var token = ctx.TokenAt(ctx.Cursor);
        var answer = new Resolver(ctx).At(token);
        return answer with { Requests = ctx.Remote.Requests, Needs = ctx.Remote.Needs };
    }

    private sealed class Resolver(SqlContext ctx)
    {
        private readonly SchemaSnapshot _schema = ctx.Schema;
        private readonly RemoteAccess _remote = ctx.Remote;
        private SqlWindow W => ctx.W;

        private enum Intent { Any, Routine }

        public TargetResult At(int token)
        {
            if (ChainOf(token) is not { } chain) return new TargetResult(null, "No name under the cursor.");
            ctx.Select(chain.First);
            var scope = ctx.ScopeAt(chain.First);
            var intent = IntentOf(chain);

            var upTo = chain.Parts.Take(chain.At + 1).ToList();
            var near = Parts(upTo, scope, intent, chain);
            if (chain.At == chain.Parts.Count - 1) return near;
            // The cursor is on an early part (the schema of schema.table): the name it is part of is what is meant, unless the part alone is already something.
            if (near.Target is { Kind: not TargetKind.Object }) return near;
            var whole = Parts(chain.Parts, scope, intent, chain);
            return whole.Target is not null || whole.Status != RemoteStatus.Ready ? whole : near;
        }

        private NameChain? ChainOf(int token)
        {
            var chain = ctx.ChainAt(token);
            if (chain is not null) return chain;
            // On the dot of x.y: the name it joins.
            if (token >= 0 && W.IsPunct(token, '.') && W.IsName(token + 1)) return ctx.ChainAt(token + 1);
            if (token >= 0 && W.IsPunct(token, '.') && W.IsName(token - 1)) return ctx.ChainAt(token - 1);
            return null;
        }

        private Intent IntentOf(NameChain chain)
        {
            if (W.IsPunct(chain.Last + 1, '(')) return Intent.Routine;
            var before = chain.First - 1;
            // EXEC @result = name
            if (W.IsPunct(before, '=') && W.KindAt(before - 1) == Tk.Var) before -= 2;
            return W.IsWord(before, "EXEC") || W.IsWord(before, "EXECUTE") ? Intent.Routine : Intent.Any;
        }

        private static TargetResult Found(NameTarget t) => new(t);

        private static TargetResult Pending(RemoteStatus status, string? error) =>
            new(null, status == RemoteStatus.Failed ? "Could not read it: " + (error ?? "").Split('\n', 2)[0].Trim() : "Reading…") { Status = status, Error = error };

        private static TargetResult Nothing(string text) => new(null, $"Nothing known about {text}.");

        private TargetResult Parts(List<string> parts, Scope scope, Intent intent, NameChain chain)
        {
            var text = string.Join('.', parts);
            // A keyword is not a name, whatever it would look up to.
            if (parts.Count == 1 && W[chain.First].Kind == Tk.Word && SqlKeywords.Reserved.Contains(parts[0]) && intent == Intent.Any) return new TargetResult(null, $"{parts[0].ToUpperInvariant()} is a keyword.");

            switch (parts.Count)
            {
                case 1:
                    {
                        if (intent == Intent.Any)
                        {
                            if (SourceNamed(scope, parts[0]) is { } src) return FromSource(src, text);
                            if (ColumnNamed(scope, parts[0]) is { } hit) return hit;
                        }
                        return InSnapshot(_schema, null, null, parts[0], intent, text) ?? Unknown(null, null, parts[0], text);
                    }
                case 2:
                    {
                        var (a, b) = (parts[0], parts[1]);
                        if (intent == Intent.Any && SourceNamed(scope, a) is { } owner)
                        {
                            if (owner.Status != RemoteStatus.Ready) return Pending(owner.Status, owner.Error);
                            if (owner.Columns.FirstOrDefault(c => Same(c.Name, b)) is { } col) return Found(ColumnOf(owner, col));
                        }
                        return InSnapshot(_schema, null, a, b, intent, text) ?? Unknown(null, a, b, text);
                    }
                case 3:
                    {
                        var (a, b, c) = (parts[0], parts[1], parts[2]);
                        if (_remote.IsDatabase(a))
                        {
                            var schema = b.Length == 0 ? null : b;
                            return InDatabase(a, snap => InSnapshot(snap, a, schema, c, intent, text) ?? Unknown(a, schema, c, text));
                        }
                        // schema.table.column
                        if (intent == Intent.Any && _schema.FindObject(a, b) is { } table && table.Columns.FirstOrDefault(x => Same(x.Name, c)) is { } column)
                            return Found(ColumnOf(table, column, null));
                        return Nothing(text);
                    }
                case 4:
                    {
                        var (a, b, c, d) = (parts[0], parts[1], parts[2], parts[3]);
                        if (_remote.IsLinked(a))
                        {
                            var answer = _remote.Columns(a, b, c.Length == 0 ? SchemaSnapshot.DefaultSchema : c, d);
                            if (answer.Status != RemoteStatus.Ready) return Pending(answer.Status, answer.Error);
                            return Found(new NameTarget(TargetKind.Linked, text) { Linked = a, Database = b, Schema = c, Name = d, Columns = answer.Value! });
                        }
                        if (intent == Intent.Any && _remote.IsDatabase(a))
                        {
                            return InDatabase(a, snap => snap.FindObject(b.Length == 0 ? null : b, c) is { } table && table.Columns.FirstOrDefault(x => Same(x.Name, d)) is { } column
                                ? Found(ColumnOf(table, column, a)) : Nothing(text));
                        }
                        return Nothing(text);
                    }
            }
            return Nothing(text);
        }

        private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        // What is in snapshot <snap> called schema.name: a table or view, a routine, in the order the place of the name makes likelier.
        private static TargetResult? InSnapshot(SchemaSnapshot snap, string? database, string? schema, string name, Intent intent, string text)
        {
            var db = database ?? snap.Database;
            var named = database is not null;
            NameTarget? Routine()
            {
                if (snap.FindRoutine(schema, name) is not { } r) return null;
                var kind = r.Kind switch { RoutineKind.Procedure => TargetKind.Procedure, RoutineKind.ScalarFunction => TargetKind.ScalarFunction, _ => TargetKind.TableFunction };
                return new NameTarget(kind, text) { Database = db, Remote = named, Schema = r.Schema, Name = r.Name, Routine = r };
            }
            NameTarget? Table()
            {
                if (snap.FindObject(schema, name) is not { } o) return null;
                return new NameTarget(o.Kind == SchemaObjectKind.Table ? TargetKind.Table : TargetKind.View, text) { Database = db, Remote = named, Schema = o.Schema, Name = o.Name, Object = o };
            }
            var found = intent == Intent.Routine ? Routine() ?? Table() : Table() ?? Routine();
            return found is null ? null : Found(found);
        }

        private static TargetResult Unknown(string? database, string? schema, string name, string text) =>
            Found(new NameTarget(TargetKind.Object, text) { Database = database, Remote = database is not null, Schema = schema, Name = name });

        // `from` over the names of database <db>: the connected one is already here, any other is read once when it is first wanted.
        private TargetResult InDatabase(string db, Func<SchemaSnapshot, TargetResult> from)
        {
            if (_remote.IsCurrent(db)) return from(_schema);
            var answer = _remote.Database(db);
            return answer.Status == RemoteStatus.Ready ? from(answer.Value!) : Pending(answer.Status, answer.Error);
        }

        // ── What the statement reads from ────────────────────────────────────

        private static Source? SourceNamed(Scope scope, string qualifier)
        {
            for (var s = scope; s is not null; s = s.Parent)
            {
                if (s.Ctes.TryGetValue(qualifier, out var cte) && !s.Sources.Any(x => Same(x.Qualifier ?? "", qualifier))) return cte;
                var named = s.Sources.Where(x => Same(x.Qualifier ?? "", qualifier)).ToList();
                if (named.Count > 0) return named.FirstOrDefault(x => x.Columns.Count > 0) ?? named[0];
            }
            return null;
        }

        private TargetResult? ColumnNamed(Scope scope, string name)
        {
            RemoteStatus? waiting = null;
            string? error = null;
            for (var s = scope; s is not null; s = s.Parent)
            {
                foreach (var source in s.Sources)
                {
                    if (source.Status != RemoteStatus.Ready) { waiting ??= source.Status; error ??= source.Error; continue; }
                    if (source.Columns.FirstOrDefault(c => Same(c.Name, name)) is { } col) return Found(ColumnOf(source, col));
                }
            }
            return waiting is { } w ? Pending(w, error) : null;
        }

        private NameTarget ColumnOf(Source source, SchemaColumn column) => new(TargetKind.Column, column.Name)
        {
            Name = column.Name,
            Column = column,
            Object = source.Table,
            Database = source.Database ?? _schema.Database,
            Remote = source.Database is not null,
            Schema = source.Table?.Schema ?? source.Schema,
            Owner = source.Display,
            Alias = source.Qualifier is { } q && source.Table is { } t && !Same(q, t.Name) ? q : null,
        };

        private NameTarget ColumnOf(SchemaObject table, SchemaColumn column, string? database) => new(TargetKind.Column, column.Name)
        {
            Name = column.Name,
            Column = column,
            Object = table,
            Database = database ?? _schema.Database,
            Remote = database is not null,
            Schema = table.Schema,
            Owner = $"{table.Schema}.{table.Name}",
        };

        private TargetResult FromSource(Source src, string text)
        {
            if (src.Status != RemoteStatus.Ready) return Pending(src.Status, src.Error);
            if (src.Table is { } table)
            {
                return Found(new NameTarget(table.Kind == SchemaObjectKind.Table ? TargetKind.Table : TargetKind.View, text)
                {
                    Database = src.Database ?? _schema.Database,
                    Remote = src.Database is not null,
                    Schema = table.Schema,
                    Name = table.Name,
                    Object = table,
                    Alias = src.Qualifier is { } q && !Same(q, table.Name) ? q : null,
                });
            }
            if (src.Linked is { } linked)
            {
                var name = src.Display.Split('.').Last();
                return Found(new NameTarget(TargetKind.Linked, src.Display) { Linked = linked, Database = src.Database, Schema = src.Schema, Name = name, Columns = src.Columns, Alias = src.Qualifier });
            }
            // A table the schema does not have: a function in FROM is a routine, anything else the server may know.
            if (!src.Remote && src.Columns.Count == 0 && src.Display is not ("CTE" or "subquery" or "temp table" or "table variable"))
            {
                var parts = src.Display.Split('.');
                if (InSnapshot(_schema, null, parts.Length > 1 ? parts[^2] : null, parts[^1], Intent.Routine, src.Display) is { Target: { } fn } found && fn.Routine is not null) return found;
                return Unknown(null, parts.Length > 1 ? parts[^2] : null, parts[^1], src.Display);
            }
            return Found(new NameTarget(TargetKind.Alias, text) { Name = src.Qualifier ?? text, Owner = src.Display, MadeAs = src.MadeAs, Columns = src.Columns, Alias = src.Qualifier });
        }
    }

    // ── Hover ────────────────────────────────────────────────────────────────

    /// <summary>
    /// What to show for <paramref name="target"/>: a column's table, type and flags, a table's size, a routine's parameters. A routine's
    /// parameters show their defaults when <paramref name="options"/> can give them; when they have not been read, the answer says where
    /// they could be (<see cref="HoverInfo.WantsDefaults"/>).
    /// </summary>
    public static HoverInfo Hover(NameTarget target, AssistOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        var inv = CultureInfo.InvariantCulture;
        var lines = new List<string>();
        switch (target.Kind)
        {
            case TargetKind.Column:
                {
                    var c = target.Column!;
                    var owner = target.Alias is { } a ? $"{target.Owner} (alias {a})" : target.Owner;
                    lines.Add("of " + owner);
                    if (c.Type.Length > 0) lines.Add(c.Type + (c.Computed ? "" : c.Nullable ? " NULL" : " NOT NULL"));
                    else if (!c.Computed) lines.Add(c.Nullable ? "type from the query" : "NOT NULL");
                    if (c.Computed) lines.Add("computed" + (c.Nullable ? "" : ", NOT NULL"));
                    if (c.Identity) lines.Add("identity");
                    if (c.Default is { } d) lines.Add("default " + d);
                    if (target is { Remote: true, Database: { } db }) lines.Add("in " + db);
                    return new HoverInfo(c.Name, "column", lines);
                }
            case TargetKind.Table or TargetKind.View:
                {
                    var o = target.Object!;
                    var n = o.Columns.Count;
                    lines.Add($"{n.ToString("N0", inv)} column{(n == 1 ? "" : "s")}");
                    if (o.Rows is { } rows) lines.Add($"{rows.ToString("N0", inv)} row{(rows == 1 ? "" : "s")}");
                    if (target.Alias is { } alias) lines.Add("alias " + alias);
                    if (target is { Remote: true, Database: { } db }) lines.Add("in " + db);
                    return new HoverInfo(o.Schema + "." + o.Name, target.Kind == TargetKind.Table ? "table" : "view", lines);
                }
            case TargetKind.Procedure or TargetKind.ScalarFunction or TargetKind.TableFunction:
                {
                    var r = target.Routine!;
                    var reference = new RoutineRef(target.Database, r.Schema, r.Name);
                    var defaults = r.Parameters.Count > 0 ? options?.Defaults?.Invoke(reference) : null;
                    foreach (var p in r.Parameters) lines.Add(ParameterText(p, defaults));
                    if (r.Parameters.Count == 0) lines.Add("no parameters");
                    if (r.Kind == RoutineKind.ScalarFunction) lines.Add("returns " + (r.Returns ?? "a value"));
                    else if (r.Kind == RoutineKind.TableFunction) lines.Add("returns table");
                    if (target is { Remote: true, Database: { } db }) lines.Add("in " + db);
                    var kind = r.Kind switch { RoutineKind.Procedure => "procedure", RoutineKind.ScalarFunction => "scalar function", _ => "table function" };
                    return new HoverInfo(r.Schema + "." + r.Name, kind, lines) { WantsDefaults = r.Parameters.Count > 0 && defaults is null ? reference : null };
                }
            case TargetKind.Alias:
                {
                    // RuleStatus is the CTE; in FROM RuleStatus RS, RS is an alias of it. A subquery has no name but its alias.
                    var itself = target.MadeAs is null || string.Equals(target.MadeAs, target.Name, StringComparison.OrdinalIgnoreCase);
                    if (!itself) lines.Add($"of {target.Owner} {target.MadeAs}");
                    var names = target.Columns.Select(c => c.Name).ToList();
                    lines.Add($"{names.Count.ToString("N0", inv)} column{(names.Count == 1 ? "" : "s")}");
                    if (names.Count > 0) lines.Add(string.Join(", ", names));
                    return new HoverInfo(target.Name, itself ? target.Owner ?? "" : "alias", lines);
                }
            case TargetKind.Linked:
                {
                    lines.Add("on linked server " + target.Linked);
                    lines.Add(target.Columns.Count == 0 ? "no columns read" : $"{target.Columns.Count.ToString("N0", inv)} column{(target.Columns.Count == 1 ? "" : "s")}");
                    return new HoverInfo(target.Text, "linked table", lines);
                }
            default:
                return new HoverInfo(target.Text, "unknown", ["not in the loaded schema", (options?.DefinitionKey?.Invoke() ?? "go to definition") + " asks the server"]);
        }
    }

    /// <summary>One parameter as it is declared: <c>@CheckDate datetime = NULL</c>, <c>@Total int OUTPUT</c>.</summary>
    internal static string ParameterText(SchemaParameter p, IReadOnlyDictionary<string, string>? defaults)
    {
        var text = new StringBuilder(p.Name).Append(' ').Append(p.Type);
        if (defaults is not null && defaults.TryGetValue(p.Name, out var value)) text.Append(" = ").Append(value);
        else if (p.HasDefault) text.Append(" = …");
        if (p.Output) text.Append(" OUTPUT");
        return text.ToString();
    }

    // ── Expanding * ──────────────────────────────────────────────────────────

    /// <summary>
    /// The explicit column list for the <c>*</c> (or <c>alias.*</c>) at <paramref name="cursor"/> in a select list: the columns of what the
    /// <c>SELECT</c> reads from, qualified with the alias or table name when there is more than one source or the star was written with
    /// one, bracketed where a name needs it, each on its own line under the first (the way the formatter lays out a select list), commas
    /// at the end of the line. <c>COUNT(*)</c> and <c>2 * 3</c> are not select-list stars and are left alone.
    /// </summary>
    public static ExpandResult ExpandStar(string script, int cursor, SchemaSnapshot? schema, AssistOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(script);
        var ctx = SqlContext.Create(script, cursor, schema ?? SchemaSnapshot.Empty, options?.Remote);
        var w = ctx.W;
        var token = ctx.TokenAt(ctx.Cursor);
        var no = new ExpandResult(ExpandOutcome.NotAStar, cursor, cursor, "", "The cursor is not on a * in a select list.");
        if (token < 0) return no;

        // The star, and the qualifier written before it: x.*, s.t.*
        var star = -1;
        if (w.IsPunct(token, '*')) star = token;
        else if (w.IsName(token) || w.IsPunct(token, '.'))
        {
            var j = token;
            while (j < w.Count && (w.IsName(j) || w.IsPunct(j, '.'))) j++;
            if (w.IsPunct(j, '*') && w.IsPunct(j - 1, '.')) star = j;
        }
        if (star < 0) return no;
        var first = star;
        while (first >= 2 && w.IsPunct(first - 1, '.') && w.IsName(first - 2)) first -= 2;
        var qualifier = new List<string>();
        for (var k = first; k < star; k += 2) qualifier.Add(w.Name(k));

        ctx.Select(star);
        var scope = ctx.ScopeAt(star);
        if (!InSelectList(ctx, scope, first, star, out var itemFirst)) return no;

        var written = qualifier.Count > 0;
        var span = (Start: w[first].Start, End: w[star].End);
        var sources = scope.Sources.Where(s => !written || Same(s.Qualifier ?? "", qualifier[^1])).ToList();
        ExpandResult Done(ExpandOutcome o, string message) => new(o, span.Start, span.End, "", message) { Requests = ctx.Remote.Requests, Needs = ctx.Remote.Needs };

        if (sources.Count == 0)
            return Done(ExpandOutcome.Unknown, written ? $"Nothing called {string.Join('.', qualifier)} is read from in this query." : "This SELECT reads from no table.");
        var waiting = sources.FirstOrDefault(s => s.Status is RemoteStatus.Missing or RemoteStatus.Loading);
        if (waiting is not null) return Done(ExpandOutcome.Loading, $"Loading the columns of {waiting.Display}…");
        if (sources.FirstOrDefault(s => s.Status == RemoteStatus.Failed) is { } failed)
            return Done(ExpandOutcome.Failed, $"Could not read the columns of {failed.Display}: {(failed.Error ?? "").Split('\n', 2)[0].Trim()}");
        if (sources.FirstOrDefault(s => s.Columns.Count == 0) is { } unknown)
            return Done(ExpandOutcome.Unknown, schema is null ? "The schema has not been read yet." : $"The columns of {(unknown.Qualifier ?? unknown.Display)} are not known (is it in the loaded schema?).")
                with { NeedsSchema = schema is null };

        // One source and a bare star: the names stand for themselves. Otherwise they need whose they are.
        var qualify = written || scope.Sources.Count > 1;
        var names = new List<string>();
        foreach (var s in sources)
        {
            foreach (var c in s.Columns)
            {
                var name = SqlKeywords.Written(c.Name);
                names.Add(qualify && s.Qualifier is { Length: > 0 } q ? SqlKeywords.Written(q) + "." + name : name);
            }
        }

        // Aligned under the first item of the list, trailing commas: ScriptDom's own layout, so formatting the result changes nothing.
        // When the list starts on another line than the star, the star's own indentation is what it lines up with.
        var starLine = LineStart(script, span.Start);
        var column = LineStart(script, w[itemFirst].Start) == starLine ? w[itemFirst].Start - starLine : LeadingWidth(script, starLine);
        var pad = IndentOf(script, starLine, column);
        var text = string.Join(",\n" + pad, names);
        return new ExpandResult(ExpandOutcome.Expanded, span.Start, span.End, text) { Columns = names.Count, Requests = ctx.Remote.Requests, Needs = ctx.Remote.Needs };
    }

    private static int LineStart(string text, int offset) => offset == 0 ? 0 : text.LastIndexOf('\n', offset - 1) + 1;

    private static int LeadingWidth(string text, int lineStart)
    {
        var i = lineStart;
        while (i < text.Length && text[i] is ' ' or '\t') i++;
        return i - lineStart;
    }

    // The text of `column` characters of line `lineStart` with everything but tabs turned into spaces, so it lines up under whatever is in it.
    private static string IndentOf(string text, int lineStart, int column)
    {
        var sb = new StringBuilder(column);
        for (var i = 0; i < column; i++) sb.Append(lineStart + i < text.Length && text[lineStart + i] == '\t' ? '\t' : ' ');
        return sb.ToString();
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    // Whether tokens first..star are a whole item of a SELECT's list (a bare * or q.*), not a product or an argument, and the index of the list's first token.
    private static bool InSelectList(SqlContext ctx, Scope scope, int first, int star, out int itemFirst)
    {
        var w = ctx.W;
        itemFirst = first;
        // Back to the SELECT whose list this is, not through a parenthesis that opened after it or a clause that ends the list.
        var depth = 0;
        var select = -1;
        for (var j = first - 1; j >= scope.From; j--)
        {
            if (w.IsPunct(j, ')')) { depth++; continue; }
            if (w.IsPunct(j, '('))
            {
                if (depth == 0) return false;
                depth--;
                continue;
            }
            if (depth > 0 || w[j].Kind != Tk.Word) continue;
            var word = w.Upper(j);
            if (word == "SELECT") { select = j; break; }
            if (word is "FROM" or "WHERE" or "GROUP" or "HAVING" or "ORDER" or "ON" or "JOIN" or "SET" or "VALUES" or "INTO" or "UNION" or "EXCEPT" or "INTERSECT") return false;
        }
        if (select < 0) return false;

        // The items of the list start after DISTINCT/ALL/TOP; the star has to start one.
        var i = select + 1;
        while (w.IsWord(i, "ALL") || w.IsWord(i, "DISTINCT")) i++;
        if (w.IsWord(i, "TOP"))
        {
            i++;
            i = w.IsPunct(i, '(') ? Math.Min(w.MatchClose(i, scope.To) + 1, scope.To) : i + 1;
            if (w.IsWord(i, "PERCENT")) i++;
            if (w.IsWord(i, "WITH") && w.IsWord(i + 1, "TIES")) i += 2;
        }
        itemFirst = i;
        var itemStart = i;
        var d = 0;
        for (var k = i; k < first; k++)
        {
            if (w.IsPunct(k, '(')) d++;
            else if (w.IsPunct(k, ')')) d--;
            else if (d == 0 && w.IsPunct(k, ',')) itemStart = k + 1;
        }
        if (itemStart != first) return false;
        // What follows the star ends the item.
        var next = star + 1;
        return next >= scope.To || w.IsPunct(next, ',') || w.IsPunct(next, ')') || w.IsPunct(next, ';') || (w[next].Kind == Tk.Word && w.Upper(next) is "FROM" or "INTO" or "UNION" or "EXCEPT" or "INTERSECT" or "WHERE" or "ORDER" or "GROUP" or "HAVING" or "FOR" or "OPTION" or "GO");
    }

    // ── Signature help ───────────────────────────────────────────────────────

    /// <summary>
    /// The parameters of the procedure or function being called at <paramref name="cursor"/>, with the one being typed marked: after
    /// <c>EXEC proc </c> (the commas after the name count the arguments; <c>@name =</c> picks a parameter by name) and inside the
    /// parentheses of <c>schema.fn(</c>. Null when the cursor is not in such a call, the routine is not known, the call is not on the
    /// cursor's line (a new line ends it), or the cursor is still on the name itself.
    /// </summary>
    public static SignatureResult Signature(string script, int cursor, SchemaSnapshot? schema, AssistOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(script);
        cursor = Math.Clamp(cursor, 0, script.Length);
        // Not worth lexing: no parenthesis and no EXEC before the cursor on its line.
        var lineStart = cursor == 0 ? 0 : script.LastIndexOf('\n', cursor - 1) + 1;
        var line = script.AsSpan(lineStart, cursor - lineStart);
        if (!line.Contains('(') && !line.Contains("EXEC", StringComparison.OrdinalIgnoreCase)) return new SignatureResult(null);

        var ctx = SqlContext.Create(script, cursor, schema ?? SchemaSnapshot.Empty, options?.Remote);
        var w = ctx.W;
        var last = w.LastEndingBy(cursor);
        if (last < 0) return new SignatureResult(null);
        ctx.Select(last);

        var found = FromExec(ctx, last, lineStart) ?? FromParenthesis(ctx, last, lineStart);
        if (found is null) return new SignatureResult(null) { Requests = ctx.Remote.Requests, Needs = ctx.Remote.Needs };
        var (chain, argumentsFrom, parenthesized) = found.Value;

        var parts = chain.Parts;
        var text = string.Join('.', parts);
        NameTarget? target = null;
        switch (parts.Count)
        {
            case 1 or 2:
                target = RoutineIn(ctx.Schema, null, parts.Count == 2 ? parts[0] : null, parts[^1], text);
                break;
            case 3 when ctx.Remote.IsDatabase(parts[0]):
                {
                    var db = parts[0];
                    var snap = ctx.Remote.IsCurrent(db) ? ctx.Schema : ctx.Remote.Database(db) is { Status: RemoteStatus.Ready } ready ? ready.Value : null;
                    if (snap is not null) target = RoutineIn(snap, db, parts[1].Length == 0 ? null : parts[1], parts[2], text);
                    break;
                }
        }
        if (target?.Routine is not { } routine)
            return new SignatureResult(null) { Requests = ctx.Remote.Requests, Needs = ctx.Remote.Needs };

        // Which parameter: counted from the commas at the call's own level, or the one named when the argument says `@name =`.
        var active = 0;
        var depth = 0;
        var segmentStart = argumentsFrom;
        for (var i = argumentsFrom; i <= last; i++)
        {
            if (w.IsPunct(i, '(')) depth++;
            else if (w.IsPunct(i, ')')) depth--;
            else if (depth == 0 && w.IsPunct(i, ',')) { active++; segmentStart = i + 1; }
        }
        if (segmentStart <= last && w.KindAt(segmentStart) == Tk.Var && w.IsPunct(segmentStart + 1, '=') && segmentStart + 1 <= last)
        {
            var named = routine.Parameters.ToList().FindIndex(p => Same(p.Name, w.Span(segmentStart).ToString()));
            if (named >= 0) active = named;
        }
        if (active >= routine.Parameters.Count) active = -1;

        var reference = new RoutineRef(target.Database, routine.Schema, routine.Name);
        var defaults = routine.Parameters.Count > 0 ? options?.Defaults?.Invoke(reference) : null;
        var help = new SignatureHelp(routine.Schema + "." + routine.Name, routine.Kind, [.. routine.Parameters.Select(p => ParameterText(p, defaults))], active, routine.Returns, parenthesized)
        {
            CalleeStart = w[chain.First].Start,
            Routine = reference,
        };
        return new SignatureResult(help) { Requests = ctx.Remote.Requests, Needs = ctx.Remote.Needs };
    }

    private static NameTarget? RoutineIn(SchemaSnapshot snap, string? database, string? schema, string name, string text)
    {
        if (snap.FindRoutine(schema, name) is not { } r) return null;
        var kind = r.Kind switch { RoutineKind.Procedure => TargetKind.Procedure, RoutineKind.ScalarFunction => TargetKind.ScalarFunction, _ => TargetKind.TableFunction };
        return new NameTarget(kind, text) { Database = database ?? snap.Database, Schema = r.Schema, Name = r.Name, Routine = r };
    }

    // EXEC [@r =] name args: the name's chain, and the token the arguments start at. The cursor must be past the name, on its line.
    private static (NameChain Chain, int ArgumentsFrom, bool Parenthesized)? FromExec(SqlContext ctx, int last, int lineStart)
    {
        var w = ctx.W;
        var depth = 0;
        for (var i = last; i >= ctx.StmtFrom; i--)
        {
            if (w.IsPunct(i, ')')) { depth++; continue; }
            // An argument still being typed may have an open parenthesis of its own.
            if (w.IsPunct(i, '(')) { if (depth > 0) depth--; continue; }
            if (depth != 0 || !(w.IsWord(i, "EXEC") || w.IsWord(i, "EXECUTE"))) continue;
            var n = i + 1;
            if (w.KindAt(n) == Tk.Var && w.IsPunct(n + 1, '=')) n += 2;
            if (!w.IsName(n) || n > last) return null;
            var chain = ctx.ChainAt(n);
            if (chain is null || chain.Last > last) return null;
            // Still typing the name: its end is the cursor. And the call must not have run onto another line.
            if (w[chain.Last].End >= ctx.Cursor || w[i].Start < lineStart) return null;
            return (chain, chain.Last + 1, false);
        }
        return null;
    }

    // name( args: the innermost enclosing parenthesis that follows the name of a routine, outward from the cursor.
    private static (NameChain Chain, int ArgumentsFrom, bool Parenthesized)? FromParenthesis(SqlContext ctx, int last, int lineStart)
    {
        var w = ctx.W;
        var depth = 0;
        for (var i = last; i >= ctx.StmtFrom; i--)
        {
            if (w.IsPunct(i, ')')) { depth++; continue; }
            if (!w.IsPunct(i, '(')) continue;
            if (depth > 0) { depth--; continue; }
            if (!w.IsName(i - 1)) continue;
            var chain = ctx.ChainAt(i - 1);
            if (chain is null || w[chain.First].Start < lineStart) continue;
            if (chain.Parts.Count == 1 && w[chain.First].Kind == Tk.Word && SqlKeywords.Reserved.Contains(chain.Parts[0])) continue;
            // A call of something the schema has; anything else (IN (, CAST(, a grouping) is skipped and the next one out is tried.
            if (IsRoutine(ctx, chain)) return (chain, i + 1, true);
        }
        return null;
    }

    private static bool IsRoutine(SqlContext ctx, NameChain chain)
    {
        var p = chain.Parts;
        return p.Count switch
        {
            1 => ctx.Schema.FindRoutine(null, p[0]) is not null,
            2 => ctx.Schema.FindRoutine(p[0], p[1]) is not null,
            3 => ctx.Remote.IsDatabase(p[0]),
            _ => false,
        };
    }
}
