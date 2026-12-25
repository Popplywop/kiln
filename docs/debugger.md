# Debugger

Step through T-SQL one statement at a time, on any SQL Server you can query. Nothing is installed on the server.

> [!WARNING]
> Changes are kept, as in a normal run. To try a script without keeping them, [debug with rollback](#debug-with-rollback).

## Start

1. Put the cursor on a line and press **F9** for a breakpoint. This is optional.
2. Press **Alt+F5**. It debugs the selection, or the whole script.
3. Step with **F10**, or continue with **F5**.

| Key | Does |
|---|---|
| F9 | Breakpoint on or off |
| F10, Alt+N | Step over |
| F11, Alt+I | Step into the procedure or function |
| Shift+F11, Alt+O | Step out |
| F5 | Continue to the next breakpoint |
| Shift+F5 | Stop |
| Shift+F9 | Add a watch |
| Esc | Cancel the running statement |

Alt+D starts it too, for terminals that swallow Alt+F5.

## What you see

`▶` marks the statement about to run. F7 goes through the tabs:

- **Locals:** every variable, plus `@@ROWCOUNT`, `@@ERROR`, `@@TRANCOUNT` and the error being handled.
- **Watch:** your own expressions.
- **Call stack:** where you are. Enter on a frame shows its code and variables.

### Watch a table

A watch can be a value, like `@total * 2`, or a table: `#t`, `@t`, or `SELECT * FROM #t WHERE id > @i`.

A table shows its size. **Enter opens the rows** in a grid that refreshes as you step. In the Watch tab, `a` adds and `d` removes.

## When it ends

Each statement commits as it would in a normal run, so there is nothing to answer. If you stop halfway, what already ran stays.

If the script left a transaction open, Kiln asks whether to commit it (**c**) or roll it back (**r**).

On a connection tagged `prod`, Kiln asks before it starts: **d** debugs, **r** debugs with rollback.

## Debug with rollback

A dry run: pick **debug with rollback** in the palette, or type `:debug rollback`. Everything runs in one transaction, and at the end you choose: **c** commits, **r** rolls back. Enter commits, except on `prod`, where it rolls back.

It has a price:

- Locks stay while you are paused, so others may have to wait.
- `COMMIT` in your script isn't permanent until you commit at the end.
- `ROLLBACK` in your script undoes everything so far. Kiln says so and starts a new transaction.
- An error can undo everything so far, for example with `XACT_ABORT ON`.
- `CREATE DATABASE`, `BACKUP` and others that SQL Server refuses inside a transaction don't run.

If the buffer already has a transaction open, finish that one first.

## Errors

- Inside `TRY`, you land in the `CATCH`.
- Outside, the session stops on the statement. F10 carries on as SQL Server would.

## Stepping into code

F11 goes into:

- T-SQL procedures: `EXEC dbo.p @a = 1, @b = @x OUTPUT`, also in other databases.
- Scalar functions, when the call is the whole right side: `SET @x = dbo.f(1)`.

These run as one step:

- Functions inside a larger query, and table-valued functions
- Triggers
- Dynamic SQL
- Encrypted, CLR, natively compiled and system modules
- Procedures on linked servers, or with table-valued or cursor parameters

Kiln says why in Messages when you press F11 on one.

## How it differs from a normal run

Kiln handles the control flow itself and sends each statement as its own batch. For most scripts you won't notice. When something looks odd, check here:

| | While debugging |
|---|---|
| **Table variables** | Become temp tables, so a rollback undoes them too |
| **Cursors** | Are made `GLOBAL`. Cursor variables aren't supported |
| **After an error dooms a transaction** (`XACT_STATE()` is -1) | It is already rolled back, so the `CATCH` can write where a real run would refuse. `@@TRANCOUNT`, `XACT_STATE()`, `COMMIT` and `ROLLBACK` behave as usual |
| **`@@ROWCOUNT`** | Isn't reset by an `IF` or `WHILE` condition |
| **Temp tables in a procedure** | Share names with the caller's |
| **`EXECUTE AS` on a procedure** | Is ignored; your own permissions apply |
| **`ANSI_NULLS`, `QUOTED_IDENTIFIER`** | Are your session's, not the procedure's |
| **Breakpoints in procedures** | Are hit when Kiln steps in or the script calls it directly, not from a trigger or dynamic SQL |

A script with `BEGIN ATOMIC`, cursor variables or a syntax error doesn't start, and Messages says why.
