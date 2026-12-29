using System.Security.Cryptography;
using ResticDesktop.Core.Enums;
using ResticDesktop.Core.Models;
using ResticDesktop.Core.Security;
using ResticDesktop.Engine;
using ResticDesktop.Storage;
using ResticDesktop.Worker.Services;
using Xunit;

namespace ResticDesktop.Tests;

public class LocalEndToEndTests : IDisposable
{
    private readonly string _testRoot;
    private readonly string _repoPath;
    private readonly string _sourcePath;
    private readonly string _mirrorRoot;
    private readonly string _logsRoot;
    private readonly string _reportsRoot;
    private readonly string _dbPath;
    private readonly string _pinnedResticExe = ResticEngineAdapter.ResolveBundledEnginePath() ?? throw new FileNotFoundException("Bundled restic.exe not found.");

    public LocalEndToEndTests()
    {
        _testRoot = Path.Combine(Path.GetTempPath(), "ResticDesktop_E2E_" + Guid.NewGuid().ToString("N"));
        _repoPath = Path.Combine(_testRoot, "repo");
        _sourcePath = Path.Combine(_testRoot, "source");
        _mirrorRoot = Path.Combine(_testRoot, "mirrors");
        _logsRoot = Path.Combine(_testRoot, "logs");
        _reportsRoot = Path.Combine(_testRoot, "reports");
        _dbPath = Path.Combine(_testRoot, "metadata.db");

        Directory.CreateDirectory(_testRoot);
        Directory.CreateDirectory(_sourcePath);
        Directory.CreateDirectory(_mirrorRoot);

        // Populate test files
        File.WriteAllText(Path.Combine(_sourcePath, "file1.txt"), "Data penting 1");
        File.WriteAllText(Path.Combine(_sourcePath, "file2.txt"), "Data penting 2");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_testRoot))
            {
                Directory.Delete(_testRoot, recursive: true);
            }
        }
        catch
        {
            // Ignore
        }
    }

    [Fact]
    public async Task E2E_Full_Pipeline_Backup_Mirror_Staging_And_Latest_Pointer()
    {
        using var store = new SqliteMetadataStore(_dbPath);
        await store.InitializeAsync();

        var vaultDir = Path.Combine(_testRoot, "vault");
        var vault = new DpapiCredentialVault(vaultDir);
        var credRef = vault.StoreSecret("RepoPasswordE2E_2026!");

        var repo = new RepositoryConfig(
            RepositoryId: "repo-e2e-01",
            Name: "Local E2E Repo",
            BackendKind: BackendKind.Local,
            EndpointSecureUri: _repoPath,
            CredentialRef: credRef,
            CapabilitiesJson: "{}",
            ObservedSizeBytes: null,
            ObservedAtUtc: null
        );
        await store.SaveRepositoryAsync(repo);

        var jobId = "job-e2e-01";
        var job = new JobConfig(
            JobId: jobId,
            DisplayName: "Data Dokumen LAB",
            RepositoryId: repo.RepositoryId,
            Enabled: true,
            TimeoutSeconds: 3600,
            CurrentScopeRevisionId: "rev-01"
        );

        var rev = new JobRevision(
            ScopeRevisionId: "rev-01",
            JobId: jobId,
            SourceRoots: new List<SourceRoot>
            {
                new SourceRoot("src-01", "local", _sourcePath, "DokumenUtama", null)
            },
            Excludes: new List<string> { "*.tmp" },
            Schedule: new ScheduleConfig("daily", "20:30:00", "Asia/Jakarta", "once"),
            Retention: new RetentionPolicy(Enabled: false, Kind: "keep_within", Duration: "30d", Ownership: "this_job"),
            Mirror: new MirrorConfig(Enabled: true, Required: true, RootPath: _mirrorRoot, Mode: "generation_staging"),
            AllowEmpty: false,
            EffectiveFromUtc: DateTime.UtcNow
        );
        await store.SaveJobAsync(job, rev);

        var redactor = new SecretRedactor();
        var adapter = new ResticEngineAdapter(_pinnedResticExe, "B0DD1FD21EEA5D8FE1325F55F7118213C21F36DE8A261E04C0624A5AB9FD7830", redactor);
        var initResult = await adapter.InitRepositoryAsync(_repoPath, "RepoPasswordE2E_2026!");
        Assert.Equal(OperationState.Success, initResult.TerminalState);

        var pathVal = new PathValidator();
        var auditWriter = new AuditLogWriter(_logsRoot, redactor);
        var mirrorMgr = new MirrorManager(_mirrorRoot, "Inst-E2E-01");
        var orchestrator = new BackupOrchestrator(store, vault, adapter, pathVal, auditWriter, mirrorMgr);

        // 1. Eksekusi Backup Penuh
        var opRecord = await orchestrator.ExecuteBackupJobAsync(jobId, occurrenceId: null, attemptNumber: 1);
        Assert.Equal(OperationState.Success, opRecord.State);

        // 2. Verifikasi Staging dan Pointer Latest
        var jobMirrorDir = Path.Combine(_mirrorRoot, jobId);
        var latestDir = Path.Combine(jobMirrorDir, "Latest");
        Assert.True(Directory.Exists(latestDir));
        Assert.True(File.Exists(Path.Combine(latestDir, "DokumenUtama", "file1.txt")));
        Assert.True(File.Exists(Path.Combine(latestDir, "DokumenUtama", "file2.txt")));

        // 3. Verifikasi Log & Manifest SHA256
        var opLogDir = auditWriter.GetOperationLogDirectory(opRecord.StartedAtUtc, opRecord.OperationId);
        Assert.True(File.Exists(Path.Combine(opLogDir, "summary.json")));
        Assert.True(File.Exists(Path.Combine(opLogDir, "summary.txt")));
        Assert.True(File.Exists(Path.Combine(opLogDir, "manifest_sha256.txt")));
    }

    [Fact]
    public void E2E_RD004_CrashRecovery_Partial_Latest_Directory_Is_Repaired()
    {
        var mirrorMgr = new MirrorManager(_mirrorRoot, "Inst-Crash-Test");
        var jobId = "job-crash-01";
        mirrorMgr.EnsureOwnershipMarker(jobId, "repo-01");

        // 1. Buat generasi komit awal dengan 3 berkas
        var gen1Dir = mirrorMgr.CreateStagingDirectory(jobId, "gen_001");
        File.WriteAllText(Path.Combine(gen1Dir, "fileA.txt"), "Konten A");
        File.WriteAllText(Path.Combine(gen1Dir, "fileB.txt"), "Konten B");
        File.WriteAllText(Path.Combine(gen1Dir, "fileC.txt"), "Konten C");

        mirrorMgr.CommitPublication(jobId, "gen_001", "snap-001");

        var latestDir = Path.Combine(_mirrorRoot, jobId, "Latest");
        Assert.True(Directory.Exists(latestDir));
        Assert.Equal(3, Directory.GetFiles(latestDir).Length);

        // 2. Simulasikan crash di tengah penyalinan: Latest menjadi parsial (hanya 1 berkas tersisa)
        File.Delete(Path.Combine(latestDir, "fileB.txt"));
        File.Delete(Path.Combine(latestDir, "fileC.txt"));
        Assert.Single(Directory.GetFiles(latestDir)); // Parsial / korup!

        // 3. Jalankan startup reconciliation (RD-004)
        mirrorMgr.ReconcileStartup(jobId);

        // Harus dipulihkan utuh kembali menjadi 3 berkas!
        Assert.Equal(3, Directory.GetFiles(latestDir).Length);
        Assert.True(File.Exists(Path.Combine(latestDir, "fileA.txt")));
        Assert.True(File.Exists(Path.Combine(latestDir, "fileB.txt")));
        Assert.True(File.Exists(Path.Combine(latestDir, "fileC.txt")));
    }

    [Fact]
    public async Task E2E_RD003_Retention_Protects_All_Snapshots_Within_30Days()
    {
        using var store = new SqliteMetadataStore(_dbPath);
        await store.InitializeAsync();

        var repo = new RepositoryConfig("repo-ret-30d", "Repo", BackendKind.Local, _repoPath, null, "{}", null, null);
        await store.SaveRepositoryAsync(repo);

        var jobId = "job-ret-30d";
        var job = new JobConfig(jobId, "Job 30d", repo.RepositoryId, true, 3600, "rev-01");
        var rev = new JobRevision("rev-01", jobId, new(), new(), new("daily", "20:30", "Asia/Jakarta", "once"),
            new(Enabled: true, Kind: "keep_within", Duration: "30d", Ownership: "this_job"),
            new(false, false, null, "generation_staging"), false, DateTime.UtcNow);
        await store.SaveJobAsync(job, rev);

        // Seed 6 snapshot berturut-turut dari 6 hari lalu (seluruhnya < 30 hari)
        for (int i = 1; i <= 6; i++)
        {
            var snap = new SnapshotRecord(
                SnapshotId: $"snap_day_{i}",
                RepositoryId: repo.RepositoryId,
                JobId: jobId,
                SnapshotTimeUtc: DateTime.UtcNow.AddDays(-i), // 1 s/d 6 hari lalu
                Paths: new List<string> { _sourcePath },
                Tags: new List<string> { $"job:{jobId}" },
                SummaryJson: "{}",
                IsManaged: true,
                LogicalBytes: 1000,
                PackedAddedBytes: 100
            );
            await store.SaveSnapshotAsync(snap);
        }

        var snapsBefore = await store.ListSnapshotsAsync(repo.RepositoryId, jobId);
        Assert.Equal(6, snapsBefore.Count);

        // Panggil langsung BackupOrchestrator.ApplyRetentionPolicyAsync per R2-08!
        var vault = new DpapiCredentialVault(Path.Combine(_testRoot, "vault"));
        var engine = new ResticEngineAdapter(_pinnedResticExe, "");
        var pathVal = new PathValidator();
        var auditWriter = new AuditLogWriter(_logsRoot);
        var orchestrator = new BackupOrchestrator(store, vault, engine, pathVal, auditWriter);

        var (result, error, deletedIds) = await orchestrator.ApplyRetentionPolicyAsync(repo, jobId, rev.Retention, "dummy_password");

        // Seluruh 6 snapshot berada di dalam 30 hari. Tidak boleh ada yang dihapus!
        Assert.Equal(PhaseResult.Success, result);
        Assert.Null(error);
        Assert.Empty(deletedIds);

        var snapsAfter = await store.ListSnapshotsAsync(repo.RepositoryId, jobId);
        Assert.Equal(6, snapsAfter.Count);
    }

    [Fact]
    public async Task E2E_RD008_Restore_Rejects_NonEmpty_Target_Directory()
    {
        using var store = new SqliteMetadataStore(_dbPath);
        await store.InitializeAsync();

        var vaultDir = Path.Combine(_testRoot, "vault");
        var vault = new DpapiCredentialVault(vaultDir);
        var credRef = vault.StoreSecret("RepoPasswordE2E_2026!");

        var repo = new RepositoryConfig("repo-rst-01", "Repo", BackendKind.Local, _repoPath, credRef, "{}", null, null);
        await store.SaveRepositoryAsync(repo);

        var jobId = "job-rst-01";
        var job = new JobConfig(jobId, "Job", repo.RepositoryId, true, 3600, "rev-01");
        var rev = new JobRevision("rev-01", jobId, new List<SourceRoot> { new("s1", "local", _sourcePath, "Src", null) },
            new(), new("daily", "20:30", "Asia/Jakarta", "once"), new(false, "keep_within", "30d", "this_job"),
            new(false, false, null, "generation_staging"), false, DateTime.UtcNow);
        await store.SaveJobAsync(job, rev);

        var redactor = new SecretRedactor();
        var adapter = new ResticEngineAdapter(_pinnedResticExe, "B0DD1FD21EEA5D8FE1325F55F7118213C21F36DE8A261E04C0624A5AB9FD7830", redactor);
        var pathVal = new PathValidator();
        var auditWriter = new AuditLogWriter(_logsRoot, redactor);
        var orchestrator = new BackupOrchestrator(store, vault, adapter, pathVal, auditWriter);

        // Buat target restore yang SUDAH BERISI BERKAS (non-empty)
        var dirtyRestoreTarget = Path.Combine(_testRoot, "dirty_restore_target");
        Directory.CreateDirectory(dirtyRestoreTarget);
        File.WriteAllText(Path.Combine(dirtyRestoreTarget, "existing_file.txt"), "File sudah ada sebelumnya!");

        // Eksekusi restore ke direktori yang tidak kosong harus ditolak (DEC-08 Out-of-Place)
        var result = await orchestrator.ExecuteRestoreJobAsync(jobId, "snap-dummy", dirtyRestoreTarget);
        Assert.Equal(OperationState.Failed, result.State);
        Assert.Contains("already exists and is not empty", result.ErrorSummary);
    }

    [Fact]
    public async Task E2E_RD010_Weekly_Report_Differentiates_Scheduled_And_Manual_Occurrences()
    {
        using var store = new SqliteMetadataStore(_dbPath);
        await store.InitializeAsync();

        var repo = new RepositoryConfig("repo-rep-01", "Repo", BackendKind.Local, _repoPath, null, "{}", null, null);
        await store.SaveRepositoryAsync(repo);

        var jobId = "job-weekly-01";
        var job = new JobConfig(jobId, "Dokumen Mingguan", repo.RepositoryId, true, 3600, "rev-01");
        var rev = new JobRevision("rev-01", jobId, new(), new(), new("daily", "20:30", "Asia/Jakarta", "once"), new(false, "keep_within", "30d", "this_job"), new(false, false, null, "generation_staging"), false, DateTime.UtcNow);
        await store.SaveJobAsync(job, rev);

        var startUtc = new DateTime(2026, 11, 2, 0, 0, 0, DateTimeKind.Utc);
        var endUtc = new DateTime(2026, 11, 8, 23, 59, 59, DateTimeKind.Utc);

        // 7 Scheduled occurrences
        for (int day = 2; day <= 8; day++)
        {
            var sched = new DateTime(2026, 11, day, 20, 30, 0, DateTimeKind.Utc);
            var occ = await store.GetOrCreateOccurrenceAsync(jobId, sched, OccurrenceType.Scheduled);
            var status = day <= 6 ? OccurrenceStatus.Success :
                         day == 7 ? OccurrenceStatus.Partial : OccurrenceStatus.Missed;
            await store.UpdateOccurrenceStatusAsync(occ.OccurrenceId, status, $"op_att_{day}");
        }

        // 2 Manual ad-hoc occurrences (di luar jadwal resmi)
        var manualOcc1 = await store.GetOrCreateOccurrenceAsync(jobId, new DateTime(2026, 11, 4, 10, 0, 0, DateTimeKind.Utc), OccurrenceType.Manual);
        await store.UpdateOccurrenceStatusAsync(manualOcc1.OccurrenceId, OccurrenceStatus.Success, "op_manual_1");

        var manualOcc2 = await store.GetOrCreateOccurrenceAsync(jobId, new DateTime(2026, 11, 6, 14, 0, 0, DateTimeKind.Utc), OccurrenceType.Manual);
        await store.UpdateOccurrenceStatusAsync(manualOcc2.OccurrenceId, OccurrenceStatus.Success, "op_manual_2");

        var generator = new WeeklyReportGenerator(store, _reportsRoot);
        var (txtPath, jsonPath, sha256) = await generator.GenerateReportAsync(startUtc, endUtc);

        Assert.True(File.Exists(txtPath));
        Assert.True(File.Exists(jsonPath));
        Assert.False(string.IsNullOrEmpty(sha256));

        var txtContent = File.ReadAllText(txtPath);
        // Denominator jadwal terjadwal harus tetap 7 (bukan 9!)
        Assert.Contains("Total Scheduled : 7 occurrences (Schedule Denominator)", txtContent);
        Assert.Contains("Manual Runs     : 2 runs", txtContent);
    }
}
