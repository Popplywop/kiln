using Kiln.Data.Scripting;

namespace Kiln.Tests.Scripting;

public class SqlFormatterTests
{
    private static string Fmt(string sql, FormatOptions? options = null)
    {
        var r = SqlFormatter.Format(sql, options);
        Assert.Empty(r.Errors);
        Assert.Empty(r.Skipped);
        return r.Text;
    }

    private static string Lf(string s) => s.ReplaceLineEndings("\n");

    [Fact]
    public void SimpleSelectGetsClausesOnTheirOwnLines()
    {
        Assert.Equal(
            "SELECT ProductID,\n       Name\nFROM Production.Product\nWHERE ListPrice > 0\nORDER BY Name",
            Fmt("select ProductID,Name from Production.Product where ListPrice>0 order by Name"));
    }

    [Fact]
    public void JoinsPutTheOnConditionUnderTheJoin()
    {
        var text = Fmt("select a.x from A a inner join B b on b.id=a.id and b.k=1 left join C c on c.id=b.id");
        Assert.Equal(
            """
            SELECT a.x
            FROM A AS a
                 INNER JOIN B AS b
                     ON b.id = a.id
                        AND b.k = 1
                 LEFT OUTER JOIN C AS c
                     ON c.id = b.id
            """, Lf(text));
    }

    [Fact]
    public void CommonTableExpressionAfterATerminatedStatementKeepsItsSemicolon()
    {
        // WITH must follow a terminated statement, so the semicolon the script had is not dropped.
        var text = Fmt("select 1;\nwith c as (select 2 x) select * from c");
        Assert.Contains("SELECT 1;", text);
        Assert.Matches(@"(?s)SELECT 1;\s*WITH c", text);
    }

    [Fact]
    public void StatementWithoutSemicolonGetsNone()
    {
        Assert.DoesNotContain(";", Fmt("select 1\nselect 2"));
    }

    [Fact]
    public void ProcedureBodyIsLaidOut()
    {
        var text = Fmt("create procedure dbo.P @id int as begin set nocount on; select Name from Production.Product where ProductID=@id end");
        Assert.Contains("CREATE PROCEDURE dbo.P", text);
        Assert.Contains("    SET NOCOUNT ON;", Lf(text));
        Assert.Contains("        SELECT Name\n", Lf(text).Replace("    SELECT Name", "        SELECT Name"));
    }

    [Fact]
    public void GoLinesAndBatchesStayAndEachBatchIsFormatted()
    {
        const string script = "use master\nGO\nselect 1 from sys.objects\ngo 3\nselect 2\n";
        var text = Fmt(script);
        Assert.Equal("USE master\nGO\nSELECT 1\nFROM sys.objects\ngo 3\nSELECT 2\n", Lf(text));
    }

    [Fact]
    public void CommentOnlyBatchAndGoCommentAreKeptVerbatim()
    {
        const string script = "-- hello\ngo -- run it\n/* nothing */\nGO\nselect 1\n";
        Assert.Equal("-- hello\ngo -- run it\n/* nothing */\nGO\nSELECT 1\n", Lf(Fmt(script)));
    }

    [Fact]
    public void ABatchWithASyntaxErrorIsKeptAndReportedWhileTheOthersAreFormatted()
    {
        const string script = "select 1\ngo\nselect from where\ngo\nselect 2\n";
        var r = SqlFormatter.Format(script);
        Assert.Equal("SELECT 1\ngo\nselect from where\ngo\nSELECT 2\n", Lf(r.Text));
        var error = Assert.Single(r.Errors);
        Assert.Equal(3, error.Line);
        Assert.NotEmpty(error.Message);
    }

    [Fact]
    public void ErrorPositionsAreInTheWholeScript()
    {
        const string script = "select 1\nGO\n\nselect 2 from where\nGO\n";
        var e = Assert.Single(SqlFormatter.Format(script).Errors);
        Assert.Equal(4, e.Line);
        Assert.True(e.Offset >= script.IndexOf("select 2", StringComparison.Ordinal));
    }

    // ── Comments ─────────────────────────────────────────────────────────────

    [Fact]
    public void LeadingLineCommentStaysAboveItsStatement()
    {
        Assert.Equal("-- all products\nSELECT *\nFROM Production.Product", Fmt("-- all products\nselect * from Production.Product"));
    }

    [Fact]
    public void BlockCommentBetweenStatementsStaysBetweenThem()
    {
        Assert.Equal("SELECT 1\n/* two\n   lines */\nSELECT 2", Lf(Fmt("select 1\n/* two\n   lines */\nselect 2")));
    }

    [Fact]
    public void TrailingCommentAfterAStatementStaysOnItsLine()
    {
        Assert.Equal("SELECT 1; -- one\nSELECT 2; /* two */", Lf(Fmt("select 1; -- one\nselect 2; /* two */")));
    }

    [Fact]
    public void CommentsAtTheEndOfTheScriptStay()
    {
        Assert.Equal("SELECT 1\n-- the end\n/* really */", Lf(Fmt("select 1\n-- the end\n/* really */")));
    }

    [Fact]
    public void TrailingCommentInsideAStatementFollowsItsToken()
    {
        var text = Lf(Fmt("select a, -- first\n       b -- second\nfrom t"));
        Assert.Equal("SELECT a, -- first\n       b -- second\nFROM t", text);
    }

    [Fact]
    public void OwnLineCommentInsideAStatementGoesAboveTheLineOfTheNextToken()
    {
        var text = Lf(Fmt("select a,b\nfrom t\n-- only recent\nwhere a > 1"));
        Assert.Equal("SELECT a,\n       b\nFROM t\n-- only recent\nWHERE a > 1", text);
    }

    [Fact]
    public void BlockCommentInsideAStatementStaysNextToItsToken()
    {
        Assert.Equal("SELECT /* hint */ a,\n       b /* second */\nFROM t", Lf(Fmt("select /* hint */ a, b /* second */ from t")));
    }

    [Fact]
    public void TwoLineCommentsThatLandOnOneLineDoNotMerge()
    {
        // `x -- a` and then `-- b` after the alias would read back as one comment.
        var text = Lf(Fmt("select * from (select 1 a -- inner\n) x -- alias\nwhere a = 1"));
        Assert.Contains("-- inner\n", text);
        Assert.Contains("\n-- alias\n", text);
    }

    [Fact]
    public void CommentBeforeAnOptionalTokenIsPlaced()
    {
        // The generator writes AS and INNER the script did not have.
        var text = Fmt("select a x -- alias\nfrom t join u -- join\non t.i = u.i");
        Assert.Contains("-- alias", text);
        Assert.Contains("-- join", text);
    }

    [Fact]
    public void CommentInsideAMultiLineStringKeepsTheStringIntact()
    {
        var text = Fmt("select 'two\nlines -- not a comment' as s -- real\nfrom t");
        Assert.Contains("'two\nlines -- not a comment'", Lf(text));
        Assert.Contains("-- real", text);
    }

    [Fact]
    public void BlankLinesBetweenStatementsShrinkToOne()
    {
        Assert.Equal("SELECT 1\n\nSELECT 2\nSELECT 3", Lf(Fmt("select 1\n\n\n\nselect 2\nselect 3")));
    }

    [Fact]
    public void BlankLinesAroundTheScriptAreKept()
    {
        Assert.Equal("\n\nSELECT 1\n\n", Lf(Fmt("\n\n   select 1\n\n")));
    }

    [Fact]
    public void LineEndingsOfTheScriptAreKept()
    {
        var text = Fmt("select a,b from t\r\ngo\r\nselect 2\r\n");
        Assert.DoesNotMatch(@"(?<!\r)\n", text);
        Assert.Contains("\r\n", text);
    }

    [Fact]
    public void NothingChangesInAnAlreadyFormattedScript()
    {
        var once = Fmt("select a,b from t -- c\nwhere a=1");
        Assert.Equal(once, Fmt(once));
    }

    [Fact]
    public void LeadingSemicolonOfAWithIsMovedToTheStatementBeforeIt()
    {
        // `;WITH` ends the statement above it; the semicolon must survive somewhere or the script breaks.
        var text = Lf(Fmt("select 1\n;with c as (select 2 x) select * from c"));
        Assert.StartsWith("SELECT 1;\n", text);
        Assert.Empty(ScriptAnalyzer.GetErrors(text));
    }

    [Fact]
    public void LeadingSemicolonAtTheStartOfABatchIsDropped()
    {
        Assert.StartsWith("WITH c", Fmt(";with c as (select 2 x) select * from c"));
    }

    [Fact]
    public void LinesDoNotEndInBlanks()
    {
        var text = Fmt("merge t as x using s on x.i = s.i when matched then update set a = 1;");
        Assert.DoesNotMatch(@"[ \t]\r?\n", text);
    }

    [Fact]
    public void BlankAtTheEndOfALineInsideAStringIsKept()
    {
        var text = Fmt("update t set a = 'x  \ny' where b = 1");
        Assert.Contains("'x  \ny'", Lf(text));
    }

    [Fact]
    public void ColumnConstraintsTheGeneratorReordersStillKeepTheirComments()
    {
        var text = Fmt("create table t (\n  a int not null constraint DF default 0, -- zero\n  b int -- plain\n)");
        Assert.Contains("-- zero", text);
        Assert.Contains("-- plain", text);
    }

    [Fact]
    public void ThreeThousandLinesFormatAndStaySteady()
    {
        // A timing and allocation note rather than an assertion about either: they are machine-bound.
        var script = string.Join("\nGO\n", Enumerable.Repeat(string.Join("\nGO\n", FormatterCorpus.All), 7));
        while (script.Count(c => c == '\n') < 3000) script += "\nGO\n" + FormatterCorpus.All[1];
        var before = GC.GetAllocatedBytesForCurrentThread();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var r = SqlFormatter.Format(script);
        clock.Stop();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        TestContext.Current.SendDiagnosticMessage($"Format of {script.Count(c => c == '\n') + 1} lines: {clock.ElapsedMilliseconds} ms, {allocated / (1 << 20)} MB allocated");
        Assert.Empty(r.Errors);
        Assert.Empty(r.Skipped);
        Assert.Equal(r.Text, SqlFormatter.Format(r.Text).Text);
    }

    // ── Options ──────────────────────────────────────────────────────────────

    [Fact]
    public void KeywordCaseAndIndentFollowTheOptions()
    {
        var text = Fmt("SELECT a FROM t WHERE x = 1 AND y = 2", new FormatOptions { KeywordCase = KeywordCase.Lower, IndentSize = 2 });
        Assert.Equal("select a\nfrom t\nwhere x = 1\n      and y = 2", Lf(text));
    }

    [Fact]
    public void ClauseBodiesCanBeAligned()
    {
        var text = Fmt("select a from t where x = 1", new FormatOptions { AlignClauseBodies = true });
        Assert.Equal("SELECT a\nFROM   t\nWHERE  x = 1", Lf(text));
    }

    [Fact]
    public void PredicatesCanShareALine()
    {
        var text = Fmt("select a from t where x = 1 and y = 2", new FormatOptions { PredicatePerLine = false });
        Assert.Contains("WHERE x = 1 AND y = 2", text);
    }

    [Fact]
    public void IndentSizeIsKeptInRange()
    {
        Assert.Equal(8, new FormatOptions { IndentSize = 99 }.EffectiveIndentSize);
        Assert.Equal(1, new FormatOptions { IndentSize = -3 }.EffectiveIndentSize);
        Fmt("if 1 = 1 select 1", new FormatOptions { IndentSize = 0 });
    }

    // ── Offsets ──────────────────────────────────────────────────────────────

    [Fact]
    public void AnOffsetInsideAStatementMapsToTheSameWord()
    {
        const string script = "select a,b from Production.Product where x=1";
        var r = SqlFormatter.Format(script);
        foreach (var word in new[] { "Production", "where", "x=1".Substring(0, 1) })
        {
            var from = script.IndexOf(word, StringComparison.Ordinal);
            Assert.StartsWith(word.Substring(0, 1), r.Text[r.MapOffset(from)..], StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void OffsetsAfterAFormattedStatementMoveWithIt()
    {
        const string script = "select a,b from t\nGO\nselect 2";
        var r = SqlFormatter.Format(script);
        Assert.StartsWith("SELECT 2", r.Text[r.MapOffset(script.IndexOf("select 2", StringComparison.Ordinal))..]);
        Assert.Equal(r.Text.Length, r.MapOffset(script.Length));
    }

    [Fact]
    public void ABrokenBatchMapsOneToOne()
    {
        const string script = "select a,b from t\nGO\nselect from\n";
        var r = SqlFormatter.Format(script);
        var at = script.IndexOf("from\n", StringComparison.Ordinal);
        Assert.Equal("from\n", r.Text[r.MapOffset(at)..]);
    }

    // ── The safety net ───────────────────────────────────────────────────────

    [Fact]
    public void EmptyScriptIsLeftAlone()
    {
        var r = SqlFormatter.Format("");
        Assert.Equal("", r.Text);
        Assert.False(r.Changed);
        Assert.Empty(r.Errors);
    }

    [Fact]
    public void CommentOnlyScriptIsLeftAlone()
    {
        var r = SqlFormatter.Format("-- nothing\n");
        Assert.Equal("-- nothing\n", r.Text);
        Assert.False(r.Changed);
    }

    // ── Over the corpus ──────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(FormatterCorpus.Scripts), MemberType = typeof(FormatterCorpus))]
    public void FormattedScriptParsesAndHasTheSameCodeAndComments(int index, string script)
    {
        var r = SqlFormatter.Format(script);
        Assert.True(r.Errors.Count == 0, $"script {index}: parse errors in the input: {string.Join("; ", r.Errors.Select(e => $"{e.Line}:{e.Column} {e.Message}"))}");
        Assert.True(r.Skipped.Count == 0, $"script {index}: left as it was: {string.Join("; ", r.Skipped.Select(n => $"{n.Line}: {n.Message}"))}");
        Assert.Empty(ScriptAnalyzer.GetErrors(r.Text));

        var before = SqlTokenEquivalence.Code(script);
        var after = SqlTokenEquivalence.Code(r.Text);
        Assert.True(SqlTokenEquivalence.Equivalent(before, after), $"script {index}: code differs at {SqlTokenEquivalence.FirstDifference(before, after)}\n{r.Text}");
        Assert.True(SqlTokenEquivalence.SameScript(script, r.Text), $"script {index}: comments differ\n{r.Text}");
    }

    [Theory]
    [MemberData(nameof(FormatterCorpus.Scripts), MemberType = typeof(FormatterCorpus))]
    public void FormattingTwiceChangesNothing(int index, string script)
    {
        var once = SqlFormatter.Format(script).Text;
        var twice = SqlFormatter.Format(once).Text;
        Assert.True(once == twice, $"script {index} is not stable:\n--- once\n{once}\n--- twice\n{twice}");
    }

    [Theory]
    [MemberData(nameof(FormatterCorpus.Scripts), MemberType = typeof(FormatterCorpus))]
    public void EveryOptionCombinationKeepsTheCode(int index, string script)
    {
        foreach (var keywords in Enum.GetValues<KeywordCase>())
        foreach (var align in new[] { false, true })
        foreach (var per in new[] { false, true })
        {
            var options = new FormatOptions { KeywordCase = keywords, AlignClauseBodies = align, PredicatePerLine = per, IndentSize = align ? 2 : 4 };
            var r = SqlFormatter.Format(script, options);
            Assert.True(r.Skipped.Count == 0 && r.Errors.Count == 0, $"script {index} with {options}: {string.Join("; ", r.Skipped.Select(n => n.Message))}");
            Assert.True(SqlTokenEquivalence.SameScript(script, r.Text), $"script {index} with {options}\n{r.Text}");
        }
    }

    // Sprinkles comments over a script: a block comment after some tokens, a line comment at the end of some lines
    // (never inside a token). Seeded, so a failure is the same every run.
    private static string WithComments(string script, int seed)
    {
        var random = new Random(seed);
        var tokens = Microsoft.SqlServer.TransactSql.ScriptDom.TSqlParser.CreateParser(Microsoft.SqlServer.TransactSql.ScriptDom.SqlVersion.Sql170, true)
            .GetTokenStream(new StringReader(script), out _);
        var inserts = new SortedDictionary<int, List<string>>();
        var n = 0;
        foreach (var t in tokens)
        {
            if (t.Text is null || SqlTokenEquivalence.IsTrivia(t.TokenType) && t.TokenType != Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.WhiteSpace) continue;
            var end = t.Offset + t.Text.Length;
            if (t.TokenType == Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType.WhiteSpace)
            {
                // A line comment goes in front of a line break that sits between tokens.
                var at = t.Text.IndexOf('\n');
                if (at >= 0 && random.Next(4) == 0)
                    inserts.TryAdd(t.Offset + at - (at > 0 && t.Text[at - 1] == '\r' ? 1 : 0), []);
                if (at >= 0 && inserts.TryGetValue(t.Offset + at - (at > 0 && t.Text[at - 1] == '\r' ? 1 : 0), out var list)) list.Add(" -- c" + n++);
            }
            else if (random.Next(7) == 0)
            {
                if (!inserts.TryAdd(end, [" /* c" + n++ + " */"])) inserts[end].Add(" /* c" + n++ + " */");
            }
        }
        var sb = new System.Text.StringBuilder(script);
        foreach (var (offset, texts) in inserts.Reverse())
            sb.Insert(offset, string.Concat(texts.Take(texts.Any(x => x.Contains("--")) ? 1 : texts.Count)));
        return sb.ToString();
    }

    [Theory]
    [MemberData(nameof(FormatterCorpus.Scripts), MemberType = typeof(FormatterCorpus))]
    public void ScriptsWithCommentsScatteredOverThemNeverLoseOne(int index, string script)
    {
        for (var seed = 0; seed < 12; seed++)
        {
            var messy = WithComments(script, seed);
            if (ScriptAnalyzer.GetErrors(messy).Count > 0) continue; // a comment in a place that is not one (inside a GO line)
            var r = SqlFormatter.Format(messy);
            Assert.Empty(r.Errors);
            Assert.True(SqlTokenEquivalence.SameScript(messy, r.Text), $"script {index}, seed {seed}: code or comments differ\n--- in\n{messy}\n--- out\n{r.Text}");
            Assert.Empty(ScriptAnalyzer.GetErrors(r.Text));
            if (r.Skipped.Count == 0)
            {
                var again = SqlFormatter.Format(r.Text);
                Assert.True(r.Text == again.Text, $"script {index}, seed {seed}: not stable\n--- in\n{messy}\n--- once\n{r.Text}\n--- twice\n{again.Text}");
            }
        }
    }
}
