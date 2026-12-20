# Installs enkidu, or updates it when it is already installed. Run it as:
#
#   irm https://github.com/Harsh-Moriya/enkidu/releases/latest/download/install.ps1 | iex
#
#   $env:ENKIDU_VERSION = 'v0.1.0'         install that release, not the latest
#   $env:ENKIDU_INSTALL_DIR = 'C:\tools'   install there, not in %LOCALAPPDATA%\Programs\enkidu
#   $env:ENKIDU_RELEASE_URL = '<address>'  download from there, not from GitHub (for tests)
#
# All of it is one & { } block, which PowerShell reads whole before it runs any of it, so a download that stops early is
# a syntax error and does nothing. It never calls exit, which would close the window it was started in. A failure is
# said on the error stream and leaves 1 in $LASTEXITCODE.

& {
    $ErrorActionPreference = 'Stop'
    # The progress bar makes Invoke-WebRequest many times slower in Windows PowerShell 5.1.
    $ProgressPreference = 'SilentlyContinue'
    $global:LASTEXITCODE = 0
    # This is about the enkidu on this computer, and a server named here would also be what the service it starts is given.
    # The script runs in the person's own session, so what it takes away is put back at the end.
    $savedRemote = $env:ENKIDU_REMOTE
    $savedRemoteProgram = $env:ENKIDU_REMOTE_PROGRAM
    Remove-Item Env:ENKIDU_REMOTE, Env:ENKIDU_REMOTE_PROGRAM -ErrorAction SilentlyContinue

    # Runs a program with nothing to read, and gives its exit code and what it wrote.
    function Invoke-Program([string] $Path, [string[]] $Arguments) {
        function Quote([string] $Text) {
            if ($Text -eq '' -or $Text -match '[\s"]') { '"' + ($Text -replace '"', '\"') + '"' } else { $Text }
        }
        $info = New-Object System.Diagnostics.ProcessStartInfo
        $info.FileName = $Path
        $info.Arguments = ($Arguments | ForEach-Object { Quote $_ }) -join ' '
        $info.UseShellExecute = $false
        $info.CreateNoWindow = $true
        $info.RedirectStandardInput = $true
        $info.RedirectStandardOutput = $true
        $info.RedirectStandardError = $true
        $process = [System.Diagnostics.Process]::Start($info)
        $process.StandardInput.Close()
        $output = $process.StandardOutput.ReadToEndAsync()
        $errors = $process.StandardError.ReadToEndAsync()
        $process.WaitForExit()
        [pscustomobject]@{ ExitCode = $process.ExitCode; Output = ($output.Result + $errors.Result).Trim() }
    }

    function Get-Hash([string] $Path) {
        (Get-FileHash -Algorithm SHA256 -LiteralPath $Path).Hash.ToLowerInvariant()
    }

    # Puts a folder on the user's PATH, as the Environment page of System Properties would. The value is read and written as
    # it is stored, because [Environment]::SetEnvironmentVariable would store the %NAME% entries of the list expanded.
    function Add-ToUserPath([string] $Folder) {
        $key = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey('Environment')
        try {
            $user = [string] $key.GetValue('Path', '', [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
            $entries = @($user -split ';' | Where-Object { $_ })
            if ($entries -contains $Folder) { return $false }
            $key.SetValue('Path', (($entries + $Folder) -join ';'), [Microsoft.Win32.RegistryValueKind]::ExpandString)
        }
        finally {
            $key.Dispose()
        }
        # Deleting a value that is not there still tells running programs that the environment changed.
        [Environment]::SetEnvironmentVariable('ENKIDU_PATH_CHANGED', $null, 'User')
        return $true
    }

    function Save-Download([string] $Address, [string] $Path) {
        try {
            Invoke-WebRequest -Uri $Address -OutFile $Path -UseBasicParsing
        }
        catch {
            throw "could not download $Address. If this is a new release, it may not be published yet. ($($_.Exception.Message))"
        }
    }

    try {
        if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) {
            throw 'this script is for Windows. On Linux, use install.sh from the same place.'
        }
        if (-not [Environment]::Is64BitOperatingSystem) {
            throw 'there is no enkidu for 32-bit Windows.'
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

        $isDefault = -not $env:ENKIDU_INSTALL_DIR
        $dir = if ($isDefault) { Join-Path $env:LOCALAPPDATA 'Programs\enkidu' } else { $env:ENKIDU_INSTALL_DIR }
        $target = Join-Path $dir 'enkidu.exe'
        New-Item -ItemType Directory -Force -Path $dir | Out-Null
        # What an earlier update moved aside, when a copy of it was still running, is removed now that it may have ended.
        Get-ChildItem -LiteralPath $dir -Filter 'enkidu.exe.old*' -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue

        # In the folder of the program, so that putting it in place is one move.
        $work = Join-Path $dir ('.install-' + [Guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $work | Out-Null
        try {
            $asset = 'enkidu-win-x64.exe'
            Save-Download "$base/SHA256SUMS" (Join-Path $work 'SHA256SUMS')
            $expected = $null
            foreach ($line in Get-Content -LiteralPath (Join-Path $work 'SHA256SUMS')) {
                $parts = $line -split '\s+', 2
                if ($parts.Count -eq 2 -and $parts[1].TrimStart('*').Trim() -eq $asset) { $expected = $parts[0].ToLowerInvariant() }
            }
            if (-not $expected) { throw "this release has no build for Windows." }

            $candidate = Join-Path $work 'enkidu.exe'
            Save-Download "$base/$asset" $candidate
            $actual = Get-Hash $candidate
            if ($actual -ne $expected) {
                throw 'the program that was downloaded does not match its checksum, so it was not installed. Nothing was changed.'
            }

            try {
                $check = Invoke-Program $candidate @('--version')
                if ($check.ExitCode -ne 0) { throw $check.Output }
            }
            catch {
                throw "the program that was downloaded does not run here, so it was not installed. Nothing was changed. It said: $($_.Exception.Message)"
            }
            $newVersion = $check.Output

            if (-not (Test-Path -LiteralPath $target)) {
                Move-Item -LiteralPath $candidate -Destination $target
                Write-Host "Installed $newVersion in $target."
                $onPath = ($env:Path -split ';') -contains $dir
                if ($isDefault) {
                    # Only the default folder is put on the PATH: a folder that was named is the person's own to arrange.
                    if (Add-ToUserPath $dir) { Write-Host "Added $dir to your PATH." }
                    if (-not $onPath) { $env:Path = "$env:Path;$dir" }
                }
                elseif (-not $onPath) {
                    Write-Host "$dir is not on your PATH, so type its whole path to run it, or add it."
                }
                Write-Host 'Next: enkidu providers add openrouter   (stores your key; it asks without showing it), then enkidu to chat.'
                return
            }

            if ((Get-Hash $target) -eq $actual) {
                Write-Host "enkidu is already up to date: $newVersion, in $target."
                return
            }

            $oldVersion = 'an old version'
            try { $oldVersion = (Invoke-Program $target @('--version')).Output } catch { }
            Write-Host "Updating $oldVersion to $newVersion."

            # What stop answers says whether the service ran, so that it runs again afterwards and a stopped one stays stopped.
            $running = $false
            try { $running = (Invoke-Program $target @('stop')).Output -match 'has stopped' } catch { }

            # A new version may change the database when it first starts, and an older program cannot read it back.
            $backups = Join-Path $env:USERPROFILE 'enkidu-backups'
            New-Item -ItemType Directory -Force -Path $backups | Out-Null
            try {
                $saved = Invoke-Program $target @('backup', '--output', $backups)
                if ($saved.ExitCode -ne 0) { throw $saved.Output }
                Write-Host $saved.Output
            }
            catch {
                Write-Host "No backup was made, which does not stop the update: $($_.Exception.Message)"
            }
            # The backup starts the service when none runs, and the file must not be in use when it is replaced.
            try { Invoke-Program $target @('stop') | Out-Null } catch { }

            # A program that is running cannot be overwritten or deleted, but it can be renamed.
            $aside = "$target.old" + [DateTime]::UtcNow.ToString('yyyyMMddHHmmssfff')
            Move-Item -LiteralPath $target -Destination $aside
            try {
                Move-Item -LiteralPath $candidate -Destination $target
            }
            catch {
                Move-Item -LiteralPath $aside -Destination $target
                throw "could not replace $target. The old program is still there."
            }
            # Still in use when a chat of the old one is open, and then removed by the next run.
            Remove-Item -LiteralPath $aside -Force -ErrorAction SilentlyContinue

            if ($running) {
                Write-Host 'Starting the service again.'
                # Started as the shell starts a program, which gives it none of this script's handles. Through Invoke-Program
                # the service would hold the pipe that this script writes to, and whatever reads it, such as a build log,
                # would wait for as long as the service lives.
                $started = Start-Process -FilePath $target -ArgumentList 'status' -WindowStyle Hidden -PassThru
                $started.WaitForExit()
                if ($started.ExitCode -ne 0) { Write-Host 'The service did not start. Run enkidu status to see why.' }
            }
            Write-Host "Updated enkidu to $newVersion."
        }
        finally {
            Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
    catch {
        [Console]::Error.WriteLine("enkidu install: $($_.Exception.Message)")
        $global:LASTEXITCODE = 1
    }
    finally {
        if ($null -ne $savedRemote) { $env:ENKIDU_REMOTE = $savedRemote }
        if ($null -ne $savedRemoteProgram) { $env:ENKIDU_REMOTE_PROGRAM = $savedRemoteProgram }
    }
}
