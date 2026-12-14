param(
    [string]$Version = ''
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$propsPath = Join-Path $repoRoot 'Directory.Build.props'

# Resolve single-source version from Directory.Build.props if -Version not supplied
if ([string]::IsNullOrWhiteSpace($Version)) {
    [xml]$propsXml = Get-Content -Path $propsPath
    $Version = $propsXml.Project.PropertyGroup.ZgMcpVersion
    if ([string]::IsNullOrWhiteSpace($Version)) {
        throw "Could not read <ZgMcpVersion> from $propsPath."
    }
}

# Ensure NuGet / .NET environment variables are set cleanly
if (-not $env:ProgramData) { $env:ProgramData = 'C:\ProgramData' }
if (-not $env:ProgramFiles) { $env:ProgramFiles = 'C:\Program Files' }
if (-not ${env:ProgramFiles(x86)}) { ${env:ProgramFiles(x86)} = 'C:\Program Files (x86)' }

$dotnet = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) { $dotnet = 'dotnet' }

$iscc = Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'
if (-not (Test-Path $iscc)) {
    $iscc = 'C:\Program Files (x86)\Inno Setup 6\ISCC.exe'
}
if (-not (Test-Path $iscc)) {
    throw "Inno Setup 6 compiler (ISCC.exe) not found in %LOCALAPPDATA%\Programs\Inno Setup 6 or Program Files (x86)."
}

Write-Host "Building ZG MCP v$Version for Revit 2022–2027 + stdio shim..." -ForegroundColor Cyan

$revitProj = Join-Path $repoRoot 'src\ZG.Mcp.Revit\ZG.Mcp.Revit.csproj'
foreach ($cfg in @('Release R22', 'Release R23', 'Release R24', 'Release R25', 'Release R26', 'Release R27')) {
    Write-Host "  -> $cfg" -ForegroundColor Gray
    & $dotnet build $revitProj -c $cfg "/p:ZgMcpVersion=$Version" -nologo
    if ($LASTEXITCODE -ne 0) { throw "Build failed for $cfg." }
}

$shimProj = Join-Path $repoRoot 'src\ZG.Mcp.Shim\ZG.Mcp.Shim.csproj'
Write-Host "  -> ZG.Mcp.Shim (Release)" -ForegroundColor Gray
& $dotnet build $shimProj -c Release "/p:ZgMcpVersion=$Version" -nologo
if ($LASTEXITCODE -ne 0) { throw "Build failed for ZG.Mcp.Shim." }

$issPath = Join-Path $repoRoot 'deploy\installer\ZG-MCP.iss'
Write-Host "Compiling installer with Inno Setup 6..." -ForegroundColor Cyan
& $iscc "/DAppVersion=$Version" $issPath
if ($LASTEXITCODE -ne 0) { throw "ISCC.exe failed with exit code $LASTEXITCODE." }

$outputExe = Join-Path $repoRoot "deploy\installer\output\ZG-MCP-Setup-$Version.exe"
if (-not (Test-Path $outputExe)) {
    throw "Expected installer output not found at $outputExe."
}

$info = Get-Item $outputExe
Write-Host ""
Write-Host "Installer built successfully:" -ForegroundColor Green
Write-Host "  $($info.FullName) ($([Math]::Round($info.Length / 1KB, 1)) KB)"
