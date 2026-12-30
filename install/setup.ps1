# Sets up enkidu with its web app on this Windows computer, in one go. Run it as:
#
#   irm https://github.com/Harsh-Moriya/enkidu/releases/latest/download/setup.ps1 | iex
#
# It runs install.ps1 from the same release, has the service start when you log in, serves the web app to this computer
# alone and makes the code that adds a browser. The rest, such as the key of a model provider, is set up in the app. It
# needs no administrator rights. It can be run again: that updates enkidu and makes a new code.
#
#   $env:ENKIDU_VERSION = 'v0.1.0'         set up that release, not the latest
#   $env:ENKIDU_INSTALL_DIR = 'C:\tools'   install there, not in %LOCALAPPDATA%\Programs\enkidu
#   $env:ENKIDU_RELEASE_URL = '<address>'  download from there, not from GitHub (for tests)
#
# All of it is one & { } block, which PowerShell reads whole before it runs any of it, so a download that stops early is
# a syntax error and does nothing. It never calls exit, which would close the window it was started in. A failure is
# said on the error stream and leaves 1 in $LASTEXITCODE.

& {
    $ErrorActionPreference = 'Stop'
    $ProgressPreference = 'SilentlyContinue'
    $global:LASTEXITCODE = 0
    # This is about the enkidu on this computer. The script runs in the person's own session, so what it takes away is put
    # back at the end.
    $savedRemote = $env:ENKIDU_REMOTE
    Remove-Item Env:ENKIDU_REMOTE -ErrorAction SilentlyContinue

    # Runs the installed program and gives what it said, which is shown only when it fails.
    function Invoke-Enkidu([string[]] $Arguments, [string] $Failure) {
        # What a program writes to its error stream is not an error of this script, which Windows PowerShell would make it.
        $ErrorActionPreference = 'Continue'
        $said = @(& $program @Arguments 2>&1 | ForEach-Object { "$_" })
        if ($LASTEXITCODE -ne 0) {
            foreach ($line in $said) { [Console]::Error.WriteLine($line) }
            throw $Failure
        }
        $said
    }

    try {
        if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) {
            throw 'this script is for Windows. On a Linux server, use setup.sh from the same place.'
        }
        # Windows PowerShell 5.1 starts with TLS 1.0, which GitHub refuses.
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

        $repository = 'Harsh-Moriya/enkidu'
        if ($env:ENKIDU_RELEASE_URL) {
            $base = $env:ENKIDU_RELEASE_URL.TrimEnd('/')
        }
        elseif ($env:ENKIDU_VERSION) {
            $base = "https://github.com/$repository/releases/download/$($env:ENKIDU_VERSION)"
        }
        else {
            $base = "https://github.com/$repository/releases/latest/download"
        }

        try {
            $installer = Invoke-RestMethod -Uri "$base/install.ps1" -UseBasicParsing
        }
        catch {
            throw "could not download $base/install.ps1. Nothing was changed. ($($_.Exception.Message))"
        }
        # Its last line names a next step that is taken here, or in the app.
        Invoke-Expression $installer 6>&1 | ForEach-Object { if ("$_" -notlike 'Next: *') { Write-Host $_ } }
        if ($LASTEXITCODE -ne 0) { throw 'enkidu was not installed.' }

        $dir = if ($env:ENKIDU_INSTALL_DIR) { $env:ENKIDU_INSTALL_DIR } else { Join-Path $env:LOCALAPPDATA 'Programs\enkidu' }
        $program = Join-Path $dir 'enkidu.exe'

        Invoke-Enkidu @('startup', 'on') 'the service was not set to start at login.' | Out-Null
        # An address that is set already is kept: the devices added for it could not sign in at another.
        $status = Invoke-Enkidu @('web', 'status') 'the web app was not turned on.'
        if (($status -join ' ') -notmatch 'is served at') {
            Invoke-Enkidu @('web', 'on', 'localhost') 'the web app was not turned on.' | Out-Null
        }
        Write-Host ''
        foreach ($line in Invoke-Enkidu @('web', 'pair') 'no pairing code was made.') { Write-Host $line }

        Write-Host ''
        Write-Host 'Then, in the app, under More: store your provider key in Models and providers.'
        Write-Host 'Run this command again to update enkidu, or for a new code.'
    }
    catch {
        [Console]::Error.WriteLine("enkidu setup: $($_.Exception.Message)")
        $global:LASTEXITCODE = 1
    }
    finally {
        if ($null -ne $savedRemote) { $env:ENKIDU_REMOTE = $savedRemote }
    }
}
