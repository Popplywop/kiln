using Kiln.Data.Scripting;

namespace Kiln.Data.Completion;

/// <summary>What a completion candidate is; the editor draws a marker for each.</summary>
public enum CompletionKind
{
    /// <summary>A T-SQL keyword, data type or built-in function.</summary>
    Keyword,

    /// <summary>A schema.</summary>
    Schema,

    /// <summary>A table (a temp table or a CTE too).</summary>
    Table,

    /// <summary>A view.</summary>
    View,

    /// <summary>A column.</summary>
    Column,

    /// <summary>A function.</summary>
    Function,

    /// <summary>A stored procedure, or a parameter of the one being executed.</summary>
    Procedure,

    /// <summary>A table alias in scope, or a table name that stands for itself.</summary>
    Alias,

    /// <summary>A variable or parameter the script declares, or one of the server's (<c>@@ROWCOUNT</c>).</summary>
    Variable,

    /// <summary>A longer piece of text, such as <c>SELECT TOP (100) * FROM</c>.</summary>
    Snippet,

    /// <summary>A database of the server.</summary>
    Database,

    /// <summary>A linked server.</summary>
    LinkedServer,

    /// <summary>
    /// Not a candidate but a word about the list: a read in progress, or why one failed. It has nothing to insert,
    /// is shown dimmed after the candidates and is never picked.
    /// </summary>
    Status,
}

/// <summary>One thing the user can pick.</summary>
/// <param name="Label">What the list shows, bare (<c>SalesOrderHeader</c>).</param>
/// <param name="Kind">What it is.</param>
/// <param name="InsertText">What replaces the word being typed: bracketed when the name needs it, schema-qualified for an object.</param>
/// <param name="Detail">Dimmed text after the label: a column's type, an object's schema, or null.</param>
public sealed record CompletionItem(string Label, CompletionKind Kind, string InsertText, string? Detail = null)
{
    /// <summary>What the typed text is matched against, when that is not <see cref="Label"/> (a table matches by its name, not its schema).</summary>
    internal string? Filter { get; init; }

    /// <summary>For a <see cref="CompletionKind.Snippet"/>, the name to expand; the editor looks the body up, since indent and case are its to apply.</summary>
    public string? SnippetName { get; init; }

    /// <summary>Lower comes first among equal matches; set by the context the item was found for.</summary>
    internal int Rank { get; init; }

    /// <summary>Position among equals of the same rank: the order keywords are listed in (SELECT before ALTER), where names go by spelling.</summary>
    internal int Order { get; init; }
}

/// <summary>What completion found at a position.</summary>
/// <param name="Start">Offset in the script where the replaced text starts: the start of the word, or of its <c>[</c>.</param>
/// <param name="End">Offset where it ends: the cursor, or past a <c>]</c> that already follows it.</param>
/// <param name="Prefix">What was typed of the word, without a bracket.</param>
/// <param name="Items">The candidates, best first. Empty when there is nothing to offer.</param>
public sealed record CompletionResult(int Start, int End, string Prefix, IReadOnlyList<CompletionItem> Items)
{
    /// <summary>
    /// What the list is waiting for: answers from <see cref="CompletionOptions.Remote"/> that were not there yet
    /// (<see cref="RemoteStatus.Missing"/>), each shown as a <see cref="CompletionKind.Status"/> row until it is. The caller reads them and completes again when they arrive.
    /// </summary>
    public IReadOnlyList<RemoteKey> Requests { get; init; } = [];

    /// <summary>Every answer the list shows a row for, asked for yet or not: the list is worth completing again when one of these arrives.</summary>
    public IReadOnlyList<RemoteKey> Needs { get; init; } = [];

    /// <summary>Nothing to offer at <paramref name="at"/>.</summary>
    public static CompletionResult None(int at) => new(at, at, "", []);

    /// <summary>Whether there is anything to pick.</summary>
    public bool HasItems => Items.Count > 0;

    /// <summary>Whether there is anything to pick: a list of nothing but <see cref="CompletionKind.Status"/> rows has not.</summary>
    public bool HasChoices => Items.Any(i => i.Kind != CompletionKind.Status);
}

/// <summary>Choices for <see cref="SqlCompleter"/>.</summary>
public sealed record CompletionOptions
{
    /// <summary>How keywords are written when inserted; <see cref="KeywordCase.Upper"/> by default, as the formatter's.</summary>
    public KeywordCase KeywordCase { get; init; } = KeywordCase.Upper;

    /// <summary>Where the names of other databases and of linked servers come from, or null when only the connected database is completed.</summary>
    public IRemoteSchemas? Remote { get; init; }

    /// <summary>The most candidates returned.</summary>
    public int MaxItems { get; init; } = 300;

    /// <summary>The snippets offered where a statement can start; the built-in ones unless the caller has merged the user's in.</summary>
    public IReadOnlyList<Snippets.Snippet> Snippets { get; init; } = Kiln.Data.Snippets.BuiltInSnippets.All;
}
