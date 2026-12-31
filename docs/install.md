# Install

Nothing else is needed: no .NET, no administrator rights. Later, [update](#update) with `kiln --update`.

**Windows** (PowerShell)

```powershell
irm https://raw.githubusercontent.com/Popplywop/kiln/main/install.ps1 | iex
```

**Linux** (x86_64)

```bash
curl -fsSL https://raw.githubusercontent.com/Popplywop/kiln/main/install.sh | sh
```

They download the latest [release](https://github.com/Popplywop/kiln/releases), check it against the published checksum, and install it for you alone.

| | Installed to |
|---|---|
| Windows | `%LOCALAPPDATA%\Programs\Kiln`, added to your PATH |
| Linux | `~/.local/bin` |

## Update

```bash
kiln --update          # to the latest release
kiln --update 0.3.2    # to a certain one, older ones too
```

It updates the program you run, in the folder it is in, and checks the download first. Kiln can be open meanwhile: windows that are open keep the old version until you close them. If Kiln was built from source or installed with `dotnet tool`, update it the same way instead.

Versions up to 0.3.2 don't have `--update`, also when you went back to one. Run the install command again instead, on Windows with Kiln closed.

## Options

| | Windows: run this first | Linux: instead of `sh` |
|---|---|---|
| A certain version | `$env:KILN_VERSION = '0.1.0'` | `sh -s -- --version 0.1.0` |
| Another folder | `$env:KILN_INSTALL_DIR = 'D:\Kiln'` | `sh -s -- --dir ~/bin` |
| Uninstall | `$env:KILN_UNINSTALL = '1'` | `sh -s -- --uninstall` |

Uninstalling keeps your settings and saved connections. On Windows, close Kiln first. The Windows variables last until you close the terminal.

## By hand

Download the archive from the releases, unpack it and run `kiln`.

- **Windows:** keep `Microsoft.Data.SqlClient.SNI.dll` next to `kiln.exe`. The program isn't signed, so SmartScreen may ask the first time: choose "More info", then "Run anyway".
- **Linux:** needs glibc 2.35 or newer (Ubuntu 22.04, Debian 12, Fedora 36), ICU and OpenSSL.

## Check that it works

```bash
kiln --check                 # the program
kiln --check -S myserver -E  # and the connection
```

It prints one line per part, and exits with 1 if anything fails.
