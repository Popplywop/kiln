# Installs, updates or removes Kiln, a terminal IDE for SQL Server. For one user: no administrator rights.
#
#   irm https://raw.githubusercontent.com/Popplywop/kiln/main/install.ps1 | iex
#
# A script run that way takes no parameters, so its options are environment variables, set before running it:
#
#   $env:KILN_VERSION = '0.1.0'          version to install (default: the latest release)
#   $env:KILN_INSTALL_DIR = 'D:\Kiln'    where it goes (default: %LOCALAPPDATA%\Programs\Kiln)
#   $env:KILN_UNINSTALL = '1'            remove Kiln instead; settings and saved connections stay
#   $env:KILN_DOWNLOAD_URL = 'https://'  directory to download the release files from, for a mirror or a test
#
# Works in Windows PowerShell 5.1 and PowerShell 7. ASCII only: 5.1 reads anything else as the wrong encoding.

# In a scope of its own, so nothing set here stays in the session it is run from; and it throws instead of calling exit, which
# would close the user's window.
& {
    $ErrorActionPreference = 'Stop'
    # 5.1 draws a progress bar that makes downloads many times slower, and may not offer TLS 1.2 by itself.
    $ProgressPreference = 'SilentlyContinue'
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

    $dir = if ($env:KILN_INSTALL_DIR) { $env:KILN_INSTALL_DIR } else { Join-Path $env:LOCALAPPDATA 'Programs\Kiln' }
    $dir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($dir).TrimEnd('\')
    $files = 'kiln.exe', 'Microsoft.Data.SqlClient.SNI.dll', 'LICENSE', 'THIRD-PARTY-NOTICES.md'

    # The user's PATH as it is stored: read through .NET it comes with %VARIABLES% expanded, and writing that back would lose them.
    function Get-UserPath { (Get-Item 'HKCU:\Environment').GetValue('Path', '', 'DoNotExpandEnvironmentNames') }
    function Set-UserPath($value) {
        Set-ItemProperty 'HKCU:\Environment' -Name Path -Value $value -Type ExpandString
        # Setting any variable through .NET tells running programs that the environment changed; this one is never there.
        [Environment]::SetEnvironmentVariable('KILN_INSTALL_NOTIFY', $null, 'User')
    }
    function Test-IsDir($entry) { [Environment]::ExpandEnvironmentVariables($entry).Trim('"', ' ').TrimEnd('\') -eq $dir }

    if ($env:KILN_UNINSTALL) {
        if (-not (Test-Path "$dir\kiln.exe")) { throw "There is no Kiln in $dir." }
        try {
            # What kiln --update leaves until the next start. First: one that is still running stops the uninstall while kiln.exe
            # is there, so that it can be run again.
            Remove-Item "$dir\*.kiln-old" -Force
            $files | ForEach-Object { "$dir\$_" } | Where-Object { Test-Path $_ } | Remove-Item -Force
        }
        catch { throw "Could not remove Kiln: close it and run this again. ($($_.Exception.Message))" }
        # Only its own files: the directory goes when nothing else is in it.
        if (-not (Get-ChildItem $dir -Force)) { Remove-Item $dir }
        $path = Get-UserPath
        $kept = @($path -split ';' | Where-Object { $_ -and -not (Test-IsDir $_) }) -join ';'
        if ($kept -ne $path.TrimEnd(';')) { Set-UserPath $kept }
        Write-Host "Removed Kiln from $dir. Settings and saved connections are still in $HOME\.config\kiln."
        return
    }

    if (-not [Environment]::Is64BitOperatingSystem) { throw 'Kiln needs 64-bit Windows.' }

    $version = "$env:KILN_VERSION".TrimStart('v')
    $releases = 'https://github.com/Popplywop/kiln/releases'
    $url = if ($env:KILN_DOWNLOAD_URL) { $env:KILN_DOWNLOAD_URL } elseif ($version) { "$releases/download/v$version" } else { "$releases/latest/download" }

    $temp = Join-Path ([IO.Path]::GetTempPath()) ('kiln-install-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory $temp | Out-Null
    try {
        Write-Host "Downloading Kiln $(if ($version) { $version } else { '(latest release)' })"
        foreach ($file in 'kiln-win-x64.zip', 'SHA256SUMS') {
            try { Invoke-WebRequest "$url/$file" -OutFile "$temp\$file" -UseBasicParsing }
            catch { throw "Could not download $url/${file}: $($_.Exception.Message)" }
        }

        $expected = Get-Content "$temp\SHA256SUMS" | Where-Object { $_ -match '^([0-9a-fA-F]{64})\s+\*?kiln-win-x64\.zip$' } | ForEach-Object { $Matches[1] }
        if (-not $expected) { throw 'The release has no checksum for this file; nothing was installed.' }
        if ((Get-FileHash "$temp\kiln-win-x64.zip" -Algorithm SHA256).Hash -ne $expected) { throw 'The download does not match its checksum; nothing was installed.' }

        Expand-Archive "$temp\kiln-win-x64.zip" $temp
        New-Item -ItemType Directory $dir -Force | Out-Null
        # Windows does not let a running program's file be replaced. The program goes first, so then nothing has changed yet.
        try { $files | ForEach-Object { Copy-Item "$temp\kiln-win-x64\$_" $dir -Force } }
        catch { throw "Could not write to ${dir}: if Kiln is running, close it and run this again. ($($_.Exception.Message))" }
    }
    finally {
        Remove-Item $temp -Recurse -Force -ErrorAction SilentlyContinue
    }

    try { $installed = & "$dir\kiln.exe" --version } catch { $installed = $null }
    if (-not $installed) { throw "Kiln is in $dir, but Windows would not run it. An antivirus or a company policy may be blocking it, since it is not signed." }
    Write-Host "Installed $installed to $dir"

    $path = Get-UserPath
    if (-not ($path -split ';' | Where-Object { $_ -and (Test-IsDir $_) })) {
        Set-UserPath ((@($path.TrimEnd(';'), $dir) | Where-Object { $_ }) -join ';')
        Write-Host 'Added it to your PATH. Terminals that are already open, other than this one, need to be closed and opened again.'
    }
    if (-not ($env:Path -split ';' | Where-Object { $_ -and (Test-IsDir $_) })) { $env:Path = "$($env:Path.TrimEnd(';'));$dir" }
    Write-Host 'Start it with: kiln -S yourserver'
}
