# Performance

## Execution plans

| Key | Shows |
|---|---|
| **Ctrl+L** | The estimated plan. Nothing is run |
| **Alt+M** | The actual plan with every run, until you press it again |

The Plan tab shows each statement as a tree, with every operator's share of the cost. Look for:

| Mark | Means |
|---|---|
| Yellow, red | 25% or more, 50% or more, of the statement's cost |
| `rows ×12` | 12 times more rows than SQL Server expected (`÷12`: fewer) |
| `⚠` | A warning, such as an implicit conversion or a spill |
| `missing index 83%` | SQL Server suggests an index. `m` puts it in a new buffer |

The box beside it has the details: predicates, rows, reads, times. Ctrl+D and Ctrl+U scroll it, Ctrl+C copies it.

"Save plan as .sqlplan" in the palette writes a file SSMS can open. You need the `SHOWPLAN` permission.

## IO and time

**Alt+S** collects them with every run, until you press it again. The Stats tab has a table per statement:

```
Statement 2 · batch 1 · compile: cpu 4 ms, elapsed 4 ms · execution: cpu 6 ms, elapsed 18 ms
Table              Scans  Logical  Physical  Read-ahead  LOB logical
SalesOrderDetail      13       83         0           0            0
Product                1        7         0           0            0
Total                 14       90         0           0            0
```

This works on servers that send messages in English.

## Activity monitor

**Alt+T** shows the server's sessions and what they wait for, refreshed every 5 seconds. It has its own connection, so it works while your query hangs.

Blocking is a tree. The session holding everyone up is at the top in red, with those waiting for it underneath.

| Key | Does |
|---|---|
| Enter | Details and the full statement |
| `k` | Kill the session, after asking |
| `s` | Show or hide sleeping sessions |
| `x` | Show or hide the server's own |
| `r` | Refresh now |

You need `VIEW SERVER STATE` to see other people's sessions. Kiln tells you if you don't have it.
