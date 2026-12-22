using Kiln.Connection;
using Kiln.Data.Execution;
using Kiln.Editor;
using Kiln.Results;
using Kiln.Running;

namespace Kiln.Buffers;

/// <summary>
/// One script and everything that belongs to it, like an SSMS query tab: the editor (text, undo, Vim
/// state, file, find bar), its own results, its own run, and its own connection. The model holds the
/// active buffer's parts as its own properties so the editing, running and results code works on
/// "the buffer" without knowing there are several; the list holds the rest, and the active one's slot
/// is refreshed whenever the model switches buffer (see <c>KilnModel.Synced</c>).
/// </summary>
internal sealed record ScriptBuffer
{
    /// <summary>
    /// Identifies the buffer in the messages of its asynchronous work (highlighting, saving, connecting)
    /// for as long as it is open. Never reused, so a late reply for a closed buffer finds nothing.
    /// </summary>
    public required int Id { get; init; }

    /// <summary>Text, undo, Vim state, file and parse errors.</summary>
    public EditorState Editor { get; init; } = new();

    /// <summary>Result sets and messages of this buffer's runs.</summary>
    public ResultsState Results { get; init; } = new();

    /// <summary>The query running in this buffer now, if any.</summary>
    public RunState? Run { get; init; }

    /// <summary>How this buffer's last run ended.</summary>
    public RunSummary? Last { get; init; }

    /// <summary>
    /// This buffer's connection: one per buffer, so a long query in one does not hold up another and
    /// a <c>USE</c> or temp table stays in the buffer that made it. Null until the first run (the first
    /// buffer is connected from the start).
    /// </summary>
    public SqlSession? Session { get; init; }

    /// <summary>Server, database and SPID of <see cref="Session"/>; before the first run, the database it will open in and SPID 0.</summary>
    public SessionInfo? Info { get; init; }

    /// <summary>
    /// Opens sessions to the server this buffer is connected to, with the credential it signed in with (in
    /// memory only). A buffer made from this one takes it, which is how a new buffer joins the same server
    /// without asking for the password again. Null before the first connection.
    /// </summary>
    public SessionOpener? Opener { get; init; }

    /// <summary>Reads the catalog of this buffer's server for the explorer; null before the first connection.</summary>
    public Data.Catalog.CatalogClient? Catalog { get; init; }

    /// <summary>
    /// Where a buffer restored from the last session was connected, without its password, until something opens a
    /// connection for it: its first run (which asks for a password a SQL login needs), or a connection chosen for it.
    /// Null for every other buffer.
    /// </summary>
    public Connection.ConnectionTarget? Deferred { get; init; }

    /// <summary>A change of this buffer's connection in flight, or null.</summary>
    public KilnModel.ConnectionSwitch? Switching { get; init; }

    /// <summary>
    /// How many transactions are open on <see cref="Session"/> (<c>@@TRANCOUNT</c>), as of the end of its last run or
    /// commit/rollback. Zero when there is no session. Only Kiln's own reads change it, so a transaction started and
    /// ended inside one run is never seen.
    /// </summary>
    public int OpenTransactions { get; init; }

    /// <summary>This buffer's find bar, or null while it is closed.</summary>
    public FindState? Find { get; init; }

    /// <summary>This buffer's breakpoints, watches and debug session.</summary>
    public Debugging.DebuggerState Debugger { get; init; } = new();

    /// <summary>A run waiting for this buffer's session to open.</summary>
    public KilnModel.RunRequest? PendingRun { get; init; }

    /// <summary>Whether a query is running, or about to be once the session is open.</summary>
    public bool IsBusy => Run is not null || PendingRun is not null;

    /// <summary>Whether the buffer holds nothing and has never been used: a new one that opening a file may take over.</summary>
    public bool IsUntouched => Editor.Path is null && !Editor.IsDirty && Editor.FullText.Length == 0 && !IsBusy && Last is null && Results.Sets.Count == 0 && Results.Log.Count == 0;
}
