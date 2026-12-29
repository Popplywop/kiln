# Results

| Key | Runs |
|---|---|
| **F5** | The selection, or the whole script |
| **F8** | The statement under the cursor |
| **Esc** | Nothing: it cancels |

Rows arrive while you keep working. **F7** goes through the tabs: Results, Messages, Plan or Stats when a run brought them, and [References](editing.md#find-references) once you have asked for them.

## In the grid

| Key | Does |
|---|---|
| Arrows, PageUp, PageDown, Home, End | Move |
| `[` `]` | Previous, next result set |
| Enter, `v` | View the whole cell |
| `s` | Sort by this column: up, down, off |
| `/` | Filter; Esc clears it |
| `y`, `Y` | Copy the cell; the row with headers |
| `c`, `C` | Copy the column; with its header |
| Ctrl+C | Copy the row |
| Alt+E | Export |

Sorting and filtering happen in Kiln. The query isn't run again.

### Filters

| Type | Shows rows where |
|---|---|
| `text` | Any cell contains it |
| `city:york` | The city contains it |
| `price=34.5` | The price is exactly that |
| `status!=open` | The status is anything else |
| `name=NULL` | The name is null |

Use brackets for a name with spaces: `[Order ID]=5`. The start of a column name is enough if only one fits.

## Viewing a cell

Enter opens the full value. XML and JSON are indented, binary is a hex dump. `w` toggles wrapping, `y` copies, Esc closes.

## Export

Alt+E, then a format, then the clipboard or a file:

| Format | Notes |
|---|---|
| CSV, TSV | Quoted so that spreadsheets read them |
| JSON | Numbers, booleans and nulls keep their type |
| INSERT | `INSERT INTO [dbo].[Results]`, 1,000 rows at a time; rename the table |

You get the rows the grid shows, sorted and filtered. The clipboard takes up to 256 KiB; use a file for more.

## Errors

Line numbers in Messages are lines in **your editor**, not in the batch. Enter or a click takes you there.

| Key | Goes to |
|---|---|
| Alt+. | The next error |
| Alt+, | The previous one |

Failed lines show `✗` in the gutter until you edit or run again.

## Query history

**Alt+H** lists what you ran, newest first. Type to filter. Enter opens a run in a new buffer, Tab inserts it here.

The last 2,000 runs are kept in `history.jsonl`, in the [settings folder](settings.md). It holds the query text, so set `"history": false` if that is a problem.

## Limits

| Setting | Does |
|---|---|
| `queryTimeoutSeconds` | Cancels a batch that runs too long |
| `maxRows` | Keeps only that many rows of each result set |

Set them for everything in [`settings.json`](settings.md), for one saved connection in `connections.json`, or for one buffer from the palette. The nearest one wins, and `0` means no limit.

> [!NOTE]
> `maxRows` saves memory, not server time. The rest of the rows are still sent and thrown away. Press Esc to stop a huge query.
