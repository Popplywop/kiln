using Kiln.Data.Catalog;

namespace Kiln.Data.References;

/// <summary>Which way references are followed.</summary>
public enum ReferenceDirection
{
    /// <summary>What refers to the object.</summary>
    ReferencedBy,

    /// <summary>What the object refers to.</summary>
    Uses,
}

/// <summary>What references are grouped under, in the order the groups are shown.</summary>
public enum ReferenceGroup
{
    /// <summary>Stored procedures.</summary>
    Procedures,

    /// <summary>Views.</summary>
    Views,

    /// <summary>Functions.</summary>
    Functions,

    /// <summary>Triggers, of a table or view and of the database.</summary>
    Triggers,

    /// <summary>Foreign keys, by the table at the other end.</summary>
    ForeignKeys,

    /// <summary>Check and default constraints, by the table they are on.</summary>
    Constraints,

    /// <summary>Indexes and keys, by the table they are on.</summary>
    Indexes,

    /// <summary>Tables.</summary>
    Tables,

    /// <summary>Synonyms.</summary>
    Synonyms,

    /// <summary>Anything else with a name: sequences, rules.</summary>
    Other,

    /// <summary>For a column: code that takes every column of its table and names none, by <c>*</c> or an <c>INSERT</c> with no columns.</summary>
    AllColumns,

    /// <summary>Objects of another database or server.</summary>
    Elsewhere,

    /// <summary>Names no object of the database has.</summary>
    Missing,

    /// <summary>The name in a string that does not read as SQL, or a column that may be another table's.</summary>
    Possible,
}

/// <summary>What a reference does with the object.</summary>
public enum ReferenceUsage
{
    /// <summary>Not known: only the catalog has said so far that there is a reference.</summary>
    Unknown,

    /// <summary>Read from.</summary>
    Select,

    /// <summary>Inserted into, by <c>INSERT</c>, <c>SELECT INTO</c> or <c>OUTPUT INTO</c>.</summary>
    Insert,

    /// <summary>Updated.</summary>
    Update,

    /// <summary>Deleted from.</summary>
    Delete,

    /// <summary>The target of a <c>MERGE</c>.</summary>
    Merge,

    /// <summary>Emptied by <c>TRUNCATE TABLE</c>.</summary>
    Truncate,

    /// <summary>Run with <c>EXEC</c>.</summary>
    Exec,

    /// <summary>A function called in an expression.</summary>
    Call,

    /// <summary>Named by a statement that defines or changes objects, such as <c>DROP TABLE</c>.</summary>
    Ddl,

    /// <summary>What a trigger is on.</summary>
    TriggerOn,

    /// <summary>A foreign key.</summary>
    ForeignKey,

    /// <summary>In the expression of a check or default constraint.</summary>
    Constraint,

    /// <summary>In the expression of a computed column.</summary>
    ComputedColumn,

    /// <summary>What a synonym stands for.</summary>
    Synonym,

    /// <summary>A column of an index's key.</summary>
    Index,

    /// <summary>A column an index includes.</summary>
    Included,
}

/// <summary>Where a reference was seen, which is how sure it is.</summary>
public enum ReferenceSource
{
    /// <summary>The server's catalog names it; the place in the text is not known.</summary>
    Catalog,

    /// <summary>In the text of a module.</summary>
    Code,

    /// <summary>In a string that reads as SQL.</summary>
    Dynamic,

    /// <summary>In a string that does not, or a column that cannot be told from another table's.</summary>
    Possible,
}

/// <summary>An object of a database as references name it.</summary>
/// <param name="Database">Its database.</param>
/// <param name="Id">Its object id, or null for one that is not in the database (missing, or elsewhere).</param>
/// <param name="Schema">Its schema; null for a trigger of the database, which has none.</param>
/// <param name="Name">Its bare name.</param>
/// <param name="Type">Its <c>sys.objects</c> type letters, or empty when not known.</param>
public sealed record ReferenceObject(string Database, int? Id, string? Schema, string Name, string Type)
{
    /// <summary>The column of it that is asked about, or null for the object as a whole.</summary>
    public string? Column { get; init; }

    /// <summary>What is asked about: the object's name, with the column when it is about one.</summary>
    public string Title => Column is null ? DisplayName : DisplayName + "." + Column;

    /// <summary>Tells it from the others of the server: ids mean nothing across databases. Null when it has none.</summary>
    public (string Database, int Id)? Identity => Id is { } id ? (Database.ToUpperInvariant(), id) : null;

    /// <summary>The name with its schema.</summary>
    public string DisplayName => Schema is { Length: > 0 } ? Schema + "." + Name : Name;

    /// <summary>Whether it is a DDL trigger of the database, which is found by its id only.</summary>
    public bool IsDatabaseTrigger => Type is "TR" or "TA" && Schema is null;

    /// <summary>Whether its text is in <c>sys.sql_modules</c>.</summary>
    public bool IsModule => Type is "P" or "V" or "FN" or "IF" or "TF" or "TR" or "RF";

    /// <summary>Whether a definition of it can be opened.</summary>
    public bool HasDefinition => Id is not null && Type is "U" or "V" or "P" or "FN" or "IF" or "TF" or "TR";

    /// <summary>What it is in words.</summary>
    public string Description => Type switch
    {
        "U" => "table",
        "V" => "view",
        "P" or "PC" or "RF" or "X" => "procedure",
        "FN" or "IF" or "TF" or "FS" or "FT" or "AF" => "function",
        "TR" or "TA" => "trigger",
        "SN" => "synonym",
        "SO" => "sequence",
        _ => "object",
    };

    /// <summary>The group it is listed in.</summary>
    public ReferenceGroup Group => Description switch
    {
        "table" => ReferenceGroup.Tables,
        "view" => ReferenceGroup.Views,
        "procedure" => ReferenceGroup.Procedures,
        "function" => ReferenceGroup.Functions,
        "trigger" => ReferenceGroup.Triggers,
        "synonym" => ReferenceGroup.Synonyms,
        _ => ReferenceGroup.Other,
    };
}

/// <summary>One reference.</summary>
/// <param name="Object">What refers to the object that was asked about, or what that object refers to.</param>
/// <param name="Group">Where it is listed.</param>
/// <param name="Usage">What is done with the object.</param>
/// <param name="Source">Where it was seen.</param>
public sealed record ObjectReference(ReferenceObject Object, ReferenceGroup Group, ReferenceUsage Usage, ReferenceSource Source)
{
    /// <summary>1-based line of the module's text the name is on, or 0 when not known.</summary>
    public int Line { get; init; }

    /// <summary>0-based character of that line the name starts at, or -1 when not known.</summary>
    public int At { get; init; } = -1;

    /// <summary>The foreign key, constraint or column the reference is made by, for one that is not in a module.</summary>
    public string? Through { get; init; }

    /// <summary>For a foreign key, the first of its columns in <see cref="Object"/>.</summary>
    public string? Column { get; init; }

    /// <summary>The SQL of such a reference.</summary>
    public string? Code { get; init; }

    /// <summary>Whether the module's text is encrypted or hidden from this sign-in, so there is no line to find.</summary>
    public bool Hidden { get; init; }
}

/// <summary>Something <see cref="CatalogClient.FindReferencesAsync"/> has found so far.</summary>
public abstract record ReferenceEvent;

/// <summary>What the catalog knows, which comes first.</summary>
/// <param name="References">The references, those in modules without their lines.</param>
public sealed record CatalogReferences(IReadOnlyList<ObjectReference> References) : ReferenceEvent;

/// <summary>What the text of one module says.</summary>
/// <param name="Module">The module.</param>
/// <param name="Text">Its text, as the server stores it.</param>
/// <param name="References">The references in it; possibly none.</param>
public sealed record ModuleReferences(ReferenceObject Module, string Text, IReadOnlyList<ObjectReference> References) : ReferenceEvent;

/// <summary>A search of the other databases has come to one of them.</summary>
/// <param name="Database">Its name.</param>
/// <param name="Number">Which of them it is, from 1.</param>
/// <param name="Count">How many there are.</param>
public sealed record SearchingDatabase(string Database, int Number, int Count) : ReferenceEvent;

/// <summary>The search is over.</summary>
/// <param name="Hidden">Modules whose text is encrypted or hidden from this sign-in, and so was not searched.</param>
/// <param name="DependenciesReadable">Whether this sign-in may read the server's own record of dependencies; without it only the text was searched.</param>
/// <param name="SeesAllObjects">Whether this sign-in is shown every object; without it there may be modules that nothing here knows of.</param>
public sealed record ReferencesSearched(int Hidden, bool DependenciesReadable, bool SeesAllObjects) : ReferenceEvent
{
    /// <summary>Databases that could not be searched: offline, or closed to this sign-in.</summary>
    public IReadOnlyList<string> Unsearched { get; init; } = [];
}
