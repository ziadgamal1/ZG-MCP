param(
    [ValidateSet('2022', '2023', '2024', '2025', '2026', '2027')]
    [string]$Version = '2024',

    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',

    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$shortVer = 'R' + $Version.Substring(2)
$revitConfig = "$Configuration $shortVer"

# Ensure NuGet / .NET environment variables are defined cleanly
if (-not $env:ProgramData) { $env:ProgramData = 'C:\ProgramData' }
if (-not $env:ProgramFiles) { $env:ProgramFiles = 'C:\Program Files' }
if (-not ${env:ProgramFiles(x86)}) { ${env:ProgramFiles(x86)} = 'C:\Program Files (x86)' }

$dotnet = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) { $dotnet = 'dotnet' }

if (-not $SkipBuild) {
    Write-Host "Building ZG.Mcp.Revit ($revitConfig)..." -ForegroundColor Cyan
    & $dotnet build (Join-Path $repoRoot 'src\ZG.Mcp.Revit\ZG.Mcp.Revit.csproj') -c $revitConfig
    if ($LASTEXITCODE -ne 0) { throw "Revit add-in build failed." }

    Write-Host "Building ZG.Mcp.Shim ($Configuration)..." -ForegroundColor Cyan
    & $dotnet build (Join-Path $repoRoot 'src\ZG.Mcp.Shim\ZG.Mcp.Shim.csproj') -c $Configuration
    if ($LASTEXITCODE -ne 0) { throw "Shim build failed." }
}

$revitOutDir = Join-Path $repoRoot "src\ZG.Mcp.Revit\bin\$revitConfig"
$shimOutDir  = Join-Path $repoRoot "src\ZG.Mcp.Shim\bin\$Configuration\net8.0"

if (-not (Test-Path (Join-Path $revitOutDir 'ZG.Mcp.Revit.dll'))) {
    throw "ZG.Mcp.Revit.dll not found at $revitOutDir. Run without -SkipBuild."
}
if (-not (Test-Path (Join-Path $shimOutDir 'zg-mcp.exe'))) {
    throw "zg-mcp.exe not found at $shimOutDir. Run without -SkipBuild."
}

# 1. Copy add-in binaries + manifest to %APPDATA%\Autodesk\Revit\Addins\<ver>
$addinsRoot = Join-Path $env:APPDATA "Autodesk\Revit\Addins\$Version"
$addinBinDir = Join-Path $addinsRoot 'ZG.Mcp'
New-Item -ItemType Directory -Force -Path $addinBinDir | Out-Null

Get-ChildItem -Path $revitOutDir -File | Where-Object {
    $_.Extension -in @('.dll', '.pdb', '.json')
} | Copy-Item -Destination $addinBinDir -Force

$addinId = '7B4E9C21-6D3A-4F88-9C12-5A7E3B1F40D2'
$assemblyPath = Join-Path $addinBinDir 'ZG.Mcp.Revit.dll'
$manifestXml = @"
<?xml version="1.0" encoding="utf-8"?>
<RevitAddIns>
  <AddIn Type="Application">
    <Name>ZG MCP</Name>
    <Assembly>$assemblyPath</Assembly>
    <AddInId>$addinId</AddInId>
    <FullClassName>ZG.Mcp.Revit.ZgMcpApplication</FullClassName>
    <VendorId>ZGAM</VendorId>
    <VendorDescription>Ziad Gamal — ZG MCP (Open-Source Revit MCP Server)</VendorDescription>
  </AddIn>
</RevitAddIns>
"@

$manifestPath = Join-Path $addinsRoot 'ZG.Mcp.addin'
[System.IO.File]::WriteAllText($manifestPath, $manifestXml, (New-Object System.Text.UTF8Encoding($false)))

# 2. Copy stdio shim to %LOCALAPPDATA%\ZG-MCP\bin
$shimTargetDir = Join-Path $env:LOCALAPPDATA 'ZG-MCP\bin'
New-Item -ItemType Directory -Force -Path $shimTargetDir | Out-Null
Get-ChildItem -Path $shimOutDir -File | Copy-Item -Destination $shimTargetDir -Force

$installedShim = Join-Path $shimTargetDir 'zg-mcp.exe'

Write-Host ""
Write-Host "ZG MCP installed successfully for Revit $Version!" -ForegroundColor Green
Write-Host "  Add-in manifest : $manifestPath"
Write-Host "  Add-in binaries : $addinBinDir"
Write-Host "  Stdio shim      : $installedShim"
Write-Host ""
Write-Host "Next steps:" -ForegroundColor Yellow
Write-Host "  1. Start Revit $Version."
Write-Host "  2. Open Revit's 'Add-Ins' tab -> 'ZG MCP' panel -> click 'ZG MCP'."
Write-Host "  3. Click 'Start' in the ZG MCP window (or enable auto-start)."
Write-Host "  4. Point your MCP client at: $installedShim"
