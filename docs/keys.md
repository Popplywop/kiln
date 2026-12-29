# Keys

**Ctrl+P** or F1 lists every command with its key. Many commands have two keys, because some terminals keep one for themselves.

With Vim keys on, [a few of these change](vim.md#where-vim-and-kiln-share-a-key).

## Change a key

Every key below can be changed in [`settings.json`](settings.md), by the command's name:

```json
{
  "keys": {
    "run.script": "ctrl+enter",
    "debug.stepOver": ["f10", "alt+n"],
    "app.quit": []
  }
}
```

- What you give replaces all the keys the command had. `[]` leaves it without one; the palette still has it.
- Commands you don't name keep theirs.
- `kiln --keys` prints every command with the keys in use, and what is wrong in your settings. In Kiln, use `:keys` or "list every key" in the palette.

### Writing a key

| | |
|---|---|
| **Modifiers** | `ctrl`, `shift`, `alt`, joined with `+`: `ctrl+shift+f5` |
| **Function keys** | `f1` to `f24` |
| **Named keys** | `enter` `esc` `tab` `space` `backspace` `delete` `insert` `home` `end` `pageUp` `pageDown` `up` `down` `left` `right` |
| **Anything else** | The character: `ctrl+e`, `alt+.`, `/` |

Case doesn't matter, except for a letter alone: `y` is y, `Y` is Shift+y. Keys as Kiln shows them, such as `ctrl+pgdn`, work too.

### What goes where

- A key you give away is taken from the command that had it, wherever both work. F5 can run a script in the editor and do something else in the grid.
- Letters, Enter, Tab and the like can only go to commands of a pane or dialog that isn't typed in. Arrows, Home, End and the page keys can't be given away.
- Ctrl with punctuation only works for `,` `.` `/` and `-`.
- In the explorer, the plan and the references, Enter and Space open and close. Give them away and Right and Left still do.
- F1 keeps opening the palette if nothing else would.

### Keys your terminal may not send

Many terminals send the same thing for different keys. These need one with the Kitty keyboard protocol, such as Kitty, Ghostty, foot or Alacritty:

| You press | They send |
|---|---|
| Ctrl+I, Ctrl+M, Ctrl+H | Tab, Enter, Backspace |
| Ctrl+Shift and a letter | Ctrl and the letter |
| Ctrl+Enter, Shift+Enter, Ctrl+Tab | Enter, Enter, Tab |
| Ctrl+0, 1, 3, 8 and 9 | Something else |
| Ctrl+2, Ctrl+7 | The same as Ctrl+Space, Ctrl+/ |

### What stays as it is

- Typing and moving the cursor, and [Vim's keys](vim.md)
- Enter, Esc and the letters that answer a question, and Ctrl+C to leave the connect screen
- Up, Down, Enter and Tab in the autocomplete list, and Tab for snippets
- Enter and Shift+Enter in the find bar, Tab in a file prompt, the digits in the list of buffers

## Every command

One without a key is in the palette.

### Run

| Keys | Does | Name |
|---|---|---|
| F5, Ctrl+E | Run the selection or script | `run.script` |
| F8, Ctrl+Enter | Run the statement under the cursor | `run.statement` |
| Esc, Ctrl+C | Cancel | `run.cancel` |
| Ctrl+L | Estimated plan | `plan.estimate` |
| | Estimated plan of the statement | `plan.estimateStatement` |
| Alt+M | Actual plan with every run | `run.toggleActualPlan` |
| Alt+S | IO and time with every run | `run.toggleStatistics` |
| | Query timeout for this buffer | `run.setTimeout` |
| | Most rows for this buffer | `run.setMaxRows` |

### Edit

| Keys | Does | Name |
|---|---|---|
| Ctrl+Space, Alt+/ | Autocomplete | `edit.complete` |
| | Pick a snippet | `edit.insertSnippet` |
| Shift+Alt+F, F4 | Format the selection or script | `edit.format` |
| | Format the script, also with a selection | `edit.formatDocument` |
| F12, Alt+G | Go to definition | `edit.goToDefinition` |
| Alt+F12, Alt+P | Peek at definition | `edit.peekDefinition` |
| Shift+F12, Alt+R | Find references | `edit.findReferences` |
| Alt+K | What is this? | `edit.showHover` |
| Alt+X | Expand `*` | `edit.expandStar` |
| Ctrl+Z | Undo | `edit.undo` |
| Ctrl+Y, Ctrl+Shift+Z | Redo | `edit.redo` |
| Ctrl+C | Copy the selection, the grid's row, the plan's details or a reference's name | `edit.copy` |
| Ctrl+X | Cut | `edit.cut` |
| Ctrl+A | Select all | `edit.selectAll` |

### Find and replace

| Keys | Does | Name |
|---|---|---|
| Ctrl+F | Find | `find.open` |
| Ctrl+H, Ctrl+R | Replace | `find.replace` |
| F3 | Next match | `find.next` |
| Shift+F3 | Previous match | `find.previous` |
| Alt+C | Match case, in the find bar | `find.toggleMatchCase` |
| Alt+W | Whole word, in the find bar | `find.toggleWholeWord` |
| Enter | Replace this match | `find.replaceOne` |
| Alt+A | Replace all | `find.replaceAll` |
| Esc | Close the find bar | `find.close` |

### Errors

| Keys | Does | Name |
|---|---|---|
| Alt+. | Next error of the last run | `error.next` |
| Alt+, | Previous error | `error.previous` |
| Enter | Go to the error, in Messages | `error.goTo` |

### Files and buffers

| Keys | Does | Name |
|---|---|---|
| Ctrl+O | Open | `file.open` |
| Ctrl+S | Save | `file.save` |
| Ctrl+Q | Quit | `app.quit` |
| Ctrl+N, Ctrl+T | New | `buffer.new` |
| Ctrl+W | Close; with Vim keys, Ctrl+W then `q` | `buffer.close` |
| Ctrl+PageDown, Ctrl+Tab | Next | `buffer.next` |
| Ctrl+PageUp, Ctrl+Shift+Tab | Previous | `buffer.previous` |
| Alt+B | List buffers | `buffer.list` |
| Alt+1 to Alt+9 | Go to a buffer | `buffer.goTo1` to `buffer.goTo9` |

### Connections and transactions

| Keys | Does | Name |
|---|---|---|
| Alt+C | Change connection | `connection.change` |
| Ctrl+U | Switch database | `connection.switchDatabase` |
| | Save the connection as a profile | `connection.save` |
| | Tag it dev, test or prod | `connection.tag` |
| | Read the names for autocomplete again | `connection.refreshSchema` |
| `n` | New connection, on the connect screen | `connection.new` |
| `e` | Edit it | `connection.edit` |
| `d` | Delete it | `connection.delete` |
| | Commit the open transaction | `transaction.commit` |
| | Roll it back | `transaction.rollback` |

### Panes

| Keys | Does | Name |
|---|---|---|
| F6 | Next pane | `pane.next` |
| Alt+Left | To the explorer, showing it if it is hidden | `pane.focusLeft` |
| Alt+Right | From the explorer back to where you were | `pane.focusRight` |
| Alt+Up | To the editor | `pane.focusUp` |
| Alt+Down | To the results | `pane.focusDown` |
| Tab, Shift+Tab | Back to the editor, from another pane | `pane.focusEditor` |
| Ctrl+F9, Alt+Z | Maximize the pane, or restore | `pane.toggleMaximize` |
| Ctrl+Down, Alt+Shift+Down | Taller editor | `pane.growEditor` |
| Ctrl+Up, Alt+Shift+Up | Taller results | `pane.growResults` |
| | Reset the sizes | `pane.resetSizes` |

### Results

| Keys | Does | Name |
|---|---|---|
| F7 | Next results tab | `results.nextTab` |
| `[` | Previous result set | `results.previousSet` |
| `]` | Next result set | `results.nextSet` |
| Alt+E | Export | `results.export` |
| Enter, `v` | View the whole cell | `grid.viewCell` |
| `s` | Sort by this column: up, down, off | `grid.sort` |
| | Clear the sort | `grid.clearSort` |
| `/` | Filter the rows | `grid.filter` |
| Esc | Clear the filter | `grid.clearFilter` |
| `y` | Copy the cell | `grid.copyCell` |
| `Y` | Copy the row with headers | `grid.copyRowWithHeaders` |
| `c` | Copy the column | `grid.copyColumn` |
| `C` | Copy the column with its header | `grid.copyColumnWithHeader` |
| | Copy every row with headers | `grid.copyAll` |
| `w` | Wrap lines, in the cell viewer | `cellViewer.toggleWrap` |
| `y`, Ctrl+C | Copy what it shows | `cellViewer.copy` |
| `Y` | Copy the value as the server sent it | `cellViewer.copyRaw` |
| `q`, Esc, Enter | Close it | `cellViewer.close` |
| | Show the execution plan | `plan.show` |
| Ctrl+D | Scroll its details down, or the code in References | `plan.scrollDown` |
| Ctrl+U | Scroll them up | `plan.scrollUp` |
| `m` | Missing index in a new buffer | `plan.scriptMissingIndex` |
| | Copy the plan's XML | `plan.copyXml` |
| | Save it as `.sqlplan` | `plan.save` |
| | Show the statistics | `stats.show` |
| Enter | Open the object, in References | `references.open` |

### Object explorer

| Keys | Does | Name |
|---|---|---|
| Ctrl+B, F2 | Show or hide it | `explorer.toggle` |
| Ctrl+Left, Alt+Shift+Left | Narrower | `explorer.narrow` |
| Ctrl+Right, Alt+Shift+Right | Wider | `explorer.widen` |
| `s` | Write `SELECT TOP 1000` | `explorer.selectTop` |
| `S` | Write it and run it | `explorer.selectTopAndRun` |
| `c` | Script its `CREATE` | `explorer.scriptCreate` |
| `m` | Open it as `CREATE OR ALTER` | `explorer.modify` |
| `d` | Find references | `explorer.findReferences` |
| `n` | New query here | `explorer.newQuery` |
| `i` | Insert its name | `explorer.insertName` |
| `u` | Switch to its database | `explorer.useDatabase` |
| `r` | Refresh | `explorer.refresh` |
| `/` | Filter by name | `explorer.filter` |
| Esc | Clear the filter | `explorer.clearFilter` |

### Debugger

| Keys | Does | Name |
|---|---|---|
| Alt+F5, Alt+D | Start | `debug.start` |
| | Start with rollback | `debug.startWithRollback` |
| F5 | Continue | `debug.continue` |
| Shift+F5 | Stop | `debug.stop` |
| F10, Alt+N | Step over | `debug.stepOver` |
| F11, Alt+I | Step into | `debug.stepInto` |
| Shift+F11, Alt+O | Step out | `debug.stepOut` |
| F9 | Breakpoint on or off | `debug.toggleBreakpoint` |
| | Clear every breakpoint | `debug.clearBreakpoints` |
| Shift+F9, `a`, `i`, Insert | Add a watch; the last three in the Watch tab | `debug.addWatch` |
| `d`, `x`, Delete | Remove it, in the Watch tab | `debug.removeWatch` |
| | Remove every watch | `debug.clearWatches` |
| Enter | Open a table's rows, in the Watch tab | `debug.showWatchRows` |
| | Show the call stack | `debug.showCallStack` |
| Enter | Show a frame, in the Call stack tab | `debug.showFrame` |

### Activity monitor and history

| Keys | Does | Name |
|---|---|---|
| Alt+T | Activity monitor | `activity.open` |
| `k` | Kill the session, after asking | `activity.kill` |
| `r` | Refresh now | `activity.refresh` |
| `s` | Show or hide sleeping sessions | `activity.toggleSleeping` |
| `x` | Show or hide the server's own | `activity.toggleSystem` |
| Backspace, Esc | From the details back to the list | `activity.back` |
| Alt+H | Query history | `history.open` |
| Tab | Insert the query at the cursor | `history.insert` |

### Settings and help

| Keys | Does | Name |
|---|---|---|
| Ctrl+P, F1 | List every command (the palette) | `palette.open` |
| | List every key in a new buffer | `help.listKeys` |
| | Vim keys on or off | `settings.toggleVim` |
| | Open `settings.json` | `settings.open` |
| | Vim shares the clipboard, or not | `settings.toggleVimClipboard` |
| | The list opens by itself, or not | `settings.toggleAutocomplete` |
| | Tint the cursor's line, or not | `settings.toggleCursorLine` |
| | Bring buffers back, or not | `settings.toggleRestoreSession` |
| | When to ask: prod, always, never | `settings.cycleConfirmDangerous` |
