using System.Collections.Frozen;

namespace Kiln.Data.Completion;

/// <summary>
/// Finds where statements start. T-SQL needs no semicolons, so that is a matter of words: a <c>SELECT</c> begins a statement
/// unless something before it is still waiting for one (<c>UNION</c>, <c>INSERT INTO t</c>, the end of a <c>WITH</c> list).
/// One set of rules, for the pass over the whole batch that picks the text worth lexing and for the tokens of that text.
/// </summary>
internal static class StatementFinder
{
    // Words that start a statement of their own whatever came before them.
    private static readonly FrozenSet<string>.AlternateLookup<ReadOnlySpan<char>> Starters = Set(
        "DECLARE", "CREATE", "ALTER", "DROP", "TRUNCATE", "PRINT", "USE", "RETURN", "EXEC", "EXECUTE");

    // Words that start a statement unless something is waiting for them.
    private static readonly FrozenSet<string>.AlternateLookup<ReadOnlySpan<char>> Dml = Set("SELECT", "INSERT", "UPDATE", "DELETE", "MERGE");

    // Words after which one of those continues the statement they are in (UNION SELECT, CREATE VIEW v AS SELECT, THEN UPDATE).
    private static readonly FrozenSet<string>.AlternateLookup<ReadOnlySpan<char>> Continues = Set(
        "UNION", "ALL", "INTERSECT", "EXCEPT", "AS", "FOR", "AFTER", "OF", "THEN", "OR", "AND", "NOT", "IN", "EXISTS", "ANY", "SOME", "WITH", "TO");

    // WITH SCHEMABINDING AS (…) and the like: options of the module being created, not a CTE.
    private static readonly FrozenSet<string>.AlternateLookup<ReadOnlySpan<char>> ModuleOptions = Set(
        "SCHEMABINDING", "ENCRYPTION", "RECOMPILE", "VIEW_METADATA", "NATIVE_COMPILATION", "EXECUTE");

    private static FrozenSet<string>.AlternateLookup<ReadOnlySpan<char>> Set(params string[] words) =>
        FrozenSet.ToFrozenSet(words, StringComparer.OrdinalIgnoreCase).GetAlternateLookup<ReadOnlySpan<char>>();

    /// <summary>
    /// The statement of <c>text[from..to]</c> that <paramref name="cursor"/> is in, or that it comes right after: from where the
    /// last one before the cursor starts to where the next one does.
    /// </summary>
    public static (int From, int To) Around(string text, int from, int to, int cursor)
    {
        var walk = new Walk(text, from, to, -1);
        while (walk.Next() is { } start)
        {
            if (start >= cursor) return (from, start);
            from = start;
        }
        return (from, to);
    }

    /// <summary>The offsets in <c>text[from..to]</c> where a statement starts, after the first.</summary>
    /// <param name="text">The script.</param>
    /// <param name="from">Offset to start at.</param>
    /// <param name="to">Offset to stop at.</param>
    /// <param name="bracketStart">A <c>[</c> being typed, as <see cref="SqlReader"/> takes it.</param>
    public static List<int> Starts(string text, int from, int to, int bracketStart)
    {
        var found = new List<int>();
        var walk = new Walk(text, from, to, bracketStart);
        while (walk.Next() is { } start) found.Add(start);
        return found;
    }

    private struct Walk(string text, int from, int to, int bracketStart)
    {
        private SqlReader _read = new(text, from, to, bracketStart);
        private SqlReader _before;
        private SqlReader.Kind _beforeKind = SqlReader.Kind.End;

        // A WITH list whose statement has not come yet; an INSERT whose rows have not.
        private bool _with, _insert;

        /// <summary>Offset of the next word that starts a statement, or null.</summary>
        public int? Next()
        {
            while (true)
            {
                var kind = _read.Next();
                if (kind == SqlReader.Kind.End) return null;
                var starts = kind == SqlReader.Kind.Word && Starts();
                var first = _beforeKind == SqlReader.Kind.End;
                (_before, _beforeKind) = (_read, kind);
                if (starts && !first) return _read.Start;
            }
        }

        private bool Starts()
        {
            var after = _beforeKind;
            // A semicolon, or the colon of a label.
            var terminated = after == SqlReader.Kind.Punct && (_before.Is(';') || _before.Is(':'));
            var afterWord = after == SqlReader.Kind.Word;

            if (Dml.Contains(_read.Text))
            {
                // What closes the WITH list, or an INSERT's target, is followed by the rest of the same statement.
                var closes = after == SqlReader.Kind.Punct && _before.Is(')');
                if (!terminated)
                {
                    if (_with && closes) return Began(continues: true);
                    if (_insert && _read.Is("SELECT")) { _insert = false; return false; }
                    // After any other punctuation (an open parenthesis, a comma, an operator) it is part of the sentence.
                    if (after == SqlReader.Kind.Punct && !closes) return false;
                    if (afterWord && Continues.Contains(_before.Text)) return false;
                    // ON DELETE CASCADE, but SET NOCOUNT ON DELETE FROM t
                    if (afterWord && _before.Is("ON") && (_read.Is("UPDATE") || _read.Is("DELETE")) && IsReferentialAction(_read)) return false;
                }
                return Began(continues: false);
            }

            if (_read.Is("WITH"))
            {
                // Inside parentheses it belongs to the query there: a derived table, or RETURN (WITH …).
                if (!BeginsCtes(_read)) return false;
                (_with, _insert) = (true, false);
                return after != SqlReader.Kind.Punct || !_before.Is('(');
            }

            if (_read.Is("VALUES") || _read.Is("DEFAULT")) _insert = false;
            if (!Starters.Contains(_read.Text)) return false;
            if (_read.Is("EXEC") || _read.Is("EXECUTE"))
            {
                // INSERT t EXEC p; WITH EXECUTE AS OWNER; GRANT EXECUTE
                if (_insert && !terminated) { _insert = false; return false; }
                if (afterWord && (_before.Is("GRANT") || _before.Is("DENY") || _before.Is("REVOKE") || _before.Is("WITH") || _before.Is("AS"))) return false;
            }
            if (afterWord && _before.Is("OR")) return false;
            (_with, _insert) = (false, false);
            return true;
        }

        // A SELECT, INSERT, UPDATE, DELETE or MERGE that is a statement, or the one a WITH list was for.
        private bool Began(bool continues)
        {
            _with = false;
            _insert = _read.Is("INSERT");
            return !continues;
        }
    }

    // After ON DELETE or ON UPDATE of a foreign key: CASCADE, NO ACTION, SET NULL, SET DEFAULT.
    private static bool IsReferentialAction(SqlReader read) =>
        read.Next() == SqlReader.Kind.Word && (read.Is("CASCADE") || read.Is("NO") || read.Is("SET"));

    // After WITH: name [(columns)] AS ( … which is what tells a list of CTEs from WITH (NOLOCK) and WITH RECOMPILE.
    private static bool BeginsCtes(SqlReader read)
    {
        var kind = read.Next();
        if (kind is not (SqlReader.Kind.Word or SqlReader.Kind.Quoted)) return false;
        if (kind == SqlReader.Kind.Word && (ModuleOptions.Contains(read.Text) || read.Is("XMLNAMESPACES"))) return read.Is("XMLNAMESPACES");
        kind = read.Next();
        if (kind == SqlReader.Kind.Punct && read.Is('('))
        {
            if (!read.SkipParentheses()) return false;
            kind = read.Next();
        }
        return kind == SqlReader.Kind.Word && read.Is("AS") && read.Next() == SqlReader.Kind.Punct && read.Is('(');
    }
}
