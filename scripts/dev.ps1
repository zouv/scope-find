[CmdletBinding()]
param()
. (Join-Path $PSScriptRoot '_common.ps1')

# Close a run recorded by this workspace normally. Never take over manually opened windows.
if (Get-ManagedProcess) { & (Join-Path $PSScriptRoot 'desktop.ps1') stop }
Assert-WorkspaceAppStopped
& (Join-Path $PSScriptRoot 'build.ps1') -Configuration Debug
& (Join-Path $PSScriptRoot 'desktop.ps1') start -Configuration Debug
exit $LASTEXITCODE
