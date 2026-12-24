# Kiln

A terminal IDE for SQL Server and T-SQL, built on
[ConsoleForge](https://github.com/Popplywop/ConsoleForge).

![Kiln running a query against AdventureWorks](docs/images/kiln.png)

> Early days: the editor shell works (connect, edit, run, results). Everything under "Planned" does not exist yet.

## Install

Kiln is one native program: no .NET or anything else to install, and no administrator rights needed.

**Windows**, in PowerShell:

```powershell
irm https://raw.githubusercontent.com/Popplywop/kiln/main/install.ps1 | iex
```

**Linux** (x86_64):

```bash
curl -fsSL https://raw.githubusercontent.com/Popplywop/kiln/main/install.sh | sh
```

That downloads the latest [release](https://github.com/Popplywop/kiln/releases), checks it against the published checksum and
installs it for you alone: to `%LOCALAPPDATA%\Programs\Kiln`, which it adds to your PATH, or to `~/.local/bin`. Run it again to
update (on Windows, close Kiln first).

| | Windows, before the command | Linux, in place of `sh` |
|---|---|---|
| A certain version | `$env:KILN_VERSION = '0.1.0'` | `sh -s -- --version 0.1.0` |
| Another directory | `$env:KILN_INSTALL_DIR = 'D:\Kiln'` | `sh -s -- --dir ~/bin` |
| Uninstall (settings and saved connections stay) | `$env:KILN_UNINSTALL = '1'` | `sh -s -- --uninstall` |

The Windows variables last until the terminal is closed.

To install by hand, download the archive from the releases, unpack it and run `kiln`:

- **Windows** (`kiln-win-x64.zip`): keep `Microsoft.Data.SqlClient.SNI.dll` next to `kiln.exe`; it is SQL Server's network
  library. The program is not signed, so SmartScreen may ask the first time ("More info", then "Run anyway").
- **Linux** (`kiln-linux-x64.tar.gz`): glibc 2.35 or newer (Ubuntu 22.04, Debian 12, Fedora 36), with ICU (`libicu`) and
  OpenSSL, which most distributions have.

`kiln --check` tests the build and, with a connection (`kiln --check -S server`), the server: it prints a line for each
part and exits with 1 if one fails.

## What works

- Connect from the command line, a saved connection or `KILN_CONNECTION`; a SQL login's password is asked for
- Optional Vim editing in the editor (`--vim`, or "toggle Vim mode" in the palette), see [Vim mode](#vim-mode)
- Find and replace in the editor, with whole-word and case options
- Highlights as in Vim: the selection, find matches, the cursor line and the selected row of the grid and lists are
  backgrounds that keep the text's own colours, not reverse video; see [Highlights](#highlights)
- Autocomplete from the connected database: tables, views, columns (aliases resolved), procedures, functions and keywords, and `db.schema.table` and linked-server `server.db.schema.table` names; see [Autocomplete](#autocomplete)
- Go to a definition (F12), peek at it (Alt+F12), expand `*` to the columns (Alt+X), hover for what a name is (Alt+K) and see a routine's parameters while typing its call: see [Definitions, hover and signature help](#definitions-hover-and-signature-help)
- Format the document or the selection through Microsoft's T-SQL parser, comments kept, in one undo step: see [Formatting](#formatting)
- Safety nets: a connection can be tagged dev, test or prod and shows it in colour; an open transaction is shown and asked about before it is lost; a statement that destroys data (`DELETE` with no `WHERE`, `DROP`, `TRUNCATE`) asks first; see [Safety](#safety)
- Several buffers, like SSMS query tabs: each has its own file, undo history, results and connection, so a long query in one does not hold up another; a buffer can be pointed at another server (Alt+C) and the object explorer shows every server in use; see [Buffers](#buffers) and [Connections per buffer](#connections-per-buffer)
- A T-SQL editor with syntax highlighting and parse errors marked in the gutter, open (with path completion), new and save files
- Run the whole script or selection (F5), or the statement under the cursor (F8), with results streaming in
  while you keep working, and cancel with Esc
- Step through a script in a debugger (Alt+F5): breakpoints (F9), step (F10), step into procedures and functions (F11)
  and out (Shift+F11) with a call stack, continue (F5), the variables in a Locals tab and T-SQL watch expressions, all inside a transaction you commit or roll back at the end; see [Debugger](#debugger)
- An object explorer on the left (Ctrl+B or F2; the help bar says "F2 explorer" while it is hidden): a root for each server in use, with databases, tables, views, procedures and functions with their columns, indexes and parameters, loaded as you open them; see [Object explorer](#object-explorer)
- Panes in rounded boxes: the focused one has the accent border; windows under 60 columns or 16 rows drop the boxes to keep room for text
- Execution plans, estimated (Ctrl+L) or actual (Alt+M), as a tree in a Plan tab with the costly operators, bad estimates, warnings and missing indexes marked; see [Execution plans](#execution-plans)
- STATISTICS IO and TIME as a table in a Stats tab (Alt+S includes them with every run), and an activity monitor (Alt+T) with the blocking tree of the buffer's server, auto refresh and a kill with a question first; see [Statistics IO and TIME](#statistics-io-and-time) and [Activity monitor](#activity-monitor)
- Go from an error in the Messages tab to its line in the editor (Enter, a click, Alt+. and Alt+, between errors, `:cn`/`:cp`), with the failed lines marked in the gutter; see [Going to an error](#going-to-an-error)
- Snippets (`sel` then Tab) with tab stops and mirrors, built in and your own in `settings.json`: see [Snippets](#snippets)
- A query timeout and a row cap per result set, set in `settings.json`, per saved connection or per buffer: see [Query timeout and row limit](#query-timeout-and-row-limit)
- Your buffers come back at the next launch, with their cursors, connections and unsaved text; see [Session restore](#session-restore)
- Results as a scrollable grid (several result sets, sideways scrolling) and a Messages tab with `PRINT`
  output, errors with their line, and row counts
- In the grid: open a cell's whole value in a viewer (XML and JSON indented), and sort and filter the rows without
  running the query again; see [Viewing a cell](#viewing-a-cell) and [Sorting and filtering the grid](#sorting-and-filtering-the-grid)

```bash
kiln [file.sql] [-S server] [-d database] [-U user | -E] [-C]
kiln [file.sql] --connection-string "<connection string>"
kiln [file.sql] --profile <name>        # from ~/.config/kiln/connections.json
kiln [file.sql] --env prod              # tag the connection dev, test, prod or none (see Safety)
kiln [file.sql] --vim                   # Vim keys in the editor for this run (--no-vim: off)
kiln [file.sql] --no-restore            # start without the buffers of the last session
kiln --check [-S server ...]            # test this build and the connection, then exit
```

With nothing to connect to, Kiln lists the saved connections. There, `n` adds one, `e` edits and `d` deletes the
selected one (name, server, database, SQL login or integrated sign-in, and whether to trust the server
certificate); "save connection as profile" in the palette (Ctrl+P) saves the one in use. Passwords are never
saved: a SQL login is asked for its password each time. `KILN_CONNECTION` holds a connection string and
is used when no option names a server.

## Keys

| Key | Does |
|---|---|
| F5, Ctrl+E | Run the selection, or the whole script (with Vim keys on, Ctrl+E is Vim's in Normal and Visual mode, see [Vim mode](#vim-mode)) |
| F8, Ctrl+Enter | Run the statement under the cursor (Ctrl+Enter needs a terminal with the Kitty keyboard protocol) |
| Esc, Ctrl+C | Cancel the running query (Ctrl+C copies when idle) |
| Ctrl+S | Save. A buffer with no file asks for a path, with the same completion as Ctrl+O: Tab completes, Up/Down pick an entry, `~` is your home directory; it asks before replacing a file that exists |
| Ctrl+O | Open a file: type a path, Tab completes, Up/Down pick an entry, Enter opens it in a new buffer (or in the current one if that is empty and never used; a file that is open already is switched to; relative paths start at the current file's directory, else where Kiln was started; files over 10 MB and binary files are refused) |
| Ctrl+N, Ctrl+T | New empty buffer, on the connection of the one it was made from |
| Alt+C | Change the buffer's connection (also `:connect`, or "change connection…" in the palette); see [Connections per buffer](#connections-per-buffer). While the find bar is open Alt+C is "match case" instead |
| Ctrl+W | Close the buffer (asks about unsaved changes and about a running query; the last buffer becomes an empty one) |
| Ctrl+PageDown / Ctrl+PageUp, Ctrl+Tab / Ctrl+Shift+Tab | Next / previous buffer, wrapping round (Ctrl+Tab needs a terminal with the Kitty keyboard protocol or xterm's modifyOtherKeys) |
| Alt+1 to Alt+9 | Go to that buffer |
| Alt+B | List the buffers (Enter or 1-9 switches) |
| Shift+Alt+F, F4 | Format the selection (whole statements), or the script when nothing is selected; see [Formatting](#formatting). F4 is for terminals and multiplexers that swallow Alt chords. "format document" in the palette formats everything even with a selection |
| Ctrl+F | Find in the editor (in Vim's Normal and Visual mode it pages instead; use F3 or the palette): a bar under it, matches highlighted as you type (over the syntax colours), `3 of 17`. A selection on one line seeds the query |
| Enter, Shift+Enter, F3, Shift+F3 | Next / previous match, wrapping round (`↻` shows when it did); F3 with the bar closed reopens the last search |
| Alt+C, Alt+W | Match case / whole word, in the find bar |
| Ctrl+H, Ctrl+R | Find and replace: a second row appears. Enter in the replace field replaces the match and moves on; Alt+A replaces all as one undo step; Tab switches fields. (Many terminals send Backspace for Ctrl+H, so Ctrl+R is the same command) |
| Esc | Close the find bar, leaving the editor on the current match |
| Ctrl+Z | Undo in the editor (a run of typing is one step, up to 100 steps; undoing back to the saved text clears the `[+]` marker) |
| Ctrl+Y, Ctrl+Shift+Z | Redo (Ctrl+Shift+Z needs a terminal with the Kitty keyboard protocol) |
| Ctrl+Space, Alt+/ | Open the completion list at the cursor (see [Autocomplete](#autocomplete)); while it is open Up/Down/PgUp/PgDn choose, Enter or Tab accept, Esc closes it. Terminals that send Ctrl+Space as NUL work too; Alt+/ is for terminals, input methods and multiplexers that swallow Ctrl+Space |
| Tab, Shift+Tab | In the editor: expand a snippet name typed in full (`sel` Tab); inside a snippet, next / previous tab stop (see [Snippets](#snippets)). Otherwise Tab fills with spaces up to the next tab stop (every four columns), and Backspace over spaces goes back to the previous one. "insert snippet…", "set query timeout…" and "set max rows…" are in the palette |
| F6 | Cycle explorer (when shown), editor, results (Tab also leaves the results and the explorer for the editor; in the editor Tab indents) |
| F2, Ctrl+B | Show or hide the object explorer; the help bar at the bottom lists it as `F2 explorer` (or `F2 hide explorer`) whenever the window is wide enough for it, and the palette lists it as "toggle object explorer". With Vim keys on, Ctrl+B is Vim's page-up in Normal and Visual mode: use F2 there; see [Object explorer](#object-explorer) |
| Ctrl+F9, Alt+Z | Maximize the focused pane, or restore the split |
| Alt+F5, Alt+D | Debug the selection, or the whole script; see [Debugger](#debugger) |
| F9 | In the editor: set or clear a breakpoint on the cursor's line |
| F10, Alt+N / F11, Alt+I | Debugger: step over / step into a procedure or function the statement calls; outside a session they start one |
| Shift+F11, Alt+O | Debugger: step out, to the statement after the call in the caller; in the script, run to the end |
| F5 / Shift+F5 | While debugging: continue to the next breakpoint / stop (asks whether to commit or roll back) |
| Shift+F9 | Debugger: add a watch expression |
| Ctrl+Down / Ctrl+Up, Alt+Down / Alt+Up | Give the editor / the results two more rows (each pane keeps at least 3; kept for the session; "reset pane sizes" in the palette). Some terminals swallow one of the two families (Ctrl+Arrow in macOS Mission Control, Alt+Arrow in some multiplexers), so both are bound |
| Ctrl+L | Show the estimated execution plan of the selection, or the whole script, without running it; see [Execution plans](#execution-plans) |
| Alt+M | Include the actual execution plan with every run, or stop (SSMS's Ctrl+M is the same byte as Enter in a terminal) |
| Alt+S | Include STATISTICS IO and TIME with every run, or stop (`stats on` in the status bar; also `:stats`); see [Statistics IO and TIME](#statistics-io-and-time) |
| Alt+T | Activity monitor: the sessions of the buffer's server, who blocks whom, kill (also `:activity`); see [Activity monitor](#activity-monitor) |
| F7 | Go round Results, Messages and (when a run brought them) Plan and Stats |
| Enter | In the Messages tab, on an error: go to its line in the editor (also a click on it); see [Going to an error](#going-to-an-error) |
| Alt+. / Alt+, | Go to the next / previous error of the last run in the editor, wrapping round (also `:cn` / `:cp`) |
| `[` `]`, Alt+Left/Right | Previous / next result set |
| Arrows, PgUp/PgDn, Home/End | In the grid: move the cell cursor (scrolls sideways too) |
| Ctrl+C | In the grid: copy the row, tab separated |
| F12, Alt+G | Go to definition: the table, view, procedure, function or trigger under the cursor opens as `CREATE OR ALTER` (a table as `CREATE TABLE`) in a new buffer on the same connection and database; see [Definitions, hover and signature help](#definitions-hover-and-signature-help) |
| Alt+F12, Alt+P | Peek definition: the same text in a read-only box over the editor; Up/Down/PgUp/PgDn scroll, Enter opens it in a buffer, Esc closes |
| Alt+X | Expand the `*` (or `alias.*`) in a select list to the columns it stands for, as one undo step |
| Alt+K | Hover: what the name under the cursor is (a column's type, nullability and table; a table's rows and columns; a routine's parameters); any key closes the box |
| Alt+H | Query history: every run is recorded; a filterable list, newest first, with a preview; Enter opens the run in a new buffer, Tab inserts it at the cursor; see [Query history](#query-history) |
| Alt+E | Export the result set (CSV, TSV, JSON or INSERT statements) to the clipboard or a file; see [Exporting and copying results](#exporting-and-copying-results) |
| Ctrl+U | Switch the buffer's database from a list (also `:use <db>`; with Vim keys on, or on the Plan tab, it is palette-only); see [Switching database](#switching-database) |
| `y`, `Y`, `c`, `C` | In the grid: copy the cell, the row with headers, the column, the column with its header |
| Enter, `v` | In the grid: open the cell's whole value in the cell viewer; see [Viewing a cell](#viewing-a-cell) |
| `s` | In the grid: sort by the cell's column, ascending, then descending, then off; see [Sorting and filtering the grid](#sorting-and-filtering-the-grid) |
| `/` | In the grid: filter the rows (Enter keeps the filter, Esc takes it off; Esc in the grid does too) |
| Ctrl+P, F1 | Command palette: every command with its key |
| Ctrl+Q | Quit (one question listing every buffer with unsaved changes: save all, discard all, cancel; with [session restore](#session-restore) on, unsaved work is kept instead and nothing is asked) |

## Buffers

Each buffer is a script with everything that goes with it: its text and undo history, its file, its find bar,
its results and messages, its run, and **its own connection to the server**. That is how SSMS works, and it is
why a `WAITFOR` or a big `SELECT` in one buffer leaves the others free, and why `USE`, `SET` options, temp
tables and open transactions stay in the buffer that made them. The first buffer uses the connection Kiln
opened at start; each later one opens its own on its first run (the status bar says "connects on run" until
then) on the **same server and sign-in as the buffer it was made from**, in the database that buffer is in (a SQL
login's password is kept in memory for that, never on disk, so it is not asked for again), and closes it with the buffer.

- **Tabs** are drawn in the editor's top edge when more than one buffer is open: `1 a.sql ● │ 2 [No Name] ▶`,
  the one in front as a chip in the accent colour, `●` for unsaved changes, `▶` for a running query, the server and database of the
  buffer in front at the right-hand end (the database alone when the window is too narrow for both). When the buffers
  are not all on one server, those on another server than the one in front carry `@server` (`2 q.sql @127.0.0.1`). With more tabs than room the strip scrolls around the active one and
  shows how many are hidden at each end (`‹3 … 5›`). Windows too small for boxes show `buffer 2/3` in the
  status bar instead; the status bar also says when queries run in buffers that are not in front.
- **Running in the background**: switch away from a running buffer and its rows keep streaming into it. Esc
  cancels the query of the buffer in front only.
- **Opening**: Ctrl+O puts the file in a new buffer, unless the current one is empty and has never been used.
  A file that is already open is switched to, not opened twice. `:e` is Vim's: it replaces the buffer in front.
- **Closing**: Ctrl+W (or `:q` when more than one is open, as `:q` closes a window in Vim). A buffer with
  unsaved changes asks; one with a running query asks first whether to cancel it. Closing the last buffer
  leaves an empty one on the same connection.
- **Quitting** with unsaved changes in several buffers asks once, listing them. Save all writes them one after
  another, switching to each; one with no file asks for a path.
- **Explorer** actions work on the buffer in front. `s` and `S` put their `SELECT` there; `c` (script CREATE)
  opens the definition in a new buffer, since it is something to read and change rather than to append to a
  query (an empty unused buffer is used as it is). `u` changes the database of that buffer's connection only.
  A node of another server than the buffer in front sends its action to a new buffer on its own server; see
  [Connections per buffer](#connections-per-buffer).
- Vim keys and the clipboard setting are the same in every buffer. Vim's registers belong to the buffer.

## Connections per buffer

A buffer's connection is its own, as in SSMS: Alt+C (also "change connection…" in the palette, and `:connect` in Vim's
command line) lists where it can go, filtered as you type: the connection it is on (`current`), the others that some
buffer is on (`open`: their password is already in memory, so none is asked), the saved connections (`saved`; one that
is already open is listed once, as open), and **New connection…**, which opens the connect form (the same one as at
start) over the window. Enter on the form saves the connection (no password) and points the buffer at it; Esc comes back
to the editor with nothing changed. `:connect <name>` goes straight to an open or saved connection (part of the name will
do, if only one matches). A SQL login asks for its password in a small prompt, used for that connection only; Windows and
Entra sign-in need none.

The change opens a **new session first** ("Connecting to X…" in the status bar, Esc gives up) and closes the old one only
when the new one is open, so a wrong password or an unreachable server leaves the buffer as it was, with the error shown.
It is refused while the buffer's query runs. What lived on the old session (the current database, `SET` options, temp
tables, an open transaction) goes with it, as in SSMS; the buffer opens in the new connection's database (the saved
connection's, else the login's default). The buffer's text, undo history, results, messages and plans stay: they are what
it produced and are still worth reading. Autocomplete reads the new server's schema (the cache is keyed by server and
database), and a completion list that was open is closed.

The object explorer shows **one root for each server any open buffer is on**, each with its Databases folder; the root of
the buffer in front is in the accent colour and marked `active` once there is more than one. Two sign-ins to the same host
are told apart by user (`localhost (sa)`, `localhost (alice)`); `localhost` and `127.0.0.1` are two servers, as in SSMS. A
root goes when no buffer is on its server any more (there is no separate "disconnect"). Actions on a node use **that
node's server**: for a node of the server the buffer in front is on they work as described under
[Object explorer](#object-explorer); for another server's node `s`, `S` and `c` open a new buffer connected there, in the
node's database (the script has no `USE`), and `i` and `u` are refused with a note, since the buffer in front cannot see
that object. `n` opens an empty buffer on the node's server and database from any node.

## Session restore

Kiln keeps the session in `~/.config/kiln/session.json`, next to `settings.json`: the open buffers in order, the one in
front, each buffer's file, cursor and scroll position, and the connection and database it was on. It is written about
5 seconds after something changes (an edit, opening, closing or switching a buffer, a new connection or database) and when
you quit; each write is a temporary file then a rename, so a crash leaves the old session or the new one. The text of a
buffer with no file, and the unsaved changes of a file, go to `~/.config/kiln/autosave/<id>.sql` (the directory is mode
0700 and the files 0600, since scripts are private); the file itself is never touched until you save.

At the next launch the buffers come back: a file reloads from disk and unsaved changes are put back on top and the buffer
is marked modified; a buffer with no file comes back from its autosave; a file that has gone is left out with a notice
(unless it had unsaved text, which stays as a new file of that name). A file named on the command line is put in front
(an open buffer for it is switched to). Autosave files of closed buffers are removed.

A password is never written: a connection is stored as server, database, sign-in and user. No connection is opened for
restoring. The front buffer connects as you launched Kiln; other buffers on the same server and sign-in share that
connection's credential and open their session on their first run; a buffer that was on another server asks for a
SQL login's password when first run (say F5 again once connected), and an integrated or Entra one just connects.

Since unsaved work is kept, Ctrl+Q does not ask about unsaved buffers while this is on (closing a single buffer still does).
`"restoreSession": false` in `settings.json`, "toggle session restore" in the palette or `:set norestore` turns it off
(and deletes what was kept); `kiln --no-restore` skips reading it for one run, and the new session replaces the old one.
Two Kilns open at once share one session file: the last to write wins.
## Safety

Three guards against the mistakes that hurt most. None has a key of its own (so none clashes with another); each is in the
palette (Ctrl+P) and has a command in Vim's `:` line.

**Environment tag.** A saved connection can be tagged `dev` (green), `test` (amber) or `prod` (red), on the connect form
(the `Env` row, last in Tab order: Left/Right or Space cycle it), with `--env dev|test|prod|none` (for `--profile`,
`--connection-string` and `KILN_CONNECTION` too; it overrides the saved tag, `none` clears it), or `:env <tag>` /
"tag connection environment…" in the palette (the active buffer only, for this session). It is stored as `"environment":
"prod"` in `connections.json`; an untagged connection omits the field, and files from before the tag still load. A tagged
buffer shows it in the colour of the theme's error, warning or success: the editor border (thick when focused, rounded
otherwise), a `PROD` chip with `server · db` in the editor's top-right title, the connection segment of the status bar,
the buffer's tab and the Alt+C picker and saved list. In a narrow title the label outlasts the server and database.

**Open transactions.** After each run (and after a cancel) Kiln reads `@@TRANCOUNT` on that buffer's session. While it is
above zero the status bar shows `TRAN n` in the warning colour, and the buffer's tab does too. Closing the buffer
(Ctrl+W, `:q`, `:bd`), pointing it at another connection (Alt+C) or quitting (Ctrl+Q, `:qa`) asks first: **c** commits,
**r** rolls back (both on that buffer's session), **a** closes anyway (the transaction is rolled back when the session is
closed), Esc cancels. After the unsaved-changes question, if there is one. The last buffer of the window is not asked
about on close, since its session carries on. `:q!`, `:qa!` and `:bd!` skip the question. `:commit` and `:rollback` (and
the palette entries) end the transaction without leaving.

**Dangerous statements.** Before a run Kiln parses the script with Microsoft's T-SQL parser and lists what it would be
sorry to run: `UPDATE` or `DELETE` with no `WHERE` (and no `TOP`; `WHERE 1=1` counts as a `WHERE`), `DROP` of a table,
view, procedure, function, database, schema, index and the like, `TRUNCATE TABLE`, and `ALTER TABLE ... DROP`. Temp tables
(`#t`) and table variables are left out. A dialog gives the line and first line of each; **r** runs anyway, Esc (or c, n)
cancels. Enter does not answer it. F5, F8, a selection, `:run` and the actual plan are guarded; the estimated plan is not,
since it runs nothing. Not looked into: `MERGE`, dynamic SQL (`EXEC('...')`), the bodies of procedures, functions and
triggers being created, and a batch that does not parse.

`confirmDangerous` in `settings.json` (or `:set confirmdangerous=prod|always|never`, or "cycle confirm dangerous
statements" in the palette) chooses when: `prod` (the default) only on a connection tagged prod, `always`, or `never`.

## Query history

Every run (F5, F8, `:run`) is appended to `~/.config/kiln/history.jsonl`, next to `settings.json`: one JSON
object per line with the time, server, database (the one the run started in), the text, duration, rows and
whether it succeeded, failed or was cancelled. No passwords or connection strings are stored. The file keeps the
last 2000 runs and trims itself when written, text over 64 KiB is cut, a line damaged by a crash is skipped, and
the file is private to you (mode 0600). `"history": false` in `settings.json` switches it off.

Alt+H (or "query history..." in the palette) lists the runs newest first, loaded in the background. Type to
filter, Up/Down to move, Enter opens the run in a new buffer, Tab inserts it at the cursor of the current one,
Esc closes. The preview under the list shows the whole text.

## Going to an error

An error in the Messages tab (F7) reads `Msg 208, Level 16, State 1, Line 7`, and the line is the one in the editor, not
the line within the batch: Kiln adds the line the batch starts on (after `GO` splitting) and, for a selection or F8, the
line the selection or statement starts on. Errors raised inside a stored procedure, function or trigger carry the object's
own line numbers and have no line to go to.

The Messages tab's cursor line has the selected-row background (dimmer while another pane has the keys). Enter on an error, or on any line of its text (or a
click on it), puts the editor's cursor on the first non-blank character of that line, scrolls it into view and gives the
editor the keys (closing the find bar, and un-maximizing the results if it filled the screen). Alt+. and Alt+, step to
the next and previous error from the editor, wrapping round, and the Messages cursor follows; in Vim `:cn`, `:cp`
do the same, `:cc` goes to the current error again and `:cc N` to the Nth, and `:copen` shows the Messages tab. "go to
error" is in the palette too.

The lines the run failed on are marked `✗` in the gutter (beside the `●` of parse errors) until the next edit, which
moves lines, or the next run. A jump goes by the line number the run reported, so after editing above it the line may
be a few off; run again to refresh. There is no timed highlight: the gutter mark stays instead.

## Exporting and copying results

Alt+E (or the palette) exports the result set in front. Pick a format, then a destination: the clipboard, or a
file whose path is asked for (default `results.<ext>` in the working directory).

| Format | Details |
|---|---|
| CSV | RFC 4180: CRLF line ends, fields quoted when they hold a comma, quote or line break, NULL is an empty field |
| TSV | Tab separated, quoted the way spreadsheets read it |
| JSON | An array of objects with typed values: numbers and booleans as such, dates in ISO 8601, binary as `0x...`, NULL as `null`, repeated column names suffixed |
| INSERT | `INSERT INTO [dbo].[Results] (...) VALUES` in batches of 1000 rows, `N'...'` strings, `0x...` binary; rename the table afterwards |

Files are written UTF-8 without a byte order mark, streamed row by row into a temporary file and then moved, so
a failure leaves nothing half written. An existing file is never overwritten silently: Kiln asks. The clipboard
takes at most 256 KiB of text; a larger set says so and points to a file.

In the grid: `y` copies the cell, `Y` the row with the column headers, `c` the column, `C` the column with its
header, Ctrl+C the row; all tab separated. "grid: copy all rows with headers (TSV)" in the palette copies the set.
There is no multi-row selection yet.

Copying and exporting work on the rows the grid shows: with a sort or a filter on, the clipboard and the file get the
rows in that order, and only those that pass. The export picker's title says how many.

## Viewing a cell

Enter or `v` in the grid (or "grid: view cell" in the palette, or `:cell` with Vim keys on) opens the current cell in a
large dialog: the column's name, its type and length (characters, or bytes for binary), and the whole value, which
the grid cuts at 40 columns. A NULL says `NULL` in the muted colour, apart from a text that spells it.

- XML (an `xml` column, or text that starts with `<` and parses) and JSON (text starting with `{` or `[` that parses) are
  shown indented. When they do not parse, or are over 2,000,000 characters, the value is shown as it is, and the line
  above says so. DTDs in XML are refused, never read.
- Text wraps at the width; indented XML and JSON, and binary (a hex dump: offset, bytes, characters), scroll sideways instead.
- Keys: arrows, PgUp/PgDn, Home/End scroll (Left/Right sideways when not wrapping); `w` turns wrapping on or off; `y` or
  Ctrl+C copies the value as shown (indented, and binary as `0x...`), `Y` as the server sent it; Esc, Enter or `q` closes.
  The copy is limited like every clipboard copy, 256 KiB; the dialog says when a value is too big and points at export.
- Only the rows on screen are built, so a value of several megabytes opens and scrolls as fast as a short one. Lines
  are broken by character count, which is exact except for wide (CJK) characters.

## Sorting and filtering the grid

Both are done in Kiln on the rows that came back; the query is not run again and the rows are not touched, so the
server's order is one `s` away.

- `s` sorts by the column under the cursor: ascending (header `▲`), descending (`▼`), then off; another column starts
  at ascending. "grid: clear sort" in the palette and `:nosort` take it off; `:sort` does what `s` does.
- Numbers compare as numbers whatever their type, dates by the instant, text ignoring case with ordinal rules (never the
  machine's culture), binary by bytes. NULL is lowest, as in SQL Server: first when ascending, last when descending.
  Equal values keep the order the server sent them in, either way.
- `/` opens a filter line in place of the help bar. A filter is one of:
  - `text`: rows where any cell contains the text, ignoring case;
  - `column:text`: that column's cell contains the text; `column=value`: it is the value (numbers compare as numbers, so
    `Price=34.5` finds `34.50`); `column!=value`: it is not. NULL is `NULL`: `Name=NULL`;
  - the column is its name ignoring case, or a prefix only one column has; `[Order ID]=5` for a name with spaces;
    `Name="  padded "` keeps the spaces of a value;
  - if the part before the `:` or `=` is no column, the whole line is plain text, so `12:30` searches for that.
  Cells are compared as the grid shows them. With 20,000 rows or fewer the grid follows each keystroke; a larger set
  is filtered at Enter. Enter keeps the filter, Esc (in the line, or later in the grid) shows all rows again.
  `:filter text` sets one from Vim's command line, `:nofilter` takes it off.
- The title says `12 of 121,317 rows`, the sorted column and the filter; the `#` column keeps each row's number from the
  server's order, so a sorted grid still says where a row came from.
- A set that is still arriving can be sorted and filtered: rows that come later are filtered and put in place as they
  arrive. A new run starts without either.

## Switching database

Ctrl+U (or "switch database..." in the palette, or `:use <db>` in Vim's command line; `[Name]` works) lists the
databases on the server, the current one first and marked, with system, offline and no-access databases noted.
Type to filter, Enter switches the buffer's connection (as `USE` does, for that buffer only); a failure is shown.

## Highlights

Highlights are backgrounds, as in Vim, so the syntax colours stay readable under them; nothing is drawn in reverse video.
They come from the theme (ConsoleForge's `Adaptive`, which follows a light or dark terminal):

| What | Looks like | Vim's group |
|---|---|---|
| The editor's selection, and a snippet's placeholder being filled in | a blue-grey background | `Visual` |
| Find matches, and the one the editor is on | a yellow background, the current one orange and bold | `Search`, `CurSearch` |
| The cursor's line and its line number, while the editor has the keys | a faint grey background across the pane | `CursorLine` |
| The selected row of the grid, the explorer, the plan tree, Locals, Watch, Call stack, Messages, the palette and the pickers | a blue-grey background | `CursorLine` |
| The same in a pane that does not have the keys | a dimmer grey, a step above the cursor line, so the row is kept but the focused pane stands out | an inactive window |
| The grid's cell cursor | a step brighter than its row | `Visual` |
| The statement the debugger is paused on | a blue background of its own over each of its lines, so it does not read as a find match; a find and the selection show over it | `debugPC` |

The status bar's mode and environment tags and the tab of the buffer in front are chips: their colour as a background
with light or dark text on it.

In a terminal with only 16 colours a faint background cannot be told from the page, so the selection, the cursor line's
tint (an underline instead), the selected rows (Kiln's own Locals, Watch, Call stack and Messages rows as well as the
grid, lists and trees) and the debugger's statement fall back to reverse video, the same way everywhere.

| Setting in `settings.json` | Default | Also |
|---|---|---|
| `"cursorLine"` | `true` | `:set cursorline` / `:set nocursorline` (`cul`, `nocul`, `cul!`, `cursorline?`), "toggle cursor line" in the palette |

## Mouse

On by default (`"mouse": false` in `settings.json` turns it off): a click puts the editor cursor there, picks the
grid cell, a result tab (Results, Messages, Plan) or a buffer tab, and focuses the pane; the wheel scrolls the
editor, moves the grid's row cursor three rows, and scrolls the explorer. Dragging and hover are not reported, so
there is no drag selection. With mouse reporting on, many terminals select text with Shift held.

## Object explorer

Ctrl+B or F2 (or "toggle object explorer" in the palette) shows a tree on the left in its own box, titled `Explorer`,
with the accent border while it has the keys. Windows of 100 columns or more show it from the start; narrower ones
start without it, and your choice is remembered in `settings.json` (`"explorer": { "visible": true, "width": 40 }`;
`visible` left out or `null` means automatic). It needs a window of at least 58 columns and never takes the editor's last
40; below 60 columns, where the panes lose their boxes, it is not drawn at all. F6 cycles explorer, editor and results.
Ctrl+Left and Ctrl+Right (or Alt+Left and Right, for terminals that swallow the first) change its width by two columns
while it is focused, and the width is remembered.

```
Server            (one root for each server a buffer is on, see Connections per buffer)
├ Databases
│ └ AdventureWorks2022            (accent colour: the editor's current database)
│   ├ Tables  ─ Sales.SalesOrderHeader (31k rows) ─ Columns, Indexes, Triggers
│   ├ Views   ─ Columns, Triggers
│   └ Programmability ─ Stored Procedures, Functions ─ Parameters
│                     └ Database Triggers             (ON DATABASE)
├ Linked Servers ─ REPORTS (what it connects to) ─ its databases ─ Tables, Views ─ Columns
└ Server Triggers                                     (ON ALL SERVER, logon included)
```

Arrows, Enter, Space, Home/End and PageUp/PageDown work as in any tree. Opening a folder reads it from the server on
connections of its own (the editor's session is never used, so a query can run while you browse, and its database,
temp tables and transaction are untouched); a "loading…" row shows meanwhile. If the server refuses (no permission,
database offline), the node closes and the status bar says why. Columns show their type on the right, `?` when nullable,
and `◆` for primary key columns; tables show a row count (9,876, 31k, 1.2M: the server's figure from `sys.partitions`).
Triggers show what fires them (`insert, update`, `instead of delete`); one that is disabled is dimmed and says `off`.
A linked server is only contacted when you open it; one that is down or slow closes again after about ten seconds with the reason in the status bar.

| Key | Does |
|---|---|
| `s` | Put `SELECT TOP 1000 * FROM [schema].[table];` for the table or view in the editor (a linked server's with its four-part name) |
| `S` | The same, and run just that statement |
| `c` | Put a `CREATE` script for the table, view, procedure, function or trigger in the editor |
| `n` | A new, empty buffer on the node's server and database (a server or Databases node: that server, in the database of a buffer on it) |
| `m` | Modify: open the view, procedure, function or trigger as `CREATE OR ALTER` in a new buffer on that server and database |
| `i` | Put the node's name at the editor's cursor (`[Sales].[Order]`, a column, `@parameter`, a database, `[linked].[db].[dbo].[table]`) |
| `u` | `USE` the node's database for the editor's session (refused while a query runs, and not for a linked server's databases, which `USE` cannot reach) |
| `r` | Read the node's folder again; whatever was open below it is reopened |
| `/` | Filter by name: contains, ignoring case, as you type; Enter keeps it, Esc drops it. Only what has been loaded is searched |

The same actions are in the palette ("explorer: ...") whenever the explorer is on screen, whatever has the keys.

- **Where text goes**: into an empty (or whitespace-only) buffer it replaces the text; otherwise it goes after the last
  line with one blank line between, and the cursor ends after it. It never replaces your text and never runs unless asked (`S`).
- **Names** are always bracket-quoted (`]` doubled), so `a]b` or a reserved word is safe. An object in a database other than
  the editor's gets a three-part name (`SELECT`, insert) or a `USE [db]` and `GO` first (`CREATE` script). Catalog queries
  take names as parameters and switch database with `ChangeDatabase`; no name is ever pasted into SQL.
- **CREATE scripts** (after other text, a view, procedure or function gets a `GO` line first so it starts its own batch) for views, procedures, functions and triggers are the stored text; encrypted ones and ones
  you cannot see say so. A table's script is generated from the catalog: columns with types, nullability, identity,
  defaults and computed columns, the primary key and unique constraints. Indexes, foreign keys, check constraints,
  collations, partitioning and filegroups are not included.
- Not there yet: Agent jobs, synonyms, user types, definitions of a linked server's objects, linked servers whose source has no
  databases (some non-SQL Server providers), schemas as a grouping level, mouse selection, and filtering folders that
  have not been opened.

## Execution plans

- **Estimated plan** (Ctrl+L, or "estimated plan" in the palette): nothing runs. Kiln turns `SET SHOWPLAN_XML ON` on
  for the buffer's session, collects the plan of each batch of the selection (or the whole script), and turns it off
  again whatever happens, an error or a cancel included, so the session never stays in showplan mode.
  "estimated plan for statement" in the palette does the same for the statement under the cursor.
- **Actual plan** (Alt+M toggles "include actual plan", shown as `actual plan on` in the status bar): every run
  (F5, F8, the explorer's SELECT TOP 1000) then runs with `SET STATISTICS XML ON`, which also switches off again at
  the end. The plans come back as extra result sets; Kiln recognises them (one `xml` column named
  *Microsoft SQL Server 2005 XML Showplan*) and keeps them out of the grid, so the Results tab holds only data.
  Without a grid, or after an estimated plan, the Plan tab comes up by itself; otherwise F7 goes there.

The **Plan** tab (it exists once a run brought a plan, and belongs to the buffer that ran) shows a tree: one root per
statement (its text and total cost), the operators below it as `Clustered Index Scan [Sales].[SalesOrderDetail].[PK_…]`
with their share of the statement's cost at the right (`34.2%`; with an actual plan also `rows / estimated rows`).
Arrow keys, PgUp/PgDn, Home/End, Enter and Space (open and close) move through it with the results pane focused.

| What is marked | How |
|---|---|
| Costly operator | Label in the warning colour from 25% of the statement's cost, in the error colour from 50%. An operator's cost is its own: its subtree less its children's, never below zero |
| Bad row estimate | Actual plans: ` rows ×12` (more rows than expected) or ` rows ÷12` (fewer) after the label when the actual rows, against the estimate for all executions, are 10 times off or more and at least 100 rows are involved on the larger side |
| Warning | `⚠` before the operator or statement: implicit conversions that affect the plan, missing join predicate, spills, missing or stale statistics, memory grant and wait warnings |
| Missing index | `missing index 83%` on the statement |

The box beside (or, in a narrow pane, below) the tree gives the details of the node under the cursor: object,
costs, estimated and actual rows, executions, time and reads (summed over threads), predicates (seek and residual),
output columns, and every warning in full; for a statement also the memory grant, parallelism and the missing index
as a `CREATE INDEX`. Ctrl+D and Ctrl+U scroll it when it has more to say than fits (`▲`/`▼` on its edge say so).

| Key (Plan tab, results focused) | Does |
|---|---|
| `m` | Put the statement's missing index suggestion (with a `USE`) in a new buffer |
| Ctrl+D, Ctrl+U | Scroll the details down / up |
| Ctrl+C | Copy the details of the node as text |

In the palette: "show execution plan", "copy plan XML" (the plan the cursor is in), "save plan as .sqlplan" (next
to the script's file, or in the directory Kiln started in; an existing file is never overwritten, the next free
`name-2.sqlplan` is used), and "plan: missing index in new buffer". A `.sqlplan` opens in SSMS and Azure Data Studio.

Needs the `SHOWPLAN` permission on the database. Not drawn: plans inside subqueries of scalar expressions.

## Statistics IO and TIME

Alt+S (palette: "include statistics IO/TIME", `:stats`; `stats on` in the status bar) runs everything with
`SET STATISTICS IO, TIME ON`, as the actual plan does (Alt+M): the session is switched back at the end of the run
whatever happened, an error or a cancel included, so it never stays chatty. An estimated plan (Ctrl+L) runs nothing and so
collects nothing.

The numbers the server sends back as messages go to a **Stats** tab (after Messages, and after Plan when there is one; F7
reaches it, "show statistics" in the palette brings it up; arrows, PgUp/PgDn, Home/End scroll it). Per statement, a heading
with its parse and compile time and its execution time (CPU and elapsed, in milliseconds), then a table:

```
Statement 2 · batch 1 · compile: cpu 4 ms, elapsed 4 ms · execution: cpu 6 ms, elapsed 18 ms
Table              Scans  Logical  Physical  Read-ahead  LOB logical
SalesOrderDetail      13       83         0           0            0
Product                1        7         0           0            0
Total                 14       90         0           0            0
```

- Lines are tied to statements by order: a statement ends at its `Execution Times` line. The number is the statement's
  place among everything the server reported on in the run; statements that read nothing and took no time (a `DECLARE`,
  a `SET`) are counted but not listed. Parse and compile time is reported once per batch, so it sits on the batch's first
  statement.
- With more than one statement a last block adds everything up: the counters and both times.
- Temp tables are named without the padding the server gives them (`#found`, not `#found_____…0000000000E6`); a columnstore's
  segment lines join their table's row; LOB physical and read-ahead reads, the page server counters of Hyperscale and the
  segment counters get columns only when something used them.
- The server's own lines stay in the Messages tab, dimmed. The two `SET` statements Kiln runs itself to switch it on and off
  are left out, so they never count as a statement.
- English servers only: the messages are in the server's language, and one in another is not recognised (it stays in
  Messages and the Stats tab is empty).

## Activity monitor

Alt+T (palette: "activity monitor…", `:activity` or `:act`) lists the sessions of the server the buffer is connected to
and what they wait for, from `sys.dm_exec_sessions`, `sys.dm_exec_requests`, `sys.dm_os_waiting_tasks` and
`sys.dm_exec_sql_text`. It reads over a connection of its own, so it works while the buffer's query is running (that is often
the thing to look at), and refreshes itself every 5 seconds while it is open (`r` reads at once).

Columns: session id, login, host, program, database, status, command, wait type and how long, the session that blocks it, CPU,
logical reads, time (how long the request has run, or for a sleeping session how long it has been idle), open
transactions, and the statement it is running (a sleeping session shows the batch it ran last, which is how a
forgotten open transaction is recognised). A narrow window drops columns, the least useful first.

**Blocking** is shown as a tree. Head blockers (sessions that block others and wait for nobody) come first, in the error
colour, with the sessions they block indented beneath them (`└ 60`, in the warning colour, deeper for a chain);
then the other sessions by id. A ring of sessions that wait for each other has no head: the lowest id stands in for one.
A session in a chain is always listed, whatever the filters say.

| Key | Does |
|---|---|
| Up, Down, PgUp, PgDn, Home, End | Move the cursor; it stays on its session when the list refreshes |
| Enter | Details: login, host, program, wait and resource, who blocks it and how many it blocks, times, the full statement and the input buffer (`sys.dm_exec_input_buffer`); Up and Down scroll; Esc goes back |
| `k` | Kill the session, after asking: the question names the session, its login, host, program, statement and open transactions; `y` kills, `n` or Esc cancels. The server's reason is shown if it refuses (typically no `ALTER ANY CONNECTION` permission) |
| `r` | Refresh now |
| `s` | Hide or show sleeping sessions (shown by default) |
| `x` | Show or hide the server's own sessions (hidden by default) |
| Esc | Close |

Kiln's own connections (one per buffer) are shown in the accent colour and are refused for killing, as are the server's
own sessions. Seeing other sessions needs `VIEW SERVER STATE` (`VIEW SERVER PERFORMANCE STATE` on SQL Server 2022 and
later, `VIEW DATABASE STATE` on Azure SQL Database); without it the dialog says what to ask for instead of showing a list that
looks complete and is not.

## Formatting

Shift+Alt+F (or F4), or "format document" / "format selection" in the palette, or `:fmt` with Vim keys on, lays the
T-SQL out with ScriptDom's own generator (`Sql180ScriptGenerator`): keywords cased, one select column per line,
`FROM`, `WHERE` and `ORDER BY` on their own lines, joins with their `ON` under them. With a selection it formats the
whole statements the selection touches; without one, the script. The result replaces the text in one undo step, the
cursor stays on the same word, and the buffer is marked modified. The work runs off the key loop (about half a second
for 3000 lines); if you type meanwhile, the answer is dropped rather than applied to text that has changed.

- **`GO` batches** are formatted one at a time. `GO` lines (with counts and comments), blank lines around them and
  comment-only batches stay exactly as they were.
- **Syntax errors**: a script that does not parse is not touched, and the status bar names the first error's line and
  column. Fix it, or select the statements that do parse.
- **Comments** are kept. A comment between statements stays between them: on the statement's last line if it started
  there (`select 1; -- why`), otherwise on its own line above the next statement. Inside a statement the generator drops
  comments, so Kiln matches the statement's tokens against its output and attaches each comment to the token it stood
  next to: a `-- comment` after a token goes at the end of that token's new line, a `/* block */` right after it, and a
  comment on its own line goes on its own line above the line of the next token, indented like it. Two line comments
  that would end on one line do not merge: the second goes on its own line below. When tokens cannot be matched or no
  safe place exists (inside a multi-line string), that statement is left as it was and the status bar says which line.
  Every batch is checked afterwards (it must parse, hold the same code and the same comments), and one that is not is
  left as it was, with a note. Nothing is dropped without a note.
- **Semicolons**: the ones you wrote stay, none are added (a `;` before `WITH` is moved onto the statement above, so the
  script still runs). A blank line between statements stays one blank line; longer runs shrink to one; statements that
  shared a line are split. Top-level statements start at column 0.
- Things the generator does by itself: `AS` before aliases, `INNER` and `OUTER` on joins, `INTO` after `INSERT`,
  `EXECUTE` for `EXEC`, `TRANSACTION` after `BEGIN`/`COMMIT`, `DELETE` without `FROM`, column constraints in its own order. These never change what a script does.

`settings.json` (next to `connections.json`) can hold a `format` object; every field is optional:

```json
{ "format": { "keywordCase": "upper", "indent": 4, "alignClauseBodies": false, "predicatePerLine": true } }
```

| Field | Default | Meaning |
|---|---|---|
| `keywordCase` | `"upper"` | `"upper"`, `"lower"` or `"pascal"`. Identifiers, function names and literals are never recased |
| `indent` | `4` | Spaces per indent level, 1 to 8 |
| `alignClauseBodies` | `false` | Line the bodies of clauses up in one column (`FROM   t`, `WHERE  x = 1`) |
| `predicatePerLine` | `true` | Each `AND`/`OR` predicate of a `WHERE` or `HAVING` on its own line |

Anything else about the layout is the generator's, deliberately: a long list of knobs means formatting that depends on
who configured it.

## Autocomplete

A list of candidates hangs under the word being typed, built from the database the buffer is connected to.
It opens by itself after a `.` or an `@`, and once a word is two characters long, and on demand with Ctrl+Space (Alt+/ where
a terminal, input method or multiplexer swallows Ctrl+Space; terminals that send it as NUL work as well).

| Key | Does |
|---|---|
| Up / Down, PgUp / PgDn | Choose (Up and Down wrap round) |
| Enter, Tab | Accept: the word is replaced in one undo step. When the word is already written in full, Enter is a new line |
| Esc | Close the list. Moving the cursor off the word closes it too; typing narrows it |

What is offered depends on where the cursor is:

- After `FROM`, `JOIN`, `INTO`, `UPDATE`, `MERGE`, `TRUNCATE TABLE` and the like: schemas, tables and views. A table is inserted as `Schema.Name`; accepting a schema inserts `Schema.` and reopens the list
- After `alias.`, `table.` or `schema.table.`: that table's columns. Aliases are resolved (`FROM Sales.SalesOrderHeader AS soh` and `FROM Sales.SalesOrderHeader soh` alike), as are CTEs (recursive ones too), derived tables, `PIVOT` and `UNPIVOT`, and `#temp` tables and `@table` variables created earlier in the script; so are your table functions, `OPENJSON` (with or without `WITH`), `STRING_SPLIT`, and `inserted.` and `deleted.` in an `OUTPUT`. `schema.` lists that schema's objects
- In `SELECT`, `WHERE`, `ON`, `GROUP BY`, `ORDER BY` and `HAVING`: the columns of the tables in scope (a name found in two of them is inserted with its alias), in `ORDER BY` the names the select list makes up, the aliases, functions and keywords
- After `EXEC`: procedures; after the name, its parameters
- After `INSERT INTO t (`: the columns of `t`. After `AS`, `CAST(x AS`, a column name in `CREATE TABLE`: data types
- After `@`, and among the columns and functions of an expression: the variables declared above the cursor in the same batch (up to `GO`, which is how far T-SQL sees them) and the parameters of the procedure or function being written, with their types. After `FROM`, `JOIN`, `INSERT INTO` and `UPDATE`, only table variables; nothing where you are naming a new one. After `@@`, the server's values (`@@ROWCOUNT`, `@@TRANCOUNT`…)
- Anywhere else: keywords, with a few statement snippets (`SELECT * FROM`, `INSERT INTO`) at the start of a statement
- Names with more parts, see [Other databases and linked servers](#other-databases-and-linked-servers)

The statement around the cursor is read whole, however long it is and with or without semicolons, and each query of a
`UNION` sees only its own tables. Nothing is offered inside comments or string literals. Matching ignores case and ranks an exact match first,
then a prefix, then the start of a word (`soh` finds `SalesOrderHeader`, `order_id` finds `OrderID`), then anything
containing it. Names that need them are bracketed (`[Order Details]`); keywords follow `format.keywordCase`
(see [Formatting](#formatting)). Each row shows a marker (`k` keyword, `s` schema, `d` database, `l` linked server,
`t` table, `v` view, `c` column, `f` function, `p` procedure, `a` alias, `@` variable), the name, and the type or owner dimmed.

The names come from one read of the catalog per server and database, made in the background when a buffer connects
or changes database; until it arrives only keywords are offered. The result is cached for the session and shared by
the buffers on that database. It is read again after a script that runs `CREATE`, `ALTER` or `DROP`, and whenever
you choose "Refresh IntelliSense cache" in the palette. Only names you can see are listed (the server's own
metadata visibility rules apply). If the read fails the error is shown once and the list stays keyword-only until
you refresh.

### Other databases and linked servers

After `FROM`, `JOIN`, `INTO`, `UPDATE` and the like the list also offers the server's **databases** (`d`) and its **linked
servers** (`l`, from `sys.servers`), which come with the schema. A name is then completed part by part, brackets or none,
any case; only the last part is replaced, and a name that needs brackets (`[Order Details]`, `[we]]ird]`, `[a.b]`) is
inserted with them:

| You type | The list holds |
|---|---|
| `db.` | that database's schemas (a name that is also a schema of the connected database is the schema, as in T-SQL) |
| `db.schema.` | its tables and views (after `EXEC`, its procedures); `db..` is the same for `dbo` |
| `db.schema.table.`, or an alias of it (`FROM db.sch.T t WHERE t.`) | the table's columns; so do `SELECT` lists and `INSERT INTO db.sch.T (` |
| `linked.` | that linked server's databases |
| `linked.db.` | the schemas in it |
| `linked.db.schema.` | its tables and views; `linked.db..` is the same for `dbo` |
| `linked.db.schema.table.`, or an alias of it | the table's columns |

The connected database is read from the schema already here. Anything else is **read on demand, in the background, the
first time it is wanted**: another database of the server with the same read as the connected one (30 s limit), a linked
server through its own `sp_catalogs`, `sp_tables_ex` and `sp_columns_ex` (parameterised; 10 s limit). Meanwhile the list
shows a dimmed `loading…` row after the candidates, which fills in when the answer arrives if the list is still open at
the same place; a failure or timeout is a dimmed `could not read: …` row. The rows are never picked, and a list with only
them leaves Enter and Tab to the editor. Each answer is asked for once per server and name, however many keystrokes or
buffers want it, and is kept (a failed one too, so a dead linked server costs one timeout) until "Refresh IntelliSense
cache", which forgets the other databases and linked servers along with re-reading the connected database. The read uses
the buffer's own connection settings. Procedures of a linked server (`EXEC linked.db.schema.`) are not completed.

Turn the automatic opening off with `"autocomplete": false` in `~/.config/kiln/settings.json` or "toggle
autocomplete" in the palette; Ctrl+Space still works, and loads the names the first time it is used.

With [Vim mode](#vim-mode) on, the list works in Insert mode only and **the first Esc closes the list**; a second
leaves Insert mode. It never opens in Normal or Visual mode. The find bar, the palette and dialogs close it and
take the keys while they are open.

## Snippets

Type a snippet's name and press Tab (or pick it from the completion list, where it has the kind `snippet`) and it expands
in place, indented like the line it lands on, as **one undo step**. The completion list offers snippets where a statement
can start, and for a word that starts a line after a finished statement.

Tab only expands when the word before the cursor is exactly a snippet name, so ordinary Tab indenting is untouched. If the
completion list is open, Tab expands a full name first; Enter always accepts the list's top choice. Inside a snippet,
**Tab** moves to the next tab stop and **Shift+Tab** to the previous one; typing replaces the selected placeholder. Stops
that share a number are mirrors and change together as you type. `$0` is where the cursor ends; Tab there (or moving the
cursor out of the snippet, or leaving Vim's Insert mode) ends the session. Works in Vim's Insert mode too, and
"insert snippet…" in the palette (or `:snippet [name]`) lists them.

Built in (keywords follow `format.keywordCase`): `sel`, `selc`, `ift`, `ifo`, `cte`, `tran`, `tc`, `proc`, `fn`, `cur`,
`ins`, `upd`, `del`, `tmp`, `decl`.

Your own go in `settings.json` and win over a built-in of the same name (names are case-insensitive); an empty body removes
a built-in. A body is a string or an array of lines:

```json
{
  "snippets": {
    "sel1": { "body": ["SELECT TOP (1) ${1:*}", "FROM ${2:table}", "$0"], "description": "first row" },
    "tc": { "body": "" }
  }
}
```

Syntax is VS Code's: `$1`, `${1}`, `${1:default}`, `$0`; write `\$`, `\\` and `\}` for a literal `$`, backslash and `}`;
`\t` is one indent level (`format.indent`). Placeholders cannot nest (the default ends at the first unescaped `}`). A
user snippet is inserted as written: keyword case is only applied to the built-ins.

## Query timeout and row limit

| Setting (`settings.json`) | Does |
|---|---|
| `queryTimeoutSeconds` | Seconds a batch may run before it is cancelled: `Query timed out after N s.` in the Messages tab. `0` (the default) is no limit |
| `maxRows` | Rows kept of each result set. `0` (the default) is no limit |

Both can be overridden for one saved connection with `queryTimeoutSeconds` and `maxRows` in its entry in
`connections.json`, and for one buffer with `:set timeout=N` and `:set maxrows=N` ("set query timeout…" and "set max
rows…" in the palette). The buffer beats the connection, which beats `settings.json`; `0` at a nearer level means no
limit even if a farther one sets one. `:set timeout?` shows the value and whose it is; `:set timeout&` (or an empty answer
in the palette prompt) goes back to the default. A change made while a query runs applies from the next run.

When a result set is cut, the Messages tab says `Showing first N rows of result set k (maxRows); the rest were not
loaded.`. The rows past the cap are read and dropped, **not** cancelled: later statements in the batch still run, and the
server still sends everything, so press Esc to stop a huge scan. `(N rows affected)` shows the server's true count. A
limit like `"maxRows": 100000` also keeps a stray `SELECT *` from filling memory.

## Definitions, hover and signature help

These read the script the way [autocomplete](#autocomplete) does, with the same schema cache and the same name resolution:
aliases, CTEs, temp tables, and names with a database in front (`AdventureWorks2022.dbo.uspLogError`) all mean here
what they mean in the completion list, and the schema, other databases and linked servers' columns they need are read in the background once.

**Go to definition** (F12, or Alt+G where a terminal or multiplexer keeps F12) opens the object the name under the cursor
stands for in a *new* buffer, never the one in front. The buffer takes the connection of the one that asked and the
object's own database, is titled `schema.name` and has no file (it is not "unsaved" until you edit it). A procedure,
function, view or trigger is read with `OBJECT_DEFINITION` in the right database and opens as `CREATE OR ALTER`: only the
leading `CREATE` (or `ALTER`) keyword is changed, the rest of the text is the server's own. A table opens as the `CREATE TABLE`
script of the explorer's `c`. A column goes to its table. A CTE, derived table or temp table made by the query has no
definition, and **linked servers' objects are not supported** (the message says so). A name the loaded schema does not
know (a trigger, a synonym, something created since) is looked up on the server. In the object explorer `m` does
the same for the selected view, procedure or function.

**Peek** (Alt+F12, Alt+P) is the same lookup in a read-only, coloured box over the editor: arrows and PgUp/PgDn scroll, Enter
opens the text in a buffer as F12 would, Esc closes it.

**Expand `*`** (Alt+X; Alt+8 is not used because Alt+1 to Alt+9 switch buffers) replaces a `*` or `alias.*` in a select list with the columns, one
per line under the first, as the formatter lays out a select list. Columns are written `alias.Column` when there is more than one source or the
star was written with an alias, and in brackets where the name needs them (spaces, keywords). It does not touch `COUNT(*)` or `2 * 3`. When the columns are
those of another database or a linked server and have not been read, the status bar says "Loading columns…" and the star is replaced when they arrive,
provided the text and the cursor have not moved meanwhile. The whole change is one undo step.

**Hover** (Alt+K, and `K` in Vim's Normal mode) opens a small box under the cursor: for a column its type, nullability, identity, computed
expression and default, and its table; for a table or view its schema, row count (from the catalog's statistics) and column count; for a procedure or function its
parameters with types, defaults and `OUTPUT`, and the return type. Any key closes it (Esc does only that).

**Signature help** appears by itself while you type a call: after `EXEC dbo.proc ` (also `EXECUTE`) and inside `dbo.fn(`. The routine's parameters are shown in a
box above the line with the one being typed in bold underline (a comma moves on; `@name =` picks that parameter), and it closes on `)`,
a new line or Esc (for that call only). The completion list takes precedence: while it is open the help is hidden and it comes back when the list closes.
It follows the [autocomplete](#autocomplete) setting, needs the schema to be read, and works in Insert mode with Vim keys on. Built-in functions have no signature help.
The catalog keeps parameter defaults only for CLR routines, so for a T-SQL routine the text of its definition is read once, in the background, and parsed for them; until then the
parameters are shown without defaults.

F12 is also ConsoleForge's inspector key when the environment variable `CONSOLEFORGE_INSPECT=1` is set; with that set use Alt+G.

## Debugger

Alt+F5 (or Alt+D, `:debug`, "debug script or selection" in the palette) steps through the selection, or the whole
script, a statement at a time. SQL Server has had no debugger since SSMS 18, so Kiln runs the control flow itself:
it reads the script with Microsoft's T-SQL parser, keeps the variables, decides `IF`, `WHILE`, `BREAK`, `CONTINUE`,
`GOTO`, `RETURN`, `TRY`/`CATCH` and `GO` on its own, and sends each statement to the buffer's session with the
variables it uses declared in front of it. Expressions are always evaluated by the server, so every built-in function
behaves as it does in a normal run. The session stops on the first statement.

| Key | Does |
|---|---|
| F9 | Breakpoint on the cursor's line (the gutter shows `●`), in the script or in a procedure being stepped through |
| F10, Alt+N | Step over: run the statement, stop at the next one (a procedure it calls runs whole, unless it has a breakpoint) |
| F11, Alt+I | Step into: go into the procedure or scalar function the statement calls (see below); otherwise the same as F10 |
| Shift+F11, Alt+O | Step out: run the rest of the procedure or function and stop in the caller after the call; in the script, run to the end |
| F5 | Continue to the next breakpoint, or the end |
| Shift+F5 | Stop; asks whether to commit or roll back |
| Shift+F9 | Add a watch: a T-SQL expression (`@total * 2`, `(SELECT COUNT(*) FROM #t)`) or a table (`#t`, `@t`, `SELECT * FROM #t WHERE id > @i`) |
| Esc | Cancel the statement that is running; the session stays on it and F10 runs it again |

While a session is open the statement it stopped on has a coloured background and `▶` in the gutter (red when
there is a breakpoint on it too), the status bar says `DEBUG line n`, and the results pane has two more tabs:
**Locals** (every variable declared so far with its type and value, then `@@ROWCOUNT`, `@@ERROR`, `SCOPE_IDENTITY()`,
`@@TRANCOUNT`, `XACT_STATE()`, `@@FETCH_STATUS`, and the error being handled in a `CATCH`), **Watch** (each watch
with its value after the last step; `a` adds one, `d` removes the selected one, Enter opens a table's rows, `:watch` and `:unwatch` too) and **Call
stack** (below). Result
sets, `PRINT`, `RAISERROR` and errors go to Results and Messages as in a normal run. The editor is read-only until the
session ends; breakpoints and watches belong to the buffer and stay for the next session, and breakpoints move with
lines added or removed above them.

**Watching a table.** A watch that is a `SELECT` (or `WITH … SELECT`), or just the name of a temp table or table variable,
shows its size, `(12 rows × 4 columns)`; Enter opens the rows in a popup grid with the result grid's keys (`s` sorts, `/`
filters, `y` copies, Enter views a cell), and Esc closes it. The stepping keys work while it is open, and it is read again
after each step, keeping the cursor, sort and filter, so a temp table can be watched as it fills. An error that stops the
session closes it, since the error is in Messages. It keeps `maxRows` rows (see [Query timeout and row
limit](#query-timeout-and-row-limit)), or 1,000 when that is not set, and shows a `+` when there were more; only a `UNION`,
`OFFSET` or `FOR XML`/`JSON` query is still read to its end by the server. A watch must not change anything, so `SELECT …
INTO` and `SELECT @x = …` are refused.

A watch that fails, such as one on a temp table that does not exist yet, shows the error as its value and leaves the
script's work alone, also under `SET XACT_ABORT ON`. The exception is an error SQL Server always rolls back for (a failed
conversion, `CAST('x' AS int)`): the watch then says that the script's changes so far are gone.

**The transaction.** The session runs inside a transaction Kiln opens, so nothing the script does is kept unless you
say so. When the script ends, or on Shift+F5, Kiln asks: **c** commits, **r** rolls back, Esc goes on debugging.
Enter commits, except on a connection tagged prod (see [Safety](#safety)), where Enter rolls back. The status bar shows
`TRAN n` throughout, counting Kiln's transaction; Locals shows the script's own `@@TRANCOUNT`, without it. Debugging
will not start while the buffer already has a transaction open (commit or roll it back first), `:commit` and
`:rollback` are refused during a session, and the dangerous-statement question is asked before a session starts as it
is before a run.

**Errors.** An error inside `TRY` goes to its `CATCH`, where `ERROR_MESSAGE()`, `ERROR_NUMBER()`, `ERROR_LINE()` (the
line in the script's batch) and the rest work, and a bare `THROW` rethrows to the next `CATCH` out. An error outside
`TRY` stops the session on the statement, with the error in Messages and the line marked; F10 goes on after it as SQL
Server would (the next statement after a statement-level error, the next batch after one that aborts the batch).

**Stepping into procedures and functions.** F11 on a statement that calls a T-SQL procedure goes into it:
`EXEC dbo.p @a = 1, @b = @x OUTPUT`, `EXEC dbo.p 1, @x OUTPUT` (positional), `@a = DEFAULT`, parameters left out
that have defaults, and `EXEC @rc = dbo.p`. Kiln reads the procedure's text from `sys.sql_modules` on the buffer's own
session (so a procedure the script has just created or altered, in its uncommitted transaction, is the one stepped
into), finds its parameters and their defaults in it, evaluates the arguments in the caller as the parameters' types,
and runs the body statement by statement in a frame of its own: its variables are its own, `RETURN n` sets the return
code, and when it ends `OUTPUT` parameters go back to the caller's variables and the return code to `@rc`. A procedure
it calls can be stepped into in turn, up to 32 levels, as SQL Server allows (error 217 past that). A scalar function is
stepped into the same way when it is the whole right side of `SET @x = dbo.f(…)` or `SELECT @x = dbo.f(…)` (no `FROM`),
and its `RETURN` value goes to `@x`. A procedure in another database (`EXEC Other.dbo.p`) is stepped into too: the
session switches to that database for the frame (`USE`) and back when it returns.

While a procedure is stepped through, the editor shows its text, read-only, titled `dbo.p (debug)` in the buffer's tab,
and the status bar says `DEBUG dbo.p line n`; the script comes back when its frame is on top again. F9 there sets
breakpoints in the procedure, which are kept by server and procedure for as long as Kiln runs, so a later session stops
at them too, and F5 and F10 go into a procedure that has breakpoints rather than running it whole. Locals shows the
frame's own variables and its `RETURN` code (or a function's value so far). The **Call stack** tab lists the frames,
the innermost first, each with the line it is at and the arguments it was called with; Enter on one shows its text in
the editor at that line and its variables in Locals (`:frame n` too), without moving execution, which carries on in
the innermost frame at the next step.

An error inside a procedure goes to the `CATCH` of the caller whose call was inside a `TRY`, leaving the frames in
between, and `ERROR_PROCEDURE()` and `ERROR_LINE()` there name the procedure and the line in its text. Without a `TRY`
the session stops on the error inside the procedure; F10 goes on as SQL Server would (the next statement after a
statement-level error; out of every frame to the end of the script's batch after one that aborts it). When a frame
returns, or an error leaves it, the temp tables it created, its table variables' stand-ins and its `LOCAL` cursors are
dropped, as a real procedure's are, and the `SET` options it changed (`NOCOUNT`, `XACT_ABORT`, `ANSI_WARNINGS`,
`ARITHABORT` and the like) are put back.

These are one step, with a note in Messages that says why when F11 is pressed on them: CLR procedures and functions,
system procedures (`sys.*` and those shipped in master), encrypted modules, natively compiled modules, table-valued
functions, procedures with table-valued or cursor parameters, numbered procedures, procedures on a linked server
(`EXEC srv.db.dbo.p`, `EXEC … AT srv`), `EXEC` of a variable's procedure name, `EXEC … WITH RESULT SETS`, dynamic SQL
(`EXEC('…')`, `sp_executesql`), and a call SQL Server would refuse (a parameter missing, too many arguments: run as one
statement, the server gives its own error). A function anywhere but the whole right side of an assignment
(`SELECT dbo.f(a) FROM t`, `SET @x = dbo.f(1) + 1`, `DECLARE @x int = dbo.f(1)`) runs inside its statement, as do
triggers: Kiln sends each statement as it is written and the server runs the function or trigger there, out of Kiln's
reach. Stepping into either would mean rewriting the statement around it, which would change what it does; they are
one step.

Where it differs from running the script:

- Each statement is its own batch. Temp tables, cursors, `SET` options and transactions carry over (it is one
  session), but anything scoped to a batch does not: a variable is re-declared with its value each time.
- Table variables are replaced by temp tables (`#kiln_dbg_t_…`), so they take part in transactions: a rollback empties
  them, which a real table variable would not do. Kiln drops them, and its cursors, when the session ends.
- Cursors are made `GLOBAL` (a `LOCAL` cursor would be deallocated at the end of each statement's batch). Cursor
  variables (`DECLARE @c CURSOR`) are not supported.
- `@@ROWCOUNT`, `@@ERROR`, `SCOPE_IDENTITY()` and `@@IDENTITY` are read after each statement and passed to the next;
  conditions (`IF`, `WHILE`) do not change them, where in a real run evaluating a condition resets `@@ROWCOUNT`.
- The script's `COMMIT` does not make anything permanent until you commit at the end, and `@@TRANCOUNT` leaves out
  Kiln's transaction. A `COMMIT` or `ROLLBACK` with no transaction of the script's open is refused as SQL Server refuses
  it (errors 3902 and 3903) rather than ending Kiln's. A `ROLLBACK` of the script's own transaction, or an error under
  `XACT_ABORT`, rolls back Kiln's too; Kiln says so in Messages and opens a new one for the rest. A procedure that
  commits a transaction it did not begin could commit Kiln's.
- Committing at the end commits everything, including a transaction the script left open.
- Stepped over, a procedure, function, trigger or dynamic SQL is one statement on the server, so a breakpoint in a
  procedure that one of them calls is not hit; only a call Kiln steps into (F11, or one to a procedure with breakpoints)
  is.
- Inside a stepped-into procedure each statement still runs as a batch of its own, outside any procedure on the server:
  Kiln adds the frame's depth to `@@NESTLEVEL` (the script is 0, a procedure it calls 1, as in a real run) and gives
  `@@PROCID` the procedure's id. A procedure called without being stepped into runs on the server from level 1 again,
  so `@@NESTLEVEL` inside it, and the 32-level limit, count from there rather than from the frame's depth.
- The body runs with the session's settings and permissions, not the procedure's: `EXECUTE AS` is not taken on, and
  `ANSI_NULLS` and `QUOTED_IDENTIFIER` are the session's, where a real procedure keeps the ones it was created with.
- A temp table a procedure creates has the session's scope, not the procedure's: if the caller already has one of the
  same name, the procedure's `CREATE TABLE` fails where a real one would make its own.
- `@@ROWCOUNT` after a stepped-into `EXEC` is what the procedure's last statement left (a `RETURN n` leaves 1), as in a
  real run; `SCOPE_IDENTITY()` is the caller's again. A procedure's parameters are bound once, at the call, and a
  function's arguments are evaluated before its body, as SQL Server does.
- Breakpoints in procedures are by line of the procedure's text: an `ALTER` that moves its lines leaves them where they
  were.
- `CREATE PROCEDURE`, `VIEW`, `FUNCTION`, `TRIGGER` and `SCHEMA` are sent alone, as they must be.
- Not supported: cursor variables, `BEGIN ATOMIC`, stepping into triggers, table-valued functions and dynamic SQL. A
  script with cursor variables or `BEGIN ATOMIC`, or that does not parse, says why in Messages and does not start.

## Vim mode

Off by default. Turn it on with `kiln --vim` (this run only), with "toggle Vim mode" in the command palette
(Ctrl+P), or `:set vim`; the last two are remembered in `~/.config/kiln/settings.json`, next to the saved
connections, and `--no-vim` switches it off for one run. A missing or unreadable settings file means the
defaults.

With it on, the editor is modal: Normal, Insert (`i a I A o O`, Esc to leave), Visual (`v`, `V`), and the `:` and
`/` `?` lines. The status bar names the mode and the half-typed command (`NORMAL 2d`), the `:` line takes
the bottom row as in Vim, and the cursor is a block in Normal and Visual and a bar in Insert. The help bar lists
what the current mode can do. The results grid is unchanged: Vim keys are for the editor only.

- Motions: `h j k l`, `w b e`, `W B E`, `0 ^ $`, `gg G` (`5G`), `f F t T` with `;` `,`, `n N`, `%`, `{ }`, all with counts
- Operators: `d c y > <` with a motion (`d2w`, `cw`, `y$`), a text object (`ci(`, `di'`, `yap`, `vi(`: brackets span lines, so they work on a multi-line `IN (` list), doubled for lines (`dd`, `2yy`, `>>`), and on a Visual selection; `x X D C s S Y`
- `p P` (also with a count, and over a Visual selection), `u` and Ctrl+R, `.` repeats the last change, `J`, `r`, `/` and `?` (literal, smartcase, with counts)
- Paging: Ctrl+D / Ctrl+U (half a window), Ctrl+F / Ctrl+B and PgDn / PgUp (a window), Ctrl+E / Ctrl+Y (a line), `H M L`, `zz zt zb`
- `gd` goes to the definition of the name under the cursor in a new buffer, `K` shows its hover box (see [Definitions, hover and signature help](#definitions-hover-and-signature-help)); Kiln's Alt+G, F12, Alt+K, Alt+X and Alt+F12 work in every mode
- Insert mode keeps the line's indentation on Enter, `o` and `O` (four spaces per Tab, as in the plain editor)
- Yanks and deletes also go to the system clipboard (like Neovim's `clipboard=unnamedplus`); `:set noclipboard` or "toggle Vim clipboard" in the palette turns that off, and it is remembered. A bracketed paste is typed in Insert mode
- Not there: named registers, macros, marks, Visual block, ranges and regexes in `:` and `/`, PgUp/PgDn and Ctrl+Home/End in Insert mode

Ex commands:

| Command | Does |
|---|---|
| `:w`, `:w <path>` | Save (to the path given, which then becomes the buffer's file); without a file, asks for one. As in Vim, `:w <path>` refuses when another file is there, and `:w! <path>` replaces it |
| `:q` | Close the buffer when more than one is open, else quit; asks first if there are unsaved changes or a transaction is open. `:q!` discards them and skips the transaction question |
| `:wq`, `:x` | Save, then close the buffer (or quit, with one) |
| `:qa`, `:qa!` | Quit from every buffer: one question listing the unsaved ones; `!` discards them |
| `:wa`, `:wqa`, `:xa` | Save every buffer with changes (a buffer with no file asks for a path); `:wqa` and `:xa` then quit |
| `:e <path>` | Open a file in the buffer in front, as Vim does: asks first if there are unsaved changes; `:e! <path>` discards them; `:e!` alone reloads the current file. A file open in another buffer is switched to. Ctrl+O is the way to open into a new buffer |
| `:enew`, `:tabnew` | New empty buffer |
| `:bn`, `:bp`, `:bf`, `:bl` | Next, previous, first, last buffer (`:bnext`, `:bprevious`, `:bNext`, `:bfirst`, `:blast`) |
| `:b <n>`, `:b <name>`, `:b#` | Go to buffer *n* (its number in the tab strip), the one whose file name matches, or the one before. Plain `:b` says which buffer this is |
| `:bd`, `:bd!`, `:bd <n>` | Close the buffer (`:bw` and `:bun` are the same); `!` discards changes and cancels a running query; with a number it closes that buffer if it is clean and idle |
| `:ls`, `:buffers`, `:files` | The list of buffers |
| `:connect`, `:connect <name>` | The list of connections to point the buffer at, or go straight to an open or saved one (a part of the name will do); see [Connections per buffer](#connections-per-buffer) |
| `:commit`, `:rollback` | End the open transaction on the buffer's session; see [Safety](#safety) |
| `:env`, `:env <dev\|test\|prod\|none>` | Tag the buffer's connection for this session (without a word: a picker) |
| `:set confirmdangerous=prod`, `=always`, `=never` | When to ask before a destructive statement, remembered |
| `:run` | Run the script, like F5 |
| `:stats` | Include STATISTICS IO and TIME with every run, or stop; see [Statistics IO and TIME](#statistics-io-and-time) |
| `:activity`, `:act` | Open the activity monitor; see [Activity monitor](#activity-monitor) |
| `:cn`, `:cp`, `:cc [N]`, `:copen` | Next / previous error of the last run, the current (or Nth) one, and show the Messages tab; see [Going to an error](#going-to-an-error) |
| `:def [name]`, `:peek [name]` | Go to the definition of `name` (a table, view, procedure, function or trigger as you would write it in a script, `dbo.uspLogError`, `Other.dbo.t`) in a new buffer, or peek at it; without a name, of the name under the cursor |
| `:set restore`, `:set norestore` | Session restore on or off, remembered (`restoreSession` in `settings.json`, on when missing); see [Session restore](#session-restore) |
| `:filter <text>`, `:filter`, `:nofilter` | Filter the results grid (the syntax of `/` in the grid), open the filter line, or show all rows |
| `:sort`, `:nosort` | Sort the grid by the cursor's column (as `s` does), or back to the server's order |
| `:cell` (`:view`) | Open the grid's cell in the cell viewer |
| `:fmt`, `:format`, `:Format` | Format the script, like "format document" (no range: select and press Shift+Alt+F to format part) |
| `:set vim`, `:set novim` | Vim keys on or off, remembered |
| `:set cursorline`, `:set nocursorline` (`:set cul`, `:set nocul`, `!` flips, `?` shows) | Tint the cursor's line, remembered (`cursorLine` in `settings.json`, on when missing); see [Highlights](#highlights) |
| `:set clipboard=unnamedplus`, `:set clipboard=` (or `:set noclipboard`) | Yanks and deletes mirrored to the system clipboard or not, remembered (`vimClipboard` in `settings.json`, on when missing) |
| `:snippet <name>`, `:snip`, `:snippet` | Insert a snippet by name, or pick one from a list; see [Snippets](#snippets) |
| `:set timeout=N`, `:set maxrows=N` | This buffer's query timeout (seconds) and row cap; `?` shows the value and whose it is, `&` goes back to the default; see [Query timeout and row limit](#query-timeout-and-row-limit) |
| `:debug` | Debug the script or selection, like Alt+F5; see [Debugger](#debugger) |
| `:break [line]`, `:breakpoint [line]`, `:break clear` | Set or clear a breakpoint on the cursor's line (or the line given), or clear them all. (`:bp` is `:bprevious`, as in Vim) |
| `:step`, `:stepin`, `:stepout` (`:finish`), `:continue` (`:cont`), `:stop` | Debugger: step over, step into, step out, continue, stop |
| `:callstack` (`:stack`, `:bt`), `:frame n` | Debugger: the Call stack tab; show frame *n* (0 is the top) in the editor and Locals |
| `:watch [expr]`, `:unwatch [n \| *]` | Add a watch (without an expression: the prompt), remove watch *n* or all of them |
| `:<n>`, `:$` | Go to a line |

Anything else says `Not an editor command: foo`.

Kiln's own keys keep working in every mode: F5/F8 run, F6/Ctrl+F9, the debugger's (Alt+F5, F9, F10, F11, Shift+F5), Ctrl+P, Ctrl+S, Ctrl+O, Ctrl+N, Ctrl+T, Ctrl+W, Ctrl+PageUp/PageDown, Alt+1 to Alt+9, Ctrl+Q. Where they
overlap Vim's:

- **Esc** leaves Insert, Visual and the `:` line, and drops half a command, before anything else. It cancels a running
  query only when Vim is already in Normal mode with nothing pending, so one Esc from Insert and a second one cancels.
  Ctrl+C cancels in any mode.
- **Ctrl+R** is Vim's redo in Normal and Visual mode, so Kiln's replace is not on it there. Ctrl+H and the palette
  still open find and replace, and Ctrl+R does in Insert mode.
- **Ctrl+Z / Ctrl+Y** are unbound while Vim is on: `u` and Ctrl+R undo and redo, in steps the way Vim counts them
  (a whole Insert session is one). Undoing back to the saved text clears `[+]` as before.
- **Ctrl+A** (select all) is unbound.
- **Ctrl+F and Ctrl+E** are Vim's page-down and scroll-line in Normal, Visual and Visual line mode, as in Neovim, so
  find and run are not on them there: find opens from F3 or the palette (and `/` is Vim's own search), run is F5, F8
  or `:run`. In Insert mode and on the `:` line they stay Kiln's (find and run), and with Vim off they always are.
  Ctrl+D, Ctrl+U, Ctrl+B and Ctrl+Y were never Kiln's in the editor (Ctrl+D and Ctrl+U now scroll the Plan tab's details, with the results focused).
- The scroll position is one value, kept across turning Vim on and off.

## Building

Needs the .NET 10 SDK.

```bash
git clone https://github.com/Popplywop/kiln
cd kiln
dotnet run --project src/Kiln
```

That builds against the ConsoleForge NuGet package (`ConsoleForgeVersion` in
`Directory.Build.props`). To build against a ConsoleForge checkout next to Kiln
(`../ConsoleForge`) instead, for framework changes that have not shipped, set
`UseConsoleForgeSource=true` (`dotnet build -p:UseConsoleForgeSource=true`, or as an
environment variable). See [AGENTS.md](AGENTS.md).

The release binaries are compiled ahead of time, which needs a C compiler (clang on Linux, the Visual Studio C++ build
tools on Windows) and is done on the system it is for:

```bash
dotnet publish src/Kiln -c Release -r linux-x64 -p:PublishAot=true -o out     # or win-x64
out/Kiln --check
```

## License

MIT
