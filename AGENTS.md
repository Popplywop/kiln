# Kiln — Agent Memory

A terminal IDE for SQL Server and T-SQL, built on ConsoleForge (Elm architecture:
Model → Update → View). Also ConsoleForge's proving ground: when Kiln needs something the
framework lacks, the gap is filled **in ConsoleForge**, not worked around here.

## Layout

| Path | What |
|---|---|
| `src/Kiln.Data/` | SQL Server and T-SQL, no UI: connections, batch splitting and statement lookup (ScriptDom), query execution as a stream of events. Testable on its own. |
| `src/Kiln/` | The TUI: models, views, key maps. Packed as the `kiln` dotnet tool (`Kiln.Sql`). |
| `tests/Kiln.Tests/` | xUnit v3. Unit tests always run; integration tests need a server (below). |

## ConsoleForge as source

Kiln builds against the ConsoleForge NuGet package (`ConsoleForgeVersion` in
`Directory.Build.props`) unless `UseConsoleForgeSource=true` is set, as an MSBuild property or
an environment variable. Then `../ConsoleForge/src/ConsoleForge` (or `ConsoleForgeRoot`) is
referenced as a project, so a framework change is usable here at once; the build fails if that
checkout is missing. The devbox sets it in `~/.bashrc`. Source is opt-in because an old
checkout that only sits next to Kiln was built in place of the package and broke a clone.

CI runs both: `build-and-test` against ConsoleForge main's source with a SQL Server, and
`package-build` against the package. `package-build` red while `build-and-test` is green means
main uses an unreleased framework change: a plain clone is broken until ConsoleForge ships and
`ConsoleForgeVersion` is bumped. A release of Kiln must build against a released ConsoleForge.

When Kiln needs a framework feature, make the change in the ConsoleForge repo, following
its own AGENTS.md (tests, CHANGELOG, WISHLIST, benchmarks), on its own branch and PR. Do
not copy framework code into Kiln.

## Native binaries and releases

The release binaries are compiled ahead of time (`-p:PublishAot=true`), where nothing can be found by reflection.
`IsAotCompatible` makes every build report such code in Kiln. What to know:

- JSON goes through a generated `JsonSerializerContext`, never `JsonSerializer` with options alone. A property with a default
  other than its type's needs `set`, not `init`, or a file that leaves it out loads the type's default
  (`Everything_the_file_leaves_out_loads_as_its_default` catches it).
- A library can still fail at run time only (ScriptDom's `SET STATISTICS` did). `kiln --check` (`SelfCheck`) goes through what
  depends on that; add to it when a feature leans on a library in a new way.
- `native.yml` builds and checks both binaries on every pull request: Linux against SQL Server, Windows against LocalDB with
  integrated security.

To build one locally, on the system it is for (needs clang on Linux, the Visual Studio C++ build tools on Windows):

```bash
dotnet publish src/Kiln -c Release -r linux-x64 -p:PublishAot=true -o out     # or win-x64
out/Kiln --check
```

To release: set `<Version>` in `src/Kiln/Kiln.csproj`, merge, then push the tag `vX.Y.Z` (**only with the maintainer's
go-ahead**, it publishes). `release.yml` builds, checks and attaches the binaries to a GitHub release.

`install.sh` and `install.ps1` download from the latest release and are served from `main`, so a merge changes them for
everyone at once. They and `kiln --update` (`SelfUpdate`) rely on the archives' names, the files inside them and `SHA256SUMS`; `install.yml` runs them against
the published release.

## User docs

The README is the front page: what Kiln is, how to install it, the few keys to know. Everything else is in `docs/`, one
page per area, and changes with the behaviour it describes. Write for someone using Kiln: short sentences, tables and
lists over paragraphs, no implementation detail. A new command also goes in `docs/keys.md`, a new setting in
`docs/settings.md`, a new `:` command in `docs/vim.md`. `docs/demo.tape` records the README's demo.

## Site

The website is a hand-written landing page (`site/index.html`, `site/kiln.css`) with `docs/` rendered by DocFX behind it.
`site.yml` builds it on pull requests and publishes it to GitHub Pages from `main`. A new page in `docs/` also goes in
`docs/toc.yml`, and a link from `docs/` to a file outside it fails the build. The landing page repeats the README's
install commands and feature list, so change them together; `site/demo-still.png` is a frame of `demo.gif`.

```bash
dotnet tool install -g docfx --version 2.78.5
docfx docfx.json --warningsAsErrors --serve     # http://localhost:8080
```

## Architecture rules

Same rules as ConsoleForge, applied to an app:

- **State lives in the model.** Immutable records; `Update` is the only place state
  changes, through `with`. Editor text, cursor and selection are `TextAreaState`; grid
  selection and scroll are framework state records, never widget fields.
- **I/O happens in commands.** Connecting and running queries go through `Cmd`s and
  `Sub`s that report back as messages; `Update` and `View` never touch the network.
- **`Kiln.Data` knows nothing about the UI.** It exposes plain types and
  `IAsyncEnumerable` streams; `src/Kiln` turns them into messages.
- **Cancellation is a first-class path.** A running query can always be cancelled, and
  the UI keeps responding while results stream in.
- **Buffers.** `KilnModel`'s `Editor`, `Results`, `Run`, `Last`, `Session`, `Info`, `Find` and `PendingRun` are the
  *active* buffer's, so editing, running and results code never mentions buffers; `Buffers` holds the rest
  (the active slot is stale until `Synced`). A reply to async work started from a buffer carries a `BufferId`
  (a run's messages are found by their `RunId`, unique across buffers) and is handled in that buffer by
  `Retargeted`/`InBuffer`. A new message type for such work needs a `BufferId`. One session per buffer, opened
  lazily by the buffer's `SessionOpener` on its first run. The connection is the buffer's too: `Opener` (which holds
  the credential in memory), `Catalog` and `Switching` are per buffer like `Session`, a new buffer copies them from the
  one it was made from, and changing a buffer's connection opens the new session first and closes the old one only
  once it is open (`KilnModel.Connection.cs`). A server is identified by `SessionOpener.KeyOf` (host as given plus
  sign-in, not database): the schema cache and the explorer's roots are keyed by it, and the explorer is reconciled
  with the buffers after every message (`WithExplorerRoots`), so no handler has to add or remove a root.
- **Completion.** `Kiln.Data/Completion` is pure: script + cursor + `SchemaSnapshot` in, replace span + ranked
  items out; only a window around the cursor is lexed (see `SqlScanner`), so a keystroke stays cheap on a long
  script. The snapshots live on the model (`Schemas`, keyed by server and database), not per buffer: a
  `SchemaLoadedMsg` carries a `BufferId` only to say who gets the notice and is deliberately *not* routed through
  `Retargeted`, so a reply for a buffer closed meanwhile still fills the cache instead of leaving it Loading.
  The open list (`Completion`) is only shown while `ActiveCompletion` says it still matches the editor.
- **References.** `CatalogClient.FindReferencesAsync` streams what the catalog says and then what each module's text says;
  `ModuleNames` reads the text, strings included, and `ModuleNames.FindColumn` works out whose column a name is, since the server
  cannot say so for a module that uses a temp table. `FindReferencesElsewhereAsync` does the same for the other databases, only
  when asked. An object id means nothing across databases: compare `ReferenceObject.Identity`. A search is a subscription for as long as `ReferencesState` holds it as
  running, so stopping one is a change of the model. The tab is part of `ResultsState` and is carried over by `ForNewRun`.
- **Keys.** A command that can have a key is an entry in `KeyCommands.All`: its name in `settings.json` (never changed once
  released), its default keys, and when it works. The key map, palette, conflicts, `kiln --keys` and the test of
  `docs/keys.md` come from that list. Keys are the user's to change, so no text names one: use `Press` or `KeyLine`, and in
  a dialog ask `On(surface, key)` which command a key is. Typing, moving and a dialog's Enter, Esc and answers are fixed.
- **settings.json is the user's text.** It is only ever changed one value at a time, in the text (`SettingsText.Set`),
  and only by `SettingsWriter`, which other windows take turns with (`SettingsLock`); never parse it and write it out
  again. A handler that changes a setting calls `WithSetting(settings, path)`, which puts it in force, in the file and
  in the buffer that has the file open. Code reads settings from `StoredSettings` when it needs them; one that is copied
  elsewhere must be carried over in `WithSettingsApplied`, or saving the file does not apply it.
- **A buffer may not be SQL.** `Editor.Language` says so; a command about T-SQL starts with `NotAScript()`.
- **T-SQL is parsed with ScriptDom**, not regexes: `GO` batches, the statement under the
  cursor, and later formatting and validation.

## Secrets

Never log, print, commit or put in test output a connection string with a password.
Connection strings in tests come from the environment (below). Saved connections must
not store passwords in plain text.

## Build and test

```bash
dotnet build Kiln.slnx
dotnet test Kiln.slnx
dotnet run --project src/Kiln
```

Integration tests run against a real SQL Server when `KILN_TEST_CONNECTION` holds a
connection string, and skip otherwise; CI sets it to a SQL Server service container. On
devbox a local SQL Server 2025 (Developer) runs from `/opt/mssql/bin/sqlservr`; the `sa`
password is in `~/.config/kiln/sa-password`:

```bash
export KILN_TEST_CONNECTION="Server=localhost;User Id=sa;Password=$(cat ~/.config/kiln/sa-password);TrustServerCertificate=true"
```

## Conventions

- Target net10.0, nullable on, warnings are errors.
- Commit messages: a plain imperative sentence, no conventional-commit prefixes.
- Every behaviour change has a test. Reducers and `Kiln.Data` are the cheap places to test.
- Comments explain why, not what.
- Ask before adding a NuGet dependency.
