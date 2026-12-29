# Object explorer

**F2** or Ctrl+B shows and hides it. Alt+Left goes to it, Alt+Right goes back. Wide windows show it from the start.

```
▾ ▣ myserver
├─▾ Databases
│ └─▾ ◉ Shop
│   ├─▸ Tables             columns, indexes, triggers
│   ├─▸ Views              columns, triggers
│   └─▸ Programmability    procedures, functions, database triggers
├─▸ Linked Servers         databases, tables, views, columns
└─▸ Server Triggers
```

Arrows move, Enter opens. Folders are read when you open them, on a separate connection, so you can browse while a query runs.

## Actions

| Key | Does | On |
|---|---|---|
| `s` | Writes `SELECT TOP 1000` | Tables, views |
| `S` | Writes it and runs it | Tables, views |
| `m` | Opens it as `CREATE OR ALTER` | Views, procedures, functions, triggers |
| `c` | Scripts its `CREATE` | The same, and tables |
| `d` | [Finds references](editing.md#find-references) in its database | Tables, views, procedures, functions, triggers |
| `n` | New query here | Anything |
| `i` | Inserts its name | Objects, columns, parameters |
| `u` | Switches to its database | Anything in a database |
| `r` | Refreshes | Anything |
| `/` | Filters by name | What has been opened so far |

The palette has them too, under "explorer:". Kiln never replaces your text, and only `S` runs anything.

A table's script has its columns, defaults, identity, primary key and unique constraints. It leaves out other indexes, foreign keys and check constraints.

## Reading the details

| You see | It means |
|---|---|
| `31k` on a table | About 31,000 rows |
| `int?` on a column | It allows nulls |
| `◆` | Part of the primary key |
| `insert, update` on a trigger | What fires it |
| A dimmed trigger with `off` | It is disabled |

## Several servers

There is one tree for each server your buffers use, and the one in front is marked `active`. An action on another server opens a new buffer there.

## Linked servers

You can browse them and use `s`, `S` and `i`, which write four-part names. Kiln only contacts one when you open it. If it doesn't answer in 10 seconds, the node closes and the status bar says so.

Not supported: definitions of objects on a linked server, and sources without databases, such as Oracle.

## Size

Ctrl+Left and Ctrl+Right, or Alt+Shift+Left and Alt+Shift+Right, change the width while it has focus. Kiln remembers it. The window has to be 60 columns wide for the explorer to fit.
