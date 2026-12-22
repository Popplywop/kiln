# Kiln

A terminal IDE for SQL Server and T-SQL, built on
[ConsoleForge](https://github.com/Popplywop/ConsoleForge).

> Early days: the editor shell works (connect, edit, run, results). Everything under "Planned" does not exist yet.

## What works

- Connect from the command line, a saved connection or `KILN_CONNECTION`; a SQL login's password is asked for
- Find and replace in the editor, with whole-word and case options
- A T-SQL editor with syntax highlighting and parse errors marked in the gutter, open (with path completion), new and save files
- Run the whole script or selection (F5), or the statement under the cursor (F8), with results streaming in
  while you keep working, and cancel with Esc
- Results as a scrollable grid (several result sets, sideways scrolling) and a Messages tab with `PRINT`
  output, errors with their line, and row counts

```bash
kiln [file.sql] [-S server] [-d database] [-U user | -E] [-C]
kiln [file.sql] --connection-string "<connection string>"
kiln [file.sql] --profile <name>        # from ~/.config/kiln/connections.json
```

With nothing to connect to, Kiln lists the saved connections. There, `n` adds one, `e` edits and `d` deletes the
selected one (name, server, database, SQL login or integrated sign-in, and whether to trust the server
certificate); "save connection as profile" in the palette (Ctrl+P) saves the one in use. Passwords are never
saved: a SQL login is asked for its password each time. `KILN_CONNECTION` holds a connection string and
is used when no option names a server.

## Keys

| Key | Does |
|---|---|
| F5, Ctrl+E | Run the selection, or the whole script |
| F8, Ctrl+Enter | Run the statement under the cursor (Ctrl+Enter needs a terminal with the Kitty keyboard protocol) |
| Esc, Ctrl+C | Cancel the running query (Ctrl+C copies when idle) |
| Ctrl+S | Save (asks for a path if the buffer has none) |
| Ctrl+O | Open a file: type a path, Tab completes, Up/Down pick an entry, Enter opens (asks first if the buffer has unsaved changes; relative paths start at the current file's directory, else where Kiln was started; files over 10 MB and binary files are refused) |
| Ctrl+N | New empty buffer (asks first if there are unsaved changes) |
| Ctrl+F | Find in the editor: a bar under it, matches highlighted as you type (over the syntax colours), `3 of 17`. A selection on one line seeds the query |
| Enter, Shift+Enter, F3, Shift+F3 | Next / previous match, wrapping round (`↻` shows when it did); F3 with the bar closed reopens the last search |
| Alt+C, Alt+W | Match case / whole word, in the find bar |
| Ctrl+H, Ctrl+R | Find and replace: a second row appears. Enter in the replace field replaces the match and moves on; Alt+A replaces all as one undo step; Tab switches fields. (Many terminals send Backspace for Ctrl+H, so Ctrl+R is the same command) |
| Esc | Close the find bar, leaving the editor on the current match |
| Ctrl+Z | Undo in the editor (a run of typing is one step, up to 100 steps; undoing back to the saved text clears the `[+]` marker) |
| Ctrl+Y, Ctrl+Shift+Z | Redo (Ctrl+Shift+Z needs a terminal with the Kitty keyboard protocol) |
| F6 | Switch between editor and results (Tab also leaves the results; in the editor Tab indents) |
| F9 | Maximize the focused pane, or restore the split |
| Ctrl+Down / Ctrl+Up, Alt+Down / Alt+Up | Give the editor / the results two more rows (each pane keeps at least 3; kept for the session; "reset pane sizes" in the palette). Some terminals swallow one of the two families (Ctrl+Arrow in macOS Mission Control, Alt+Arrow in some multiplexers), so both are bound |
| F7 | Results / Messages |
| `[` `]`, Alt+Left/Right | Previous / next result set |
| Arrows, PgUp/PgDn, Home/End | In the grid: move the cell cursor (scrolls sideways too) |
| Ctrl+C | In the grid: copy the row, tab separated |
| Ctrl+P, F1 | Command palette: every command with its key |
| Ctrl+Q | Quit (asks if there are unsaved changes) |

## Planned

- Several buffers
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
