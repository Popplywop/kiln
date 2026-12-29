using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Kiln.Data.References;

/// <summary>What is known of a table, view or function when an unqualified column is looked for in it.</summary>
public enum ColumnOwner
{
    /// <summary>It is the one whose column is looked for, by its own name or a synonym.</summary>
    Target,

    /// <summary>Another, which has a column of that name.</summary>
    Has,

    /// <summary>Another, which has none.</summary>
    HasNot,

    /// <summary>Nothing says what its columns are.</summary>
    Unknown,
}

/// <summary>A column as a module's text has it.</summary>
/// <param name="Line">1-based line it is on.</param>
/// <param name="Usage">What is done with it; <see cref="ReferenceUsage.Select"/> for anything that reads it.</param>
/// <param name="Source">Where it was seen: <see cref="ReferenceSource.Possible"/> also when another table there may be the one that has it.</param>
/// <param name="All">It is not named: every column is meant, by <c>*</c> or an <c>INSERT</c> with no columns.</param>
public sealed record ColumnUse(int Line, ReferenceUsage Usage, ReferenceSource Source, bool All)
{
    /// <summary>0-based character of the line it starts at.</summary>
    public int At { get; init; }
}

/// <summary>Says what an object of a script is to the column that is looked for. Any part but the name can be null.</summary>
public delegate ColumnOwner ColumnOwnerLookup(string? server, string? database, string? schema, string name);

// Which table a column belongs to is worked out as the server does it: by the alias in front of it, or from the innermost query
// outwards by which of the tables there has one of that name.
public static partial class ModuleNames
{
    /// <summary>Where <paramref name="text"/> uses the column <paramref name="column"/> of the object <paramref name="owner"/> calls <see cref="ColumnOwner.Target"/>.</summary>
    /// <param name="text">The module's text.</param>
    /// <param name="column">The column's bare name.</param>
    /// <param name="owner">Tells the objects of the database apart.</param>
    /// <param name="quotedIdentifiers">Whether the module was made with <c>QUOTED_IDENTIFIER</c> on.</param>
    public static IReadOnlyList<ColumnUse> FindColumn(string text, string column, ColumnOwnerLookup owner, bool quotedIdentifiers = true)
    {
        ArgumentNullException.ThrowIfNull(text);
        var search = new Search(text, null, quotedIdentifiers, new ColumnLook(column, owner));
        search.Module();
        return [.. search.Columns.OrderBy(f => f.At).Select(f => f.Use).DistinctBy(u => u with { At = 0 })];
    }

    private sealed record ColumnLook(string Name, ColumnOwnerLookup Owner);

    private sealed partial class Search
    {
        public List<(int At, ColumnUse Use)> Columns { get; } = [];

        public void AddColumn(Piece piece, int offset, ReferenceUsage usage, bool all = false, bool doubtful = false)
        {
            var at = piece.At(offset);
            var line = LineOf(at);
            Columns.Add((at, new ColumnUse(line, usage, doubtful ? ReferenceSource.Possible : piece.Source, all) { At = at - _lineStarts[line - 1] }));
        }

        // Words that follow a table's name and are not its alias.
        private static readonly HashSet<string> NotAliases = new(StringComparer.OrdinalIgnoreCase)
        {
            "AS", "OPTION", "FOR", "DEFAULT", "OUTPUT", "WHEN", "PIVOT", "UNPIVOT", "TABLESAMPLE", "GO", "END", "ELSE", "RETURN", "PRINT", "OFFSET",
        };

        // The column among the words of a piece of a statement: which table it belongs to can only be told from the tables in that piece.
        private void ColumnWords(Piece piece, bool reads, ColumnLook look)
        {
            var tokens = Lex(piece.Text);
            if (!reads) { ColumnProse(piece, tokens, look); return; }

            var tables = new List<(string Name, ColumnOwner Owner)>();
            var uses = new List<(int First, int Last, List<string?> Parts, int Start)>();
            var insertColumns = (From: -1, To: -1);
            for (var i = 0; i < tokens.Count; i++)
            {
                if (tokens[i].Kind == Kind.String) { Inner(piece, tokens[i]); continue; }
                if (!tokens[i].IsName || (i > 0 && tokens[i - 1].Is('.'))) continue;
                var (parts, starts, last) = Dotted(tokens, i);
                var (placed, usage) = Place(tokens, i, last);
                if (placed && parts[^1] is { } name)
                {
                    string? Part(int fromEnd) => parts.Count > fromEnd ? parts[^(fromEnd + 1)] : null;
                    var owner = name[0] == '#' ? ColumnOwner.Unknown : look.Owner(Part(3), Part(2), Part(1), name);
                    var next = last + 1 < tokens.Count && tokens[last + 1].Kind == Kind.Word && Same(tokens[last + 1].Text, "AS") ? last + 2 : last + 1;
                    tables.Add((next < tokens.Count && tokens[next].IsName && !(tokens[next].Kind == Kind.Word && (Starters.Contains(tokens[next].Text) || NotAliases.Contains(tokens[next].Text))) ? tokens[next].Text : name, owner));
                    if (usage == ReferenceUsage.Insert && owner == ColumnOwner.Target && last + 1 < tokens.Count && tokens[last + 1].Is('('))
                        insertColumns = (last + 1, tokens.FindIndex(last + 1, t => t.Is(')')) is var close and >= 0 ? close : tokens.Count);
                }
                else if (Same(parts[^1], look.Name) && !(i > 0 && tokens[i - 1].Kind == Kind.Word && Same(tokens[i - 1].Text, "AS"))) uses.Add((i, last, parts, starts[^1]));
                i = last;
            }

            foreach (var (first, _, parts, start) in uses)
            {
                var usage = first > insertColumns.From && first < insertColumns.To ? ReferenceUsage.Insert
                    : first > 0 && tokens[first - 1].Kind == Kind.Word && Same(tokens[first - 1].Text, "SET") ? ReferenceUsage.Update : ReferenceUsage.Select;
                if (parts.Count > 1)
                {
                    var at = tables.FindIndex(t => Same(t.Name, parts[^2]));
                    // What the alias stands for may be in another piece.
                    if (at < 0 || tables[at].Owner == ColumnOwner.Target) AddColumn(piece, start, usage, doubtful: at < 0);
                }
                else if (tables.Count == 0 || tables.Any(t => t.Owner == ColumnOwner.Target))
                    AddColumn(piece, start, usage, doubtful: tables.Count == 0 || tables.Any(t => t.Owner is ColumnOwner.Has or ColumnOwner.Unknown));
            }
            for (var i = 1; i < tokens.Count; i++)
            {
                if (!tokens[i].Is('*')) continue;
                var of = tokens[i - 1].Is('.') && i > 1 ? tokens[i - 2].Text : null;
                if (of is null && !(tokens[i - 1].Kind == Kind.Word && tokens[i - 1].Text.ToUpperInvariant() is "SELECT" or "DISTINCT")) continue;
                if (tables.Any(t => t.Owner == ColumnOwner.Target && (of is null || Same(t.Name, of)))) AddColumn(piece, tokens[i].Start, ReferenceUsage.Select, all: true);
            }
        }

        // A string that is not SQL: only one that is the column's name and nothing else, or has the table in front of it, is about it.
        // The name alone in a message ("Status changed") is a word like any other.
        private void ColumnProse(Piece piece, List<Token> tokens, ColumnLook look)
        {
            for (var i = 0; i < tokens.Count; i++)
            {
                if (!tokens[i].IsName || (i > 0 && tokens[i - 1].Is('.'))) continue;
                var (parts, starts, last) = Dotted(tokens, i);
                if (Same(parts[^1], look.Name) && (parts.Count > 1
                    ? parts[^2] is { } table && look.Owner(null, null, parts.Count > 2 ? parts[^3] : null, table) == ColumnOwner.Target
                    : tokens.Count == 1)) AddColumn(piece, starts[^1], ReferenceUsage.Unknown, doubtful: true);
                i = last;
            }
        }
    }

    // ── What parses ──────────────────────────────────────────────────────────

    private sealed class ColumnVisitor(Search search, Piece piece, ColumnLook look) : PieceVisitor(search, piece)
    {
        // The tables of one query, by the name its columns are written with.
        private sealed record Scope(IReadOnlyList<(string? Name, ColumnOwner Owner)> Tables, Scope? Outer);

        // Their first argument is a word (day, month) that parses as a column.
        private static readonly HashSet<string> TakesDatePart = new(StringComparer.OrdinalIgnoreCase) { "DATEPART", "DATENAME", "DATEADD", "DATEDIFF", "DATEDIFF_BIG", "DATETRUNC", "DATE_BUCKET" };

        private readonly Dictionary<string, ColumnOwner> _made = new(StringComparer.OrdinalIgnoreCase);
        private readonly Stack<ColumnOwner> _changed = new();
        private Dictionary<string, ColumnOwner> _ctes = new(StringComparer.OrdinalIgnoreCase);
        private ColumnOwner? _trigger;
        private Scope? _scope;

        private bool Named(string? name) => Same(name, look.Name);

        private ColumnOwner Among(IEnumerable<Identifier> columns) => columns.Any(c => Named(c.Value)) ? ColumnOwner.Has : ColumnOwner.HasNot;

        // ── What the names stand for ─────────────────────────────────────────

        private ColumnOwner OwnerOf(SchemaObjectName? name)
        {
            if (name?.BaseIdentifier?.Value is not { Length: > 0 } bare) return ColumnOwner.Unknown;
            if (bare[0] == '#') return _made.GetValueOrDefault(bare, ColumnOwner.Unknown);
            if (name.SchemaIdentifier is null && name.DatabaseIdentifier is null)
            {
                if (_ctes.TryGetValue(bare, out var cte)) return cte;
                if (_trigger is { } on && (Same(bare, "inserted") || Same(bare, "deleted"))) return on;
            }
            return look.Owner(name.ServerIdentifier?.Value, name.DatabaseIdentifier?.Value, name.SchemaIdentifier?.Value, bare);
        }

        private List<(string? Name, ColumnOwner Owner)> TablesOf(IEnumerable<TableReference>? references)
        {
            var tables = new List<(string?, ColumnOwner)>();
            foreach (var reference in references ?? []) Add(reference);
            return tables;

            void Add(TableReference? reference)
            {
                switch (reference)
                {
                    case JoinTableReference join: Add(join.FirstTableReference); Add(join.SecondTableReference); return;
                    case JoinParenthesisTableReference parenthesis: Add(parenthesis.Join); return;
                    case OdbcQualifiedJoinTableReference odbc: Add(odbc.TableReference); return;
                    // Its columns are those of the table inside, less some and plus some that are new.
                    case PivotedTableReference pivot: Add(pivot.TableReference); return;
                    case UnpivotedTableReference unpivot: Add(unpivot.TableReference); return;
                }
                var alias = (reference as TableReferenceWithAlias)?.Alias?.Value;
                if (reference is TableReferenceWithAliasAndColumns { Columns.Count: > 0 } listed) { tables.Add((alias, Among(listed.Columns))); return; }
                tables.Add(reference switch
                {
                    NamedTableReference named => (alias ?? named.SchemaObject?.BaseIdentifier?.Value, OwnerOf(named.SchemaObject)),
                    SchemaObjectFunctionTableReference function => (alias ?? function.SchemaObject?.BaseIdentifier?.Value, OwnerOf(function.SchemaObject)),
                    QueryDerivedTable derived => (alias, Outputs(derived.QueryExpression)),
                    VariableTableReference variable => (alias ?? variable.Variable?.Name, _made.GetValueOrDefault(variable.Variable?.Name ?? "", ColumnOwner.Unknown)),
                    OpenJsonTableReference { SchemaDeclarationItems.Count: > 0 } json => (alias, Among(json.SchemaDeclarationItems.Select(i => i.ColumnDefinition.ColumnIdentifier))),
                    OpenJsonTableReference => (alias, look.Name.ToUpperInvariant() is "KEY" or "VALUE" or "TYPE" ? ColumnOwner.Has : ColumnOwner.HasNot),
                    // STRING_SPLIT and GENERATE_SERIES.
                    GlobalFunctionTableReference => (alias, look.Name.ToUpperInvariant() is "VALUE" or "ORDINAL" ? ColumnOwner.Has : ColumnOwner.HasNot),
                    _ => (alias, ColumnOwner.Unknown),
                });
            }
        }

        // Whether what a query returns has a column of the name. The first of a UNION names them all.
        private ColumnOwner Outputs(QueryExpression? query)
        {
            switch (query)
            {
                case BinaryQueryExpression both: return Outputs(both.FirstQueryExpression);
                case QueryParenthesisExpression parenthesis: return Outputs(parenthesis.QueryExpression);
                case QuerySpecification one:
                    var unknown = false;
                    foreach (var element in one.SelectElements)
                    {
                        if (element is SelectScalarExpression scalar)
                        {
                            if (Named(scalar.ColumnName?.Value ?? (scalar.Expression as ColumnReferenceExpression)?.MultiPartIdentifier?.Identifiers[^1].Value)) return ColumnOwner.Has;
                        }
                        else if (element is SelectStarExpression star)
                        {
                            var of = star.Qualifier?.Identifiers[^1].Value;
                            foreach (var (name, owner) in TablesOf(one.FromClause?.TableReferences))
                            {
                                if (of is not null && !Same(of, name)) continue;
                                if (owner is ColumnOwner.Target or ColumnOwner.Has) return ColumnOwner.Has;
                                unknown |= owner == ColumnOwner.Unknown;
                            }
                        }
                    }
                    return unknown ? ColumnOwner.Unknown : ColumnOwner.HasNot;
                default: return ColumnOwner.Unknown;
            }
        }

        // Whichever of a statement's kinds it is visited as last, its CTEs are the ones there are.
        public override void Visit(TSqlStatement node)
        {
            _ctes = new(StringComparer.OrdinalIgnoreCase);
            foreach (var cte in (node as StatementWithCtesAndXmlNamespaces)?.WithCtesAndXmlNamespaces?.CommonTableExpressions ?? [])
            {
                // It can name itself.
                _ctes[cte.ExpressionName.Value] = ColumnOwner.Unknown;
                _ctes[cte.ExpressionName.Value] = cte.Columns.Count > 0 ? Among(cte.Columns) : Outputs(cte.QueryExpression);
            }
        }

        public override void Visit(SelectStatement node)
        {
            base.Visit(node);
            if (node.Into?.BaseIdentifier?.Value is { } into && into.StartsWith('#')) _made[into] = Outputs(node.QueryExpression);
        }

        public override void Visit(CreateTableStatement node)
        {
            base.Visit(node);
            if (node.SchemaObjectName?.BaseIdentifier?.Value is { } name && name.StartsWith('#') && node.Definition is { } definition)
                _made[name] = Among(definition.ColumnDefinitions.Select(c => c.ColumnIdentifier));
        }

        public override void Visit(DeclareTableVariableBody node)
        {
            if (node.VariableName?.Value is { } name && node.Definition is { } definition) _made[name] = Among(definition.ColumnDefinitions.Select(c => c.ColumnIdentifier));
        }

        public override void Visit(TriggerStatementBody node)
        {
            base.Visit(node);
            if (node.TriggerObject?.Name is { } on) _trigger = OwnerOf(on);
        }

        // ── Queries and changes ──────────────────────────────────────────────

        private void In(IReadOnlyList<(string?, ColumnOwner)> tables, Action visit)
        {
            var outer = _scope;
            _scope = new Scope(tables, outer);
            visit();
            _scope = outer;
        }

        public override void ExplicitVisit(QuerySpecification node)
        {
            // ORDER BY sees what the query calls its columns before it sees the tables'.
            if (node.OrderByClause is { } order && node.SelectElements.OfType<SelectScalarExpression>().Any(e => Named(e.ColumnName?.Value)))
                foreach (var by in order.OrderByElements)
                    if (by.Expression is ColumnReferenceExpression { MultiPartIdentifier.Identifiers.Count: 1 }) Skip(by.Expression);
            In(TablesOf(node.FromClause?.TableReferences), () => base.ExplicitVisit(node));
        }

        // The tables a change can name, and what is changed among them: UPDATE o ... FROM dbo.Orders o changes dbo.Orders.
        private void Changing(TableReference? target, string? alias, IEnumerable<TableReference>? from, Action visit)
        {
            var tables = TablesOf(from);
            var own = TablesOf(target is null ? [] : [target]).FirstOrDefault((Name: null, Owner: ColumnOwner.Unknown));
            var at = target is NamedTableReference { SchemaObject.SchemaIdentifier: null } ? tables.FindIndex(t => Same(t.Name, own.Name)) : -1;
            if (at >= 0) own = tables[at];
            else tables.Add((alias ?? own.Name, own.Owner));
            _changed.Push(own.Owner);
            In(tables, visit);
            _changed.Pop();
        }

        public override void ExplicitVisit(UpdateSpecification node) => Changing(node.Target, null, node.FromClause?.TableReferences, () => base.ExplicitVisit(node));

        public override void ExplicitVisit(DeleteSpecification node) => Changing(node.Target, null, node.FromClause?.TableReferences, () => base.ExplicitVisit(node));

        public override void ExplicitVisit(MergeSpecification node) =>
            Changing(node.Target, node.TableAlias?.Value, node.TableReference is null ? null : [node.TableReference], () => base.ExplicitVisit(node));

        public override void ExplicitVisit(InsertSpecification node)
        {
            var owner = TablesOf(node.Target is null ? [] : [node.Target]).FirstOrDefault((null, ColumnOwner.Unknown)).Owner;
            Filled(owner, node.Columns, node.InsertSource is ValuesInsertSource { IsDefaultValues: true } ? null : (node.Target as NamedTableReference)?.SchemaObject?.BaseIdentifier);
            _changed.Push(owner);
            // The query that fills it does not see it.
            In([], () => base.ExplicitVisit(node));
            _changed.Pop();
        }

        public override void Visit(InsertMergeAction node) => Filled(_changed.Count > 0 ? _changed.Peek() : ColumnOwner.Unknown, node.Columns, node);

        public override void Visit(OutputIntoClause node) =>
            Filled(TablesOf(node.IntoTable is null ? [] : [node.IntoTable]).FirstOrDefault((null, ColumnOwner.Unknown)).Owner, node.IntoTableColumns, (node.IntoTable as NamedTableReference)?.SchemaObject?.BaseIdentifier);

        // Rows put into a table, into the columns that are listed or, with none, into all.
        private void Filled(ColumnOwner owner, IList<ColumnReferenceExpression> columns, TSqlFragment? all)
        {
            foreach (var column in columns) Changes(owner, column, ReferenceUsage.Insert);
            if (columns.Count == 0 && owner == ColumnOwner.Target && all is not null) Search.AddColumn(Piece, all.StartOffset, ReferenceUsage.Insert, all: true);
        }

        private void Changes(ColumnOwner owner, ColumnReferenceExpression? column, ReferenceUsage usage)
        {
            if (column is null || !Done.Add(column) || owner != ColumnOwner.Target || column.MultiPartIdentifier?.Identifiers[^1] is not { } name) return;
            if (Named(name.Value)) Search.AddColumn(Piece, name.StartOffset, usage);
        }

        public override void Visit(AssignmentSetClause node) => Changes(_changed.Count > 0 ? _changed.Peek() : ColumnOwner.Unknown, node.Column, ReferenceUsage.Update);

        // ── The columns ──────────────────────────────────────────────────────

        public override void Visit(FunctionCall node)
        {
            base.Visit(node);
            if (TakesDatePart.Contains(node.FunctionName?.Value ?? "")) Skip(node.Parameters.FirstOrDefault());
        }

        public override void Visit(ColumnReferenceExpression node)
        {
            if (Done.Contains(node) || node.ColumnType != ColumnType.Regular || node.MultiPartIdentifier?.Identifiers is not { Count: > 0 } parts || !Named(parts[^1].Value)) return;
            if (Resolve(parts.Count > 1 ? parts[^2].Value : null) is { } sure) Search.AddColumn(Piece, parts[^1].StartOffset, ReferenceUsage.Select, doubtful: !sure);
        }

        // Whether it is the column that is looked for; null when it is not, false when that cannot be told.
        private bool? Resolve(string? table)
        {
            if (table is not null)
            {
                for (var scope = _scope; scope is not null; scope = scope.Outer)
                    foreach (var (name, owner) in scope.Tables)
                        if (Same(name, table)) return owner == ColumnOwner.Target ? true : null;
                // OUTPUT inserted.Total.
                return (Same(table, "inserted") || Same(table, "deleted")) && _changed.TryPeek(out var changed) && changed == ColumnOwner.Target ? true : null;
            }
            var unknown = false;
            for (var scope = _scope; scope is not null; scope = scope.Outer)
            {
                var owners = scope.Tables.Select(t => t.Owner).ToList();
                unknown |= owners.Contains(ColumnOwner.Unknown);
                if (owners.Contains(ColumnOwner.Target)) return !unknown && !owners.Contains(ColumnOwner.Has);
                if (owners.Contains(ColumnOwner.Has)) return null;
            }
            return null;
        }

        public override void Visit(ExistsPredicate node)
        {
            // What it selects is never read.
            if (node.Subquery?.QueryExpression is QuerySpecification query) foreach (var star in query.SelectElements.OfType<SelectStarExpression>()) Skip(star);
        }

        public override void Visit(SelectStarExpression node)
        {
            if (Done.Contains(node) || _scope is null) return;
            var of = node.Qualifier?.Identifiers[^1].Value;
            var ours = _scope.Tables.Any(t => t.Owner == ColumnOwner.Target && (of is null || Same(of, t.Name)))
                || (of is not null && _changed.TryPeek(out var changed) && changed == ColumnOwner.Target && (Same(of, "inserted") || Same(of, "deleted")));
            if (ours) Search.AddColumn(Piece, node.StartOffset, ReferenceUsage.Select, all: true);
        }

        // IF UPDATE(Total), in a trigger.
        public override void Visit(UpdateCall node)
        {
            if (_trigger == ColumnOwner.Target && node.Identifier is { } column && Named(column.Value)) Search.AddColumn(Piece, column.StartOffset, ReferenceUsage.Select);
        }

        // ── Changes to the table itself ──────────────────────────────────────

        public override void Visit(CreateIndexStatement node)
        {
            base.Visit(node);
            var owner = OwnerOf(node.OnName);
            foreach (var column in node.Columns.Select(c => c.Column).Concat(node.IncludeColumns)) Changes(owner, column, ReferenceUsage.Ddl);
        }

        public override void Visit(AlterTableAlterColumnStatement node)
        {
            base.Visit(node);
            if (Named(node.ColumnIdentifier?.Value) && OwnerOf(node.SchemaObjectName) == ColumnOwner.Target) Search.AddColumn(Piece, node.ColumnIdentifier!.StartOffset, ReferenceUsage.Ddl);
        }

        public override void Visit(AlterTableDropTableElementStatement node)
        {
            base.Visit(node);
            foreach (var dropped in node.AlterTableDropTableElements)
                if (dropped.TableElementType == TableElementType.Column && Named(dropped.Name?.Value) && OwnerOf(node.SchemaObjectName) == ColumnOwner.Target)
                    Search.AddColumn(Piece, dropped.Name!.StartOffset, ReferenceUsage.Ddl);
        }
    }
}
