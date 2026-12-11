# Builds Tools\DTXManiaNXUpdater\DTXManiaNXUpdater.cs into Runtime\DTXManiaNXUpdater.exe
# with the .NET Framework 4 compiler (C# 5, no external packages).
param(
    [string]$RepoRoot = ""
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($RepoRoot)) {
    $RepoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
}
$RepoRoot = [IO.Path]::GetFullPath($RepoRoot)
$src = Join-Path $RepoRoot "Tools\DTXManiaNXUpdater\DTXManiaNXUpdater.cs"
$outDir = Join-Path $RepoRoot "Runtime"
$out = Join-Path $outDir "DTXManiaNXUpdater.exe"

if (-not (Test-Path $src)) { throw "source not found: $src" }
if (-not (Test-Path $outDir)) { throw "runtime folder not found: $outDir" }

$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework\v4.0.30319\csc.exe" }
if (-not (Test-Path $csc)) { throw "csc.exe not found" }

if (Test-Path $out) { Remove-Item $out -Force }

& $csc /nologo /target:exe /platform:x64 /optimize+ /warn:4 `
    /out:$out $src `
    /r:System.dll /r:System.Core.dll /r:System.Web.Extensions.dll `
    /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll

if ($LASTEXITCODE -ne 0) { throw "csc failed with exit code $LASTEXITCODE" }
if (-not (Test-Path $out)) { throw "output missing: $out" }

$hash = (Get-FileHash $out -Algorithm SHA256).Hash
$len = (Get-Item $out).Length
Write-Host ("BUILT {0} ({1} bytes, sha256 {2})" -f $out, $len, $hash.ToLower())
