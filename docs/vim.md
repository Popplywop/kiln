# Vim keys

They apply to the editor, and [move around](#in-the-results-and-the-explorer) the results and the explorer. Off by default.

## What works

| | |
|---|---|
| **Motions** | `h j k l` `w b e` `W B E` `0 ^ $` `gg G` `f F t T` `; ,` `n N` `%` `{ }`, with counts |
| **Operators** | `d c y > <` with motions, objects and selections; `x X D C s S Y` |
| **Text objects** | Words, quotes, brackets, paragraphs: `ciw` `di'` `ci(` `yap` |
| **Other** | `v V` `p P` `u` Ctrl+R `.` `r` `J` `/ ?` |
| **Paging** | Ctrl+D/U/F/B/E/Y, `H M L`, `zz zt zb` |
| **SQL** | `gd` goes to the definition, `gr` finds references, `K` says what a name is |

`ci(` works across the lines of a long `IN (` list.

**Not there:** named registers, macros, marks, Visual block, regular expressions.

## In the results and the explorer

| Key | Results grid | Explorer |
|---|---|---|
| `j` `k` | Row down, up | Down, up |
| `h` `l` | Column left, right | Close or go to the parent, open or go inside |
| `gg` `G` | First, last row | Top, bottom |
| `0` `$` | First, last column | |
| Ctrl+D, Ctrl+U | Half a page down, up | Half a page down, up |

Counts work with `j`, `k`, `gg` and `G` (`5j`, `20G`), and with `h` and `l` in the grid. The other results tabs move with the same keys; on the Plan and References tabs, Ctrl+D and Ctrl+U scroll what is beside the tree.

Every other key does what it does [without Vim](keys.md): `/` filters, and `n` in the explorer opens a new query.

## Moving between panes

Press Ctrl+W, then:

| Key | Does |
|---|---|
| `h` `j` `k` `l`, or an arrow | Go to the explorer, the results, the editor, or back from the explorer |
| `w` | Next pane |
| `o` | Maximize the pane, or restore |
| `=` | Reset the sizes |
| `q` | Close the buffer |

This works in the editor, the results and the explorer. In Insert mode, and wherever you type a filter or a search, Ctrl+W deletes the word before the cursor.

## Where Vim and Kiln share a key

In the editor's Normal and Visual mode, Vim wins:

| Key | Is Vim's | For Kiln's, use |
|---|---|---|
| Ctrl+F | Page down | F3 to find |
| Ctrl+E | Scroll | F5 to run |
| Ctrl+B | Page up | F2 for the explorer |
| Ctrl+R | Redo | Ctrl+H to replace |
| Ctrl+U | Half a page up | `:use`, or the palette, to switch database |

Ctrl+U is also Vim's in the results and the explorer; the rest of these stay Kiln's there. Ctrl+W is Vim's [in every pane](#moving-between-panes) and every mode: `:q` closes the buffer too.

Keys you [set yourself](keys.md#change-a-key) follow the same rule: Vim's come first in the modes that read them.

**Esc** leaves Insert first. A second Esc cancels a running query; Ctrl+C cancels at once.

## Commands

**Files and buffers**

| Command | Does |
|---|---|
| `:w`, `:w path`, `:w! path` | Save; to a path; replacing a file |
| `:q`, `:q!`, `:wq`, `:x` | Close the buffer, or quit from the last one |
| `:qa`, `:wa`, `:wqa` | The same for all |
| `:e path`, `:e!` | Open in this buffer; reload the file |
| `:enew`, `:tabnew` | New buffer |
| `:bn` `:bp` `:b 2` `:b name` `:b#` | Move between buffers |
| `:bd`, `:ls` | Close one, list them |

**Running**

| Command | Does |
|---|---|
| `:run`, `:stats` | Run; include statistics |
| `:cn` `:cp` `:cc` `:copen` | Next, previous, current error; show Messages |
| `:commit`, `:rollback` | End the open transaction |
| `:sort` `:nosort` `:filter text` `:nofilter` | Sort and filter the grid |
| `:cell` | View the cell |

**Connections and tools**

| Command | Does |
|---|---|
| `:connect name`, `:use db` | Change server, change database |
| `:env prod` | Tag the connection |
| `:def name`, `:peek name` | Open or peek at a definition |
| `:refs name` | Find references, to an object or a column (`:refs Orders.Total`); without a name, to what is under the cursor |
| `:fmt`, `:snippet name` | Format, insert a snippet |
| `:activity` | Activity monitor |
| `:keys` | Every command and its keys |
| `:settings` | Open [`settings.json`](settings.md) |

**Debugging**

| Command | Does |
|---|---|
| `:debug` | Start |
| `:debug rollback` | Start in a transaction you can roll back at the end |
| `:break`, `:break 12`, `:break clear` | Breakpoints |
| `:step` `:stepin` `:stepout` `:continue` `:stop` | Step |
| `:watch expr`, `:unwatch 1`, `:frame 2` | Watches and call stack |

**Options**

| Command | Does |
|---|---|
| `:set vim`, `:set novim` | Vim keys |
| `:set cursorline`, `:set nocursorline` | Tint the cursor's line |
| `:set clipboard=unnamedplus`, `:set noclipboard` | Share the system clipboard (on by default) |
| `:set timeout=30`, `:set maxrows=1000` | Limits for this buffer; `?` shows them, `&` resets them |
| `:set confirmdangerous=always` | `prod`, `always` or `never` |
| `:set restore`, `:set norestore` | Bring buffers back next time |
