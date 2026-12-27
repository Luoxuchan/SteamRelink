[CmdletBinding()]
param(
    # Explicit build number (e.g. 1004). Default 0 = current BuildInfo number + 1. Use -SkipVersionBump to rebuild as-is.
    [int]$BuildNumber = 0,
    [switch]$SkipVersionBump,
    # Optional ~0.4 MB framework-dependent single file (requires Microsoft.WindowsDesktop.App 10.x installed on target PC).
    # Default self-contained single file remains self-contained with all runtime dependencies packed.
    [switch]$FrameworkDependent,
    [string]$OutputDir = ''
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$proj = Join-Path $root 'standalone\SteamRelink.csproj'
$csprojPath = $proj
$buildInfoPath = Join-Path $root 'standalone\BuildInfo.cs'

$biText = Get-Content -LiteralPath $buildInfoPath -Raw -Encoding UTF8
if ($biText -notmatch 'BuildNumber\s*=\s*"(\d+)"') { throw "Cannot read BuildNumber from $buildInfoPath" }
$currentBuild = [int]$Matches[1]
if ($SkipVersionBump) { $newBuild = $currentBuild }
elseif ($BuildNumber -gt 0) { $newBuild = $BuildNumber }
else { $newBuild = $currentBuild + 1 }

$biNew = [regex]::Replace($biText, 'BuildNumber\s*=\s*"\d+"', ('BuildNumber = "' + $newBuild + '"'))
[IO.File]::WriteAllText($buildInfoPath, $biNew, [Text.UTF8Encoding]::new($false))

$projText = [IO.File]::ReadAllText($csprojPath)
$projText = [regex]::Replace($projText, '<Version>1\.0\.\d+</Version>', "<Version>1.0.$newBuild</Version>")
$projText = [regex]::Replace($projText, '<FileVersion>1\.0\.\d+\.0</FileVersion>', "<FileVersion>1.0.$newBuild.0</FileVersion>")
$projText = [regex]::Replace($projText, '<AssemblyVersion>1\.0\.\d+\.0</AssemblyVersion>', "<AssemblyVersion>1.0.$newBuild.0</AssemblyVersion>")
$projText = [regex]::Replace($projText, '<InformationalVersion>1\.0\.\d+</InformationalVersion>', "<InformationalVersion>1.0.$newBuild</InformationalVersion>")
[IO.File]::WriteAllText($csprojPath, $projText, [Text.UTF8Encoding]::new($false))

$outDir = if ($OutputDir -ne '') {
    if ([IO.Path]::IsPathRooted($OutputDir)) { $OutputDir } else { Join-Path $root $OutputDir }
} elseif ($FrameworkDependent) {
    Join-Path $root 'dist-framework-dependent'
} else {
    Join-Path $root 'dist'
}

# Clean obj/bin so incremental bundle/deps caches never reuse stale file lists.
$binDir = Join-Path $root 'standalone\bin'
$objDir = Join-Path $root 'standalone\obj'
Remove-Item -LiteralPath $binDir, $objDir -Recurse -Force -ErrorAction SilentlyContinue
if (Test-Path -LiteralPath $outDir) { Remove-Item -LiteralPath $outDir -Recurse -Force }
New-Item -ItemType Directory -Path $outDir -Force | Out-Null

$pubArgs = @(
    $proj, '-c', 'Release', '-r', 'win-x64',
    '-p:PublishSingleFile=true', '-p:DebugType=None', '-p:DebugSymbols=false',
    '-o', $outDir
)
if ($FrameworkDependent) {
    $pubArgs += @('-p:SelfContained=false', '-p:EnableCompressionInSingleFile=false')
}
else {
    $pubArgs += @('-p:SelfContained=true', '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:EnableCompressionInSingleFile=true')
}

Write-Host "Publishing build $newBuild (FrameworkDependent=$FrameworkDependent)..."
& dotnet publish @pubArgs
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

$exe = Join-Path $outDir 'SteamRelink.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw "Expected output missing: $exe" }

if (-not $FrameworkDependent) {
    & (Join-Path $root 'tools\Optimize-SingleFile.ps1') -InputPath $exe
    if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) { throw "Optimize-SingleFile failed" }
}

$bytes = (Get-Item -LiteralPath $exe).Length
$fi = (Get-Item -LiteralPath $exe).VersionInfo.FileVersion
Write-Host ("Done: {0}`n  BuildNumber={1}  FileVersion={2}  Size={3:N0} bytes ({4:N2} MiB)" -f $exe, $newBuild, $fi, $bytes, ($bytes / 1MB))
