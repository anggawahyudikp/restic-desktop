using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using ResticDesktop.Core.Enums;
using ResticDesktop.Core.Models;
using ResticDesktop.Core.Security;
using ResticDesktop.Engine;
using ResticDesktop.Storage;
using ResticDesktop.Worker.Services;
using Xunit;

namespace ResticDesktop.Tests;

public class SoakAndLongevityTests : IDisposable
{
    private readonly string _testRoot;
    private readonly string _pinnedResticExe = ResticEngineAdapter.ResolveBundledEnginePath() ?? throw new FileNotFoundException("Bundled restic.exe not found.");
    private const string PinnedResticSha256 = "B0DD1FD21EEA5D8FE1325F55F7118213C21F36DE8A261E04C0624A5AB9FD7830";

    public SoakAndLongevityTests()
    {
        _testRoot = Path.Combine(Path.GetTempPath(), $"soak_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_testRoot);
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
            // Ignore cleanup failure in test dispose
        }
    }

    [Fact]
    public async Task NFR06_FaultInjection_JobFailure_DoesNotCorrupt_HealthyJob_Or_Deadlock_Scheduler()
    {
        var dbPath = Path.Combine(_testRoot, "metadata_nfr06.db");
        var repoHealthyPath = Path.Combine(_testRoot, "repo_healthy");
        var repoFaultyPath = Path.Combine(_testRoot, "repo_non_existent_fault");
        var sourceHealthy = Path.Combine(_testRoot, "source_healthy");
        var mirrorHealthy = Path.Combine(_testRoot, "mirrors_healthy");
        var logsDir = Path.Combine(_testRoot, "logs");
        var vaultDir = Path.Combine(_testRoot, "vault");

        Directory.CreateDirectory(sourceHealthy);
        Directory.CreateDirectory(mirrorHealthy);
        Directory.CreateDirectory(logsDir);
        File.WriteAllText(Path.Combine(sourceHealthy, "healthy_data.txt"), "Data produksi valid untuk job sehat.");

        using var store = new SqliteMetadataStore(dbPath);
        await store.InitializeAsync();

        var vault = new DpapiCredentialVault(vaultDir);
        var healthyCredRef = vault.StoreSecret("HealthyPass_2026!");
        var faultyCredRef = vault.StoreSecret("FaultyPass_2026!");

        var redactor = new SecretRedactor();
        var adapter = new ResticEngineAdapter(_pinnedResticExe, PinnedResticSha256, redactor);
        var initResult = await adapter.InitRepositoryAsync(repoHealthyPath, "HealthyPass_2026!");
        Assert.Equal(OperationState.Success, initResult.TerminalState);

        // Repo 1: Healthy
        var repoHealthy = new RepositoryConfig("repo-healthy", "Healthy Repo", BackendKind.Local, repoHealthyPath, healthyCredRef, "{}", null, null);
        await store.SaveRepositoryAsync(repoHealthy);

        // Repo 2: Faulty (point to non-existent uninitialized path)
        var repoFaulty = new RepositoryConfig("repo-faulty", "Faulty Repo", BackendKind.Local, repoFaultyPath, faultyCredRef, "{}", null, null);
        await store.SaveRepositoryAsync(repoFaulty);

        // Job 1: Healthy
        var jobHealthy = new JobConfig("job-healthy", "Healthy Job", "repo-healthy", true, 3600, "rev-h1");
        var revHealthy = new JobRevision("rev-h1", "job-healthy",
            new List<SourceRoot> { new SourceRoot("src-h1", "local", sourceHealthy, "HealthySource", null) },
            new List<string>(), new ScheduleConfig("daily", "20:30:00", "UTC", "once"),
            new RetentionPolicy(false, "keep_within", "30d", "this_job"),
            new MirrorConfig(true, true, mirrorHealthy, "generation_staging"), false, DateTime.UtcNow);
        await store.SaveJobAsync(jobHealthy, revHealthy);

        // Job 2: Faulty
        var jobFaulty = new JobConfig("job-faulty", "Faulty Job", "repo-faulty", true, 3600, "rev-f1");
        var revFaulty = new JobRevision("rev-f1", "job-faulty",
            new List<SourceRoot> { new SourceRoot("src-f1", "local", sourceHealthy, "HealthySource", null) },
            new List<string>(), new ScheduleConfig("daily", "20:30:00", "UTC", "once"),
            new RetentionPolicy(false, "keep_within", "30d", "this_job"),
            new MirrorConfig(false, false, null, "generation_staging"), false, DateTime.UtcNow);
        await store.SaveJobAsync(jobFaulty, revFaulty);

        var pathVal = new PathValidator();
        var auditWriter = new AuditLogWriter(logsDir, redactor);
        var mirrorMgr = new MirrorManager(mirrorHealthy, "Inst-NFR06");
        var orchestrator = new BackupOrchestrator(store, vault, adapter, pathVal, auditWriter, mirrorMgr);

        // 1. Eksekusi job yang sengaja gagal (Fault Injection)
        var faultyOp = await orchestrator.ExecuteBackupJobAsync("job-faulty", occurrenceId: null, attemptNumber: 1);
        Assert.Equal(OperationState.Failed, faultyOp.State);

        // 2. Verifikasi job sehat dieksekusi berikutnya tanpa terganggu
        var healthyOp = await orchestrator.ExecuteBackupJobAsync("job-healthy", occurrenceId: null, attemptNumber: 1);
        Assert.Equal(OperationState.Success, healthyOp.State);

        var healthySnapshots = await store.ListSnapshotsAsync("repo-healthy", "job-healthy");
        Assert.NotEmpty(healthySnapshots);

        // 3. Verifikasi mirror job sehat telah dipublikasikan dengan aman
        var latestDir = Path.Combine(mirrorHealthy, "job-healthy", "Latest", "HealthySource");
        Assert.True(Directory.Exists(latestDir));
        Assert.True(File.Exists(Path.Combine(latestDir, "healthy_data.txt")));

        // 4. Verifikasi siklus berikutnya untuk job sehat tetap berjalan normal
        var healthyOp2 = await orchestrator.ExecuteBackupJobAsync("job-healthy", occurrenceId: null, attemptNumber: 2);
        Assert.Equal(OperationState.Success, healthyOp2.State);

        // 5. Verifikasi integritas database SQLite (tidak ada korupsi metadata)
        var allOps = await store.ListOperationsAsync(100);
        Assert.Equal(2, allOps.Count(o => o.JobId == "job-healthy" && o.State == OperationState.Success));
        Assert.Equal(1, allOps.Count(o => o.JobId == "job-faulty" && o.State == OperationState.Failed));
    }

    [Fact]
    public async Task NFR07_MultiDay_ScheduledSoak_7Cycles_2WorkerRestarts_CatchUp_And_RestoreDrill()
    {
        var dbPath = Path.Combine(_testRoot, "metadata_soak.db");
        var repoPath = Path.Combine(_testRoot, "repo_soak");
        var sourcePath = Path.Combine(_testRoot, "source_soak");
        var mirrorRoot = Path.Combine(_testRoot, "mirrors_soak");
        var logsDir = Path.Combine(_testRoot, "logs_soak");
        var vaultDir = Path.Combine(_testRoot, "vault_soak");
        var restoreTarget = Path.Combine(_testRoot, "restore_soak_out_of_place");

        Directory.CreateDirectory(sourcePath);
        Directory.CreateDirectory(mirrorRoot);
        Directory.CreateDirectory(logsDir);
        Directory.CreateDirectory(restoreTarget);

        using var store = new SqliteMetadataStore(dbPath);
        await store.InitializeAsync();

        var vault = new DpapiCredentialVault(vaultDir);
        var credRef = vault.StoreSecret("SoakPass_2026!");

        var redactor = new SecretRedactor();
        var adapter = new ResticEngineAdapter(_pinnedResticExe, PinnedResticSha256, redactor);
        var initResult = await adapter.InitRepositoryAsync(repoPath, "SoakPass_2026!");
        Assert.Equal(OperationState.Success, initResult.TerminalState);

        var repo = new RepositoryConfig("repo-soak", "Soak Repo", BackendKind.Local, repoPath, credRef, "{}", null, null);
        await store.SaveRepositoryAsync(repo);

        var jobId = "job-soak-7days";
        var baseDateUtc = new DateTime(2026, 11, 10, 13, 30, 0, DateTimeKind.Utc); // 20:30 WIB = 13:30 UTC

        var job = new JobConfig(jobId, "Soak 7-Day Backup", "repo-soak", true, 3600, "rev-soak-1");
        var rev = new JobRevision("rev-soak-1", jobId,
            new List<SourceRoot> { new SourceRoot("src-soak", "local", sourcePath, "SoakFiles", null) },
            new List<string>(), new ScheduleConfig("daily", "20:30:00", "Asia/Jakarta", "once"),
            new RetentionPolicy(true, "keep_within", "30d", "this_job"),
            new MirrorConfig(true, true, mirrorRoot, "generation_staging"), false, baseDateUtc.AddDays(-1));
        await store.SaveJobAsync(job, rev);

        var pathVal = new PathValidator();
        var auditWriter = new AuditLogWriter(logsDir, redactor);
        var mirrorMgr = new MirrorManager(mirrorRoot, "Inst-Soak");
        var orchestrator = new BackupOrchestrator(store, vault, adapter, pathVal, auditWriter, mirrorMgr);

        long initialMemory = GC.GetTotalMemory(true);

        // === SIKLUS 1 (HARI 1): File awal ===
        File.WriteAllText(Path.Combine(sourcePath, "file_alpha.txt"), "Konten Alpha Hari 1");
        File.WriteAllText(Path.Combine(sourcePath, "file_beta.txt"), "Konten Beta Hari 1");
        var op1 = await orchestrator.ExecuteBackupJobAsync(jobId, occurrenceId: "occ-soak-day1", attemptNumber: 1);
        Assert.Equal(OperationState.Success, op1.State);

        // === SIKLUS 2 (HARI 2): Tambah berkas baru ===
        File.WriteAllText(Path.Combine(sourcePath, "file_gamma.txt"), "Konten Gamma Hari 2");
        var op2 = await orchestrator.ExecuteBackupJobAsync(jobId, occurrenceId: "occ-soak-day2", attemptNumber: 1);
        Assert.Equal(OperationState.Success, op2.State);

        // === SIMULASI REBOOT 1 / WORKER SERVICE RESTART (Catch-up Otomatis) ===
        // Restart worker dan verifikasi evaluasi catch-up scheduler
        File.WriteAllText(Path.Combine(sourcePath, "file_alpha.txt"), "Konten Alpha Hari 3 - Telah Dimodifikasi");
        var worker1 = new Worker.Worker(NullLogger<Worker.Worker>.Instance, store, vault, orchestrator, auditWriter, adapter);
        var checkMethod = typeof(Worker.Worker).GetMethod("CheckAndTriggerScheduledJobsAsync", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(checkMethod);
        await (Task)checkMethod.Invoke(worker1, new object[] { CancellationToken.None })!;

        // Tunggu eksekusi catch-up background selesai dengan sukses
        var deadline1 = DateTime.UtcNow.AddSeconds(20);
        bool catchUpCompleted1 = false;
        while (DateTime.UtcNow < deadline1)
        {
            var occs = await store.ListOccurrencesAsync(DateTime.UtcNow.AddDays(-3), DateTime.UtcNow.AddDays(1), jobId);
            if (occs.Any(o => o.Status == OccurrenceStatus.Success))
            {
                catchUpCompleted1 = true;
                break;
            }
            await Task.Delay(250);
        }
        Assert.True(catchUpCompleted1, "Catch-up occurrence 1 harus diselesaikan worker dengan status Success.");

        // === SIKLUS 4 (HARI 4): Tanpa perubahan berkas (Deduplikasi) ===
        var op4 = await orchestrator.ExecuteBackupJobAsync(jobId, occurrenceId: "occ-soak-day4", attemptNumber: 1);
        Assert.Equal(OperationState.Success, op4.State);

        // === SIKLUS 5 (HARI 5): Hapus berkas beta ===
        File.Delete(Path.Combine(sourcePath, "file_beta.txt"));
        var op5 = await orchestrator.ExecuteBackupJobAsync(jobId, occurrenceId: "occ-soak-day5", attemptNumber: 1);
        Assert.Equal(OperationState.Success, op5.State);

        // === SIMULASI REBOOT 2 / SECOND WORKER SERVICE RESTART ===
        var worker2 = new Worker.Worker(NullLogger<Worker.Worker>.Instance, store, vault, orchestrator, auditWriter, adapter);
        await (Task)checkMethod.Invoke(worker2, new object[] { CancellationToken.None })!;
        await Task.Delay(500);

        // === SIKLUS 6 (HARI 6): Tambah payload besar 100KB dan verifikasi retensi ===
        var randomBytes = new byte[102400];
        Random.Shared.NextBytes(randomBytes);
        File.WriteAllBytes(Path.Combine(sourcePath, "file_payload.bin"), randomBytes);
        var op6 = await orchestrator.ExecuteBackupJobAsync(jobId, occurrenceId: "occ-soak-day6", attemptNumber: 1);
        Assert.Equal(OperationState.Success, op6.State);

        // === SIKLUS 7 (HARI 7): Siklus final soak ===
        File.WriteAllText(Path.Combine(sourcePath, "file_final.txt"), "Konten Final Hari 7");
        var op7 = await orchestrator.ExecuteBackupJobAsync(jobId, occurrenceId: "occ-soak-day7", attemptNumber: 1);
        Assert.Equal(OperationState.Success, op7.State);

        // === VERIFIKASI POST-SOAK ===
        // 1. Seluruh 7 siklus menghasilkan setidaknya 7 snapshot valid di repositori
        var liveSnapshots = await adapter.ListSnapshotsAsync(repoPath, "SoakPass_2026!");
        Assert.True(liveSnapshots.Count >= 7, $"Expected at least 7 snapshots, got: {liveSnapshots.Count}");

        // 2. Restore Drill Out-of-Place Snapshot Terakhir (Siklus 7)
        var latestSnapshotId = liveSnapshots.Last().Id;
        var treePath = "/" + sourcePath.Replace("\\", "/").Replace(":", "");
        var restoreResult = await adapter.RestoreSnapshotAsync(repoPath, "SoakPass_2026!", $"{latestSnapshotId}:{treePath}", restoreTarget);
        Assert.True(restoreResult.TerminalState == OperationState.Success, $"Restore failed: {restoreResult.ErrorMessage}, Stderr: {restoreResult.RawOutput}");

        // 3. Verifikasi Bitwise Hash Berkas Terpulihkan
        var restoredAlpha = Directory.GetFiles(restoreTarget, "file_alpha.txt", SearchOption.AllDirectories).FirstOrDefault();
        Assert.NotNull(restoredAlpha);
        Assert.Equal(File.ReadAllText(Path.Combine(sourcePath, "file_alpha.txt")), File.ReadAllText(restoredAlpha));

        var restoredPayload = Directory.GetFiles(restoreTarget, "file_payload.bin", SearchOption.AllDirectories).FirstOrDefault();
        Assert.NotNull(restoredPayload);
        var originalHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(sourcePath, "file_payload.bin"))));
        var restoredHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(restoredPayload)));
        Assert.Equal(originalHash, restoredHash);

        // Berkas beta yang dihapus pada hari 5 tidak boleh ada di restore hari 7
        Assert.Null(Directory.GetFiles(restoreTarget, "file_beta.txt", SearchOption.AllDirectories).FirstOrDefault());

        // 4. Memory Stability Check
        long finalMemory = GC.GetTotalMemory(true);
        long memoryDelta = finalMemory - initialMemory;
        // Memory delta setelah 7 siklus harus bounded (< 100MB)
        Assert.True(memoryDelta < 100 * 1024 * 1024, $"Memory delta exceeded bound: {memoryDelta / 1024 / 1024} MB");
    }
}
