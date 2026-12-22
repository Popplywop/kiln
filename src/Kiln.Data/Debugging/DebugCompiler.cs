using System.Collections.Immutable;
using Kiln.Data.Scripting;

using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Kiln.Data.Debugging;

/// <summary>What compiling a script for the debugger gave: a program, or why there is none.</summary>
/// <param name="Program">The program, or null when <paramref name="Errors"/> says why not.</param>
/// <param name="Errors">Parse errors, and what the debugger does not support, each with its editor line.</param>
public sealed record DebugCompilation(DebugProgram? Program, IReadOnlyList<string> Errors);

/// <summary>
/// Compiles a script into a <see cref="DebugProgram"/>. ScriptDom parses it; control flow becomes instructions Kiln
/// runs, and every other statement becomes one instruction sent to the server as written (rewritten only where a
/// statement on its own would mean something else: see <see cref="SqlRewriter"/>). Pure.
/// </summary>
public static class DebugCompiler
{
    /// <summary>Compiles <paramref name="script"/>.</summary>
    /// <param name="script">The text to debug (the buffer, or the selection).</param>
    /// <param name="startLine">Editor line of the first line of <paramref name="script"/>.</param>
    /// <param name="startColumn">Editor column of its first character, for a selection that starts inside a line.</param>
    /// <param name="tag">Makes the temp tables standing in for table variables unique to this debug session.</param>
    public static DebugCompilation Compile(string script, int startLine = 1, int startColumn = 0, string tag = "0")
    {
        ArgumentNullException.ThrowIfNull(script);
        var builder = new Builder(startLine, startColumn, tag);
        var batches = BatchSplitter.Split(script);
        for (var i = 0; i < batches.Count; i++) builder.Batch(i, batches[i]);
        if (builder.Errors.Count > 0) return new DebugCompilation(null, builder.Errors);
        return new DebugCompilation(builder.Build(), []);
    }

    private sealed class Builder(int runStartLine, int runStartColumn, string tag)
    {
        private readonly List<Instruction> _code = [];
        private readonly List<string> _cursors = [];
        private readonly List<string> _tempTables = [];
        // TRY blocks are numbered while their CATCH is not yet placed; the numbers become program counters at the end.
        private readonly List<int> _catchOf = [];
        private ImmutableArray<int> _handlers = [];
        private int _catchDepth;
        private int _tableCount;

        public List<string> Errors { get; } = [];

        // Per batch.
        private IList<TSqlParserToken> _tokens = [];
        private string _text = "";
        private int[] _lineStarts = [];
        private int _batchLine;
        private int _batch;
        private int _batchFirstPc;
        private readonly Stack<(List<int> Breaks, int Continue)> _loops = new();
        private readonly Dictionary<string, int> _labels = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<(int Pc, string Label, int Line)> _gotos = [];
        private readonly List<int> _returns = [];
        private Dictionary<string, string> _tables = [];
        private readonly List<string> _localCursors = [];
        private readonly List<string> _batchTables = [];

        public void Batch(int index, ScriptBatch batch)
        {
            _batch = index;
            _text = batch.Text;
            _batchLine = ScriptLines.BatchStart(runStartLine, batch.StartLine);
            _lineStarts = LineStarts(_text);
            _batchFirstPc = _code.Count;
            _labels.Clear();
            _gotos.Clear();
            _returns.Clear();
            _localCursors.Clear();
            _batchTables.Clear();

            var parser = ScriptParsers.Create();
            var fragment = parser.Parse(new StringReader(_text), out var errors);
            if (errors.Count > 0)
            {
                foreach (var e in errors.Take(5)) Errors.Add($"Line {_batchLine + e.Line - 1}: {e.Message}");
                return;
            }
            _tokens = fragment.ScriptTokenStream;
            var statements = ((TSqlScript)fragment).Batches.SelectMany(b => b.Statements).ToList();
            _tables = TableVariables(statements);

            foreach (var s in statements) Emit(s);

            var end = _code.Count;
            foreach (var (pc, label, line) in _gotos)
            {
                if (_labels.TryGetValue(label, out var target)) _code[pc] = ((JumpInstruction)_code[pc]) with { Target = target };
                else Errors.Add($"Line {line}: GOTO {label}, but there is no label {label} in its batch.");
            }
            foreach (var pc in _returns) _code[pc] = ((JumpInstruction)_code[pc]) with { Target = end };
            var cleanup = Cleanup.Sql(_localCursors, _batchTables);
            _code.Add(new EndBatchInstruction(_batchFirstPc, batch.Repeat, cleanup) { Batch = index, BatchStartLine = _batchLine });
            for (var pc = _batchFirstPc; pc < _code.Count; pc++) _code[pc] = _code[pc] with { BatchEnd = end };
        }

        public DebugProgram Build()
        {
            var code = _code.Select(i => i.Handlers.IsEmpty ? i : i with { Handlers = [.. i.Handlers.Select(h => _catchOf[h])] });
            return new DebugProgram([.. code], [.. _cursors.Distinct(StringComparer.OrdinalIgnoreCase)], [.. _tempTables]);
        }

        // ── Statements ───────────────────────────────────────────────────────

        private void Emit(TSqlStatement s)
        {
            switch (s)
            {
                case BeginEndAtomicBlockStatement:
                    Refuse(s, "BEGIN ATOMIC blocks (natively compiled modules) cannot be debugged.");
                    return;
                case BeginEndBlockStatement block:
                    foreach (var inner in block.StatementList.Statements) Emit(inner);
                    return;
                case IfStatement i:
                    EmitIf(i);
                    return;
                case WhileStatement w:
                    EmitWhile(w);
                    return;
                case BreakStatement:
                    if (_loops.Count == 0) { Refuse(s, "BREAK outside a WHILE loop."); return; }
                    _loops.Peek().Breaks.Add(Add(new JumpInstruction(-1) { Span = SpanOf(s) }));
                    return;
                case ContinueStatement:
                    if (_loops.Count == 0) { Refuse(s, "CONTINUE outside a WHILE loop."); return; }
                    Add(new JumpInstruction(_loops.Peek().Continue) { Span = SpanOf(s) });
                    return;
                case TryCatchStatement t:
                    EmitTry(t);
                    return;
                case ReturnStatement:
                    _returns.Add(Add(new JumpInstruction(-1) { Span = SpanOf(s) }));
                    return;
                case GoToStatement g:
                    _gotos.Add((Add(new JumpInstruction(-1) { Span = SpanOf(s) }), g.LabelName.Value, SpanOf(s).StartLine));
                    return;
                case LabelStatement l:
                    _labels[l.Value.TrimEnd(':').Trim()] = _code.Count;
                    return;
                case ThrowStatement { ErrorNumber: null }:
                    if (_catchDepth == 0) { Refuse(s, "THROW without arguments is not allowed outside a CATCH block."); return; }
                    Add(new RethrowInstruction { Span = SpanOf(s) });
                    return;
                case DeclareVariableStatement d:
                    EmitDeclare(d);
                    return;
                case DeclareTableVariableStatement t:
                    EmitTableVariable(t);
                    return;
                case DeclareCursorStatement c:
                    EmitCursor(c);
                    return;
                case CommitTransactionStatement:
                    EmitStatement(s, StatementKind.Commit);
                    return;
                case RollbackTransactionStatement { Name: null }:
                    EmitStatement(s, StatementKind.Rollback);
                    return;
                // These must be the first statement of their batch, so they are sent alone, as written.
                case ProcedureStatementBodyBase or ViewStatementBody or CreateSchemaStatement:
                    Add(new ExecuteInstruction(_text.Substring(s.StartOffset, s.FragmentLength), [], [], StatementKind.Raw) { Span = SpanOf(s) });
                    return;
                default:
                    EmitStatement(s, StatementKind.Other);
                    return;
            }
        }

        private void EmitStatement(TSqlStatement s, StatementKind kind)
        {
            var r = SqlRewriter.Rewrite(_tokens, s.FirstTokenIndex, s.LastTokenIndex, _tables);
            Add(new ExecuteInstruction(r.Sql, [.. r.Variables], [], kind) { Span = SpanOf(s) });
        }

        private void EmitIf(IfStatement i)
        {
            var pred = SqlRewriter.Rewrite(_tokens, i.Predicate.FirstTokenIndex, i.Predicate.LastTokenIndex, _tables);
            var test = Add(new ConditionInstruction(pred.Sql, [.. pred.Variables], -1, -1) { Span = SpanOf(i, i.Predicate) });
            Emit(i.ThenStatement);
            int falseTarget;
            if (i.ElseStatement is { } otherwise)
            {
                var skip = Add(new JumpInstruction(-1));
                falseTarget = _code.Count;
                Emit(otherwise);
                _code[skip] = ((JumpInstruction)_code[skip]) with { Target = _code.Count };
            }
            else
            {
                falseTarget = _code.Count;
            }
            _code[test] = ((ConditionInstruction)_code[test]) with { FalseTarget = falseTarget, ExitTarget = _code.Count };
        }

        private void EmitWhile(WhileStatement w)
        {
            var pred = SqlRewriter.Rewrite(_tokens, w.Predicate.FirstTokenIndex, w.Predicate.LastTokenIndex, _tables);
            var test = Add(new ConditionInstruction(pred.Sql, [.. pred.Variables], -1, -1) { Span = SpanOf(w, w.Predicate) });
            var breaks = new List<int>();
            _loops.Push((breaks, test));
            Emit(w.Statement);
            _loops.Pop();
            Add(new JumpInstruction(test));
            var after = _code.Count;
            foreach (var b in breaks) _code[b] = ((JumpInstruction)_code[b]) with { Target = after };
            _code[test] = ((ConditionInstruction)_code[test]) with { FalseTarget = after, ExitTarget = after };
        }

        private void EmitTry(TryCatchStatement t)
        {
            var id = _catchOf.Count;
            _catchOf.Add(-1);
            var outer = _handlers;
            _handlers = _handlers.Add(id);
            foreach (var s in t.TryStatements.Statements) Emit(s);
            _handlers = outer;
            var skip = Add(new JumpInstruction(-1));
            _catchOf[id] = _code.Count;
            _catchDepth++;
            Add(new NopInstruction());
            foreach (var s in t.CatchStatements.Statements) Emit(s);
            _catchDepth--;
            _code[skip] = ((JumpInstruction)_code[skip]) with { Target = _code.Count };
        }

        private void EmitDeclare(DeclareVariableStatement d)
        {
            var declares = new List<DeclaredVariable>();
            foreach (var e in d.Declarations)
            {
                var type = e.DataType is null ? "" : _text.Substring(e.DataType.StartOffset, e.DataType.FragmentLength);
                if (type.Trim().Equals("cursor", StringComparison.OrdinalIgnoreCase))
                {
                    Refuse(d, $"Cursor variables ({e.VariableName.Value} CURSOR) are not supported by the debugger yet; use a named cursor.");
                    return;
                }
                declares.Add(new DeclaredVariable(e.VariableName.Value, type, e.Value is not null));
            }
            if (declares.All(v => !v.HasValue))
            {
                Add(new ExecuteInstruction("", [], [.. declares], StatementKind.LocalDeclare) { Span = SpanOf(d) });
                return;
            }
            var r = SqlRewriter.Rewrite(_tokens, d.FirstTokenIndex, d.LastTokenIndex, _tables);
            var own = declares.Select(v => v.Name.ToLowerInvariant()).ToHashSet();
            Add(new ExecuteInstruction(r.Sql, [.. r.Variables.Where(v => !own.Contains(v))], [.. declares]) { Span = SpanOf(d) });
        }

        // A table variable lives as long as its batch, and each statement is a batch of its own here: a temp table stands in for it.
        private void EmitTableVariable(DeclareTableVariableStatement t)
        {
            var name = t.Body.VariableName.Value;
            var temp = _tables[name.ToLowerInvariant()];
            var table = Find(t.FirstTokenIndex, t.LastTokenIndex, TSqlTokenType.Table);
            var r = SqlRewriter.Rewrite(_tokens, t.FirstTokenIndex, t.LastTokenIndex, _tables,
                i => i == t.FirstTokenIndex ? "CREATE TABLE " + temp : i <= table ? "" : null);
            Add(new ExecuteInstruction(r.Sql, [.. r.Variables], [new DeclaredVariable(name, "TABLE", false)], StatementKind.TableDeclare, (name.ToLowerInvariant(), temp)) { Span = SpanOf(t) });
            _batchTables.Add(temp);
            _tempTables.Add(temp);
        }

        // A LOCAL cursor (or one local by the database's default) would be gone by the next statement: it is declared GLOBAL,
        // and deallocated where the batch ends when the script asked for LOCAL.
        private void EmitCursor(DeclareCursorStatement c)
        {
            var name = c.Name.Value;
            _cursors.Add(name);
            var cursorToken = Find(c.FirstTokenIndex, c.LastTokenIndex, TSqlTokenType.Cursor);
            var options = c.CursorDefinition?.Options ?? [];
            var local = options.FirstOrDefault(o => o.OptionKind == CursorOptionKind.Local);
            var global = options.Any(o => o.OptionKind == CursorOptionKind.Global);
            // ISO syntax (DECLARE c INSENSITIVE SCROLL CURSOR) puts its options before CURSOR and takes no scope.
            var iso = options.Any(o => o.FirstTokenIndex < cursorToken);
            Func<int, string?>? replace = null;
            if (local is not null)
            {
                _localCursors.Add(name);
                replace = i => i == local.FirstTokenIndex ? "GLOBAL" : null;
            }
            else if (!global && !iso && cursorToken >= 0)
            {
                replace = i => i == cursorToken ? _tokens[i].Text + " GLOBAL" : null;
            }
            var r = SqlRewriter.Rewrite(_tokens, c.FirstTokenIndex, c.LastTokenIndex, _tables, replace);
            Add(new ExecuteInstruction(r.Sql, [.. r.Variables], []) { Span = SpanOf(c) });
        }

        private Dictionary<string, string> TableVariables(IEnumerable<TSqlStatement> statements)
        {
            var found = new Dictionary<string, string>();
            var visitor = new TableVariableVisitor();
            foreach (var s in statements) s.Accept(visitor);
            foreach (var name in visitor.Names)
            {
                var key = name.ToLowerInvariant();
                if (found.ContainsKey(key)) continue;
                var safe = new string([.. name.Skip(1).Where(ch => char.IsAsciiLetterOrDigit(ch) || ch == '_').Take(40)]);
                found[key] = $"#kiln_dbg_t_{tag}_{_tableCount++}_{safe}";
            }
            return found;
        }

        private sealed class TableVariableVisitor : TSqlFragmentVisitor
        {
            public List<string> Names { get; } = [];

            public override void Visit(DeclareTableVariableBody node) => Names.Add(node.VariableName.Value);
        }

        // ── Helpers ──────────────────────────────────────────────────────────

        private int Add(Instruction i)
        {
            _code.Add(i with { Handlers = _handlers, CatchDepth = _catchDepth, Batch = _batch, BatchStartLine = _batchLine });
            return _code.Count - 1;
        }

        private void Refuse(TSqlFragment f, string why) => Errors.Add($"Line {SpanOf(f).StartLine}: {why}");

        private int Find(int first, int last, TSqlTokenType type)
        {
            for (var i = first; i <= last; i++)
                if (_tokens[i].TokenType == type) return i;
            return -1;
        }

        private SourceSpan SpanOf(TSqlFragment f) => SpanOf(f, f);

        // From the start of `from` to the end of `to`: an IF is its keyword and predicate, not its branches.
        private SourceSpan SpanOf(TSqlFragment from, TSqlFragment to)
        {
            var (startLine, startCol) = Position(from.StartOffset);
            var (endLine, endCol) = Position(to.StartOffset + to.FragmentLength);
            return new SourceSpan(startLine, endLine, startCol, endCol);
        }

        private (int Line, int Column) Position(int offset)
        {
            var row = Array.BinarySearch(_lineStarts, offset);
            if (row < 0) row = ~row - 1;
            var line = _batchLine + row;
            var col = offset - _lineStarts[row];
            if (line == runStartLine) col += runStartColumn;
            return (line, col);
        }

        private static int[] LineStarts(string text)
        {
            var starts = new List<int> { 0 };
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] == '\n') starts.Add(i + 1);
                else if (text[i] == '\r' && (i + 1 >= text.Length || text[i + 1] != '\n')) starts.Add(i + 1);
            }
            return [.. starts];
        }
    }
}
