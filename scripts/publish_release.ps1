param(
    [Parameter(Mandatory)]
    [string]$PublishDirectory
)

$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$dotnet = Join-Path $root "tools\dotnet\dotnet.exe"
$publishDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($PublishDirectory)
$pinnedRestic = Join-Path $root "tools\engine\restic.exe"
$engineDigest = 'B0DD1FD21EEA5D8FE1325F55F7118213C21F36DE8A261E04C0624A5AB9FD7830'

if ((Get-FileHash -LiteralPath $pinnedRestic -Algorithm SHA256).Hash -ne $engineDigest) {
    throw "Checksum biner Restic tidak cocok dengan versi pinned."
}

if (Test-Path -LiteralPath $publishDir) {
    throw "Pilih direktori publikasi baru: $publishDir"
}

Write-Output "=== 1. Menyiapkan Direktori Publikasi ==="

$uiPub = Join-Path $publishDir "ui"
$workerPub = Join-Path $publishDir "worker"
$enginePub = Join-Path $publishDir "engine"

New-Item -ItemType Directory -Path $uiPub -Force | Out-Null
New-Item -ItemType Directory -Path $workerPub -Force | Out-Null
New-Item -ItemType Directory -Path $enginePub -Force | Out-Null

Write-Output "=== 2. Mempublikasikan ResticDesktop.UI (Self-Contained x64) ==="
& $dotnet publish (Join-Path $root "src\ResticDesktop.UI\ResticDesktop.UI.csproj") -c Release -r win-x64 --self-contained true -o $uiPub
if ($LASTEXITCODE -ne 0) { throw "Publikasi UI gagal (exit $LASTEXITCODE)." }

Write-Output "=== 3. Mempublikasikan ResticDesktop.Worker (Self-Contained x64) ==="
& $dotnet publish (Join-Path $root "src\ResticDesktop.Worker\ResticDesktop.Worker.csproj") -c Release -r win-x64 --self-contained true -o $workerPub
if ($LASTEXITCODE -ne 0) { throw "Publikasi worker gagal (exit $LASTEXITCODE)." }

Write-Output "=== 4. Menyalin Biner Pinned Restic ==="
Copy-Item -LiteralPath $pinnedRestic -Destination (Join-Path $enginePub "restic.exe")

Write-Output "=== 5. Menghitung Manifest Checksum SHA256 ==="
$manifestFile = Join-Path $publishDir "manifest_sha256.txt"
$files = Get-ChildItem -LiteralPath $publishDir -Recurse -File | Sort-Object FullName
$lines = foreach ($f in $files) {
    $hash = (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $rel = $f.FullName.Substring($publishDir.Length + 1)
    "$hash *$rel"
}
$lines | Set-Content $manifestFile -Encoding UTF8

Write-Output "Publikasi selesai sukses! Folder: $publishDir"
Write-Output "Total files: $($files.Count)"
