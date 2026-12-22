namespace Kiln.Data.Completion;

/// <summary>
/// What the editor assists (go to definition, hover, expanding <c>*</c>, signature help) need to know about a place in a
/// script: its tokens, the statement around it and what that statement reads from. It is the same reading of the script the
/// completer does (<see cref="SqlScanner"/> picks the window, <see cref="ScopeBuilder"/> finds the sources), so a name means
/// the same thing to all of them.
/// </summary>
internal sealed class SqlContext
{
    private Dictionary<string, IReadOnlyList<SchemaColumn>>? _temps;

    private SqlContext(string text, int cursor, SchemaSnapshot schema, RemoteAccess remote, ScanProbe probe, SqlWindow window)
    {
        Text = text;
        Cursor = cursor;
        Schema = schema;
        Remote = remote;
        Probe = probe;
        W = window;
        Builder = new ScopeBuilder(window, schema, TempColumns, remote);
        Root = Builder.Statement(0, 0);
    }

    public string Text { get; }

    public int Cursor { get; }

    public SchemaSnapshot Schema { get; }

    public RemoteAccess Remote { get; }

    public ScanProbe Probe { get; }

    public SqlWindow W { get; }

    public ScopeBuilder Builder { get; }

    /// <summary>First token of the statement <see cref="Select"/> chose.</summary>
    public int StmtFrom { get; private set; }

    /// <summary>One past its last token.</summary>
    public int StmtTo { get; private set; }

    /// <summary>The statement's scope tree.</summary>
    public Scope Root { get; private set; }

    /// <summary>Lexes the statement around <paramref name="cursor"/>. A bracket the cursor is inside is read as the name it is, not as what completion does with one being typed.</summary>
    public static SqlContext Create(string text, int cursor, SchemaSnapshot schema, IRemoteSchemas? remote)
    {
        cursor = Math.Clamp(cursor, 0, text.Length);
        var probe = SqlScanner.Probe(text, cursor);
        var window = SqlWindow.Lex(text, probe.WindowStart, probe.WindowEnd, -1, cursor);
        return new SqlContext(text, cursor, schema, new RemoteAccess(remote, schema), probe, window);
    }

    /// <summary>Makes the statement holding token <paramref name="token"/> the one scopes are found in.</summary>
    public void Select(int token)
    {
        var starts = Builder.StatementStarts();
        StmtFrom = 0;
        StmtTo = W.Count;
        if (token >= 0)
        {
            var k = starts.FindLastIndex(s => s <= token);
            StmtFrom = starts[Math.Max(0, k)];
            StmtTo = k + 1 < starts.Count ? starts[k + 1] : W.Count;
        }
        Root = Builder.Statement(StmtFrom, StmtTo);
    }

    /// <summary>The innermost scope holding token <paramref name="token"/>, in the statement chosen by <see cref="Select"/>.</summary>
    public Scope ScopeAt(int token) => ScopeBuilder.Innermost(Root, token);

    /// <summary>
    /// The token the offset <paramref name="offset"/> is in or at the end of, or -1. Between two tokens that touch (<c>p|.Name</c>)
    /// a name wins over the dot, and at the start of a name after a dot the name wins, so the word the user is on is the one found.
    /// </summary>
    public int TokenAt(int offset)
    {
        var best = -1;
        for (var i = 0; i < W.Count; i++)
        {
            var t = W[i];
            if (t.Start > offset) break;
            if (t.End < offset) continue;
            var isName = t.Kind is Tk.Word or Tk.Quoted or Tk.Var;
            // Cursor strictly inside a token: that one. Touching two: a name over punctuation.
            if (t.Start < offset && offset < t.End) return i;
            if (best < 0 || (isName && W[best].Kind is not (Tk.Word or Tk.Quoted or Tk.Var))) best = i;
        }
        return best;
    }

    /// <summary>
    /// The chain of names (<c>db.schema.table</c>, any part empty for <c>db..table</c>) token <paramref name="token"/> is part of, as
    /// its parts, the token range and which part the token is; null when it is not a name.
    /// </summary>
    public NameChain? ChainAt(int token)
    {
        if (token < 0 || !W.IsName(token)) return null;
        var first = token;
        while (true)
        {
            if (W.IsPunct(first - 1, '.') && W.IsName(first - 2)) first -= 2;
            // db..table: an empty schema between two dots.
            else if (W.IsPunct(first - 1, '.') && W.IsPunct(first - 2, '.') && W.IsName(first - 3)) first -= 3;
            else break;
        }
        var parts = new List<string>();
        var at = -1;
        var i = first;
        var last = first;
        while (true)
        {
            if (W.IsName(i))
            {
                if (i == token) at = parts.Count;
                parts.Add(W.Name(i));
                last = i;
                i++;
            }
            else break;
            if (!W.IsPunct(i, '.')) break;
            i++;
            if (W.IsPunct(i, '.')) { parts.Add(""); i++; }
            if (!W.IsName(i)) break;
        }
        return at < 0 ? null : new NameChain(parts, first, last, at);
    }

    /// <summary>The columns a script gives a <c>#temp</c> table or table variable, or null when it does not define it.</summary>
    public IReadOnlyList<SchemaColumn>? TempColumns(string name) => Temps().TryGetValue(name, out var c) ? c : null;

    // Found by lexing the script before the window (a temp table outlives its batch), which only happens when one is in play.
    private Dictionary<string, IReadOnlyList<SchemaColumn>> Temps()
    {
        if (_temps is not null) return _temps;
        _temps = new(StringComparer.OrdinalIgnoreCase);
        var from = Math.Max(0, Probe.WindowStart - 60_000);
        var to = Probe.WindowEnd;
        var span = Text.AsSpan(from, to - from);
        if (!span.Contains('#') && !span.Contains("TABLE", StringComparison.OrdinalIgnoreCase)) return _temps;
        TempTableFinder.Find(SqlWindow.Lex(Text, from, to, -1, Cursor), Schema, _temps);
        return _temps;
    }
}

/// <summary>A dotted name in a script: its parts, where it is in the tokens, and which part the cursor's token is.</summary>
/// <param name="Parts">The parts, unquoted; an empty one for <c>db..table</c>.</param>
/// <param name="First">Index of the first token.</param>
/// <param name="Last">Index of the last token.</param>
/// <param name="At">Index in <paramref name="Parts"/> of the part the cursor is on.</param>
internal sealed record NameChain(List<string> Parts, int First, int Last, int At);
