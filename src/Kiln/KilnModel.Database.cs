using ConsoleForge.Core;

using Kiln.Data.Catalog;

namespace Kiln;

// The database switcher: SSMS's database drop-down, as a filterable list.
internal sealed partial record KilnModel
{
    private Step OpenDatabases()
    {
        if (Catalog is not { } catalog) return Say("Not connected.", error: true);
        if (Run is not null) return Say("A query is running; cancel it or wait before changing database.", error: true);
        return (Say("Reading databases…"), DatabaseCommands.List(catalog, ActiveId));
    }

    private Step OnDatabasesListed(DatabasesListedMsg listed)
    {
        // The list was asked for from a buffer or screen the user has since left; opening it now would surprise them.
        if (listed.BufferId != ActiveId || Overlay is not null) return this;
        if (listed.Error is { } error) return Say("Could not read the databases: " + error, error: true);
        var current = Info?.Database;
        var entries = DatabaseChoices(listed.Databases, current);
        return (this with { Overlay = new PickerOverlay("Switch database", CommandPaletteState.From(entries, 12)), Notice = null }, null);
    }

    /// <summary>
    /// The picker's rows: the current database first (the list cannot start with a highlight elsewhere), then the user
    /// databases, then the system ones, as the server lists them. Those that cannot be entered say why on the right.
    /// </summary>
    internal static IReadOnlyList<CommandPaletteEntry> DatabaseChoices(IReadOnlyList<CatalogDatabase> databases, string? current)
    {
        string Note(CatalogDatabase d) =>
            string.Equals(d.Name, current, StringComparison.OrdinalIgnoreCase) ? "current"
            : !d.CanAccess ? "no access"
            : !d.State.Equals("ONLINE", StringComparison.OrdinalIgnoreCase) ? d.State.ToLowerInvariant()
            : d.IsSystem ? "system" : "user"; // never empty: a keyless palette row has its text cut short

        var ordered = databases
            .OrderByDescending(d => string.Equals(d.Name, current, StringComparison.OrdinalIgnoreCase))
            .ToList();
        return [.. ordered.Select(d => new CommandPaletteEntry(Note(d), d.Name, Cmd.Msg(new UseDatabaseMsg(d.Name))))];
    }

    /// <summary>Makes <paramref name="database"/> the active buffer's database, as <c>USE</c> would.</summary>
    private Step UseDatabase(string database)
    {
        if (Run is not null) return Say("A query is running; cancel it or wait before changing database.", error: true);
        if (string.IsNullOrWhiteSpace(database)) return Say("Which database? :use <name>", error: true);
        if (string.Equals(database, Info?.Database, StringComparison.OrdinalIgnoreCase)) return Say($"Already using {Info!.Database}");
        // A buffer that has not connected yet opens in the database it is set to.
        if (Session is null && Opener is not null && Info is { } pending)
            return (this with { Info = pending with { Database = database }, Explorer = Explorer.WithCurrent(database) }).Say($"Using {database}");
        if (Session is not { } session) return Say("Not connected.", error: true);
        return (Say($"Using {database}…"), Commands.UseDatabase(session, database, ActiveId));
    }

    /// <summary><c>:use Sales</c>, <c>:use [My DB]</c>; with no name, the picker.</summary>
    private Step UseCommand(string args)
    {
        var name = args.Trim();
        if (name.Length == 0) return OpenDatabases();
        if (name.Length > 1 && name[0] == '[' && name[^1] == ']') name = name[1..^1].Replace("]]", "]", StringComparison.Ordinal);
        return UseDatabase(name);
    }
}

/// <summary>The database list's I/O.</summary>
internal static class DatabaseCommands
{
    /// <summary>Lists the server's databases; replies with <see cref="DatabasesListedMsg"/> for buffer <paramref name="bufferId"/>.</summary>
    public static ICmd List(CatalogClient catalog, int bufferId) => Cmd.Run(async ct =>
    {
        try
        {
            return new DatabasesListedMsg(bufferId, await catalog.ListDatabasesAsync(ct).ConfigureAwait(false), null);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new DatabasesListedMsg(bufferId, [], e.Message);
        }
    });
}
