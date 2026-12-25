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

    /// <summary>
    /// Compiles the body of the procedure or scalar function <paramref name="lookup"/> describes, to run in a frame of its own;
    /// null with <paramref name="reason"/> when it cannot be stepped into (a CLR or natively compiled module, an encrypted one,
    /// a table-valued function), and is then run as one step.
    /// </summary>
    /// <param name="lookup">The module, as the server described it.</param>
    /// <param name="nestLevel">The frame's depth, 1 for a module the script calls: <c>@@NESTLEVEL</c> inside it.</param>
    /// <param name="tag">Makes the temp tables standing in for its table variables unique to this frame.</param>
    /// <param name="reason">Why it cannot be stepped into.</param>
    public static DebugProgram? CompileModule(ModuleLookup lookup, int nestLevel, string tag, out string? reason)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        reason = lookup switch
        {
            { IsSystem: true } => "it is a system procedure",
            { Type: "PC" or "FS" or "FT" or "TA" } => "it is a CLR module",
            { Type: "IF" or "TF" } => "it is a table-valued function",
            { Type: not ("P" or "FN") } => "it is not a procedure or scalar function",
            { NativelyCompiled: true } => "it is natively compiled",
            { Definition: null } => "its definition is not available (encrypted, or no permission to see it)",
            _ => null,
        };
        if (reason is not null) return null;

        var definition = lookup.Definition!;
        var fragment = ScriptParsers.Create().Parse(new StringReader(definition), out var errors);
        if (errors.Count > 0)
        {
            reason = $"its definition does not parse (line {errors[0].Line}: {errors[0].Message})";
            return null;
        }
        var statement = ((TSqlScript)fragment).Batches.SelectMany(b => b.Statements).OfType<ProcedureStatementBodyBase>().FirstOrDefault();
        string returnType;
        bool isFunction;
        switch (statement)
        {
            case ProcedureStatementBody { MethodSpecifier: null, ProcedureReference.Number: null, StatementList: not null } proc:
                if (proc.Options.Any(o => o.OptionKind == ProcedureOptionKind.NativeCompilation)) { reason = "it is natively compiled"; return null; }
                returnType = "int";
                isFunction = false;
                break;
            case FunctionStatementBody { MethodSpecifier: null, ReturnType: ScalarFunctionReturnType scalar, StatementList: not null }:
                returnType = definition.Substring(scalar.DataType.StartOffset, scalar.DataType.FragmentLength);
                isFunction = true;
                break;
            default:
                reason = "its body is not one the debugger can run";
                return null;
        }

        var defaults = ParameterDefaults.Parse(definition);
        var parameters = statement.Parameters.Select(p => new ModuleParameter(
            p.VariableName.Value, definition.Substring(p.DataType.StartOffset, p.DataType.FragmentLength),
            defaults.TryGetValue(p.VariableName.Value, out var d) ? d : null,
            p.Modifier == ParameterModifier.Output, p.Modifier == ParameterModifier.ReadOnly)).ToImmutableArray();

        var body = statement.StatementList.Statements;
        var scan = new ModuleScan();
        foreach (var b in body) b.Accept(scan);

        var builder = new Builder(1, 0, tag, new SqlRewriter.ModuleScope(nestLevel, lookup.ObjectId));
        var cleanup = builder.ModuleBody(definition, fragment.ScriptTokenStream, body, scan.CreatedTemps.Distinct(StringComparer.OrdinalIgnoreCase));
        if (builder.Errors.Count > 0)
        {
            reason = builder.Errors[0];
            return null;
        }
        var module = new DebugModule(DebugModule.KeyOf(lookup.Database, lookup.Schema, lookup.Name), lookup.Database, lookup.Schema, lookup.Name,
            lookup.ObjectId, isFunction, definition, parameters, returnType, cleanup, scan.SetsOptions);
        return builder.Build() with { Name = module.DisplayName, Module = module };
    }

    // What a module's body does that its return has to undo: temp tables it creates, session options it sets.
    private sealed class ModuleScan : TSqlFragmentVisitor
    {
        public List<string> CreatedTemps { get; } = [];

        public bool SetsOptions { get; private set; }

        public override void Visit(CreateTableStatement node) => Add(node.SchemaObjectName);

        public override void Visit(SelectStatement node)
        {
            if (node.Into is { } into) Add(into);
        }

        public override void Visit(SetOnOffStatement node) => SetsOptions = true;

        private void Add(SchemaObjectName name)
        {
            var table = name.BaseIdentifier.Value;
            if (table.StartsWith('#') && !table.StartsWith("##", StringComparison.Ordinal)) CreatedTemps.Add(table);
        }
    }

    private sealed class Builder(int runStartLine, int runStartColumn, string tag, SqlRewriter.ModuleScope? scope = null)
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
            Begin(index, batch.Text, ScriptLines.BatchStart(runStartLine, batch.StartLine));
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
            Finish(batch.Repeat, Cleanup.Sql(_localCursors, _batchTables));
        }

        /// <summary>A module's body as the one batch of the program; returns what its return must remove.</summary>
        public string? ModuleBody(string definition, IList<TSqlParserToken> tokens, IList<TSqlStatement> body, IEnumerable<string> createdTemps)
        {
            Begin(0, definition, 1);
            _tokens = tokens;
            _tables = TableVariables(body);
            foreach (var s in body) Emit(s);
            // A module's local cursors and table variables go when its frame returns, however it returns: the return does it.
            var cleanup = Cleanup.Sql(_localCursors, [.. _batchTables, .. createdTemps]);
            Finish(1, null);
            return cleanup;
        }

        private void Begin(int index, string text, int batchLine)
        {
            _batch = index;
            _text = text;
            _batchLine = batchLine;
            _lineStarts = LineStarts(_text);
            _batchFirstPc = _code.Count;
            _labels.Clear();
            _gotos.Clear();
            _returns.Clear();
            _localCursors.Clear();
            _batchTables.Clear();
        }

        private void Finish(int repeat, string? cleanup)
        {
            var end = _code.Count;
            foreach (var (pc, label, line) in _gotos)
            {
                if (_labels.TryGetValue(label, out var target)) _code[pc] = ((JumpInstruction)_code[pc]) with { Target = target };
                else Errors.Add($"Line {line}: GOTO {label}, but there is no label {label} in its batch.");
            }
            foreach (var pc in _returns) _code[pc] = ((JumpInstruction)_code[pc]) with { Target = end };
            _code.Add(new EndBatchInstruction(_batchFirstPc, repeat, cleanup) { Batch = _batch, BatchStartLine = _batchLine });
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
                case ReturnStatement { Expression: { } value } when scope is not null:
                    {
                        // A module's RETURN n: the value is evaluated by the server into the frame's return variable, then the jump.
                        var r = Rewrite(value.FirstTokenIndex, value.LastTokenIndex);
                        Add(new ExecuteInstruction($"SET {CallBinding.ReturnValue} = ({r.Sql})", [.. r.Variables, CallBinding.ReturnValue], []) { Span = SpanOf(s) });
                        _returns.Add(Add(new JumpInstruction(-1)));
                        return;
                    }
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
            var r = Rewrite(s.FirstTokenIndex, s.LastTokenIndex);
            var (call, why) = kind == StatementKind.Other ? CallIn(s) : (null, null);
            Add(new ExecuteInstruction(r.Sql, [.. r.Variables], [], kind) { Span = SpanOf(s), Call = call, NoStepReason = why, OutsideDoomed = s is CursorStatement || WritesTableVariable(s) });
        }

        private SqlRewriter.Result Rewrite(int first, int last, Func<int, string?>? replace = null) =>
            SqlRewriter.Rewrite(_tokens, first, last, _tables, replace, scope);

        // ── Calls ────────────────────────────────────────────────────────────

        // The procedure or function the statement calls in a way the debugger can step into, or why it cannot.
        private (CallInfo? Call, string? Why) CallIn(TSqlStatement s)
        {
            switch (s)
            {
                case ExecuteStatement e:
                    return ExecCall(e);
                case SetVariableStatement { AssignmentKind: AssignmentKind.Equals, Variable: { } v, Expression: { } x } when Unwrap(x) is FunctionCall f:
                    return (FunctionCall(f, v.Name), null);
                case SelectStatement { Into: null, QueryExpression: QuerySpecification { FromClause: null, WhereClause: null, TopRowFilter: null, GroupByClause: null, HavingClause: null } q }
                    when q.SelectElements is [SelectSetVariable { AssignmentKind: AssignmentKind.Equals } set] && Unwrap(set.Expression) is FunctionCall f:
                    return (FunctionCall(f, set.Variable.Name), null);
            }
            return (null, null);
        }

        private (CallInfo?, string?) ExecCall(ExecuteStatement e)
        {
            var spec = e.ExecuteSpecification;
            if (spec.LinkedServer is not null) return (null, "EXEC … AT runs on a linked server");
            if (spec.ExecutableEntity is ExecutableStringList) return (null, "dynamic SQL (EXEC of a string) runs as one step");
            if (spec.ExecutableEntity is not ExecutableProcedureReference p) return (null, null);
            if (p.AdHocDataSource is not null) return (null, "OPENDATASOURCE runs on another server");
            if (p.ProcedureReference?.ProcedureReference is not { } reference) return (null, "the procedure's name is in a variable");
            var name = reference.Name;
            if (name.ServerIdentifier is not null) return (null, $"{name.ServerIdentifier.Value} is a linked server");
            if (reference.Number is not null) return (null, "numbered procedures cannot be stepped into");
            if (name.BaseIdentifier.Value.Equals("sp_executesql", StringComparison.OrdinalIgnoreCase)) return (null, "dynamic SQL (sp_executesql) runs as one step");
            if (e.Options.Count > 0) return (null, "EXEC … WITH options runs as one step");
            var args = ImmutableArray.CreateBuilder<CallArgument>();
            foreach (var a in p.Parameters)
            {
                var parameter = a.Variable?.Name;
                if (a.ParameterValue is DefaultLiteral)
                {
                    args.Add(new CallArgument(parameter, "", [], IsDefault: true));
                    continue;
                }
                var r = Rewrite(a.ParameterValue.FirstTokenIndex, a.ParameterValue.LastTokenIndex);
                var output = a.IsOutput && a.ParameterValue is VariableReference v ? v.Name : null;
                args.Add(new CallArgument(parameter, r.Sql, [.. r.Variables], OutputVariable: output));
            }
            return (new CallInfo(name.DatabaseIdentifier?.Value, name.SchemaIdentifier?.Value, name.BaseIdentifier.Value, args.ToImmutable(), false, spec.Variable?.Name), null);
        }

        // A user scalar function is always called with its schema: dbo.f(…), or db.dbo.f(…).
        private CallInfo? FunctionCall(FunctionCall f, string target)
        {
            if (f.CallTarget is not MultiPartIdentifierCallTarget { MultiPartIdentifier.Identifiers: { Count: 1 or 2 } ids } || f.OverClause is not null) return null;
            var args = ImmutableArray.CreateBuilder<CallArgument>();
            foreach (var a in f.Parameters)
            {
                if (a is DefaultLiteral) { args.Add(new CallArgument(null, "", [], IsDefault: true)); continue; }
                var r = Rewrite(a.FirstTokenIndex, a.LastTokenIndex);
                args.Add(new CallArgument(null, r.Sql, [.. r.Variables]));
            }
            var database = ids.Count == 2 ? ids[0].Value : null;
            return new CallInfo(database, ids[^1].Value, f.FunctionName.Value, args.ToImmutable(), true, target);
        }

        private static ScalarExpression Unwrap(ScalarExpression x)
        {
            while (x is ParenthesisExpression p) x = p.Expression;
            return x;
        }

        private void EmitIf(IfStatement i)
        {
            var pred = Rewrite(i.Predicate.FirstTokenIndex, i.Predicate.LastTokenIndex);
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
            var pred = Rewrite(w.Predicate.FirstTokenIndex, w.Predicate.LastTokenIndex);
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
            var r = Rewrite(d.FirstTokenIndex, d.LastTokenIndex);
            var own = declares.Select(v => v.Name.ToLowerInvariant()).ToHashSet();
            Add(new ExecuteInstruction(r.Sql, [.. r.Variables.Where(v => !own.Contains(v))], [.. declares]) { Span = SpanOf(d) });
        }

        // A table variable lives as long as its batch, and each statement is a batch of its own here: a temp table stands in for it.
        private void EmitTableVariable(DeclareTableVariableStatement t)
        {
            var name = t.Body.VariableName.Value;
            var temp = _tables[name.ToLowerInvariant()];
            var table = Find(t.FirstTokenIndex, t.LastTokenIndex, TSqlTokenType.Table);
            var r = Rewrite(t.FirstTokenIndex, t.LastTokenIndex,
                i => i == t.FirstTokenIndex ? "CREATE TABLE " + temp : i <= table ? "" : null);
            Add(new ExecuteInstruction(r.Sql, [.. r.Variables], [new DeclaredVariable(name, "TABLE", false)], StatementKind.TableDeclare, (name.ToLowerInvariant(), temp)) { Span = SpanOf(t), OutsideDoomed = true });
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
            var r = Rewrite(c.FirstTokenIndex, c.LastTokenIndex, replace);
            Add(new ExecuteInstruction(r.Sql, [.. r.Variables], []) { Span = SpanOf(c), OutsideDoomed = true });
        }

        // INSERT, UPDATE, DELETE or MERGE of a table variable, by its name or by an alias (UPDATE t … FROM @t t).
        private static bool WritesTableVariable(TSqlStatement s)
        {
            DataModificationSpecification? change = s switch
            {
                InsertStatement i => i.InsertSpecification,
                UpdateStatement u => u.UpdateSpecification,
                DeleteStatement d => d.DeleteSpecification,
                MergeStatement m => m.MergeSpecification,
                _ => null,
            };
            if (change?.Target is VariableTableReference) return true;
            if (change is not UpdateDeleteSpecificationBase { FromClause: { } from, Target: NamedTableReference { SchemaObject: { Identifiers: [{ Value: var alias }] } } }) return false;
            var aliases = new TableVariableAliasVisitor();
            from.Accept(aliases);
            return aliases.Names.Contains(alias);
        }

        private sealed class TableVariableAliasVisitor : TSqlFragmentVisitor
        {
            public HashSet<string> Names { get; } = new(StringComparer.OrdinalIgnoreCase);

            public override void Visit(VariableTableReference node)
            {
                if (node.Alias?.Value is { } alias) Names.Add(alias);
            }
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
