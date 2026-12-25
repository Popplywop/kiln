# Settings

Kiln reads `settings.json` from its settings folder. Everything is optional; this shows the defaults:

| | Settings folder |
|---|---|
| Windows | `%USERPROFILE%\.config\kiln` |
| Linux | `~/.config/kiln` |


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

Most can be changed from the palette, which saves them for you.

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
