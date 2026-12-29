<div align="center">

<img src="https://raw.githubusercontent.com/Popplywop/kiln/main/docs/images/logo.png" alt="Kiln logo: a smoking bottle kiln with a fire in its door" width="160">

# Kiln

**A SQL Server IDE in your terminal.** Autocomplete, execution plans, an object explorer and a step-through T-SQL debugger, in one small program.

[![Release](https://img.shields.io/github/v/release/Popplywop/kiln)](https://github.com/Popplywop/kiln/releases)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue)](https://github.com/Popplywop/kiln/blob/main/LICENSE)

</div>

![Kiln completing a query, running it and stepping through a script](https://raw.githubusercontent.com/Popplywop/kiln/main/docs/images/demo.gif)

## Install

Nothing else is needed: no .NET, no administrator rights. Run the same command again to update.

**Windows** (PowerShell; close Kiln first when updating)

```powershell
irm https://raw.githubusercontent.com/Popplywop/kiln/main/install.ps1 | iex
```

**Linux** (x86_64)

```bash
curl -fsSL https://raw.githubusercontent.com/Popplywop/kiln/main/install.sh | sh
```

[Other versions, folders and uninstalling](https://github.com/Popplywop/kiln/blob/main/docs/install.md)

## Connect

```bash
kiln -S myserver -d MyDatabase -E          # Windows sign-in
kiln -S localhost -U sa                    # SQL login; asks for the password
kiln                                       # pick a saved connection, or add one
```

Passwords are never saved. [More on connecting](https://github.com/Popplywop/kiln/blob/main/docs/connections.md)

## The keys to know

| Key | Does |
|---|---|
| **Ctrl+P** | Every command, searchable |
| **F5** | Run the script or selection |
| **F8** | Run the statement under the cursor |
| **F2** | Object explorer |
| **F6**, **Alt+Arrow** | Next pane, or the one on that side |
| **F12**, **Shift+F12** | Go to definition, find references |
| **Alt+F5** | Debug |

The bar at the bottom shows what works where you are. [All keys](https://github.com/Popplywop/kiln/blob/main/docs/keys.md)

## What it does

| | |
|---|---|
| [**Write**](https://github.com/Popplywop/kiln/blob/main/docs/editing.md) | Autocomplete that follows aliases, CTEs, temp tables and linked servers. Snippets, formatting, go to definition, find references also in dynamic SQL |
| [**Run**](https://github.com/Popplywop/kiln/blob/main/docs/results.md) | Results stream in while you keep working. Sort, filter, view, copy and export them |
| [**Debug**](https://github.com/Popplywop/kiln/blob/main/docs/debugger.md) | Breakpoints, stepping into procedures, locals, watches, call stack |
| [**Explore**](https://github.com/Popplywop/kiln/blob/main/docs/explorer.md) | Tables, views, procedures, functions, triggers, linked servers |
| [**Tune**](https://github.com/Popplywop/kiln/blob/main/docs/performance.md) | Estimated and actual plans, IO and time statistics, who is blocking whom |
| [**Stay safe**](https://github.com/Popplywop/kiln/blob/main/docs/connections.md#staying-safe) | Red borders on production, a question before `DELETE` with no `WHERE`, open transactions in plain sight |
| [**Use Vim keys**](https://github.com/Popplywop/kiln/blob/main/docs/vim.md) | Optional, with text objects, counts and `.` |

Kiln is young and moving fast. If something breaks, [open an issue](https://github.com/Popplywop/kiln/issues) with your `kiln --version`.

**Not there yet:** SQL Agent jobs, CSV import, synonyms and user types in the explorer.

## Building

Needs the .NET 10 SDK.

```bash
git clone https://github.com/Popplywop/kiln
cd kiln
dotnet run --project src/Kiln
```

[AGENTS.md](https://github.com/Popplywop/kiln/blob/main/AGENTS.md) covers native builds, tests and working on ConsoleForge alongside.

## Built with ConsoleForge

Kiln is made with [ConsoleForge](https://github.com/Popplywop/ConsoleForge), an Elm-style terminal UI framework for .NET.

## How this was built

All of Kiln's code was written by Claude under my direction. I decide the features, the design and what ships, and I understand how it works.

Every pull request is tested against a real SQL Server. The Linux and Windows programs are then compiled and checked against a live server.

## License

MIT
