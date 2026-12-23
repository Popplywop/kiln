using System.Text;

using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Kiln.Data.Scripting;

/// <summary>
/// Lays out T-SQL with ScriptDom's <see cref="Sql180ScriptGenerator"/>, one top-level statement at a time.
/// <para>
/// <b>Batches.</b> A script is split on <c>GO</c> as <see cref="BatchSplitter"/> does and each batch is
/// formatted on its own; <c>GO</c> lines, comment-only batches and the blank lines around them stay
/// byte for byte. A batch that has a syntax error is left untouched and its errors are reported.
/// </para>
/// <para>
/// <b>Comments.</b> The generator drops comments, so they are put back by Kiln. A comment between
/// statements is kept where it was: on the statement's last line if it started on that line,
/// otherwise on its own line above the next statement (or at the end of the batch). A comment
/// inside a statement is placed by matching the statement's tokens against the generated text: a
/// comment that followed a token on the same line goes at the end of that token's new line (a block
/// comment right after the token instead), and a comment on its own line goes on its own line above
/// the line of the next token, indented like it. If the tokens cannot be matched, or a place cannot
/// be found (inside a multi-line string, say), that statement is left as it was and reported in
/// <see cref="FormatResult.Skipped"/>. Every batch is checked afterwards: the output must parse, have
/// the same code (see <see cref="SqlTokenEquivalence"/>) and the same comments, or the batch is left as
/// it was. No text goes missing without a note.
/// </para>
/// <para>
/// <b>Layout rules of Kiln's own.</b> Original semicolons are kept and none are added (the generator
/// would terminate every statement, which changes the script and is not always wanted). A blank line
/// between two statements or comments is kept as one blank line; runs of them shrink to one, and
/// statements that shared a line are split. The text is indented from column 0: a script's own
/// indentation of top-level statements is not kept.
/// </para>
/// </summary>
public static class SqlFormatter
{
    // ScriptDom writes SET STATISTICS from Enum.GetValues(typeof(SetStatisticsOptions)), which an ahead-of-time compiler cannot
    // see needs the enum's array type; without it the statement cannot be formatted in the release binaries. Asking for the
    // values here keeps the type. It is the only such enum in ScriptDom's generator; SelfCheck formats one to be sure.
    static SqlFormatter() => GC.KeepAlive(Enum.GetValues<SetStatisticsOptions>());

    /// <summary>Formats <paramref name="script"/> with <paramref name="options"/> (the defaults when null).</summary>
    public static FormatResult Format(string script, FormatOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(script);
        var run = new Run(script, options ?? new FormatOptions());
        return run.Execute();
    }

    private sealed class Run(string script, FormatOptions options)
    {
        private readonly string _nl = script.Contains("\r\n", StringComparison.Ordinal) ? "\r\n"
            : script.Contains('\r') && !script.Contains('\n') ? "\r" : "\n";
        private readonly StringBuilder _out = new(script.Length + script.Length / 4);
        private readonly List<ScriptError> _errors = [];
        private readonly List<FormatNote> _skipped = [];
        private readonly List<FormatSegment> _segments = [];
        private readonly TSql180Parser _parser = ScriptParsers.Create();
        private readonly Sql180ScriptGenerator _generator = new(ToGeneratorOptions(options));

        public FormatResult Execute()
        {
            var pos = 0;
            foreach (var batch in BatchSplitter.Split(script))
            {
                _out.Append(script, pos, batch.Start - pos);
                var formatted = FormatBatch(batch, out var segments);
                if (formatted is null)
                {
                    var start = _out.Length;
                    _out.Append(batch.Text);
                    _segments.Add(new FormatSegment(batch.Start, batch.Length, start, batch.Length, Verbatim: true));
                }
                else
                {
                    var start = _out.Length;
                    _out.Append(formatted);
                    foreach (var s in segments) _segments.Add(s with { NewStart = s.NewStart + start });
                }
                pos = batch.Start + batch.Length;
            }
            _out.Append(script, pos, script.Length - pos);
            return new FormatResult(script, _out.ToString(), _errors, _skipped, _segments);
        }

        // ── One batch ────────────────────────────────────────────────────────

        private enum Kind { Statement, Comment }

        // Lines are the batch's own, 1-based; Old* are script offsets of a statement, for the offset map.
        private sealed record Item(Kind Kind, string Text, int StartLine, int EndLine, bool Trailing = false, int OldStart = 0, int OldEnd = 0, bool Verbatim = false);

        private string? FormatBatch(ScriptBatch batch, out List<FormatSegment> segments)
        {
            segments = [];
            var fragment = _parser.Parse(new StringReader(batch.Text), out var parseErrors);
            if (parseErrors.Count > 0)
            {
                // A batch starts at a line start, so the column needs no shifting.
                foreach (var e in parseErrors)
                    _errors.Add(new ScriptError(batch.StartLine + e.Line - 1, e.Column, batch.Start + e.Offset, e.Message));
                return null;
            }
            if (fragment is not TSqlScript parsed) return Skip(batch.StartLine, "Not a T-SQL script.");

            var tokens = parsed.ScriptTokenStream;
            var statements = parsed.Batches
                .SelectMany(b => b.Statements)
                .Where(s => s.FirstTokenIndex >= 0 && s.LastTokenIndex >= s.FirstTokenIndex)
                .OrderBy(s => s.FirstTokenIndex)
                .ToList();
            if (statements.Count == 0) return null;

            var lines = new LineMap(batch.Text);
            var items = new List<Item>();
            var previousEnd = -1;
            foreach (var statement in statements)
            {
                var first = statement.FirstTokenIndex;
                if (first <= previousEnd) return Skip(batch.StartLine, "Statements overlap; left as it was.");

                if (!Gap(previousEnd + 1, first)) return Unexpected(batch, lines, tokens, previousEnd + 1, first);

                var last = ExtendOverSemicolon(tokens, statement.LastTokenIndex);
                var text = FormatStatement(statement, tokens, first, last, lines, batch, out var verbatim);
                var oldStart = batch.Start + tokens[first].Offset;
                var oldEnd = batch.Start + tokens[last].Offset + tokens[last].Text.Length;
                items.Add(new Item(Kind.Statement, Normalize(text), lines.LineOf(tokens[first].Offset), EndLine(tokens[last], lines), false, oldStart, oldEnd, verbatim));
                previousEnd = last;
            }
            var end = tokens.Count;
            while (end > 0 && tokens[end - 1].TokenType == TSqlTokenType.EndOfFile) end--;
            if (!Gap(previousEnd + 1, end)) return Unexpected(batch, lines, tokens, previousEnd + 1, end);

            // Comments and blanks from token `from` up to `to`. A comment is "trailing" when it starts on
            // the line the statement before it ended on; false when anything but them is in the way.
            bool Gap(int from, int to)
            {
                var newline = items.Count == 0;
                for (var i = from; i < to; i++)
                {
                    var t = tokens[i];
                    switch (t.TokenType)
                    {
                        case TSqlTokenType.WhiteSpace:
                            if (t.Text.AsSpan().IndexOfAny('\r', '\n') >= 0) newline = true;
                            break;
                        case TSqlTokenType.SingleLineComment or TSqlTokenType.MultilineComment:
                            var single = t.TokenType == TSqlTokenType.SingleLineComment;
                            var text = single ? t.Text.TrimEnd() : t.Text;
                            items.Add(new Item(Kind.Comment, Normalize(text), lines.LineOf(t.Offset), EndLine(t, lines), !newline));
                            if (text.AsSpan().IndexOfAny('\r', '\n') >= 0) newline = true;
                            break;
                        case TSqlTokenType.Semicolon:
                            // An empty statement: `x` then `;WITH ...`. The one before it takes the `;` it needs,
                            // when it has none.
                            if (items.FindLastIndex(i => i.Kind == Kind.Statement) is >= 0 and var at && !items[at].Text.EndsWith(';'))
                                items[at] = items[at] with { Text = items[at].Text + ";" };
                            break;
                        default:
                            return false;
                    }
                }
                return true;
            }

            var core = Compose(items, out segments);
            if (!Verify(tokens, core)) return Skip(batch.StartLine, "Formatting would have changed the script's code or comments; left as it was.");

            // Blank lines at either end of the batch stay as they were; only the text between is laid out.
            var (lead, trail) = Margins(batch.Text);
            for (var i = 0; i < segments.Count; i++) segments[i] = segments[i] with { NewStart = segments[i].NewStart + lead.Length };
            return lead + core + trail;
        }

        // The batch is left as it was when something other than whitespace and comments sits between statements.
        private string? Unexpected(ScriptBatch batch, LineMap lines, IList<TSqlParserToken> tokens, int from, int to)
        {
            for (var i = from; i < to; i++)
            {
                if (!IsTriviaOrComment(tokens[i]))
                    return Skip(batch.StartLine + lines.LineOf(tokens[i].Offset) - 1, $"Unexpected '{tokens[i].Text}' between statements; batch left as it was.");
            }
            return null;
        }

        private static bool IsTriviaOrComment(TSqlParserToken t) => SqlTokenEquivalence.IsTrivia(t.TokenType);

        private string? Skip(int line, string message)
        {
            _skipped.Add(new FormatNote(line, message));
            return null;
        }

        private static int EndLine(TSqlParserToken t, LineMap lines) => lines.LineOf(t.Offset + Math.Max(t.Text.Length - 1, 0));

        private string Normalize(string text) => text.ReplaceLineEndings(_nl);

        // A statement's `;` sits outside its fragment for most statement types, and the generator
        // does not write it back, so the range is widened to take it: dropping it could break the next
        // statement (a CTE needs the one before it terminated).
        private static int ExtendOverSemicolon(IList<TSqlParserToken> tokens, int last)
        {
            for (var i = last + 1; i < tokens.Count; i++)
            {
                var type = tokens[i].TokenType;
                if (type == TSqlTokenType.Semicolon) return i;
                if (!SqlTokenEquivalence.IsTrivia(type)) break;
            }
            return last;
        }

        private static (string Lead, string Trail) Margins(string text)
        {
            var firstCode = 0;
            while (firstCode < text.Length && char.IsWhiteSpace(text[firstCode])) firstCode++;
            var leadEnd = firstCode;
            while (leadEnd > 0 && text[leadEnd - 1] is not ('\n' or '\r')) leadEnd--;

            var lastCode = text.Length;
            while (lastCode > firstCode && char.IsWhiteSpace(text[lastCode - 1])) lastCode--;
            var trailStart = lastCode;
            // Blanks before the first line break on the last code line are trailing spaces, not margin.
            while (trailStart < text.Length && text[trailStart] is not ('\n' or '\r')) trailStart++;
            return (text[..leadEnd], text[trailStart..]);
        }

        private string Compose(List<Item> items, out List<FormatSegment> segments)
        {
            segments = [];
            var sb = new StringBuilder();
            var previousEnd = -1;
            foreach (var item in items)
            {
                // A comment that followed the statement on its line goes back on that line, unless the line
                // already ends in a comment: `-- a -- b` would read back as one.
                if (item.Trailing && sb.Length > 0 && !EndsInLineComment(sb))
                {
                    sb.Append(' ').Append(item.Text);
                    previousEnd = item.EndLine;
                    continue;
                }
                if (sb.Length > 0)
                {
                    sb.Append(_nl);
                    // One blank line stays; none appear where there was none.
                    if (item.StartLine - previousEnd >= 2) sb.Append(_nl);
                }
                if (item.Kind == Kind.Statement)
                {
                    segments.Add(new FormatSegment(item.OldStart, item.OldEnd - item.OldStart, sb.Length, item.Text.Length, item.Verbatim));
                }
                sb.Append(item.Text);
                previousEnd = item.EndLine;
            }
            return sb.ToString();
        }

        private bool EndsInLineComment(StringBuilder sb)
        {
            var start = sb.Length;
            while (start > 0 && sb[start - 1] is not ('\n' or '\r')) start--;
            var lastLine = sb.ToString(start, sb.Length - start);
            var tokens = _parser.GetTokenStream(new StringReader(lastLine), out _);
            for (var i = tokens.Count - 1; i >= 0; i--)
            {
                if (tokens[i].TokenType is TSqlTokenType.WhiteSpace or TSqlTokenType.EndOfFile) continue;
                return tokens[i].TokenType == TSqlTokenType.SingleLineComment;
            }
            return false;
        }

        // ── One statement ────────────────────────────────────────────────────

        // The statement's formatted text. When it cannot be formatted safely, its own text as it was.
        private string FormatStatement(TSqlStatement statement, IList<TSqlParserToken> tokens, int first, int last, LineMap lines, ScriptBatch batch, out bool verbatim)
        {
            verbatim = false;
            string? result;
            string? why = null;
            try
            {
                _generator.GenerateScript(statement, out var generated);
                generated = TrimLineEnds(generated.ReplaceLineEndings("\n").TrimEnd());
                if (tokens[last].TokenType == TSqlTokenType.Semicolon && !generated.EndsWith(';')) generated += ";";
                result = HasComment(tokens, first, last)
                    ? CommentPlacer.Place(_parser, generated, tokens, first, last, lines)
                    : generated;
                if (result is null) why = "A comment inside it could not be placed";
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                result = null;
                why = "The formatter failed on it (" + e.Message + ")";
            }

            if (result is not null) return result;
            verbatim = true;
            _skipped.Add(new FormatNote(batch.StartLine + lines.LineOf(tokens[first].Offset) - 1, why + "; statement left as it was."));
            return string.Concat(Enumerable.Range(first, last - first + 1).Select(i => tokens[i].Text));
        }

        // The generator leaves a blank at the end of some lines (after UPDATE in a MERGE). A blank
        // that ends a line inside a multi-line string is the string's, so those lines are not touched.
        private string TrimLineEnds(string text)
        {
            if (!text.Contains(" \n", StringComparison.Ordinal) && !text.Contains("\t\n", StringComparison.Ordinal)) return text;
            var protectedLines = new HashSet<int>();
            var lines = new LineMap(text);
            foreach (var t in _parser.GetTokenStream(new StringReader(text), out _))
            {
                if (t.Text is null || t.TokenType == TSqlTokenType.WhiteSpace) continue;
                var (a, b) = (lines.LineOf(t.Offset), lines.LineOf(t.Offset + Math.Max(t.Text.Length - 1, 0)));
                for (var l = a; l < b; l++) protectedLines.Add(l);
            }
            var parts = text.Split('\n');
            for (var i = 0; i < parts.Length; i++)
            {
                if (!protectedLines.Contains(i + 1)) parts[i] = parts[i].TrimEnd();
            }
            return string.Join('\n', parts);
        }

        private static bool HasComment(IList<TSqlParserToken> tokens, int first, int last)
        {
            for (var i = first; i <= last; i++)
            {
                if (tokens[i].TokenType is TSqlTokenType.SingleLineComment or TSqlTokenType.MultilineComment) return true;
            }
            return false;
        }

        // The output must parse, say the same thing and keep every comment.
        private bool Verify(IList<TSqlParserToken> original, string after)
        {
            var parsed = _parser.Parse(new StringReader(after), out var errors);
            if (errors.Count > 0 || parsed is not TSqlScript { ScriptTokenStream: { } formatted }) return false;
            return SqlTokenEquivalence.Equivalent(SqlTokenEquivalence.Code(original), SqlTokenEquivalence.Code(formatted))
                && SqlTokenEquivalence.Comments(original).SequenceEqual(SqlTokenEquivalence.Comments(formatted));
        }
    }

    private static SqlScriptGeneratorOptions ToGeneratorOptions(FormatOptions o) => new()
    {
        KeywordCasing = o.KeywordCase switch
        {
            KeywordCase.Lower => KeywordCasing.Lowercase,
            KeywordCase.Pascal => KeywordCasing.PascalCase,
            _ => KeywordCasing.Uppercase,
        },
        IndentationSize = o.EffectiveIndentSize,
        AlignClauseBodies = o.AlignClauseBodies,
        MultilineWherePredicatesList = o.PredicatePerLine,
        MultilineHavingPredicatesList = o.PredicatePerLine,
        // `INNER JOIN t` then `ON ...` indented under it, the way people write it by hand.
        NewLineAfterJoinKeyword = false,
        // NVARCHAR(50), as typed everywhere else, not NVARCHAR (50).
        SpaceBetweenDataTypeAndParameters = false,
        SpaceBetweenParametersInDataType = true,
        PreserveComments = false,
        IncludeSemicolons = false,
    };
}
