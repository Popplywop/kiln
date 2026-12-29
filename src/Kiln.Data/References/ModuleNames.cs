using System.Text;

using Kiln.Data.Scripting;

using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Kiln.Data.References;

/// <summary>A name of an object as a module's text has it.</summary>
/// <param name="Server">The linked server in front of it, or null.</param>
/// <param name="Database">The database in front of it, or null.</param>
/// <param name="Schema">The schema in front of it, or null.</param>
/// <param name="Name">The object's own name, without brackets.</param>
/// <param name="Line">1-based line it is on.</param>
/// <param name="Usage">What is done with it.</param>
/// <param name="Source">Whether it is in code or in a string.</param>
public sealed record NameUse(string? Server, string? Database, string? Schema, string Name, int Line, ReferenceUsage Usage, ReferenceSource Source)
{
    /// <summary>0-based character of the line it starts at.</summary>
    public int At { get; init; }
}

/// <summary>
/// Finds the names of objects in the text of a module (a procedure, view, function or trigger), with what is done with each:
/// in its code, in the SQL it builds in strings, and, for a name that is asked for, in its other strings. Comments, columns,
/// aliases, CTEs and temp tables are not objects and are left out. A name that is put together at run time cannot be found.
/// <para>
/// A string is read with the ones it is joined to (<c>'SELECT * FROM ' + @schema + '.Orders'</c>), with a variable in place of
/// what is not a literal. When that parses it is searched like code; when it does not, being a piece of a statement, its words are.
/// </para>
/// </summary>
public static partial class ModuleNames
{
    // Strings in strings in strings: deeper than anything written by hand.
    private const int MaxDepth = 8;

    /// <summary>The names in <paramref name="text"/>, in the order they are in it.</summary>
    /// <param name="text">The module's text.</param>
    /// <param name="lookFor">Keep only this name (in any schema), and also report where it is in strings that are not SQL; null for every name.</param>
    /// <param name="quotedIdentifiers">Whether the module was made with <c>QUOTED_IDENTIFIER</c> on; with it off, <c>"text"</c> is a string.</param>
    public static IReadOnlyList<NameUse> Find(string text, string? lookFor = null, bool quotedIdentifiers = true)
    {
        ArgumentNullException.ThrowIfNull(text);
        var search = new Search(text, lookFor, quotedIdentifiers);
        search.Module();
        return [.. search.Found.OrderBy(f => f.At).Select(f => f.Use).DistinctBy(u => u with { At = 0 })];
    }

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>A piece of SQL and where each of its characters is in the module.</summary>
    private readonly record struct Piece(string Text, int[]? Map, ReferenceSource Source, int Depth)
    {
        // What stands in for an expression has no place of its own: the next character that has.
        public int At(int offset)
        {
            if (Map is null) return offset;
            for (var i = offset; i < Map.Length; i++) if (Map[i] >= 0) return Map[i];
            for (var i = Math.Min(offset, Map.Length) - 1; i >= 0; i--) if (Map[i] >= 0) return Map[i];
            return 0;
        }
    }

    private sealed partial class Search(string module, string? lookFor, bool quotedIdentifiers, ColumnLook? column = null)
    {
        // What stands in a joined string for the parts that are not literals. No name can be it, since it is a variable's.
        private const string Unknown = "@p";

        private readonly int[] _lineStarts = LineStarts(module);
        private readonly string[] _written = lookFor is null ? [] : Written(lookFor);

        public List<(int At, NameUse Use)> Found { get; } = [];

        public void Module()
        {
            var piece = new Piece(module, null, ReferenceSource.Code, 0);
            if (Parse(module) is { } parsed) parsed.Accept(Reader(piece));
            // The server took it and the parser did not (syntax newer than it): the words are still there.
            else Words(piece, reads: true, all: true);
        }

        private PieceVisitor Reader(Piece piece) => column is null ? new Visitor(this, piece) : new ColumnVisitor(this, piece, column);

        public void Add(Piece piece, int offset, IReadOnlyList<string?> parts, ReferenceUsage usage, ReferenceSource? source = null)
        {
            if (parts.Count is 0 or > 4 || parts[^1] is not { Length: > 0 } name) return;
            if (name[0] is '#' or '@' || (lookFor is not null && !Same(name, lookFor))) return;
            string? Part(int fromEnd) => parts.Count > fromEnd && parts[^(fromEnd + 1)] is { Length: > 0 } part ? part : null;
            if (Part(1) is null && Part(2) is null && (Same(name, "inserted") || Same(name, "deleted"))) return;
            // A schema that is put in at run time could be any.
            var open = parts.Any(p => p?.Contains(Unknown, StringComparison.Ordinal) == true);
            if (open && lookFor is null) return;
            var at = piece.At(offset);
            var line = LineOf(at);
            Found.Add((at, new NameUse(Part(3), Part(2), open ? null : Part(1), name, line, usage, open ? ReferenceSource.Possible : source ?? piece.Source) { At = at - _lineStarts[line - 1] }));
        }

        private TSqlFragment? Parse(string text)
        {
            var parsed = ScriptParsers.Create(quotedIdentifiers).Parse(new StringReader(text), out var errors);
            return errors.Count == 0 && parsed is TSqlScript { Batches.Count: > 0 } ? parsed : null;
        }

        // ── Strings ──────────────────────────────────────────────────────────

        /// <summary>A string, or several joined with other things. <paramref name="runs"/>: it is what <c>EXEC</c> or <c>sp_executesql</c> is given, so it is SQL whatever it looks like.</summary>
        public void Joined(Piece piece, IEnumerable<TSqlFragment> parts, bool runs)
        {
            var text = new StringBuilder();
            var map = new List<int>();
            foreach (var part in parts)
            {
                if (part is StringLiteral literal) Decode(piece, literal.StartOffset, literal.StartOffset + literal.FragmentLength, text, map);
                else { text.Append(Unknown); map.AddRange(Enumerable.Repeat(-1, Unknown.Length)); }
            }
            String(new Piece(text.ToString(), [.. map], ReferenceSource.Dynamic, piece.Depth + 1), runs);
        }

        // The characters a literal stands for, each with its place in the module.
        private static void Decode(Piece piece, int start, int end, StringBuilder text, List<int> map)
        {
            if (start < end && piece.Text[start] is 'N' or 'n') start++;
            if (start >= end) return;
            var quote = piece.Text[start];
            for (var i = start + 1; i < end; i++)
            {
                if (piece.Text[i] == quote && ++i >= end) break;
                text.Append(piece.Text[i]);
                map.Add(piece.At(i));
            }
        }

        private void String(Piece piece, bool runs)
        {
            if (piece.Depth > MaxDepth || (lookFor is not null && !_written.Any(w => piece.Text.Contains(w, StringComparison.OrdinalIgnoreCase)))) return;

            // A lone name parses too, as a procedure to run; so does "note: ...", as a label. Only an EXEC says a string is that.
            var first = Lex(piece.Text).FirstOrDefault(t => t.Kind is not (Kind.Punct or Kind.Variable));
            var reads = runs || (first.Kind == Kind.Word && Starters.Contains(first.Text));
            if (reads && Parse(piece.Text) is { } parsed)
            {
                parsed.Accept(Reader(piece));
                return;
            }
            Words(piece, reads, runs);
        }

        // ── Words, for what does not parse ───────────────────────────────────

        // What a piece of a statement can start with when it is written out in parts.
        private static readonly HashSet<string> Starters = new(StringComparer.OrdinalIgnoreCase)
        {
            "SELECT", "INSERT", "UPDATE", "DELETE", "MERGE", "EXEC", "EXECUTE", "WITH", "DECLARE", "TRUNCATE", "CREATE", "ALTER", "DROP", "IF", "WHILE", "BEGIN", "SET", "USE",
            "FROM", "INTO", "JOIN", "INNER", "LEFT", "RIGHT", "FULL", "CROSS", "OUTER", "ON", "WHERE", "AND", "OR", "UNION", "EXCEPT", "INTERSECT", "GROUP", "HAVING", "ORDER", "VALUES", "USING",
        };

        /// <summary>
        /// The names among the words of <paramref name="piece"/>. <paramref name="reads"/>: it reads as SQL, so a name where a
        /// statement has a table or a procedure is one. <paramref name="all"/>: any word that is the name counts, since it is known to be SQL.
        /// </summary>
        private void Words(Piece piece, bool reads, bool all)
        {
            if (column is not null) { ColumnWords(piece, reads, column); return; }
            if (!reads)
            {
                // Prose, where a quote is an apostrophe: there is nothing to read, only the word to find.
                if (lookFor is not null) Prose(piece);
                return;
            }
            var tokens = Lex(piece.Text);
            for (var i = 0; i < tokens.Count; i++)
            {
                if (tokens[i].Kind == Kind.String) { Inner(piece, tokens[i]); continue; }
                if (!tokens[i].IsName || (i > 0 && tokens[i - 1].Is('.'))) continue;

                var (parts, starts, last) = Dotted(tokens, i);
                var (placed, usage) = Place(tokens, i, last);
                if (placed) { Add(piece, starts[^1], parts, usage); continue; }
                // Not where a name is expected: a column of the table (`Orders.Id`), or a word that is only spelled like it.
                var at = lookFor is null ? -1 : parts.FindLastIndex(p => Same(p, lookFor));
                if (at < 0 || (tokens[i].Kind == Kind.Word && parts.Count == 1 && Starters.Contains(tokens[i].Text))) continue;
                Add(piece, starts[at], parts[..(at + 1)], ReferenceUsage.Unknown, all || at > 0 ? null : ReferenceSource.Possible);
            }
        }

        // A string among the words.
        private void Inner(Piece piece, Token token)
        {
            var (text, map) = (new StringBuilder(), new List<int>());
            Decode(piece, token.Start, token.End, text, map);
            String(new Piece(text.ToString(), [.. map], ReferenceSource.Dynamic, piece.Depth + 1), runs: false);
        }

        // The name that starts at a token: its parts, where each starts, and its last token.
        private static (List<string?> Parts, List<int> Starts, int Last) Dotted(List<Token> tokens, int first)
        {
            var parts = new List<string?> { tokens[first].Text };
            var starts = new List<int> { tokens[first].Start };
            var last = first;
            while (last + 1 < tokens.Count && tokens[last + 1].Is('.'))
            {
                // `db..name` leaves the schema out.
                if (last + 2 < tokens.Count && tokens[last + 2].Is('.')) { parts.Add(null); starts.Add(tokens[last + 2].Start); last++; continue; }
                if (last + 2 >= tokens.Count || !tokens[last + 2].IsName) break;
                parts.Add(tokens[last + 2].Text);
                starts.Add(tokens[last + 2].Start);
                last += 2;
            }
            return (parts, starts, last);
        }

        // Whether the name at tokens [first..last] is where a statement names an object, and what the statement does with it.
        private static (bool, ReferenceUsage) Place(List<Token> tokens, int first, int last)
        {
            string? Word(int i) => i >= 0 && i < tokens.Count && tokens[i].Kind == Kind.Word ? tokens[i].Text.ToUpperInvariant() : null;
            var next = Word(last + 1);
            // "Update Orders failed" is a message; a statement goes on like one, or is cut off.
            var ends = last + 1 >= tokens.Count || tokens[last + 1].Kind == Kind.Variable || tokens[last + 1].Is(';');
            return Word(first - 1) switch
            {
                "FROM" when Word(first - 2) == "DELETE" => (true, ReferenceUsage.Delete),
                "FROM" or "JOIN" or "APPLY" or "USING" => (true, ReferenceUsage.Select),
                "INTO" when Word(first - 2) == "MERGE" => (true, ReferenceUsage.Merge),
                "INTO" => (true, ReferenceUsage.Insert),
                "INSERT" when ends || next is "SELECT" or "VALUES" or "DEFAULT" or "EXEC" || tokens[last + 1].Is('(') => (true, ReferenceUsage.Insert),
                "UPDATE" when ends || next is "SET" or "WITH" => (true, ReferenceUsage.Update),
                "DELETE" when ends || next is "WHERE" or "FROM" or "OUTPUT" => (true, ReferenceUsage.Delete),
                "MERGE" => (true, ReferenceUsage.Merge),
                "EXEC" or "EXECUTE" => (true, ReferenceUsage.Exec),
                "TABLE" when Word(first - 2) == "TRUNCATE" => (true, ReferenceUsage.Truncate),
                "TABLE" or "VIEW" or "PROCEDURE" or "PROC" or "FUNCTION" or "TRIGGER" when Word(first - 2) is "CREATE" or "ALTER" or "DROP" => (true, ReferenceUsage.Ddl),
                _ => (false, ReferenceUsage.Unknown),
            };
        }

        private void Prose(Piece piece)
        {
            foreach (var written in _written)
            {
                for (var at = 0; (at = piece.Text.IndexOf(written, at, StringComparison.OrdinalIgnoreCase)) >= 0; at += written.Length)
                {
                    var end = at + written.Length;
                    if ((at > 0 && IsWordPart(piece.Text[at - 1])) || (end < piece.Text.Length && IsWordPart(piece.Text[end]))) continue;
                    // `Sales.Orders` is not about dbo.Orders.
                    var before = Lex(piece.Text[..at].TrimEnd('[', '"'));
                    var schema = before.Count > 1 && before[^1].Is('.') && before[^1].End == piece.Text[..at].TrimEnd('[', '"').Length && before[^2].IsName ? before[^2].Text : null;
                    Add(piece, at, [schema, lookFor], ReferenceUsage.Unknown, ReferenceSource.Possible);
                }
            }
        }

        // ── Places ───────────────────────────────────────────────────────────

        private int LineOf(int offset)
        {
            var i = Array.BinarySearch(_lineStarts, offset);
            return i >= 0 ? i + 1 : ~i;
        }

        private static int[] LineStarts(string text)
        {
            var starts = new List<int> { 0 };
            for (var i = 0; i < text.Length; i++)
                if (text[i] == '\n' || (text[i] == '\r' && (i + 1 >= text.Length || text[i + 1] != '\n'))) starts.Add(i + 1);
            return [.. starts];
        }
    }

    /// <summary>The ways <paramref name="name"/> can be written: as it is, and with its brackets or quotes doubled.</summary>
    internal static string[] Written(string name) =>
        [.. new[] { name, name.Replace("]", "]]", StringComparison.Ordinal), name.Replace("\"", "\"\"", StringComparison.Ordinal), name.Replace("'", "''", StringComparison.Ordinal) }.Distinct(StringComparer.Ordinal)];

    // ── A lexer for pieces of SQL ────────────────────────────────────────────

    // ScriptDom's gives up at a quote that is never closed, which is how most pieces of a joined string end.

    private enum Kind { Punct, Word, Quoted, Variable, Number, String }

    private readonly record struct Token(Kind Kind, int Start, int End, string Text)
    {
        public bool IsName => Kind is Kind.Word or Kind.Quoted;

        public bool Is(char c) => Kind == Kind.Punct && Text[0] == c;
    }

    private static bool IsWordPart(char c) => char.IsLetterOrDigit(c) || c is '_' or '$' or '#' or '@';

    private static List<Token> Lex(string s)
    {
        var tokens = new List<Token>();
        for (var i = 0; i < s.Length;)
        {
            var start = i;
            var c = s[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '-' && i + 1 < s.Length && s[i + 1] == '-') { while (i < s.Length && s[i] != '\n') i++; continue; }
            if (c == '/' && i + 1 < s.Length && s[i + 1] == '*')
            {
                var end = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? s.Length : end + 2;
                continue;
            }
            if (c == '\'' || (c is 'N' or 'n' && i + 1 < s.Length && s[i + 1] == '\''))
            {
                i = Closing(s, c == '\'' ? i : i + 1, '\'', out _);
                tokens.Add(new Token(Kind.String, start, i, ""));
                continue;
            }
            if (c is '[' or '"')
            {
                i = Closing(s, i, c == '[' ? ']' : '"', out var name);
                tokens.Add(new Token(Kind.Quoted, start, i, name));
                continue;
            }
            if (IsWordPart(c))
            {
                while (i < s.Length && IsWordPart(s[i])) i++;
                tokens.Add(new Token(c == '@' ? Kind.Variable : char.IsDigit(c) ? Kind.Number : Kind.Word, start, i, s[start..i]));
                continue;
            }
            tokens.Add(new Token(Kind.Punct, start, ++i, c.ToString()));
        }
        return tokens;
    }

    // The offset after the quote that closes the one at `open`, or the end; a doubled one is one of the text.
    private static int Closing(string s, int open, char close, out string text)
    {
        var inside = new StringBuilder();
        var i = open + 1;
        for (; i < s.Length; i++)
        {
            if (s[i] == close)
            {
                if (i + 1 >= s.Length || s[i + 1] != close) { i++; break; }
                i++;
            }
            inside.Append(s[i]);
        }
        text = inside.ToString();
        return i;
    }

    // ── What parses ──────────────────────────────────────────────────────────

    // What reading names and reading columns have in common: the strings, each read once and with what it is joined to.
    private abstract class PieceVisitor(Search search, Piece piece) : TSqlFragmentVisitor
    {
        protected Search Search { get; } = search;

        protected Piece Piece { get; } = piece;

        // Nodes that have been dealt with from one above them.
        protected HashSet<TSqlFragment> Done { get; } = new(ReferenceEqualityComparer.Instance);

        protected void Skip(TSqlFragment? node) { if (node is not null) Done.Add(node); }

        public override void Visit(ExecutableProcedureReference node)
        {
            if (Same(node.ProcedureReference?.ProcedureReference?.Name?.BaseIdentifier?.Value, "sp_executesql") && node.Parameters.FirstOrDefault()?.ParameterValue is StringLiteral sql) Strings([sql], runs: true);
        }

        public override void Visit(FunctionCall node)
        {
            if (Same(node.FunctionName?.Value, "CONCAT") && node.CallTarget is null) Strings(node.Parameters, runs: false);
        }

        public override void Visit(ExecutableStringList node) => Strings(node.Strings, runs: true);

        public override void Visit(BinaryExpression node)
        {
            if (node.BinaryExpressionType == BinaryExpressionType.Add && !Done.Contains(node)) Strings(Operands(node), runs: false);
        }

        public override void Visit(StringLiteral node)
        {
            if (!Done.Contains(node)) Strings([node], runs: false);
        }

        private List<ScalarExpression> Operands(ScalarExpression expression)
        {
            // Joined from the left, so a long one is deep on that side only.
            var operands = new Stack<ScalarExpression>();
            var rest = expression;
            while (true)
            {
                if (rest is ParenthesisExpression parenthesis) { rest = parenthesis.Expression; continue; }
                if (rest is not BinaryExpression { BinaryExpressionType: BinaryExpressionType.Add } sum) break;
                Done.Add(sum);
                operands.Push(sum.SecondExpression);
                rest = sum.FirstExpression;
            }
            operands.Push(rest);
            return [.. operands];
        }

        private void Strings(IEnumerable<ScalarExpression> parts, bool runs)
        {
            var all = parts.ToList();
            var any = false;
            foreach (var literal in all.OfType<StringLiteral>()) any |= Done.Add(literal);
            if (any) Search.Joined(Piece, all, runs);
        }
    }

    // A node is visited before what is in it, so a statement says what its target is there for before the name itself comes by.
    private sealed class Visitor(Search search, Piece piece) : PieceVisitor(search, piece)
    {
        private static readonly HashSet<string> XmlMethods = new(StringComparer.OrdinalIgnoreCase) { "value", "query", "exist", "nodes", "modify" };

        private readonly Dictionary<TSqlFragment, ReferenceUsage> _usages = new(ReferenceEqualityComparer.Instance);
        private ReferenceUsage _otherwise;

        private void Mark(TSqlFragment? name, ReferenceUsage usage) { if (name is not null) _usages.TryAdd(name, usage); }

        // ── Names that are not references ────────────────────────────────────

        public override void Visit(ProcedureStatementBody node) => Skip(node.ProcedureReference?.Name);
        public override void Visit(FunctionStatementBody node) => Skip(node.Name);
        public override void Visit(ViewStatementBody node) => Skip(node.SchemaObjectName);
        public override void Visit(TriggerStatementBody node) => Skip(node.Name);
        public override void Visit(DataTypeReference node) => Skip(node.Name);

        public override void Visit(StatementWithCtesAndXmlNamespaces node)
        {
            if (node.WithCtesAndXmlNamespaces?.CommonTableExpressions is not { Count: > 0 } ctes) return;
            var names = ctes.Select(c => c.ExpressionName.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
            node.Accept(new CteUses(names, Done));
        }

        private sealed class CteUses(HashSet<string> names, HashSet<TSqlFragment> done) : TSqlFragmentVisitor
        {
            public override void Visit(NamedTableReference node)
            {
                if (node.SchemaObject is { SchemaIdentifier: null, BaseIdentifier.Value: { } name } && names.Contains(name)) done.Add(node.SchemaObject);
            }
        }

        // ── What is done with a name ─────────────────────────────────────────

        public override void Visit(TSqlStatement node)
        {
            var kind = node.GetType().Name;
            _otherwise = kind.StartsWith("Create", StringComparison.Ordinal) || kind.StartsWith("Alter", StringComparison.Ordinal) || kind.StartsWith("Drop", StringComparison.Ordinal)
                ? ReferenceUsage.Ddl : ReferenceUsage.Unknown;
        }

        public override void Visit(TriggerObject node) => Mark(node.Name, ReferenceUsage.TriggerOn);
        public override void Visit(TruncateTableStatement node) => Mark(node.TableName, ReferenceUsage.Truncate);
        public override void Visit(SelectStatement node) => Mark(node.Into, ReferenceUsage.Insert);
        public override void Visit(InsertSpecification node) => Target(node.Target, ReferenceUsage.Insert);
        public override void Visit(MergeSpecification node) => Target(node.Target, ReferenceUsage.Merge);
        public override void Visit(OutputIntoClause node) => Target(node.IntoTable, ReferenceUsage.Insert);
        public override void Visit(UpdateSpecification node) => Target(node.Target, ReferenceUsage.Update, node.FromClause);
        public override void Visit(DeleteSpecification node) => Target(node.Target, ReferenceUsage.Delete, node.FromClause);
        public override void Visit(NamedTableReference node) => Mark(node.SchemaObject, ReferenceUsage.Select);

        public override void Visit(SchemaObjectFunctionTableReference node)
        {
            // CROSS APPLY t.doc.nodes('/a') is written like a function of a schema.
            if (XmlMethods.Contains(node.SchemaObject?.BaseIdentifier?.Value ?? "")) Skip(node.SchemaObject);
            Mark(node.SchemaObject, ReferenceUsage.Select);
        }

        private void Target(TableReference? target, ReferenceUsage usage, FromClause? from = null)
        {
            if (target is not NamedTableReference { SchemaObject: { } name }) return;
            // UPDATE o SET ... FROM dbo.Orders o: it is dbo.Orders that is updated.
            if (name is { SchemaIdentifier: null, BaseIdentifier.Value: { } alias }
                && from?.TableReferences.SelectMany(Tables).FirstOrDefault(t => Same(t.Alias?.Value, alias)) is { } aliased)
            {
                Mark(aliased.SchemaObject, usage);
                Skip(name);
                return;
            }
            Mark(name, usage);
        }

        private static IEnumerable<NamedTableReference> Tables(TableReference table) => table switch
        {
            NamedTableReference named => [named],
            JoinTableReference join => Tables(join.FirstTableReference).Concat(Tables(join.SecondTableReference)),
            JoinParenthesisTableReference parenthesis => Tables(parenthesis.Join),
            _ => [],
        };

        public override void Visit(ExecutableProcedureReference node)
        {
            Mark(node.ProcedureReference?.ProcedureReference?.Name, ReferenceUsage.Exec);
            base.Visit(node);
        }

        public override void Visit(FunctionCall node)
        {
            base.Visit(node);
            if (node.CallTarget is not MultiPartIdentifierCallTarget { MultiPartIdentifier.Identifiers: { } before } || node.FunctionName is not { } name || XmlMethods.Contains(name.Value)) return;
            Search.Add(Piece, name.StartOffset, [.. before.Select(i => i.Value), name.Value], ReferenceUsage.Call);
        }

        public override void Visit(SchemaObjectName node)
        {
            if (!Done.Add(node) || node.BaseIdentifier is not { } name) return;
            Search.Add(Piece, name.StartOffset, [.. node.Identifiers.Select(i => i.Value)], _usages.GetValueOrDefault(node, _otherwise));
        }
    }
}
