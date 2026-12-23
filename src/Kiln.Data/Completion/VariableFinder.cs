using System.Text;

namespace Kiln.Data.Completion;

/// <summary>A variable or parameter a script declares.</summary>
/// <param name="Name">Its name as declared, <c>@</c> and all.</param>
/// <param name="Type">Its type as written (<c>decimal(10, 2)</c>, <c>TABLE</c>), or empty while it has none yet.</param>
internal readonly record struct DeclaredName(string Name, string Type)
{
    /// <summary>A table variable: it goes where a table does, and nowhere else.</summary>
    public bool IsTable => Type.Equals("TABLE", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Finds the variables that can be used at a position: those a <c>DECLARE</c> before it in the same batch names, and the
/// parameters of the procedure or function the batch creates. T-SQL gives a variable the rest of its batch, whatever block
/// it was declared in, so order is all that matters.
/// <para>
/// A batch can be thousands of lines and this runs as the user types, so it reads the characters itself, as
/// <see cref="SqlScanner"/> does, and allocates only for what it finds.
/// </para>
/// </summary>
internal static class VariableFinder
{
    // Words that begin a statement, and so end a DECLARE that has no semicolon.
    private static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> Statements = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "SELECT", "INSERT", "UPDATE", "DELETE", "MERGE", "WITH", "SET", "IF", "ELSE", "WHILE", "BEGIN", "END", "BREAK", "CONTINUE", "GOTO", "RETURN",
        "PRINT", "RAISERROR", "THROW", "EXEC", "EXECUTE", "OPEN", "FETCH", "CLOSE", "DEALLOCATE", "CREATE", "ALTER", "DROP", "TRUNCATE", "DECLARE",
        "COMMIT", "ROLLBACK", "SAVE", "USE", "WAITFOR", "GRANT", "REVOKE", "DENY",
    }.GetAlternateLookup<ReadOnlySpan<char>>();

    private enum Kind { End, Word, Quoted, Variable, Punct, Other }

    private enum In { Nothing, Declare, Header }

    /// <summary>
    /// The names <c>text[start..end]</c> declares, in order, a later declaration replacing an earlier one of the same name.
    /// <paramref name="naming"/> is true when a name at <paramref name="end"/> would be another declaration: the user is
    /// inventing it, and there is nothing to suggest.
    /// </summary>
    public static List<DeclaredName> Find(string text, int start, int end, out bool naming)
    {
        var found = new List<DeclaredName>();
        var read = new Reader(text, start, end);
        var place = In.Nothing;
        var (depth, cases) = (0, 0);
        var expectsName = false;
        var creates = false;

        while (true)
        {
            var kind = read.Next();
            if (kind == Kind.End) break;
            switch (kind)
            {
                case Kind.Word:
                    var word = read.Text;
                    if (place == In.Declare)
                    {
                        // CASE … ELSE … END in a value has two of the words that otherwise begin a statement.
                        if (Is(word, "CASE")) { cases++; continue; }
                        if (cases > 0) { if (Is(word, "END")) cases--; continue; }
                        // DECLARE c CURSOR: a name without an @ is not a variable.
                        if (depth > 0 || (!expectsName && !Statements.Contains(word))) continue;
                        place = In.Nothing;
                    }
                    else if (place == In.Header)
                    {
                        if (Is(word, "AS") || Is(word, "BEGIN")) place = In.Nothing;
                        expectsName = true;
                        continue;
                    }

                    if (Is(word, "DECLARE")) (place, expectsName, depth, cases) = (In.Declare, true, 0, 0);
                    else if (Is(word, "CREATE") || Is(word, "ALTER")) creates = true;
                    else if (creates && (Is(word, "PROC") || Is(word, "PROCEDURE") || Is(word, "FUNCTION"))) (place, expectsName, creates) = (In.Header, true, false);
                    else if (!Is(word, "OR")) creates = false;
                    break;

                case Kind.Variable when place != In.Nothing && expectsName:
                    var name = read.Text.ToString();
                    var type = Type(ref read);
                    Declare(found, new DeclaredName(name, type));
                    expectsName = false;
                    break;

                case Kind.Punct when place != In.Nothing:
                    switch (read.Text[0])
                    {
                        case '(': depth++; expectsName |= place == In.Header; break;
                        case ')': depth = Math.Max(0, depth - 1); break;
                        case ',': expectsName = place == In.Header || depth == 0; break;
                        case '=': expectsName = false; break;
                        case ';': place = In.Nothing; break;
                    }
                    break;
            }
        }
        naming = place != In.Nothing && expectsName;
        return found;
    }

    // On its own, because a lambda in the loop above would allocate for every token whether or not it is reached.
    private static void Declare(List<DeclaredName> found, DeclaredName name)
    {
        found.RemoveAll(v => v.Name.Equals(name.Name, StringComparison.OrdinalIgnoreCase));
        found.Add(name);
    }

    private static bool Is(ReadOnlySpan<char> word, string keyword) => word.Equals(keyword, StringComparison.OrdinalIgnoreCase);

    // The type after a variable's name: [AS] name[.name][(…)]. Anything else is left to be read again.
    private static string Type(ref Reader read)
    {
        var before = read;
        var kind = read.Next();
        if (kind == Kind.Word && Is(read.Text, "AS")) kind = read.Next();
        if (kind is not (Kind.Word or Kind.Quoted) || (kind == Kind.Word && Statements.Contains(read.Text)))
        {
            read = before;
            return "";
        }
        var from = read.Start;
        var to = read.End;
        var table = Is(read.Text, "TABLE");
        while (true)
        {
            before = read;
            kind = read.Next();
            if (kind != Kind.Punct) break;
            if (read.Text[0] == '.' && read.Next() is Kind.Word or Kind.Quoted) { to = read.End; continue; }
            if (read.Text[0] != '(' || table) break;
            for (var depth = 1; depth > 0;)
            {
                kind = read.Next();
                if (kind == Kind.End) break;
                if (kind == Kind.Punct) depth += read.Text[0] switch { '(' => 1, ')' => -1, _ => 0 };
            }
            to = read.End;
            before = read;
            break;
        }
        read = before;
        return Tidy(read.Slice(from, to));
    }

    // On one line, with single spaces: it is shown beside the name.
    private static string Tidy(ReadOnlySpan<char> type)
    {
        var sb = new StringBuilder(type.Length);
        foreach (var c in type)
        {
            if (!char.IsWhiteSpace(c)) sb.Append(c);
            else if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
        }
        return sb.ToString();
    }

    // Tokens straight from the characters, comments left out. A struct, so a copy is a place to come back to.
    private struct Reader(string text, int start, int end)
    {
        private int _at = start;

        public int Start { get; private set; } = start;

        public readonly int End => _at;

        public readonly ReadOnlySpan<char> Text => text.AsSpan(Start, _at - Start);

        public readonly ReadOnlySpan<char> Slice(int from, int to) => text.AsSpan(from, to - from);

        public Kind Next()
        {
            while (_at < end)
            {
                var c = text[_at];
                if (char.IsWhiteSpace(c)) _at++;
                else if (c == '-' && Peek(1) == '-') { while (_at < end && text[_at] != '\n') _at++; }
                else if (c == '/' && Peek(1) == '*') SkipBlockComment();
                else break;
            }
            Start = _at;
            if (_at >= end) return Kind.End;

            var first = text[_at++];
            switch (first)
            {
                case '\'': SkipTo('\''); return Kind.Other;
                case '"': SkipTo('"'); return Kind.Quoted;
                case '[': SkipTo(']'); return Kind.Quoted;
            }
            if (!IsNameChar(first)) return Kind.Punct;
            while (_at < end && IsNameChar(text[_at])) _at++;
            if (first == '@') return _at - Start > 1 && text[Start + 1] != '@' ? Kind.Variable : Kind.Other;
            return char.IsDigit(first) ? Kind.Other : Kind.Word;
        }

        private readonly char Peek(int by) => _at + by < end ? text[_at + by] : '\0';

        private static bool IsNameChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '@' or '#' or '$';

        // Past the closing character; doubled, it stands for itself.
        private void SkipTo(char close)
        {
            while (_at < end)
            {
                if (text[_at++] != close) continue;
                if (_at < end && text[_at] == close) { _at++; continue; }
                return;
            }
        }

        private void SkipBlockComment()
        {
            var depth = 0;
            while (_at < end)
            {
                if (text[_at] == '/' && Peek(1) == '*') { depth++; _at += 2; }
                else if (text[_at] == '*' && Peek(1) == '/') { _at += 2; if (--depth == 0) return; }
                else _at++;
            }
        }
    }
}
