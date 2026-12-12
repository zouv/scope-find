[CmdletBinding()]
param()
. (Join-Path $PSScriptRoot '_common.ps1')
. (Join-Path $PSScriptRoot 'PackageTransaction.ps1')

# A running instance can lock the build output. Ask it to exit normally; never force-kill.
Stop-WorkspaceApps

$runtime = 'win-x64'
$version = Get-AppVersion
$dist = Assert-ManagedPath (Join-Path $Root 'dist')
$stageRoot = Assert-ManagedPath (Join-Path $RuntimeDir 'staging')
$staging = Join-Path $stageRoot ('package-' + [Guid]::NewGuid().ToString('N'))
$stageDev = Join-Path $staging 'dev'
$stageRelease = Join-Path $staging 'release'
$devFolder = "$AppName`_${version}`_${runtime}-unpack-debug"
$devSource = Join-Path $staging "source/$devFolder"
$devZip = Join-Path $stageDev "$devFolder.zip"
$releaseUnpack = Join-Path $stageRelease 'unpack'
$releaseZip = Join-Path $stageRelease "$AppName`_${version}`_${runtime}-unpack.zip"
$releaseSha = Join-Path $stageRelease 'SHA256SUMS.txt'

function Get-Sha256([string]$Path) {
    (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Find-Iscc {
    $candidates = @()
    if ($env:LOCALAPPDATA) { $candidates += (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe') }
    if (${env:ProgramFiles(x86)}) { $candidates += (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe') }
    if ($env:ProgramFiles) { $candidates += (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe') }
    $found = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if ($found) { return $found }
    $command = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($command) { return $command.Source }
    throw '找不到 Inno Setup 6 的 ISCC.exe。请先安装：winget install JRSoftware.InnoSetup'
}

function Write-BuildInfo([string]$Directory, [string]$Mode) {
    $sdk = (& dotnet --version 2>$null | Select-Object -First 1)
    $deployment = if ($Mode -eq 'Release') { 'self-contained' } else { 'framework-dependent' }
    $lines = @(
        "Product: $AppName"
        "Version: $version"
        "Runtime: $runtime"
        "Mode: $Mode"
        "Deployment: $deployment"
        "Built: $((Get-Date).ToUniversalTime().ToString('o'))"
        "Git: $(Get-GitSha)"
        ".NET SDK: $sdk"
    )
    Write-Utf8File (Join-Path $Directory 'build-info.txt') (($lines -join "`n") + "`n")
}

function Write-ReadmeText([string]$Directory, [string]$Mode) {
    $runtimeNote = if ($Mode -eq 'Release') { 'The .NET Desktop Runtime is included.' } else { 'Requires .NET 10 Desktop Runtime x64.' }
    $lines = @(
        "$AppName $version ($runtime)"
        "=================================="
        ""
        "$Mode portable build: double-click $AppName.exe."
        "For Windows x64. $runtimeNote"
        ""
        "Move or copy the WHOLE folder; do not move the exe by itself."
        "In Options, add only the folders you want searchable. No folders are added by default."
        "See USER-GUIDE.md for search syntax and usage."
    )
    Write-Utf8File (Join-Path $Directory 'README.txt') (($lines -join "`n") + "`n")
    $guide = Get-ChildItem -LiteralPath (Join-Path $Root 'docs') -File -Filter '02-*.md' | Select-Object -First 1
    if (-not $guide) { throw 'Missing user guide' }
    Copy-Item -LiteralPath $guide.FullName -Destination (Join-Path $Directory 'USER-GUIDE.md')
}

function New-Zip([string]$Source, [string]$ZipPath, [string]$Prefix) {
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    if (Test-Path -LiteralPath $ZipPath) { Remove-Item -LiteralPath $ZipPath -Force }
    $archive = [IO.Compression.ZipFile]::Open($ZipPath, [IO.Compression.ZipArchiveMode]::Create)
    try {
        $base = [IO.Path]::GetFullPath($Source).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
        foreach ($file in Get-ChildItem -LiteralPath $Source -Recurse -File) {
            $relative = $file.FullName.Substring($base.Length).Replace('\', '/')
            $entry = if ([string]::IsNullOrEmpty($Prefix)) { $relative } else { "$Prefix/$relative" }
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, $entry) | Out-Null
        }
    }
    finally { $archive.Dispose() }
}

function Write-Manifest([string]$Directory) {
    $manifestPath = Join-Path $Directory 'unpack-manifest.json'
    $base = [IO.Path]::GetFullPath($Directory).TrimEnd('\') + '\'
    $manifestFull = [IO.Path]::GetFullPath($manifestPath)
    $files = @(Get-ChildItem -LiteralPath $Directory -Recurse -File |
        Where-Object { -not [string]::Equals($_.FullName, $manifestFull, [StringComparison]::OrdinalIgnoreCase) } |
        Sort-Object FullName)
    $entries = @(foreach ($file in $files) {
        [ordered]@{
            path = $file.FullName.Substring($base.Length).Replace('\', '/')
            size = $file.Length
            sha256 = Get-Sha256 $file.FullName
        }
    })
    $manifest = [ordered]@{
        format = 1
        product = $AppName
        version = $version
        mode = 'Release'
        platform = $runtime
        createdAt = (Get-Date).ToUniversalTime().ToString('o')
        files = $entries
    }
    $json = $manifest | ConvertTo-Json -Depth 5
    Write-Utf8File $manifestPath ($json + "`n")
}

function Test-PackageContents([string]$Directory, [bool]$AllowSymbols) {
    foreach ($required in @("$AppName.exe", "$AppName.Core.dll", 'build-info.txt')) {
        if (-not (Test-Path -LiteralPath (Join-Path $Directory $required))) {
            throw "Package incomplete, missing: $required"
        }
    }
    $base = [IO.Path]::GetFullPath($Directory).TrimEnd('\') + '\'
    $forbidden = @(Get-ChildItem -LiteralPath $Directory -Recurse -Force -File |
        Where-Object { $_.FullName.Substring($base.Length).Replace('\', '/') -match '(^|/)(\.env|node_modules|\.git|\.runtime)(/|$)' })
    if ($forbidden.Count -gt 0) { throw "Disallowed package content: $($forbidden[0].Name)" }
    if (-not $AllowSymbols) {
        $symbols = @(Get-ChildItem -LiteralPath $Directory -Recurse -File -Filter '*.pdb')
        if ($symbols.Count -gt 0) { throw "Release package contains symbols: $($symbols[0].Name)" }
    }
}

$lock = $null
try {
    New-Item -ItemType Directory -Force -Path $stageRoot | Out-Null
    $lockPath = Join-Path $stageRoot 'package.lock'
    try { $lock = [IO.File]::Open($lockPath, 'OpenOrCreate', 'ReadWrite', 'None') }
    catch { throw "Another packaging run holds $lockPath. Wait for it to finish." }

    New-Item -ItemType Directory -Force -Path $devSource, $releaseUnpack, $stageDev | Out-Null

    Write-Step '[1/7] Debug publish'
    Invoke-Tool 'dotnet' @('publish', $DesktopProj, '-c', 'Debug', '-o', $devSource, '--nologo')
    Write-BuildInfo $devSource 'Debug'
    Write-ReadmeText $devSource 'Debug'
    Test-PackageContents $devSource $true

    Write-Step '[2/7] Release publish'
    Invoke-Tool 'dotnet' @('publish', $DesktopProj, '-c', 'Release', '-r', $runtime, '--self-contained', 'true', '-o', $releaseUnpack, '--nologo')
    Get-ChildItem -LiteralPath $releaseUnpack -Recurse -File -Filter '*.pdb' | Remove-Item -Force
    Write-BuildInfo $releaseUnpack 'Release'
    Write-ReadmeText $releaseUnpack 'Release'
    Test-PackageContents $releaseUnpack $false

    Write-Step '[3/7] Manifest'
    Write-Manifest $releaseUnpack

    Write-Step '[4/7] Zip'
    New-Zip $devSource $devZip $devFolder
    New-Zip $releaseUnpack $releaseZip ''
    Test-PackageZip $devSource $devZip $devFolder
    Test-PackageZip $releaseUnpack $releaseZip ''

    Write-Step '[5/7] Installer'
    $releaseSetup = Join-Path $stageRelease "$AppName`_${version}_${runtime}-setup.exe"
    $iscc = Find-Iscc
    & $iscc "/DMyVersion=$version" "/DSourceDir=$releaseUnpack" "/DOutputDir=$stageRelease" (Join-Path $Root 'installer\ScopeFind.iss') 2>&1 | Out-File -LiteralPath (Join-Path $staging 'installer.log') -Encoding utf8
    if ($LASTEXITCODE -ne 0) {
        Get-Content -LiteralPath (Join-Path $staging 'installer.log') -Tail 40
        throw "Inno Setup failed. Log: $(Join-Path $staging 'installer.log')"
    }
    if (-not (Test-Path -LiteralPath $releaseSetup)) { throw "Missing installer output: $releaseSetup" }
    $setupVersion = (Get-Item -LiteralPath $releaseSetup).VersionInfo.FileVersion
    if ([string]::IsNullOrEmpty($setupVersion) -or -not $setupVersion.StartsWith($version)) {
        throw "Installer version mismatch: $releaseSetup ($setupVersion != $version)"
    }

    Write-Step '[6/7] SHA256'
    @(
        "$(Get-Sha256 $releaseZip) *$(Split-Path -Leaf $releaseZip)"
        "$(Get-Sha256 $releaseSetup) *$(Split-Path -Leaf $releaseSetup)"
    ) | Set-Content -LiteralPath $releaseSha -Encoding ASCII

    Write-Step '[7/7] Publish'
    New-Item -ItemType Directory -Force -Path $dist | Out-Null
    Publish-PackageSet $Root $staging $dist
    Remove-ManagedPath $staging

    Write-Ok "Packaged $AppName $version"
    Write-Info "  dev     : $(Join-Path $dist ("dev/" + (Split-Path -Leaf $devZip)))"
    Write-Info "  unpack  : $(Join-Path $dist 'release/unpack')"
    Write-Info "  release : $(Join-Path $dist ("release/" + (Split-Path -Leaf $releaseZip)))"
    Write-Info "  setup   : $(Join-Path $dist ("release/" + (Split-Path -Leaf $releaseSetup)))"
    Write-Info "  sha256  : $(Join-Path $dist 'release/SHA256SUMS.txt')"
}
catch {
    Write-Host "[fail] Packaging failed; staging kept for inspection: $staging" -ForegroundColor Red
    throw
}
finally {
    if ($lock) { $lock.Dispose() }
}
