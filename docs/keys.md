# Keys

**Ctrl+P** or F1 lists every command with its key. Many commands have two keys, because some terminals keep one for themselves.

With Vim keys on, [a few of these change](vim.md#where-vim-and-kiln-share-a-key).

## Run

| Key | Does |
|---|---|
| F5, Ctrl+E | Run the selection or script |
| F8, Ctrl+Enter | Run the statement under the cursor |
| Esc, Ctrl+C | Cancel |
| Ctrl+L | Estimated plan |
| Alt+M | Actual plan with every run |
| Alt+S | IO and time with every run |
| Alt+H | Query history |
| Alt+T | Activity monitor |

## Edit

| Key | Does |
|---|---|
| Ctrl+Space, Alt+/ | Autocomplete |
| Tab, Shift+Tab | Expand a snippet; next, previous blank |
| F4, Shift+Alt+F | Format |
| F12, Alt+G | Go to definition |
| Alt+F12, Alt+P | Peek at definition |
| Alt+K | What is this? |
| Alt+X | Expand `*` |
| Ctrl+Z, Ctrl+Y | Undo, redo |
| Ctrl+X, Ctrl+C, Ctrl+A | Cut, copy, select all |
| Ctrl+F, F3, Shift+F3 | Find, next, previous |
| Ctrl+R, Ctrl+H | Replace |
| Alt+., Alt+, | Next, previous error |

## Files and buffers

| Key | Does |
|---|---|
| Ctrl+N, Ctrl+T | New |
| Ctrl+O | Open |
| Ctrl+S | Save |
| Ctrl+W | Close |
| Ctrl+PageDown, Ctrl+Tab | Next |
| Ctrl+PageUp, Ctrl+Shift+Tab | Previous |
| Alt+1 to Alt+9 | Go to a buffer |
| Alt+B | List buffers |
| Alt+C | Change connection |
| Ctrl+U | Switch database |

## Panes

| Key | Does |
|---|---|
| F6 | Next pane |
| F7 | Next results tab |
| F2, Ctrl+B | Object explorer |
| Ctrl+F9, Alt+Z | Maximize the pane, or restore |
| Ctrl+Down, Ctrl+Up | Taller editor, taller results (also with Alt) |
| Ctrl+Q | Quit |

## Debug

| Key | Does |
|---|---|
| Alt+F5, Alt+D | Start |
| F9 | Breakpoint |
| F10, Alt+N | Step over |
| F11, Alt+I | Step into |
| Shift+F11, Alt+O | Step out |
| F5, Shift+F5 | Continue, stop |
| Shift+F9 | Add a watch |

## In a pane

- [Results grid](results.md#in-the-grid)
- [Object explorer](explorer.md#actions)
- [Plan](performance.md#execution-plans) and [activity monitor](performance.md#activity-monitor)
