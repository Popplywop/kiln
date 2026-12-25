# Settings

"Open settings" in the palette (Ctrl+P), or `:settings`, opens `settings.json`. Save it and it applies at once, in every buffer.
Only `mouse` waits for the next start.

The file is in the settings folder:

| | Settings folder |
|---|---|
| Windows | `%USERPROFILE%\.config\kiln` |
| Linux | `~/.config/kiln` |

Everything is optional; this shows the defaults:

```json
{
  "vim": false,
  "vimClipboard": true,
  "autocomplete": true,
  "history": true,
  "mouse": true,
  "restoreSession": true,
  "cursorLine": true,
  "confirmDangerous": "prod",
  "queryTimeoutSeconds": 0,
  "maxRows": 0,
  "explorer": { "visible": null, "width": 40 },
  "format": { "keywordCase": "upper", "indent": 4, "alignClauseBodies": false, "predicatePerLine": true },
  "snippets": {},
  "keys": {}
}
```

| Setting | Does |
|---|---|
| `vim` | [Vim keys](vim.md) in the editor |
| `vimClipboard` | Vim yanks and deletes also go to the system clipboard |
| `autocomplete` | The list opens by itself. Ctrl+Space works either way |
| `history` | Keeps a [query history](results.md#query-history) |
| `mouse` | Clicks and the wheel. While it is on, hold Shift to select text with the mouse |
| `restoreSession` | [Brings your buffers back](editing.md#your-work-comes-back) |
| `cursorLine` | Tints the line the cursor is on |
| `confirmDangerous` | When to ask before a [destructive statement](connections.md#dangerous-statements): `prod`, `always` or `never` |
| `queryTimeoutSeconds`, `maxRows` | [Limits](results.md#limits); 0 is none |
| `keys` | [Your own keys](keys.md#change-a-key) |
| `explorer.visible` | `null` shows it in windows of 100 columns or more |

Most can also be changed from the palette, which saves them for you. That changes the one value in the file and leaves the rest,
your comments included, as it is.

- Comments (`//` and `/* */`) and a comma after the last value are fine.
- A wrong name or value is marked at its line, and the status bar says why. The rest of the file still counts.
- A file that isn't valid JSON is saved but not applied. Kiln doesn't write to it until you have fixed it. What you changed from
  the palette in the meantime goes in when you save the fixed file.
- If the file is broken when Kiln starts, the defaults are used, but history and session restore stay off unless the file clearly
  has them on.
- A read-only file is never written; the change then lasts until you quit.
- Two windows of Kiln can change settings side by side. They take turns with `settings.json.lock`, an empty file you can ignore.

## Formatting

| `format.` | Does |
|---|---|
| `keywordCase` | `upper`, `lower` or `pascal` |
| `indent` | Spaces per level, 1 to 8 |
| `alignClauseBodies` | Lines clause bodies up in one column |
| `predicatePerLine` | Puts each `AND` and `OR` on its own line |

## Your own snippets

```json
{
  "snippets": {
    "top": { "body": ["SELECT TOP (10) ${1:*}", "FROM ${2:table}", "$0"], "description": "first rows" },
    "tc": { "body": "" }
  }
}
```

- The syntax is VS Code's: `$1`, `${1:default}`, and `$0` for where the cursor ends up.
- The same number twice fills in together.
- A name Kiln already has is replaced by yours. An empty body removes it.

## Files

All in the settings folder:

| File | Holds |
|---|---|
| `settings.json` | This |
| `connections.json` | Saved connections, no passwords |
| `history.jsonl` | Queries you ran |
| `session.json`, `autosave/` | Buffers to bring back |
