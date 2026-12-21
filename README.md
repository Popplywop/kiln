# Kiln

A terminal IDE for SQL Server and T-SQL, built on
[ConsoleForge](https://github.com/Popplywop/ConsoleForge).

> Early days: Kiln is being built in the open. Nothing here is usable yet.

## Planned

- An editor with T-SQL highlighting, running the whole batch or the statement under the cursor
- Results as a scrollable grid, several result sets per batch, and a messages pane for
  `PRINT`, `RAISERROR` and row counts
- Cancelling a running query, with results streaming in while it runs
- Execution plans drawn as a tree, with the expensive operators marked
- An object explorer that scripts tables, views and procedures
- Completion from the schema, and formatting through Microsoft's own T-SQL parser

## Building

```bash
git clone https://github.com/Popplywop/ConsoleForge
git clone https://github.com/Popplywop/kiln
cd kiln
dotnet run --project src/Kiln
```

With ConsoleForge checked out next to it, Kiln builds against that source; without it,
against the NuGet package. See [AGENTS.md](AGENTS.md).

## License

MIT
