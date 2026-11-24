[CmdletBinding()]
param(
    [Parameter(Position = 0)][ValidateSet('start', 'stop', 'restart', 'status')][string]$Command = 'status',
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Debug',
    [ValidateRange(1, 300)][int]$StopTimeoutSeconds = 30
)
. (Join-Path $PSScriptRoot '_common.ps1')

function Start-App {
    $process = Get-ManagedProcess
    if ($process) { Write-Info 'Already running.'; Show-Status; return }
    $exe = Get-ExePath $Configuration
    if (-not $exe) {
        Write-Info "No $Configuration build found; building first."
        & (Join-Path $PSScriptRoot 'build.ps1') -Configuration $Configuration
        $exe = Get-ExePath $Configuration
        if (-not $exe) { throw 'Build produced no exe' }
    }
    $started = Start-Process -FilePath $exe -WorkingDirectory (Split-Path -Parent $exe) -PassThru
    Start-Sleep -Milliseconds 1200
    if ($started.HasExited) {
        throw "The app exited immediately (code $($started.ExitCode))."
    }
    Save-RunRecord $started $exe $Configuration
    Write-Ok "Started $AppName (pid $($started.Id), $Configuration)."
}

function Stop-App {
    $process = Get-ManagedProcess
    if (-not $process) {
        Write-Info 'Not running.'
        Remove-Item -LiteralPath $RunRecord -Force -ErrorAction SilentlyContinue
        return
    }
    $deadline = (Get-Date).AddSeconds($StopTimeoutSeconds)
    $ticks = $process.StartTime.ToUniversalTime().Ticks.ToString([Globalization.CultureInfo]::InvariantCulture)
    $name = "$AppName.Exit.$($process.Id).$ticks"
    $client = New-Object IO.Pipes.NamedPipeClientStream -ArgumentList @('.', $name, [IO.Pipes.PipeDirection]::InOut, [IO.Pipes.PipeOptions]::Asynchronous)
    $rejected = $false
    $connected = $false
    try {
        $client.Connect([Math]::Min(3500, $StopTimeoutSeconds * 1000))
        $connected = $true
        $client.WriteByte(1)
        $reply = New-Object byte[] 1
        $read = $client.ReadAsync($reply, 0, 1)
        $budget = [Math]::Max(0, [int]($deadline - (Get-Date)).TotalMilliseconds)
        $rejected = $read.Wait([Math]::Min(3500, $budget)) -and $read.Result -eq 1 -and $reply[0] -eq 0
    } catch {
        if (-not $connected -and -not $process.HasExited) {
            throw 'Could not reach the managed app. Use File > Exit or the tray Exit command, then try again.'
        }
        # An app that exits quickly may close the pipe before the reply arrives.
    } finally { $client.Dispose() }
    if ($rejected) { throw 'The app is busy or has a dialog open. Finish that operation and try again.' }
    Write-Info "Asked the managed app to exit; waiting (never force-killed)."
    do {
        $process.Refresh()
        if ($process.HasExited) {
            Remove-Item -LiteralPath $RunRecord -Force -ErrorAction SilentlyContinue
            Write-Ok 'Stopped.'
            return
        }
        Start-Sleep -Milliseconds 150
    } while ((Get-Date) -lt $deadline)
    Write-Host "[fail] $AppName is still running after ${StopTimeoutSeconds}s. This script never force-kills." -ForegroundColor Red
    Write-Host '       Use File > Exit or the tray Exit command, then run stop again.' -ForegroundColor Red
    exit 1
}

function Show-Status {
    $process = Get-ManagedProcess
    if ($process) {
        $saved = Get-Content -LiteralPath $RunRecord -Raw | ConvertFrom-Json
        Write-Ok "Running: pid $($process.Id), $($saved.configuration), since $($saved.startedAt)"
        Write-Info "Exe: $($saved.path)"
    } else {
        Write-Info 'Not running.'
    }
}

switch ($Command) {
    'start'   { Start-App }
    'stop'    { Stop-App }
    'restart' { Stop-App; Start-App }
    'status'  { Show-Status }
}
