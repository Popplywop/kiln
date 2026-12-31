# Connections

## From the command line

```bash
kiln [file.sql] [-S server] [-d database] [-U user | -E] [-C]
```

| Option | Means |
|---|---|
| `-S`, `-d` | Server and database |
| `-E` | Integrated sign-in |
| `-U` | SQL login; Kiln asks for the password |
| `-C` | Trust the server's certificate |
| `--profile <name>` | A saved connection |
| `--connection-string "…"` | A whole connection string |
| `--env dev\|test\|prod\|none` | [Tag](#tag-your-servers) the connection |
| `--vim`, `--no-vim` | Vim keys on or off for this run |
| `--keys` | Print every command and its [keys](keys.md) |
| `--no-restore` | Start without last session's buffers |
| `--check` | [Test the build and connection](install.md#check-that-it-works) |
| `--update [version]` | [Update Kiln](install.md#update) |

With no option, Kiln uses `KILN_CONNECTION` if it is set, and otherwise lists your saved connections.

> [!TIP]
> A certificate error usually means the name you typed isn't the one on the certificate. Try the server's full name, such as `sql01.corp.example.com`. `-C` skips the check.

## Saved connections

In the list, `n` adds one, `e` edits and `d` deletes. "Save connection as profile" in the palette keeps the current one. They live in `connections.json`, in the [settings folder](settings.md).

**Passwords are never saved.** A SQL login is asked for each time.

## Every buffer has its own

As in SSMS, each buffer has its own session. A long query in one doesn't hold up the others, and temp tables, `SET` options and transactions stay where they were made.

| To | Use |
|---|---|
| Point this buffer at another server | **Alt+C** |
| Change its database | **Ctrl+U**, or "switch database…" in the palette |

- A new buffer connects like the one you made it from, on its first run.
- Alt+C opens the new session first. If that fails, you stay where you were.
- Changing server drops what lived in the old session: temp tables, `SET` options, an open transaction. Your text and results stay.

## Staying safe

### Tag your servers

Mark a connection `dev`, `test` or `prod` on the connect form, with `--env`, or with "tag connection environment…" in the palette. Its colour then shows on the editor border, the tab and the status bar. Production is red.

### Dangerous statements

On a **prod** connection, Kiln asks before running:

- `UPDATE` or `DELETE` without a `WHERE`
- `DROP`, `TRUNCATE TABLE` and `ALTER TABLE … DROP`

Press `r` to run anyway, Esc to stop. Enter does nothing, on purpose. To ask on every connection, or never, set [`confirmDangerous`](settings.md).

> [!WARNING]
> It doesn't ask about temp tables, or an `UPDATE` or `DELETE` with `TOP`. It doesn't look inside `MERGE`, dynamic SQL, or the body of a procedure you are creating. It is a safety net, not a guarantee.

### Open transactions

While a transaction is open, the status bar and tab show `TRAN 1`. Closing the buffer, changing its server or quitting asks first: `c` commits, `r` rolls back. The palette has both too.
