using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Kiln.Data.Scripting;

/// <summary>What makes a statement worth asking about before it runs.</summary>
public enum DangerKind
{
    /// <summary><c>UPDATE</c> with no <c>WHERE</c> (and no <c>TOP</c>): every row of the table.</summary>
    UpdateWithoutWhere,
    /// <summary><c>DELETE</c> with no <c>WHERE</c> (and no <c>TOP</c>): every row of the table.</summary>
    DeleteWithoutWhere,
    /// <summary>Any <c>DROP</c>.</summary>
    Drop,
    /// <summary><c>TRUNCATE TABLE</c>.</summary>
    Truncate,
    /// <summary><c>ALTER TABLE ... DROP COLUMN</c> or <c>DROP CONSTRAINT</c>.</summary>
    AlterTableDrop,
}

/// <summary>A statement <see cref="DangerousStatements.Find"/> flagged.</summary>
/// <param name="Kind">Why.</param>
/// <param name="Description">The reason in words: <c>DELETE without WHERE</c>, <c>DROP TABLE</c>.</param>
/// <param name="Line">1-based line of the statement in the script that was checked.</param>
/// <param name="Text">The statement's first line, trimmed.</param>
public sealed record DangerousStatement(DangerKind Kind, string Description, int Line, string Text);

/// <summary>
/// Finds the statements of a script that destroy data or objects in one go, so the UI can ask before running
/// them. T-SQL is parsed with ScriptDom (a <c>GO</c> batch at a time), so a keyword in a string, a comment or a
/// <c>PRINT</c> is not mistaken for a statement.
/// <para>
/// Flagged: <c>UPDATE</c> and <c>DELETE</c> with no <c>WHERE</c> (a <c>WHERE 1=1</c> counts as one: the user wrote the
/// predicate; and so does <c>TOP</c>, which bounds the damage), every <c>DROP</c>, <c>TRUNCATE TABLE</c> and
/// <c>ALTER TABLE ... DROP</c>. Not flagged: anything aimed at a temp table (<c>#t</c>) or table variable (<c>@t</c>),
/// which the script made for itself; a <c>DELETE</c> through a CTE whose query filters, limits or reads only temp
/// tables; <c>MERGE</c> (its <c>ON</c> clause is its predicate); the bodies of <c>CREATE PROCEDURE</c>, functions and
/// triggers, which are not run by the script that defines them; text a script builds and passes to <c>EXEC</c>; and a
/// batch that does not parse, which the server refuses whole.
/// </para>
/// </summary>
public static class DangerousStatements
{
    // A script with none of these words cannot hold a dangerous statement, so most scripts skip the parse.
    private static readonly string[] Words = ["update", "delete", "drop", "truncate", "alter"];

    /// <summary>The flagged statements of <paramref name="script"/> in script order; empty when there are none.</summary>
    public static IReadOnlyList<DangerousStatement> Find(string script)
    {
        ArgumentNullException.ThrowIfNull(script);
        if (!Words.Any(w => script.Contains(w, StringComparison.OrdinalIgnoreCase))) return [];

        var found = new List<DangerousStatement>();
        foreach (var batch in BatchSplitter.Split(script))
        {
            var fragment = ScriptParsers.Create().Parse(new StringReader(batch.Text), out var errors);
            if (errors.Count > 0 || fragment is null) continue;
            var visitor = new Visitor(batch);
            fragment.Accept(visitor);
            found.AddRange(visitor.Found);
        }
        found.Sort((a, b) => a.Line.CompareTo(b.Line));
        return found;
    }

    private sealed class Visitor(ScriptBatch batch) : TSqlFragmentVisitor
    {
        public List<DangerousStatement> Found { get; } = [];

        private void Add(TSqlFragment statement, DangerKind kind, string description)
        {
            var start = Math.Clamp(statement.StartOffset, 0, batch.Text.Length);
            var end = start;
            while (end < batch.Text.Length && batch.Text[end] is not ('\r' or '\n')) end++;
            var text = batch.Text[start..end].Trim();
            if (text.Length > 200) text = text[..200];
            Found.Add(new DangerousStatement(kind, description, batch.StartLine + statement.StartLine - 1, text));
        }

        // What a definition holds is not run by the script that creates it.
        public override void ExplicitVisit(CreateProcedureStatement node) { }
        public override void ExplicitVisit(AlterProcedureStatement node) { }
        public override void ExplicitVisit(CreateOrAlterProcedureStatement node) { }
        public override void ExplicitVisit(CreateFunctionStatement node) { }
        public override void ExplicitVisit(AlterFunctionStatement node) { }
        public override void ExplicitVisit(CreateOrAlterFunctionStatement node) { }
        public override void ExplicitVisit(CreateTriggerStatement node) { }
        public override void ExplicitVisit(AlterTriggerStatement node) { }
        public override void ExplicitVisit(CreateOrAlterTriggerStatement node) { }

        // One place for every statement: the parser's own overloads are per concrete type, and there are a hundred DROPs.
        public override void Visit(TSqlStatement node)
        {
            switch (node)
            {
                case UpdateStatement { UpdateSpecification: { } spec } update when Unfiltered(spec, update.WithCtesAndXmlNamespaces):
                    Add(node, DangerKind.UpdateWithoutWhere, "UPDATE without WHERE");
                    break;
                case DeleteStatement { DeleteSpecification: { } spec } delete when Unfiltered(spec, delete.WithCtesAndXmlNamespaces):
                    Add(node, DangerKind.DeleteWithoutWhere, "DELETE without WHERE");
                    break;
                case TruncateTableStatement truncate when !IsTemp(truncate.TableName):
                    Add(node, DangerKind.Truncate, "TRUNCATE TABLE");
                    break;
                case AlterTableDropTableElementStatement alter when !IsTemp(alter.SchemaObjectName):
                    Add(node, DangerKind.AlterTableDrop, "ALTER TABLE ... DROP");
                    break;
                case DropObjectsStatement drop:
                    if (!drop.Objects.All(IsTemp)) Add(node, DangerKind.Drop, DropName(node));
                    break;
                case DropIndexStatement index:
                    // An index on a temp table goes with the table; one named the old way (table.index) cannot be told, so it is asked about.
                    var onTemp = index.DropIndexClauses.Count > 0 && index.DropIndexClauses.All(c => c is DropIndexClause { Object: { } table } && IsTemp(table));
                    if (!onTemp) Add(node, DangerKind.Drop, DropName(node));
                    break;
                // The remaining DROPs (database, schema, login, ...): nothing temp about them.
                case not null when node.GetType().Name is var name && name.StartsWith("Drop", StringComparison.Ordinal) && name.EndsWith("Statement", StringComparison.Ordinal):
                    Add(node, DangerKind.Drop, DropName(node));
                    break;
            }
            base.Visit(node);
        }
    }

    // DropPartitionFunctionStatement -> "DROP PARTITION FUNCTION".
    private static string DropName(TSqlFragment node)
    {
        var name = node.GetType().Name;
        name = name["Drop".Length..^"Statement".Length];
        var words = new List<string>();
        var word = "";
        foreach (var c in name)
        {
            if (char.IsUpper(c) && word.Length > 0) { words.Add(word); word = ""; }
            word += c;
        }
        if (word.Length > 0) words.Add(word);
        return "DROP " + string.Join(' ', words).ToUpperInvariant();
    }

    // A temp table's name starts with #, whatever qualifies it (tempdb..#t).
    private static bool IsTemp(SchemaObjectName? name) => name?.BaseIdentifier?.Value is { } b && b.StartsWith('#');

    private static bool Unfiltered(UpdateDeleteSpecificationBase spec, WithCtesAndXmlNamespaces? ctes)
    {
        if (spec.WhereClause is not null || spec.TopRowFilter is not null) return false;
        return !AimsAtOwn(spec.Target, spec.FromClause, ctes);
    }

    // Whether the target is something the script made (a temp table or a table variable), or a CTE that filters or reads only those.
    private static bool AimsAtOwn(TableReference? target, FromClause? from, WithCtesAndXmlNamespaces? ctes, int depth = 0)
    {
        switch (target)
        {
            case VariableTableReference:
                return true;
            case NamedTableReference named:
                {
                    var name = named.SchemaObject;
                    if (IsTemp(name)) return true;
                    // UPDATE t SET ... FROM dbo.Orders t: the target is the alias, so what it stands for decides.
                    if (name.SchemaIdentifier is null && name.DatabaseIdentifier is null && name.ServerIdentifier is null)
                    {
                        var id = name.BaseIdentifier.Value;
                        if (from is not null)
                        {
                            var aliased = Leaves(from.TableReferences).FirstOrDefault(t => t is NamedTableReference { Alias: { } a } && a.Value.Equals(id, StringComparison.OrdinalIgnoreCase)
                                || t is VariableTableReference { Alias: { } v } && v.Value.Equals(id, StringComparison.OrdinalIgnoreCase));
                            if (aliased is not null && depth < 8 && !ReferenceEquals(aliased, target)) return AimsAtOwn(aliased, null, ctes, depth + 1);
                        }
                        var cte = ctes?.CommonTableExpressions.FirstOrDefault(c => c.ExpressionName.Value.Equals(id, StringComparison.OrdinalIgnoreCase));
                        if (cte is not null && depth < 8) return CteIsSafe(cte.QueryExpression, ctes, depth + 1);
                    }
                    return false;
                }
            default:
                return false;
        }
    }

    // A CTE of a DELETE or UPDATE writes through to what it reads: it is as safe as its query is narrow.
    private static bool CteIsSafe(QueryExpression? query, WithCtesAndXmlNamespaces? ctes, int depth) => query switch
    {
        QuerySpecification q => q.WhereClause is not null || q.TopRowFilter is not null
            || q.FromClause is { } f && Leaves(f.TableReferences) is var leaves && leaves.Count > 0 && leaves.All(l => AimsAtOwn(l, null, ctes, depth)),
        QueryParenthesisExpression p => CteIsSafe(p.QueryExpression, ctes, depth),
        BinaryQueryExpression b => CteIsSafe(b.FirstQueryExpression, ctes, depth) || CteIsSafe(b.SecondQueryExpression, ctes, depth),
        _ => false,
    };

    // The tables a FROM clause names, joins taken apart. Anything that is not a plain table (a derived table, a function) stands for itself.
    private static List<TableReference> Leaves(IEnumerable<TableReference> references)
    {
        var leaves = new List<TableReference>();
        foreach (var r in references) Collect(r);
        return leaves;

        void Collect(TableReference r)
        {
            switch (r)
            {
                case JoinTableReference join:
                    Collect(join.FirstTableReference);
                    Collect(join.SecondTableReference);
                    break;
                case JoinParenthesisTableReference paren:
                    Collect(paren.Join);
                    break;
                default:
                    leaves.Add(r);
                    break;
            }
        }
    }
}
