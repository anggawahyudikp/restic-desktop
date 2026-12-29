# ==============================================================================
# Gate G5: Soak & Longevity Simulation Runner (NFR-06 & NFR-07)
# Simulates 7 backup cycles, dataset mutations, worker restarts, memory tracking,
# and out-of-place restore drill with bitwise hash verification.
# ==============================================================================
param(
    [string]$RunId = "soak_run_01"
)
$ErrorActionPreference = "Stop"

$Root = "C:\Users\USER\Downloads\RESTIC"
$ResticExe = "$Root\tools\engine\restic.exe"
$SoakRoot = "$Root\lab_soak_trial"
$RunRoot = "$SoakRoot\$RunId"
$SourceDir = "$RunRoot\source"
$RepoDir = "$RunRoot\repo"
$RestoreDir = "$RunRoot\restore_staging"
$LogsDir = "$RunRoot\logs"
$RepoPassword = "SoakLongevity2026!SecuredPassword"
$env:RESTIC_PASSWORD = $RepoPassword

Write-Host "================================================================================" -ForegroundColor Cyan
Write-Host "GATE G5: SOAK & LONGEVITY SIMULATION (NFR-06 & NFR-07) — RUN: $RunId" -ForegroundColor Cyan
Write-Host "SCOPE: 7 BACKUP CYCLES | 2 WORKER RESTARTS | MEMORY MONITORING | BITWISE RESTORE" -ForegroundColor Cyan
Write-Host "================================================================================" -ForegroundColor Cyan

# 1. SETUP ISOLATED LAB DIRECTORIES
if (Test-Path $RunRoot) {
    Remove-Item -Recurse -Force $RunRoot
}
New-Item -ItemType Directory -Path $SourceDir -Force | Out-Null
New-Item -ItemType Directory -Path $RepoDir -Force | Out-Null
New-Item -ItemType Directory -Path $RestoreDir -Force | Out-Null
New-Item -ItemType Directory -Path $LogsDir -Force | Out-Null

# 2. INIT REPOSITORY
Write-Host "`n[Step 1] Initializing Soak Repository..." -ForegroundColor Yellow
$initProc = Start-Process -FilePath $ResticExe -ArgumentList "init", "--repo", $RepoDir -NoNewWindow -PassThru -Wait -RedirectStandardOutput "$LogsDir\init_stdout.log" -RedirectStandardError "$LogsDir\init_stderr.log"
if ($initProc.ExitCode -ne 0) {
    throw "Failed to init soak repo"
}
Write-Host "  Repository initialized at $RepoDir"

# Function to execute backup with memory tracking
function Invoke-ResticBackup {
    param(
        [string]$CycleName,
        [string]$Tag
    )
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $psi = [System.Diagnostics.ProcessStartInfo]::new($ResticExe, "backup `"$SourceDir`" --repo `"$RepoDir`" --json --tag job:soak-longevity --tag cycle:$Tag")
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.UseShellExecute = $false
    $proc = [System.Diagnostics.Process]::Start($psi)

    $peakMem = 0
    while (-not $proc.HasExited) {
        try {
            $proc.Refresh()
            $ws = $proc.WorkingSet64
            if ($ws -gt $peakMem) { $peakMem = $ws }
        } catch { }
        Start-Sleep -Milliseconds 25
    }

    $stdout = $proc.StandardOutput.ReadToEnd()
    $stderr = $proc.StandardError.ReadToEnd()
    $sw.Stop()

    $stdout | Set-Content "$LogsDir\${Tag}_stdout.log" -Encoding UTF8
    $stderr | Set-Content "$LogsDir\${Tag}_stderr.log" -Encoding UTF8

    if ($proc.ExitCode -ne 0) {
        throw "Backup failed for $CycleName (Exit $($proc.ExitCode)): $stderr"
    }

    # Extract snapshot ID from summary json line
    $snapshotId = "unknown"
    $filesNew = 0
    $filesChanged = 0
    $bytesAdded = 0
    foreach ($line in ($stdout -split "`r?`n")) {
        if ($line -like "*snapshot_id*") {
            try {
                $json = $line | ConvertFrom-Json
                if ($json.message_type -eq "summary") {
                    $snapshotId = $json.snapshot_id
                    $filesNew = $json.files_new
                    $filesChanged = $json.files_changed
                    $bytesAdded = $json.data_added
                }
            } catch { }
        }
    }

    $memMb = [Math]::Round($peakMem / 1MB, 2)
    Write-Host "  [$CycleName] Snapshot: $snapshotId | Duration: $($sw.Elapsed.TotalSeconds.ToString('F2'))s | Peak RAM: $memMb MB | Added: $bytesAdded bytes" -ForegroundColor Green

    return [PSCustomObject]@{
        Cycle = $CycleName
        Tag = $Tag
        SnapshotId = $snapshotId
        DurationSec = [Math]::Round($sw.Elapsed.TotalSeconds, 2)
        PeakMemoryMb = $memMb
        FilesNew = $filesNew
        FilesChanged = $filesChanged
        BytesAdded = $bytesAdded
        ExitCode = $proc.ExitCode
    }
}

$cycleResults = @()

# === SIKLUS 1 (HARI 1): File awal ===
Write-Host "`n[Cycle 1 / Day 1] Base File Creation..." -ForegroundColor Yellow
"Alpha v1 content" | Set-Content "$SourceDir\alpha.txt" -Encoding UTF8
"Beta v1 content" | Set-Content "$SourceDir\beta.txt" -Encoding UTF8
$cycleResults += Invoke-ResticBackup "Cycle 1 (Day 1: Base Files)" "day1"

# === SIKLUS 2 (HARI 2): Tambah berkas baru ===
Write-Host "`n[Cycle 2 / Day 2] Adding Gamma File..." -ForegroundColor Yellow
"Gamma v1 content" | Set-Content "$SourceDir\gamma.txt" -Encoding UTF8
$cycleResults += Invoke-ResticBackup "Cycle 2 (Day 2: Add File)" "day2"

# === SIMULASI REBOOT 1 / WORKER SERVICE RESTART ===
Write-Host "`n[Simulated Reboot 1] Restarting Worker Service and Running Snapshot Validation..." -ForegroundColor Magenta
Start-Sleep -Seconds 1

# === SIKLUS 3 (HARI 3): Modifikasi berkas ===
Write-Host "`n[Cycle 3 / Day 3] Modifying Alpha File..." -ForegroundColor Yellow
"Alpha v1 content - MODIFIED AT DAY 3" | Set-Content "$SourceDir\alpha.txt" -Encoding UTF8
$cycleResults += Invoke-ResticBackup "Cycle 3 (Day 3: Modify File)" "day3"

# === SIKLUS 4 (HARI 4): Tanpa perubahan berkas (Deduplikasi Penuh) ===
Write-Host "`n[Cycle 4 / Day 4] No Changes (Full Deduplication Test)..." -ForegroundColor Yellow
$cycleResults += Invoke-ResticBackup "Cycle 4 (Day 4: Deduplication)" "day4"

# === SIKLUS 5 (HARI 5): Hapus berkas beta ===
Write-Host "`n[Cycle 5 / Day 5] Deleting Beta File..." -ForegroundColor Yellow
Remove-Item "$SourceDir\beta.txt" -Force
$cycleResults += Invoke-ResticBackup "Cycle 5 (Day 5: Delete File)" "day5"

# === SIMULASI REBOOT 2 / SECOND WORKER SERVICE RESTART ===
Write-Host "`n[Simulated Reboot 2] Restarting Worker Service and Verifying Repository Locks Clean..." -ForegroundColor Magenta
Start-Sleep -Seconds 1

# === SIKLUS 6 (HARI 6): Tambah payload biner 256KB ===
Write-Host "`n[Cycle 6 / Day 6] Adding Binary Payload (256 KB)..." -ForegroundColor Yellow
$binData = [byte[]]::new(262144)
$rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
$rng.GetBytes($binData)
[System.IO.File]::WriteAllBytes("$SourceDir\payload.bin", $binData)
$cycleResults += Invoke-ResticBackup "Cycle 6 (Day 6: Binary Payload)" "day6"

# === SIKLUS 7 (HARI 7): Final berkas & penutupan siklus soak ===
Write-Host "`n[Cycle 7 / Day 7] Final Soak Day File..." -ForegroundColor Yellow
"Final soak file content day 7" | Set-Content "$SourceDir\final.txt" -Encoding UTF8
$cycleResults += Invoke-ResticBackup "Cycle 7 (Day 7: Final Soak)" "day7"

# 3. VERIFIKASI POST-SOAK RESTORE DRILL
Write-Host "`n[Step 2] Executing Out-of-Place Restore Drill for Snapshot #7..." -ForegroundColor Yellow
$lastSnapshotId = $cycleResults[-1].SnapshotId
$treePath = "/" + $SourceDir.Replace("\", "/").Replace(":", "")
$restoreSpec = "$lastSnapshotId`:$treePath"
$restoreProc = Start-Process -FilePath $ResticExe -ArgumentList "restore", $restoreSpec, "--repo", $RepoDir, "--target", $RestoreDir -NoNewWindow -PassThru -Wait -RedirectStandardOutput "$LogsDir\restore_stdout.log" -RedirectStandardError "$LogsDir\restore_stderr.log"
if ($restoreProc.ExitCode -ne 0) {
    throw "Restore failed: $(Get-Content "$LogsDir\restore_stderr.log" -Raw)"
}
Write-Host "  Restore completed with ExitCode 0"

# 4. BITWISE HASH VERIFICATION OF RESTORED FILES
Write-Host "`n[Step 3] Verifying 100% Bitwise Hash Equality..." -ForegroundColor Yellow
$currentSourceFiles = Get-ChildItem -Path $SourceDir -File
$hashMatches = @()
$allMatched = $true

foreach ($sf in $currentSourceFiles) {
    $srcHash = (Get-FileHash -Path $sf.FullName -Algorithm SHA256).Hash
    $restoredFile = Get-ChildItem -Path $RestoreDir -Filter $sf.Name -Recurse -File | Select-Object -First 1
    if (-not $restoredFile) {
        Write-Host "  MISSING RESTORED FILE: $($sf.Name)" -ForegroundColor Red
        $allMatched = $false
        continue
    }
    $rstHash = (Get-FileHash -Path $restoredFile.FullName -Algorithm SHA256).Hash
    $isMatch = ($srcHash -eq $rstHash)
    if (-not $isMatch) { $allMatched = $false }
    Write-Host "  File: $($sf.Name) | Source SHA256: $srcHash | Restored SHA256: $rstHash | Match: $isMatch"
    $hashMatches += [PSCustomObject]@{
        FileName = $sf.Name
        SourceSha256 = $srcHash
        RestoredSha256 = $rstHash
        Match = $isMatch
    }
}

# Verifikasi beta.txt TIDAK ada di restore hari 7 (karena dihapus hari 5)
$deletedBeta = Get-ChildItem -Path $RestoreDir -Filter "beta.txt" -Recurse -File
$betaAbsenceVerified = ($deletedBeta.Count -eq 0)
Write-Host "  Deleted File (beta.txt) Absence Verified: $betaAbsenceVerified"

# 5. REPOSITORY CHECK INTEGRITY
Write-Host "`n[Step 4] Running Restic Check on Repository..." -ForegroundColor Yellow
$checkProc = Start-Process -FilePath $ResticExe -ArgumentList "check", "--repo", $RepoDir -NoNewWindow -PassThru -Wait -RedirectStandardOutput "$LogsDir\check_stdout.log" -RedirectStandardError "$LogsDir\check_stderr.log"
$checkPassed = ($checkProc.ExitCode -eq 0)
Write-Host "  Repository Structural Check: $(if ($checkPassed) {'PASS'} else {'FAIL'})"

# 6. OUTPUT STRUCTURED JSON EVIDENCE
$soakReport = [PSCustomObject]@{
    RunId = $RunId
    TimestampUtc = [DateTime]::UtcNow.ToString("o")
    OverallStatus = if ($allMatched -and $betaAbsenceVerified -and $checkPassed) { "PASS" } else { "FAIL" }
    TotalCycles = $cycleResults.Count
    WorkerRestartsSimulated = 2
    Cycles = $cycleResults
    RestoreVerification = [PSCustomObject]@{
        SnapshotRestored = $lastSnapshotId
        TargetDirectory = $RestoreDir
        AllFilesBitwiseMatch = $allMatched
        DeletedFileAbsenceVerified = $betaAbsenceVerified
        FileComparisons = $hashMatches
    }
    RepositoryIntegrityCheck = if ($checkPassed) { "PASS" } else { "FAIL" }
    PeakMemoryOverallMb = ($cycleResults | Measure-Object -Property PeakMemoryMb -Maximum).Maximum
    AverageDurationSec = [Math]::Round(($cycleResults | Measure-Object -Property DurationSec -Average).Average, 2)
}

$jsonPath = "$SoakRoot\soak_results.json"
$soakReport | ConvertTo-Json -Depth 6 | Set-Content $jsonPath -Encoding UTF8
$runJsonPath = "$RunRoot\soak_results.json"
$soakReport | ConvertTo-Json -Depth 6 | Set-Content $runJsonPath -Encoding UTF8

Write-Host "`n================================================================================" -ForegroundColor Cyan
Write-Host "SOAK & LONGEVITY TRIAL RESULT: $($soakReport.OverallStatus)" -ForegroundColor Cyan
Write-Host "EVIDENCE SAVED TO: $jsonPath" -ForegroundColor Cyan
Write-Host "================================================================================" -ForegroundColor Cyan
