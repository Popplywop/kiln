namespace Kiln.Data.Completion;

/// <summary>What a name in a script turned out to be.</summary>
public enum TargetKind
{
    /// <summary>A table.</summary>
    Table,

    /// <summary>A view.</summary>
    View,

    /// <summary>A stored procedure.</summary>
    Procedure,

    /// <summary>A scalar function.</summary>
    ScalarFunction,

    /// <summary>A function returning a table.</summary>
    TableFunction,

    /// <summary>A column of a table, a view, a CTE or a derived table.</summary>
    Column,

    /// <summary>The alias of a CTE, a derived table or a temp table: something the query makes up, with no object behind it.</summary>
    Alias,

    /// <summary>A table or view of a linked server.</summary>
    Linked,

    /// <summary>A name that looks like an object but is not in what is loaded (a trigger, a synonym, something created since): only the server can say.</summary>
    Object,
}

/// <summary>
/// The thing a name under the cursor stands for, found by the same rules completion uses (aliases, CTEs, multi-part names that
/// reach other databases and linked servers).
/// </summary>
/// <param name="Kind">What it is.</param>
/// <param name="Text">The name as it is written, dotted.</param>
public sealed record NameTarget(TargetKind Kind, string Text)
{
    /// <summary>The database it is in; null when that is not known (a snapshot built by hand), which means the connected one.</summary>
    public string? Database { get; init; }

    /// <summary>Whether the script named the database (<c>db.schema.name</c>), so saying where it is says something.</summary>
    public bool Remote { get; init; }

    /// <summary>Its schema, or null when none was written and none was found.</summary>
    public string? Schema { get; init; }

    /// <summary>The object's own name, or the column's.</summary>
    public string Name { get; init; } = "";

    /// <summary>The table or view, for <see cref="TargetKind.Table"/>, <see cref="TargetKind.View"/>, or the owner of a <see cref="TargetKind.Column"/> when it is one.</summary>
    public SchemaObject? Object { get; init; }

    /// <summary>The procedure or function.</summary>
    public SchemaRoutine? Routine { get; init; }

    /// <summary>The column.</summary>
    public SchemaColumn? Column { get; init; }

    /// <summary>For a column, what it belongs to in words (<c>Production.Product</c>, <c>CTE</c>).</summary>
    public string? Owner { get; init; }

    /// <summary>The alias it was reached through, when the name written was one.</summary>
    public string? Alias { get; init; }

    /// <summary>The columns of an alias or a linked table, as far as they are known.</summary>
    public IReadOnlyList<SchemaColumn> Columns { get; init; } = [];

    /// <summary>For an alias of something the script made (a CTE, a temp table), the name it was made with.</summary>
    public string? MadeAs { get; init; }

    /// <summary>The linked server, for <see cref="TargetKind.Linked"/>.</summary>
    public string? Linked { get; init; }

    /// <summary>The table's or view's schema-qualified name, <c>Production.Product</c>.</summary>
    public string QualifiedName => Schema is { Length: > 0 } s ? s + "." + Name : Name;

    /// <summary>Whether the server holds a definition that could be opened for it (not a column, an alias or a linked table).</summary>
    public bool HasDefinition => Kind is TargetKind.Table or TargetKind.View or TargetKind.Procedure or TargetKind.ScalarFunction or TargetKind.TableFunction or TargetKind.Object;
}

/// <summary>What looking up the name under the cursor found, or why it did not.</summary>
/// <param name="Target">The thing, or null when there is nothing to say about the position.</param>
/// <param name="Message">Why there is no target, or null.</param>
public sealed record TargetResult(NameTarget? Target, string? Message = null)
{
    /// <summary>Whether the answer is ready: not waiting for another database or a linked server to be read.</summary>
    public RemoteStatus Status { get; init; } = RemoteStatus.Ready;

    /// <summary>Why a read this depends on failed.</summary>
    public string? Error { get; init; }

    /// <summary>Answers from <see cref="IRemoteSchemas"/> that were not there and nobody has asked for yet (see <see cref="CompletionResult.Requests"/>).</summary>
    public IReadOnlyList<RemoteKey> Requests { get; init; } = [];

    /// <summary>Every answer it waits for, asked for yet or not.</summary>
    public IReadOnlyList<RemoteKey> Needs { get; init; } = [];
}

/// <summary>What hovering over a name shows: a title, what it is, and the facts, one per line.</summary>
/// <param name="Title">The name, as it is written in a script.</param>
/// <param name="Kind">What it is, in a word or two (<c>column</c>, <c>procedure</c>).</param>
/// <param name="Lines">The facts, in the order they are shown.</param>
public sealed record HoverInfo(string Title, string Kind, IReadOnlyList<string> Lines)
{
    /// <summary>
    /// For a procedure or function: where its text can be read to find the parameters' defaults, which the catalog does not keep
    /// for T-SQL routines. The caller reads them and asks again with them.
    /// </summary>
    public RoutineRef? WantsDefaults { get; init; }
}

/// <summary>A procedure or function by where it lives.</summary>
/// <param name="Database">Its database, or null for the connected one.</param>
/// <param name="Schema">Its schema.</param>
/// <param name="Name">Its name.</param>
public sealed record RoutineRef(string? Database, string Schema, string Name);

/// <summary>What the caller can add to an assist: the answers it has about other databases and linked servers, and routines' parameter defaults.</summary>
public sealed record AssistOptions
{
    /// <summary>Where other databases and linked servers are read from, or null for the connected database only.</summary>
    public IRemoteSchemas? Remote { get; init; }

    /// <summary>The defaults of a routine's parameters by name, when they have been read (see <see cref="HoverInfo.WantsDefaults"/>); null when not.</summary>
    public Func<RoutineRef, IReadOnlyDictionary<string, string>?>? Defaults { get; init; }

    /// <summary>What the user presses to go to a definition, to name it in the hover text; null to say it in words.</summary>
    public Func<string>? DefinitionKey { get; init; }
}

/// <summary>How an attempt to expand a <c>*</c> came out.</summary>
public enum ExpandOutcome
{
    /// <summary>The text to put in its place is ready.</summary>
    Expanded,

    /// <summary>The cursor is not on a <c>*</c> of a select list.</summary>
    NotAStar,

    /// <summary>The columns are not known, and nothing is being read that would tell.</summary>
    Unknown,

    /// <summary>The schema, or another database's or a linked server's columns, has not arrived.</summary>
    Loading,

    /// <summary>Reading the columns failed.</summary>
    Failed,
}

/// <summary>The result of <see cref="SqlInspector.ExpandStar"/>.</summary>
/// <param name="Outcome">How it came out.</param>
/// <param name="Start">Offset where the <c>*</c> (or <c>alias.*</c>) starts.</param>
/// <param name="End">Offset after it.</param>
/// <param name="Text">What replaces it, for <see cref="ExpandOutcome.Expanded"/>.</param>
/// <param name="Message">What to tell the user when it is not expanded.</param>
public sealed record ExpandResult(ExpandOutcome Outcome, int Start, int End, string Text, string? Message = null)
{
    /// <summary>Whether the connected database's schema is missing, so it needs reading.</summary>
    public bool NeedsSchema { get; init; }

    /// <summary>Answers that were not there and nobody has asked for yet.</summary>
    public IReadOnlyList<RemoteKey> Requests { get; init; } = [];

    /// <summary>Every answer it waits for.</summary>
    public IReadOnlyList<RemoteKey> Needs { get; init; } = [];

    /// <summary>How many columns went into <see cref="Text"/>.</summary>
    public int Columns { get; init; }
}

/// <summary>The parameter list of the procedure or function being called, with the one being typed marked.</summary>
/// <param name="Callee">The routine as written (<c>dbo.uspGetBillOfMaterials</c>).</param>
/// <param name="Kind">Procedure or function.</param>
/// <param name="Parameters">Each parameter as it is declared (<c>@CheckDate datetime = NULL</c>, <c>@Total int OUTPUT</c>).</param>
/// <param name="Active">Index of the parameter being typed, or -1 when there is none (too many arguments, or none to take).</param>
/// <param name="Returns">What a scalar function returns, or null.</param>
/// <param name="Parenthesized">Called with parentheses (<c>fn(a, b)</c>) rather than as <c>EXEC proc a, b</c>.</param>
public sealed record SignatureHelp(string Callee, RoutineKind Kind, IReadOnlyList<string> Parameters, int Active, string? Returns, bool Parenthesized)
{
    /// <summary>Offset in the script of the name the call begins at, which tells one call from another.</summary>
    public int CalleeStart { get; init; }

    /// <summary>The routine, for finding its defaults.</summary>
    public RoutineRef? Routine { get; init; }
}
