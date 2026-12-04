# Shared helpers for scripts/*.ps1 (dot-source this file). ASCII only; runs on Windows PowerShell 5.1 and PowerShell 7+.
$ErrorActionPreference = 'Stop'

$script:AppName = 'ScopeFind'
$script:EnvPrefix = 'SCOPE_FIND_'
$script:Root = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$script:RuntimeDir = Join-Path $Root '.runtime'
$script:RunRecord = Join-Path $RuntimeDir 'app.json'
$script:Sln = Join-Path $Root ($AppName + '.sln')
$script:DesktopProj = Join-Path $Root "src/$AppName.App/$AppName.App.csproj"
$script:TestsProj = Join-Path $Root "tests/$AppName.Tests/$AppName.Tests.csproj"

function Write-Step([string]$Text) { Write-Host "[step] $Text" -ForegroundColor Cyan }
function Write-Info([string]$Text) { Write-Host "[info] $Text" }
function Write-Ok([string]$Text) { Write-Host "[ ok ] $Text" -ForegroundColor Green }
function Write-Warn([string]$Text) { Write-Host "[warn] $Text" -ForegroundColor Yellow }

function Invoke-Tool([string]$File, [string[]]$Arguments, [string]$WorkingDirectory = $Root) {
    Push-Location $WorkingDirectory
    try {
        & $File @Arguments
        if ($LASTEXITCODE -ne 0) { throw "Command failed ($LASTEXITCODE): $File $($Arguments -join ' ')" }
    } finally { Pop-Location }
}

function Write-Utf8File([string]$Path, [string]$Text) {
    [IO.File]::WriteAllText($Path, $Text, (New-Object Text.UTF8Encoding($false)))
}

# Single version source: Directory.Build.props (read through MSBuild, so imports and overrides are honoured).
function Get-AppVersion {
    $value = & dotnet msbuild $DesktopProj -getProperty:Version -nologo
    if ($LASTEXITCODE -ne 0) { throw 'Cannot read Version from MSBuild' }
    $version = ($value -join '').Trim()
    if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "Invalid Version '$version' (expected major.minor.patch)" }
    return $version
}

# Newest built exe for a configuration (TFM folder is decided at init time, so glob it).
function Get-ExePath([string]$Configuration = 'Debug') {
    $bin = Join-Path $Root "src/$AppName.App/bin/$Configuration"
    if (-not (Test-Path -LiteralPath $bin)) { return $null }
    $found = Get-ChildItem -LiteralPath $bin -Filter "$AppName.exe" -Recurse -File |
        Where-Object { $_.FullName -notmatch '[\\/]publish[\\/]' } | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if ($found) { return $found.FullName }
    return $null
}

# ---- path safety: never operate outside the repo, never follow junctions / symlinks ----
function Assert-ManagedPath([string]$Path, [string]$Base = $Root) {
    $baseFull = [IO.Path]::GetFullPath($Base).TrimEnd('\', '/')
    $target = [IO.Path]::GetFullPath($Path).TrimEnd('\', '/')
    if (-not $target.StartsWith($baseFull + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Unsafe path: $target (must be inside $baseFull)"
    }
    $probe = $target
    while ($probe -and $probe.Length -gt $baseFull.Length) {
        if ((Test-Path -LiteralPath $probe) -and ((Get-Item -LiteralPath $probe -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Path contains a reparse point (junction/symlink): $probe"
        }
        $probe = Split-Path -Parent $probe
    }
    return $target
}

function Remove-ManagedPath([string]$Path, [string]$Base = $Root) {
    $target = Assert-ManagedPath $Path $Base
    if (-not (Test-Path -LiteralPath $target)) { return }
    $nestedLink = Get-ChildItem -LiteralPath $target -Recurse -Force -ErrorAction Stop |
        Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint } | Select-Object -First 1
    if ($nestedLink) { throw "Path contains a nested reparse point (junction/symlink): $($nestedLink.FullName)" }
    for ($attempt = 1; $attempt -le 5; $attempt++) {
        try { Remove-Item -LiteralPath $target -Recurse -Force; return }
        catch {
            if ($attempt -eq 5) { throw "Cannot delete $target (is the app still running? use: sh manager.sh stop): $($_.Exception.Message)" }
            Start-Sleep -Seconds 1
        }
    }
}

# ---- desktop process state (.runtime/app.json: pid + exe path + start time, so a reused pid is not mistaken for us) ----
function Get-ManagedProcess {
    if (-not (Test-Path -LiteralPath $RunRecord)) { return $null }
    try { $saved = Get-Content -LiteralPath $RunRecord -Raw | ConvertFrom-Json } catch { return $null }
    $process = Get-Process -Id $saved.pid -ErrorAction SilentlyContinue
    if (-not $process) { return $null }
    try {
        $path = [string]$process.Path
        [void](Assert-ManagedPath $path)
        if ([string]::Equals($path, [string]$saved.path, [StringComparison]::OrdinalIgnoreCase) -and
            [IO.Path]::GetFileName($path) -eq "$AppName.exe" -and
            $process.StartTime.ToUniversalTime().Ticks.ToString() -eq [string]$saved.started) { return $process }
    } catch { }
    return $null
}

function Save-RunRecord($Process, [string]$Exe, [string]$Configuration) {
    New-Item -ItemType Directory -Path $RuntimeDir -Force | Out-Null
    $record = [ordered]@{
        pid = $Process.Id; path = $Exe; configuration = $Configuration
        started = $Process.StartTime.ToUniversalTime().Ticks.ToString()
        startedAt = (Get-Date).ToString('o')
    }
    Write-Utf8File $RunRecord ($record | ConvertTo-Json)
}

# Never close a manually started or unrelated instance. Check only files below this checkout.
function Get-RunningAppProcesses {
    $workspace = $Root.TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
    return @(Get-Process -Name $AppName -ErrorAction SilentlyContinue | Where-Object {
        $path = $null
        try { $path = [string]$_.Path } catch { }
        $path -and $path.StartsWith($workspace, [StringComparison]::OrdinalIgnoreCase)
    })
}

# Ask one workspace instance to exit through the same named pipe that stop.bat uses.
# Returns Accepted, Rejected (busy/dialog), Unreachable, NoReply, or Exited. Never kills.
function Request-AppExit([System.Diagnostics.Process]$Process, [int]$TimeoutMilliseconds = 4000) {
    try { if ($Process.HasExited) { return 'Exited' } } catch { return 'Unreachable' }
    try { $ticks = $Process.StartTime.ToUniversalTime().Ticks.ToString([Globalization.CultureInfo]::InvariantCulture) }
    catch { return 'Unreachable' }
    $name = "$AppName.Exit.$($Process.Id).$ticks"
    $client = New-Object IO.Pipes.NamedPipeClientStream -ArgumentList @('.', $name, [IO.Pipes.PipeDirection]::InOut, [IO.Pipes.PipeOptions]::Asynchronous)
    try {
        $client.Connect($TimeoutMilliseconds)
        $client.WriteByte(1)
        $reply = New-Object byte[] 1
        $read = $client.ReadAsync($reply, 0, 1)
        if (-not $read.Wait($TimeoutMilliseconds) -or $read.Result -ne 1) { return 'NoReply' }
        if ($reply[0] -eq 1) { return 'Accepted' }
        return 'Rejected'
    } catch {
        return 'Unreachable'
    } finally { $client.Dispose() }
}

# dev.bat / package.bat must replace files that a running instance may lock. Ask every
# instance whose exe lives in this checkout to exit normally, then wait; never force-kill.
function Stop-WorkspaceApps([int]$TimeoutSeconds = 30) {
    $processes = @(Get-RunningAppProcesses)
    if ($processes.Count -eq 0) { return }
    Write-Step "Requesting $AppName instance(s) from this workspace to exit (never force-killed)"
    $refused = @()
    foreach ($process in $processes) {
        Write-Info ("PID {0}  {1}" -f $process.Id, $process.Path)
        $result = Request-AppExit $process
        if ($result -eq 'Rejected') {
            $refused += $process.Id
            Write-Warn "PID $($process.Id) is busy or has a dialog open; it refused to exit."
        }
        elseif ($result -eq 'Unreachable') { Write-Warn "PID $($process.Id) did not accept an exit request." }
        elseif ($result -eq 'NoReply') { Write-Warn "PID $($process.Id) did not reply; waiting for it to finish exiting." }
        $process.Dispose()
    }
    if ($refused.Count -gt 0) {
        Start-Sleep -Milliseconds 500
        $blocked = @(Get-RunningAppProcesses | Where-Object { $refused -contains $_.Id })
        if ($blocked.Count -gt 0) {
            $details = ($blocked | ForEach-Object { "PID $($_.Id)" }) -join ', '
            foreach ($process in $blocked) { $process.Dispose() }
            throw "$AppName refused to exit ($details): finish the open dialog or close the app manually, then retry. This script never force-kills."
        }
    }
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ($true) {
        $remaining = @(Get-RunningAppProcesses)
        if ($remaining.Count -eq 0) { break }
        if ((Get-Date) -ge $deadline) {
            $details = ($remaining | ForEach-Object { "PID $($_.Id) $($_.Path)" }) -join '; '
            foreach ($process in $remaining) { $process.Dispose() }
            throw "$AppName is still running ($details). Use File > Exit or the tray Exit command, then retry. This script never force-kills."
        }
        foreach ($process in $remaining) { $process.Dispose() }
        Start-Sleep -Milliseconds 200
    }
    Write-Ok "Running $AppName instance(s) closed."
}

function Get-GitSha {
    if (-not (Get-Command git -ErrorAction SilentlyContinue)) { return 'unknown (git not found)' }
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $head = & git -C $Root rev-parse --verify --quiet HEAD 2>$null
        if ($LASTEXITCODE -eq 0 -and $head) { return (($head -join '').Trim()) }
    } finally { $ErrorActionPreference = $previous }
    return 'unknown (no commit)'
}
