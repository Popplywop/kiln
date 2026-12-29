using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.CompilerServices;

using Kiln.Data.Catalog;
using Kiln.Data.Completion;
using Kiln.Data.Connections;
using Kiln.Data.Debugging;
using Kiln.Data.Execution;
using Kiln.Data.Plans;
using Kiln.Data.References;
using Kiln.Data.Scripting;
using Kiln.History;
using Kiln.Keys;
using Kiln.Session;
using Kiln.Settings;

namespace Kiln.Cli;

/// <summary>
/// <c>kiln --check</c>: exercises the parts of Kiln that depend on how it was built and where it runs (its files, the T-SQL
/// parser, the connection and what is read over it) and prints a line for each, without starting the UI. The release
/// workflow runs it on every binary: they are compiled ahead of time, where code that needs reflection compiles and then
/// fails when it is reached. It also answers "is it Kiln or the server?" for someone who cannot connect.
/// </summary>
internal static class SelfCheck
{
    private const string Sample = "set statistics io, time on; declare @n int = 1; select o.name, count(*) as n from sys.objects as o where o.object_id > @n group by o.name order by n desc;";

    // A value of each kind the driver or the formatter treats in its own way.
    private const string Types =
        "SELECT 1 AS i, CAST(1.5 AS decimal(10, 2)) AS d, CAST('12.34' AS money) AS m, N'é' AS s, SYSDATETIMEOFFSET() AS o, NEWID() AS g, 0x01FF AS b, "
        + "CAST('<a/>' AS xml) AS x, CAST(1 AS sql_variant) AS v, CAST('/1/' AS hierarchyid) AS h, geography::Point(1, 2, 4326) AS p;";

    /// <summary>Runs the checks, the server's only when <paramref name="connectionString"/> is given; returns the process exit code.</summary>
    public static async Task<int> RunAsync(string? connectionString, TextWriter output, CancellationToken ct = default)
    {
        await output.WriteLineAsync($"kiln {ArgumentParser.Version} ({(RuntimeFeature.IsDynamicCodeSupported ? "JIT" : "native")}, {System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier})");
        var failed = 0;

        async Task Check(string name, Func<Task<string>> run)
        {
            var clock = Stopwatch.StartNew();
            string line;
            try
            {
                line = $"ok      {name}: {await run()}";
            }
            catch (Exception e)
            {
                failed++;
                // The message only: a stack trace is no use to the user, and nothing here puts a connection string in one.
                line = $"FAILED  {name}: {e.GetType().Name}: {e.Message.ReplaceLineEndings(" ")}";
            }
            await output.WriteLineAsync($"{line} ({clock.ElapsedMilliseconds} ms)");
        }

        await Check("files", () => Task.FromResult(Files()));
        await Check("T-SQL parser", () => Task.FromResult(Parser()));
        if (connectionString is null)
        {
            await output.WriteLineAsync("skipped server: none given (-S, --profile, --connection-string or KILN_CONNECTION)");
            return failed == 0 ? 0 : 1;
        }

        SqlSession? session = null;
        await Check("connect", async () =>
        {
            session = await SqlSession.OpenAsync(connectionString, ct);
            return $"SQL Server {session.ServerVersion}, database {session.Database}, spid {session.Spid}";
        });
        if (session is null) return 1;
        await using (session)
        {
            await Check("query", async () => $"{(await RowsAsync(session, Types, null, ct))[0].Length} types read");
            await Check("plan", async () =>
            {
                var plan = await RowsAsync(session, "SELECT name FROM sys.objects;", new QueryRunOptions(Plan: PlanMode.Estimated), ct);
                return $"{ShowPlanParser.Parse((string)plan[0][0]!).Statements.Count} statement";
            });
            await Check("debugger", () => DebuggerAsync(session, ct));
            await Check("references", async () =>
            {
                var catalog = new CatalogClient(connectionString);
                // Whatever is there: an empty database has nothing to look up, and the queries run all the same.
                await foreach (var _ in catalog.FindReferencesAsync(new ReferenceObject(session.Database, 0, "dbo", "kiln", "P"), ReferenceDirection.ReferencedBy, ct)) { }
                return "catalog and module text searched";
            });
            await Check("schema", async () =>
            {
                var catalog = new CatalogClient(connectionString);
                var databases = await catalog.ListDatabasesAsync(ct);
                var schema = await catalog.LoadSchemaAsync(session.Database, ct: ct);
                return $"{databases.Count} databases, {SqlCompleter.Complete("SELECT * FROM ", 14, schema).Items.Count} completions";
            });
        }
        return failed == 0 ? 0 : 1;
    }

    // Everything Kiln keeps, written and read back in a directory of its own: the user's files are not touched.
    private static string Files()
    {
        var directory = Directory.CreateTempSubdirectory("kiln-check-").FullName;
        try
        {
            var settings = new SettingsStore(Path.Combine(directory, "settings.json"));
            settings.Save(new KilnSettings { Vim = true, Snippets = new Dictionary<string, SnippetSetting?> { ["x"] = new() { Body = "SELECT 1" } }, Keys = KeyOverrides.Parse("""{ "run.script": "f13" }""") });
            Expect(settings.Load(out var problem) is { Vim: true, History: true } s && s.Snippets["x"]?.Body == "SELECT 1" && s.Keys.Table.IsSet(KeyCommands.Run), problem ?? "settings");
            // Reading value by value goes through the serializer's metadata, which is where an ahead-of-time build differs.
            var reading = SettingsText.Read("{ \"vmi\": 1, \"maxRows\": \"x\", \"confirmDangerous\": \"never\", \"format\": { \"indent\": 2 }, }");
            Expect(reading is { Problems.Count: 2, Settings: { ConfirmDangerous: DangerGuard.Never, Format.Indent: 2 } }, reading.Summary ?? "settings problems");
            new SettingsWriter().Write(settings.Path, [new SettingChange(1, ["explorer", "width"], "33")], () => "", out _);
            Expect(settings.Load(out problem) is { Vim: true, Explorer.Width: 33 }, problem ?? "settings change");

            var profile = new ConnectionProfile("check", "server", Encrypt: EncryptMode.Strict, Environment: ConnectionEnvironment.Prod);
            var profiles = new ProfileStore(Path.Combine(directory, "connections.json"));
            profiles.Save([profile]);
            Expect(profiles.Load() is [var saved] && saved == profile, "connections");

            var history = new HistoryStore(Path.Combine(directory, "history.jsonl"));
            history.Append(new HistoryEntry(DateTimeOffset.UnixEpoch, "server", "db", "SELECT 1", 1, 1, HistoryStatus.Cancelled));
            Expect(history.Load(out _) is [{ Status: HistoryStatus.Cancelled }], "history");

            var session = new SessionStore(directory);
            session.Save(new SessionSnapshot(0, [new SessionBufferSnapshot(new SessionBuffer { Id = 1, Connection = profile }, 1, () => "SELECT 1")]));
            Expect(session.Load(out problem) is { Buffers: [{ Connection: { } connection }] } && connection == profile, problem ?? "session");
            return "settings, connections, history and session round trip";
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string Parser()
    {
        var formatted = SqlFormatter.Format(Sample);
        Expect(formatted.Text.Contains("SELECT", StringComparison.Ordinal) && formatted.Skipped.Count == 0, formatted.Skipped is [var note, ..] ? note.Message : "format");
        Expect(DebugCompiler.Compile(Sample).Program is not null, "debugger");
        // The scanner walks every kind of node there is, and goes by the names of some.
        var names = ModuleNames.Find("CREATE PROC dbo.p AS UPDATE dbo.a SET n = 1; EXEC('DROP TABLE dbo.b');");
        Expect(names is [{ Name: "a", Usage: ReferenceUsage.Update }, { Name: "b", Usage: ReferenceUsage.Ddl, Source: ReferenceSource.Dynamic }], "references");
        var columns = ModuleNames.FindColumn("CREATE PROC dbo.p AS SELECT a.n FROM dbo.a a WHERE EXISTS (SELECT 1 FROM dbo.b WHERE n = 1);", "n", (_, _, _, name) => name == "a" ? ColumnOwner.Target : ColumnOwner.HasNot);
        Expect(columns.Count == 1 && columns[0].Source == ReferenceSource.Code, "column references");
        var tokens = SqlHighlighter.Tokenize(Sample).Count;
        return $"{tokens} tokens, formatted to {formatted.Text.Split('\n').Length} lines";
    }

    private static async Task<List<object?[]>> RowsAsync(SqlSession session, string sql, QueryRunOptions? options, CancellationToken ct)
    {
        var rows = new List<object?[]>();
        await foreach (var e in new QueryRunner(session, options).RunAsync(sql, 1, ct))
        {
            if (e is QueryError error) throw new InvalidOperationException(error.Message);
            if (e is RowsReceived received) rows.AddRange(received.Rows);
        }
        Expect(rows.Count > 0, "no rows");
        return rows;
    }

    private static async Task<string> DebuggerAsync(SqlSession session, CancellationToken ct)
    {
        var executor = new DebugExecutor(session);
        var advance = DebugState.Start(DebugCompiler.Compile("DECLARE @n int = 20;\nWHILE @n < 22 SET @n = @n + 1;").Program!).State.Go(DebugMode.Continue, ImmutableHashSet<int>.Empty);
        try
        {
            while (advance.Request is { } request)
                await foreach (var e in executor.RunAsync(request, 0, ct))
                    if (e is DebugCompleted done) advance = advance.State.Apply(done.Outcome, ImmutableHashSet<int>.Empty);
        }
        finally
        {
            await executor.EndAsync(commit: false, null, ct);
        }
        Expect(Equals(advance.State.Frame.Find("@n")?.Value, 22), advance.State.Error?.Message ?? "wrong value");
        return "stepped a loop, rolled back";
    }

    private static void Expect(bool holds, string what)
    {
        if (!holds) throw new InvalidOperationException(what);
    }
}
