using System.Data;
using System.Diagnostics;
using System.Threading.Channels;

using Kiln.Data.Scripting;

using Microsoft.Data.SqlClient;

namespace Kiln.Data.Execution;

/// <summary>
/// Runs scripts on a <see cref="SqlSession"/> and reports what happens as a stream of
/// <see cref="QueryEvent"/>s.
/// <para>
/// Semantics follow SSMS. The script is split on <c>GO</c> with <see cref="BatchSplitter"/>; batches
/// run in order on the session's connection, each <c>GO n</c> batch n times. An error in a batch is
/// reported and the next batch still runs. Only a dead connection or cancellation stops the run.
/// </para>
/// <para>
/// Ordering of messages: the connection has <c>FireInfoMessageEventOnUserErrors</c> on, so SqlClient
/// raises PRINT, low-severity RAISERROR <i>and</i> errors of severity 11 and up through the same
/// <c>InfoMessage</c> event, the moment it parses them, instead of throwing at the end of the
/// read. Without it an error would only surface as an exception from the next reader call and
/// the rest of the batch (including later result sets) would be lost. Events raised while a reader
/// call runs are queued and sent right after that call returns, before any row from the next call,
/// so they sit in the stream where SQL Server sent them relative to result sets: a message sent before
/// a result set comes before <see cref="ResultSetStarted"/>; one sent after the last row comes after
/// <see cref="ResultSetCompleted"/>. Severity 11 and up becomes <see cref="QueryError"/>, the rest
/// <see cref="InfoMessage"/>. Failures SqlClient still throws (severity 20 and up, a dropped
/// connection) also become <see cref="QueryError"/>. A dead connection ends the run.
/// </para>
/// <para>
/// Cancelling the token cancels the running command on the server; the stream then ends with
/// <see cref="QueryCancelled"/> and no exception. Stopping enumeration early does the same.
/// </para>
/// </summary>
public sealed class QueryRunner
{
    private readonly SqlSession _session;
    private readonly QueryRunOptions _options;

    /// <summary>Creates a runner for <paramref name="session"/>.</summary>
    public QueryRunner(SqlSession session, QueryRunOptions? options = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _options = options ?? new QueryRunOptions();
        if (_options.RowBatchSize < 1) throw new ArgumentOutOfRangeException(nameof(options), "RowBatchSize must be at least 1.");
    }

    /// <summary>
    /// Runs <paramref name="script"/>. Nothing happens until enumeration starts; the stream always ends
    /// with <see cref="QueryCompleted"/> or <see cref="QueryCancelled"/>. Exceptions from the server never
    /// escape; they arrive as <see cref="QueryError"/>.
    /// </summary>
    /// <param name="script">T-SQL, possibly with <c>GO</c> lines.</param>
    /// <param name="startLine">Script line of the first line of <paramref name="script"/>, for
    /// <see cref="ServerMessage.ScriptLine"/> when running a statement cut out of a larger editor buffer.</param>
    /// <param name="cancellationToken">Cancels the run.</param>
    /// <exception cref="InvalidOperationException">On the first <c>MoveNextAsync</c>, if the session is busy.</exception>
    public IAsyncEnumerable<QueryEvent> RunAsync(string script, int startLine = 1, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(script);
        return Iterate(script, startLine, cancellationToken);
    }

    private async IAsyncEnumerable<QueryEvent> Iterate(
        string script, int startLine, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (!_session.TryBeginRun()) throw new InvalidOperationException("A query is already running on this session.");

        // Bounded, so a slow consumer slows the reader instead of buffering a huge result in memory.
        var channel = Channel.CreateBounded<QueryEvent>(new BoundedChannelOptions(32)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait,
        });
        // abandon: the consumer stopped reading. cancellationToken: the user wants the query stopped.
        using var abandon = new CancellationTokenSource();
        using var run = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, abandon.Token);
        var batches = BatchSplitter.Split(script);
        var producer = Task.Run(() => new Execution(_session, _options, channel.Writer, startLine, abandon.Token)
            .RunAsync(batches, run.Token));
        try
        {
            await foreach (var e in channel.Reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
            {
                yield return e;
            }
        }
        finally
        {
            await abandon.CancelAsync().ConfigureAwait(false);
            await producer.ConfigureAwait(false); // Execution.RunAsync does not throw
            _session.EndRun();
        }
    }

    // One run's state: the batch being executed, messages queued by SqlClient callbacks, the stopwatch.
    private sealed class Execution(SqlSession session, QueryRunOptions options, ChannelWriter<QueryEvent> writer, int startLine, CancellationToken abandon)
    {
        private readonly object _gate = new();
        private List<QueryEvent> _pending = [];
        private int _batchIndex = -1;
        private int _batchScriptLine = 1;
        private int _resultSetIndex = -1;
        private int _errors;
        private int _batchErrors;
        private volatile bool _muted;

        public async Task RunAsync(IReadOnlyList<ScriptBatch> batches, CancellationToken ct)
        {
            var total = Stopwatch.StartNew();
            var connection = session.Connection;
            connection.InfoMessage += OnInfoMessage;
            var planOn = false;
            var statisticsOn = false;
            try
            {
                if (options.Statistics && options.Plan != PlanMode.Estimated)
                {
                    // Set first: a cancel that lands while the switch is in flight must still turn it off.
                    statisticsOn = true;
                    await RunHiddenAsync(StatisticsSwitch(on: true), ct).ConfigureAwait(false);
                }
                if (options.Plan != PlanMode.None)
                {
                    var errorsBefore = _errors;
                    await RunHiddenAsync(PlanSwitch(options.Plan, on: true), ct).ConfigureAwait(false);
                    planOn = true;
                    // Typically no SHOWPLAN permission: say so and run nothing rather than the script for real.
                    if (_errors > errorsBefore)
                    {
                        await FlushAsync().ConfigureAwait(false);
                        await WriteAsync(new QueryCompleted(total.Elapsed, _errors)).ConfigureAwait(false);
                        return;
                    }
                }
                for (var i = 0; i < batches.Count; i++)
                {
                    var batch = batches[i];
                    for (var iteration = 1; iteration <= batch.Repeat; iteration++)
                    {
                        _batchIndex = i;
                        _batchScriptLine = Scripting.ScriptLines.BatchStart(startLine, batch.StartLine);
                        _batchErrors = 0;
                        await WriteAsync(new BatchStarted(i, iteration, batch.Repeat, _batchScriptLine)).ConfigureAwait(false);
                        var sw = Stopwatch.StartNew();
                        await ExecuteBatchAsync(batch, ct).ConfigureAwait(false);
                        await FlushAsync().ConfigureAwait(false);
                        await WriteAsync(new BatchCompleted(i, iteration, sw.Elapsed, _batchErrors > 0)).ConfigureAwait(false);
                        if (!session.IsOpen) { i = batches.Count; break; }
                    }
                }
                await WriteAsync(new QueryCompleted(total.Elapsed, _errors)).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                await TryWriteAsync(new QueryCancelled(total.Elapsed)).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                // A bug or an unforeseen failure must not escape as an exception into the consumer's loop.
                _errors++;
                await TryWriteAsync(new QueryError { BatchIndex = _batchIndex, Message = e.Message, Severity = 20 }).ConfigureAwait(false);
                await TryWriteAsync(new QueryCompleted(total.Elapsed, _errors)).ConfigureAwait(false);
            }
            finally
            {
                // The switch belongs to the session, which outlives this run: left on, the next query would
                // return a plan instead of rows. So it is turned off whatever happened, cancel included,
                // before the stream ends and the session is handed back.
                if (planOn && session.IsOpen) await SwitchPlanOffAsync().ConfigureAwait(false);
                // The same for STATISTICS IO and TIME: left on, every later query of the session would chatter.
                if (statisticsOn && session.IsOpen) await SwitchStatisticsOffAsync().ConfigureAwait(false);
                connection.InfoMessage -= OnInfoMessage;
                writer.TryComplete();
            }
        }

        private static string StatisticsSwitch(bool on) => "SET STATISTICS IO, TIME " + (on ? "ON" : "OFF");

        private static string PlanSwitch(PlanMode mode, bool on) =>
            (mode == PlanMode.Estimated ? "SET SHOWPLAN_XML " : "SET STATISTICS XML ") + (on ? "ON" : "OFF");

        // Runs a statement of Kiln's own: not a batch of the script, so no batch events and no script lines.
        private async Task RunHiddenAsync(string sql, CancellationToken ct)
        {
            _batchIndex = -1;
            await ExecuteBatchAsync(new ScriptBatch(sql, 0, 1, 1), ct).ConfigureAwait(false);
            await FlushAsync().ConfigureAwait(false);
        }

        private async Task SwitchPlanOffAsync()
        {
            try { await RunHiddenAsync(PlanSwitch(options.Plan, on: false), CancellationToken.None).ConfigureAwait(false); }
            catch (OperationCanceledException) { /* the consumer is gone; the switch itself has been sent */ }
        }

        private async Task SwitchStatisticsOffAsync()
        {
            // OFF is itself a statement that reports its time, after the run's last event; nothing in the stream may follow QueryCompleted.
            // The cancelled batch's last messages can still be on their way for the same reason, so what is queued goes too.
            _muted = true;
            lock (_gate) _pending = [];
            try { await RunHiddenAsync(StatisticsSwitch(on: false), CancellationToken.None).ConfigureAwait(false); }
            catch (OperationCanceledException) { /* the consumer is gone; the switch itself has been sent */ }
        }

        private async Task ExecuteBatchAsync(ScriptBatch batch, CancellationToken ct)
        {
            using var command = session.Connection.CreateCommand();
            command.CommandText = batch.Text;
            command.CommandTimeout = options.CommandTimeoutSeconds;
            command.StatementCompleted += OnStatementCompleted;
            using var finished = new CancellationTokenSource();
            try
            {
                // Not ExecuteReaderAsync(ct): SqlClient hands the token to SqlCommand.Cancel at once, and a Cancel
                // that arrives before the request has really gone out is remembered as done without an attention
                // ever being sent, and so is every later one. Esc right after F5 then left a WAITFOR running to
                // its end. The cancel is held back until the server can be seen running the batch.
                ct.ThrowIfCancellationRequested();
                var begun = Stopwatch.StartNew();
                var executing = command.ExecuteReaderAsync(CancellationToken.None);
                using var cancel = ct.Register(() => _ = Task.Run(() => CancelWhenSentAsync(command, begun, finished.Token)));
                await using var reader = await executing.ConfigureAwait(false);
                await FlushAsync().ConfigureAwait(false);
                do
                {
                    if (reader.FieldCount > 0) await ReadResultSetAsync(reader, ct).ConfigureAwait(false);
                    var more = await reader.NextResultAsync(ct).ConfigureAwait(false);
                    await FlushAsync().ConfigureAwait(false);
                    if (!more) break;
                } while (true);
            }
            catch (Exception e) when (IsCancellation(e, ct))
            {
                throw new OperationCanceledException(ct);
            }
            catch (SqlException e) when (e.Number == TimeoutNumber && options.CommandTimeoutSeconds > 0)
            {
                // SqlClient's own text is "Execution Timeout Expired. The timeout period elapsed prior to completion of the
                // operation or the server is not responding.": true, and nothing that says which setting to change.
                await FlushAsync().ConfigureAwait(false);
                await WriteAsync(new QueryError
                {
                    BatchIndex = _batchIndex,
                    Message = $"Query timed out after {options.CommandTimeoutSeconds} s.",
                    Number = e.Number,
                    Severity = 11,
                }).ConfigureAwait(false);
                _errors++;
                _batchErrors++;
            }
            catch (SqlException e)
            {
                await FlushAsync().ConfigureAwait(false);
                foreach (SqlError error in e.Errors) await WriteAsync(ToMessage(error, forceError: true)).ConfigureAwait(false);
                if (e.Errors.Count == 0) await WriteAsync(new QueryError { BatchIndex = _batchIndex, Message = e.Message, Number = e.Number, Severity = e.Class }).ConfigureAwait(false);
                _errors += Math.Max(e.Errors.Count, 1);
                _batchErrors += Math.Max(e.Errors.Count, 1);
            }
            catch (Exception e) when (e is InvalidOperationException or IOException)
            {
                // Typically the connection died under us (severity 20+ also arrives here).
                await FlushAsync().ConfigureAwait(false);
                _errors++;
                _batchErrors++;
                await WriteAsync(new QueryError { BatchIndex = _batchIndex, Message = e.Message, Severity = 20 }).ConfigureAwait(false);
            }
            finally
            {
                command.StatementCompleted -= OnStatementCompleted;
                await finished.CancelAsync().ConfigureAwait(false);
            }
        }

        // SqlClient numbers a client-side timeout -2 (a SqlException that no server sent).
        private const int TimeoutNumber = -2;

        // A batch older than this has certainly left the client; only a younger one can lose its cancel.
        private static readonly TimeSpan SentForSure = TimeSpan.FromSeconds(2);

        // Without VIEW SERVER STATE the other connection sees no request of ours, so looking longer than this only delays the cancel.
        private static readonly TimeSpan ProbeFor = TimeSpan.FromSeconds(1);

        private async Task CancelWhenSentAsync(SqlCommand command, Stopwatch sinceExecute, CancellationToken finished)
        {
            try
            {
                if (sinceExecute.Elapsed < SentForSure && !await ServerIsRunningAsync(sinceExecute, finished).ConfigureAwait(false))
                {
                    // Could not ask (no permission, no second connection): a moment is the next best thing.
                    await Task.Delay(250, finished).ConfigureAwait(false);
                }
                if (!finished.IsCancellationRequested) command.Cancel();
            }
            catch (Exception e) when (e is OperationCanceledException or InvalidOperationException or ObjectDisposedException)
            {
                // The batch ended first, which is what the cancel was for.
            }
        }

        // Whether the server has a request from this session: the batch is then fully received, so an attention
        // sent now cannot overtake it. A session may always see its own request; the look is taken on a second
        // connection, since this one is busy with it.
        private async Task<bool> ServerIsRunningAsync(Stopwatch sinceExecute, CancellationToken finished)
        {
            try
            {
                await using var side = new SqlConnection(session.ConnectionString);
                await side.OpenAsync(finished).ConfigureAwait(false);
                await using var look = side.CreateCommand();
                look.CommandText = "select count(*) from sys.dm_exec_requests where session_id = @spid";
                look.Parameters.AddWithValue("@spid", session.Spid);
                while (sinceExecute.Elapsed < ProbeFor)
                {
                    if ((int)(await look.ExecuteScalarAsync(finished).ConfigureAwait(false))! > 0) // count(*) is never null
                    {
                        // The row appears when the request starts; the client's last write may still be finishing.
                        await Task.Delay(20, finished).ConfigureAwait(false);
                        return true;
                    }
                    await Task.Delay(5, finished).ConfigureAwait(false);
                }
                return false;
            }
            catch (Exception e) when (e is SqlException or InvalidOperationException or InvalidCastException)
            {
                return false;
            }
        }

        // The server answers a cancel with an attention, which SqlClient surfaces as a SqlException
        // ("Operation cancelled by user") or an OperationCanceledException depending on the call.
        private static bool IsCancellation(Exception e, CancellationToken ct) =>
            ct.IsCancellationRequested && e is OperationCanceledException or SqlException or InvalidOperationException;

        private async Task ReadResultSetAsync(SqlDataReader reader, CancellationToken ct)
        {
            var resultSet = ++_resultSetIndex;
            var schema = reader.GetColumnSchema();
            var columns = new ColumnInfo[reader.FieldCount];
            var wideDecimal = new bool[columns.Length];
            for (var i = 0; i < columns.Length; i++)
            {
                var s = schema[i];
                var type = reader.GetDataTypeName(i).ToLowerInvariant();
                var precision = s.NumericPrecision is null or 255 ? (int?)null : s.NumericPrecision;
                var scale = s.NumericScale is null or 255 ? (int?)null : s.NumericScale;
                columns[i] = new ColumnInfo(i, s.ColumnName ?? "", type, s.ColumnSize ?? 0, precision, scale, s.AllowDBNull ?? true);
                // System.Decimal holds 28 digits; wider decimal(38, x) values would throw on GetValue.
                wideDecimal[i] = type is "decimal" or "numeric" && precision > 28;
            }
            await WriteAsync(new ResultSetStarted(_batchIndex, resultSet, columns)).ConfigureAwait(false);

            var rows = new List<object?[]>(Math.Min(options.RowBatchSize, 1024));
            long count = 0;
            var truncated = false;
            var interval = options.EffectiveFlushInterval;
            var sinceFlush = Stopwatch.StartNew();
            while (true)
            {
                var read = reader.ReadAsync(ct);
                // The server is slow with the next row: don't keep the ones we have waiting for it.
                if (!read.IsCompleted && rows.Count > 0) await SendRowsAsync().ConfigureAwait(false);
                if (!await read.ConfigureAwait(false)) break;

                // The cap: stop keeping rows but do not cancel. A cancel would also end the rest of the batch, and
                // "SELECT ...; UPDATE ..." must not lose its UPDATE to a limit on what is shown. NextResultAsync
                // skips what is left without building it into rows.
                if (options.MaxRows > 0 && count >= options.MaxRows)
                {
                    truncated = true;
                    break;
                }

                var row = new object?[columns.Length];
                for (var i = 0; i < row.Length; i++) row[i] = ReadValue(reader, i, wideDecimal[i]);
                rows.Add(row);
                count++;
                if (rows.Count >= options.RowBatchSize || sinceFlush.Elapsed >= interval) await SendRowsAsync().ConfigureAwait(false);
            }
            await SendRowsAsync().ConfigureAwait(false);
            if (truncated) await WriteAsync(new ResultSetTruncated(_batchIndex, resultSet, options.MaxRows)).ConfigureAwait(false);
            await WriteAsync(new ResultSetCompleted(_batchIndex, resultSet, count)).ConfigureAwait(false);
            await FlushAsync().ConfigureAwait(false);

            async Task SendRowsAsync()
            {
                if (rows.Count > 0)
                {
                    var batch = rows;
                    rows = new List<object?[]>(Math.Min(options.RowBatchSize, 1024));
                    await WriteAsync(new RowsReceived(_batchIndex, resultSet, batch)).ConfigureAwait(false);
                }
                sinceFlush.Restart();
            }
        }

        private static object? ReadValue(SqlDataReader reader, int i, bool wideDecimal)
        {
            if (reader.IsDBNull(i)) return null;
            try
            {
                return wideDecimal ? reader.GetSqlDecimal(i) : reader.GetValue(i);
            }
            catch (Exception e) when (e is InvalidCastException or InvalidOperationException or FileNotFoundException or NotSupportedException or OverflowException)
            {
                // Spatial and hierarchyid values need Microsoft.SqlServer.Types, which Kiln does not carry:
                // show their bytes rather than fail the row.
                try { return reader.GetSqlBinary(i).Value; }
                catch (Exception) { return "<unsupported type>"; }
            }
        }

        private void OnInfoMessage(object sender, SqlInfoMessageEventArgs e)
        {
            foreach (SqlError error in e.Errors) Enqueue(ToMessage(error, forceError: false));
        }

        private void OnStatementCompleted(object sender, StatementCompletedEventArgs e) =>
            Enqueue(new RecordsAffected(_batchIndex, e.RecordCount));

        private ServerMessage ToMessage(SqlError error, bool forceError)
        {
            var procedure = string.IsNullOrEmpty(error.Procedure) ? null : error.Procedure;
            var scriptLine = Scripting.ScriptLines.OfError(_batchScriptLine, error.LineNumber, procedure is not null);
            if (forceError || error.Class > 10)
            {
                return new QueryError
                {
                    BatchIndex = _batchIndex, Message = error.Message, Number = error.Number, Severity = error.Class,
                    State = error.State, LineNumber = error.LineNumber, Procedure = procedure, ScriptLine = scriptLine,
                };
            }
            return new InfoMessage
            {
                BatchIndex = _batchIndex, Message = error.Message, Number = error.Number, Severity = error.Class,
                State = error.State, LineNumber = error.LineNumber, Procedure = procedure, ScriptLine = scriptLine,
            };
        }

        private void Enqueue(QueryEvent e)
        {
            if (_muted) return;
            lock (_gate)
            {
                if (e is QueryError) { _errors++; _batchErrors++; }
                _pending.Add(e);
            }
        }

        private async Task FlushAsync()
        {
            List<QueryEvent> items;
            lock (_gate)
            {
                if (_pending.Count == 0) return;
                items = _pending;
                _pending = [];
            }
            foreach (var e in items) await WriteAsync(e).ConfigureAwait(false);
        }

        private ValueTask WriteAsync(QueryEvent e) => writer.WriteAsync(e, abandon);

        private async Task TryWriteAsync(QueryEvent e)
        {
            try { await writer.WriteAsync(e, abandon).ConfigureAwait(false); }
            catch (OperationCanceledException) { /* consumer is gone */ }
        }
    }
}
