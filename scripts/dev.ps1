[CmdletBinding()]
param()
. (Join-Path $PSScriptRoot '_common.ps1')

# Ask any instance from this checkout to exit normally before rebuilding; never force-kill.
Stop-WorkspaceApps
& (Join-Path $PSScriptRoot 'build.ps1') -Configuration Debug
& (Join-Path $PSScriptRoot 'desktop.ps1') start -Configuration Debug
exit $LASTEXITCODE
