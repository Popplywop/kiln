# Editing

## Autocomplete

The list opens after two letters, a `.` or an `@`. Ctrl+Space or Alt+/ opens it any time.

| Key | Does |
|---|---|
| Up, Down | Choose |
| Tab, Enter | Accept |
| Esc | Close |

It reads the whole statement around the cursor, so it knows:

- **Your tables:** aliases, CTEs, subqueries, `PIVOT`, `#temp` tables and table variables from earlier in the script.
- **Your variables:** everything declared above in the same batch, and the parameters of a procedure you are writing.
- **Procedures and functions:** names after `EXEC`, then their parameters.
- **Other places:** `database.schema.table` and `linkedserver.database.schema.table`, one part at a time.

Letters can match the start of a word inside a name: `order` finds `SalesOrderHeader`. Names that need brackets get them.

**Something missing?** Names are read once per database, and again after you run a `CREATE`, `ALTER` or `DROP`. If someone else changed the database, use "Refresh IntelliSense cache" in the palette.

## Look things up

| Key | Does |
|---|---|
| **F12**, Alt+G | Open the definition in a new buffer, ready to change and run |
| **Alt+F12**, Alt+P | Peek at it without leaving |
| **Shift+F12**, Alt+R | [Find references](#find-references) |
| **Alt+K** | Type, nullability, row count or parameters of the name under the cursor |
| **Alt+X** | Replace `*` with the columns it stands for |

While you type a call to one of your procedures or functions, its parameters show above the line.

Objects on linked servers have no definition to open.

## Find references

**Shift+F12** or Alt+R looks up the name under the cursor: what refers to it, and what it uses. It works on tables, views, procedures, functions, triggers, synonyms and [columns](#references-to-a-column), also those of another database. You can also press `d` on an object or a column in the [explorer](explorer.md).

The answer is a **References** tab beside your results. It stays there when you run queries, and each buffer has its own.

```
▾ Referenced by                      3 objects
├─▾ Procedures                               2
│ ├─▸ dbo.CloseMonth              UPDATE · 12
│ └─▸ dbo.MonthlyReport          dynamic · 40
├─▾ Foreign keys                             1
│ └─▸ Sales.OrderLine    FK_Line · foreign key
└─▾ Possible matches                         1
  └─▸ dbo.Archive                    text · 3
▸ Uses                                 1 object
▸ Other databases                  not searched
```

Each row has how the object is used and the line. The code is beside it, with the name highlighted.

| Key | Does |
|---|---|
| **Enter** | Opens the object at that line, in its buffer if it is already open |
| Right, Space | Shows that object's own references |
| Ctrl+D, Ctrl+U | Scroll the code |
| **Esc** | Stops the search and keeps what it found |

| You see | It means |
|---|---|
| `dynamic` | The name is in a string that reads as SQL |
| Possible matches | The name is in some other string, such as a message or a parameter |
| `↻` | The object is already above this one, so it isn't followed again |
| `encrypted or hidden` | Its text can't be read, so there is no line |

Enter on something under **Uses** opens that object from its start.

### References to a column

On a column you get what refers to that column: the code that reads or changes it, and the indexes, keys, constraints and computed columns it is in. For the whole table, put the cursor on the table's name or alias.

| You see | It means |
|---|---|
| All columns (*) | The code takes every column and names none: `SELECT *`, or an `INSERT` with no column list |
| `SELECT?` under Possible matches | The column has no table in front of it, and may belong to another one in the query |

### Other databases

Open the **Other databases** row to search the rest of the server. Kiln goes through the databases one after another, which can take a while on a large server. **Esc** stops it. Databases that are offline or closed to you are named and skipped.

Code in another database counts when it writes the database's name, as in `Shop.dbo.Orders`, or goes through a synonym. For an object, open the synonym's own row to see what uses it.

### What it can't find

- Names put together at run time, such as `'Orders_' + @year`.
- SQL Agent jobs, and anything on linked servers.

**Seeing less than you expect?** The complete answer needs `SELECT` and `VIEW DEFINITION` on the database. Without them Kiln searches the text of the modules you can see, and the tab says `text only`. Encrypted modules are counted as skipped.

## Snippets

Type a name, press Tab. Tab then moves between the blanks, Shift+Tab goes back.

`sel` `selc` `ift` `ifo` `cte` `tran` `tc` `proc` `fn` `cur` `ins` `upd` `del` `tmp` `decl`

"Insert snippet…" in the palette shows what each one does. Add your own in [`settings.json`](settings.md#your-own-snippets).

## Formatting

**F4** or Shift+Alt+F formats the selection, or the whole script. It uses Microsoft's own T-SQL parser.

- It is one undo step, and comments are kept.
- `GO` lines stay as they are.
- A script with a syntax error isn't touched; the status bar says where the error is.

A few [options](settings.md#formatting) cover keyword case, indent and clause layout.

## Find and replace

| Key | Does |
|---|---|
| Ctrl+F, F3 | Find; Enter and Shift+Enter move between matches |
| Ctrl+R, Ctrl+H | Replace |
| Alt+C, Alt+W | Match case, whole word |
| Alt+A | Replace all, as one undo step |

## Tab and Backspace

Tab fills with spaces to the next multiple of four. Backspace over spaces goes back to the previous one.

## Buffers

A buffer is like a query tab in SSMS: its own file, undo, results and [connection](connections.md#every-buffer-has-its-own).

| Key | Does |
|---|---|
| Ctrl+N | New |
| Ctrl+O | Open a file, with path completion |
| Ctrl+S | Save |
| Ctrl+W | Close ([with Vim keys](vim.md#moving-between-panes), Ctrl+W then `q`) |
| Ctrl+PageDown, Ctrl+PageUp | Next, previous |
| Alt+1 to Alt+9, Alt+B | Go to one, or list them |

A new buffer is called `[Query 1]`, `[Query 2]` and so on until you save it. It keeps its number, also when Kiln brings it back.

In the tabs, `●` means unsaved and `▶` means running. Alt+1 is the first tab from the left, Alt+2 the second; Alt+B lists them with their numbers.

## JSON files

A file ending in `.json` is edited as JSON: its own colours, and a mark at the line with a mistake. It isn't a script, so there is
no autocomplete, formatting or running. Save it under another extension and it is a script again, and the other way round.

## Your work comes back

Close Kiln, or lose it to a crash, and your buffers return next time: text, cursor and connection, unsaved changes included. So Ctrl+Q doesn't ask about saving.

- Your files are never touched until you save. Unsaved text is kept in `autosave`, in the [settings folder](settings.md).
- No passwords are kept.
- Turn it off with `"restoreSession": false`, which also deletes what was kept.
- Two Kilns open at once share one session; the last to write wins.
