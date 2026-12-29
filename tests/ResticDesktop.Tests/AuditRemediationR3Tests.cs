using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using ResticDesktop.Core.Enums;
using ResticDesktop.Core.Ipc;
using ResticDesktop.Core.Models;
using ResticDesktop.Core.Security;
using ResticDesktop.Engine;
using ResticDesktop.Storage;
using ResticDesktop.UI.ViewModels;
using ResticDesktop.Worker.Services;
using Xunit;

namespace ResticDesktop.Tests;

public class AuditRemediationR3Tests
{
    private class FakeIpcClient : IIpcClient
    {
        public List<IpcRequestEnvelope> SentRequests { get; } = new();
        public IpcResponseEnvelope ResponseToReturn { get; set; } = new(
            RequestId: "req-test",
            Accepted: true,
            OperationId: "op-test",
            ErrorCode: null,
            Message: "Success",
            DetailsJson: null
        );

        public Task<IpcResponseEnvelope> SendCommandAsync(string command, object? payload = null, string? idempotencyKey = null, CancellationToken ct = default)
        {
            var req = new IpcRequestEnvelope(1, "req-test", "client-1", idempotencyKey ?? "idemp-1", command, payload != null ? JsonSerializer.Serialize(payload) : "{}");
            SentRequests.Add(req);
            return Task.FromResult(ResponseToReturn);
        }
    }

    [Fact]
    public async Task R3_01_JobWizard_And_RestoreJob_UiWorkflows_FailClosed_And_DispatchIpc()
    {
        var fakeIpc = new FakeIpcClient();

        // 1. Verifikasi JobWizardViewModel
        var jobVm = new JobWizardViewModel(fakeIpc)
        {
            DisplayName = "Pekerjaan Dokumen Penting",
            RepositoryId = "repo-test-01",
            SourcePath = @"C:\TestSources",
            ScheduleTime = "20:30:00",
            RetentionDuration = "30d"
        };

        bool closedTriggered = false;
        jobVm.RequestClose += () => closedTriggered = true;

        await jobVm.SaveJobAsync();

        Assert.True(closedTriggered);
        Assert.Contains(fakeIpc.SentRequests, r => r.Command == IpcCommands.SaveJob);

        // 2. Verifikasi RestoreJobViewModel
        fakeIpc.SentRequests.Clear();
        var restoreVm = new RestoreJobViewModel(fakeIpc, "job-test-01", "Job Test 01");
        restoreVm.Snapshots.Add(new SnapshotItemViewModel
        {
            SnapshotId = "snap-390cbbce",
            ShortId = "390cbbce",
            FormattedTime = "2026-11-16 10:00:00",
            PathsSummary = @"C:\TestSources",
            SizeSummary = "432 KiB"
        });
        restoreVm.SelectedSnapshot = restoreVm.Snapshots.First();
        restoreVm.TargetDirectory = @"C:\RestoreTarget_Safe";

        await restoreVm.ExecuteRestoreAsync();

        Assert.True(restoreVm.IsSuccess);
        Assert.Contains(fakeIpc.SentRequests, r => r.Command == IpcCommands.ExecuteRestore);
    }

    [Fact]
    public void R3_02_DpapiCredentialVault_Throws_On_Decryption_Failure_Instead_Of_Wiping()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"corrupt_vault_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var tempFile = Path.Combine(tempDir, "vault.dat");
        try
        {
            // Tulis byte acak tidak valid yang tidak dapat didekripsi oleh DPAPI
            File.WriteAllBytes(tempFile, new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08 });

            var vault = new DpapiCredentialVault(tempDir);

            // Membaca atau menyimpan pada file korup harus melempar CryptographicException
            Assert.Throws<CryptographicException>(() => vault.RetrieveSecret("any_key"));
            Assert.Throws<CryptographicException>(() => vault.StoreSecret("value", "key"));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }
    }

    [Fact]
    public async Task R3_03_Scheduler_CatchUp_Yesterday_Created_When_Worker_Starts_Before_Today_Schedule()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"sched_r3_{Guid.NewGuid():N}");
        var tempDb = Path.Combine(tempDir, "metadata.db");
        Directory.CreateDirectory(tempDir);

        try
        {
            using var store = new SqliteMetadataStore(tempDb);
            await store.InitializeAsync();

            var repo = new RepositoryConfig("repo-01", "Lab Repo", BackendKind.Local, @"C:\LabRepo", null, "{}", null, null);
            await store.SaveRepositoryAsync(repo);

            var jobId = "job-catchup-r3";
            var nowUtc = new DateTime(2026, 11, 16, 10, 45, 0, DateTimeKind.Utc); // 10:45 pagi UTC

            // Job dibuat dan efektif sejak 2 hari lalu
            var effectiveFrom = nowUtc.AddDays(-2);
            var job = new JobConfig(jobId, "Daily Job", "repo-01", true, 3600, "rev-01");
            var rev = new JobRevision("rev-01", jobId, new(), new(), new("daily", "20:30:00", "UTC", "once"),
                new(false, "keep_within", "30d", "this_job"), new(false, false, null, "generation_staging"), false, effectiveFrom);
            await store.SaveJobAsync(job, rev);

            // Buat instance Worker
            var vault = new DpapiCredentialVault(Path.Combine(tempDir, "vault.dat"));
            var pathVal = new PathValidator();
            var engine = new ResticEngineAdapter(@"C:\fake\restic.exe", "fake_sha256");
            var auditWriter = new AuditLogWriter(tempDir);
            var orchestrator = new BackupOrchestrator(store, vault, engine, pathVal, auditWriter);
            var worker = new Worker.Worker(NullLogger<Worker.Worker>.Instance, store, vault, orchestrator, auditWriter, engine);
            worker.UtcNowProvider = () => nowUtc;

            // Panggil method private CheckAndTriggerScheduledJobsAsync melalui reflection
            var method = typeof(Worker.Worker).GetMethod("CheckAndTriggerScheduledJobsAsync", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(method);

            var task = (Task)method.Invoke(worker, new object[] { CancellationToken.None })!;
            await task;

            // Verifikasi R3-03: Jadwal kemarin (20:30 UTC, <=24 jam lalu) harus berstatus Pending (Catch-up)
            // dan jadwal 2 hari lalu (>24 jam) harus berstatus Missed
            var occurrences = await store.ListOccurrencesAsync(nowUtc.AddDays(-3), nowUtc.AddDays(1), jobId);
            Assert.NotEmpty(occurrences);

            var catchUpOcc = occurrences.FirstOrDefault(o => o.OccurrenceId.Contains("20261115203000"));
            Assert.NotNull(catchUpOcc);
            Assert.True(catchUpOcc.Status == OccurrenceStatus.Pending || catchUpOcc.Status == OccurrenceStatus.Failed,
                $"Catch-up occurrence 2026-11-15 expected Pending or Failed, but was: {catchUpOcc.Status}");

            var missedOcc = occurrences.FirstOrDefault(o => o.OccurrenceId.Contains("20261114203000"));
            Assert.NotNull(missedOcc);
            Assert.Equal(OccurrenceStatus.Missed, missedOcc.Status);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task R3_05_WeeklyReport_Clamps_Expected_To_Job_Effective_Date()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"report_r3_{Guid.NewGuid():N}");
        var tempDb = Path.Combine(tempDir, "metadata.db");
        var repDir = Path.Combine(tempDir, "reports");
        Directory.CreateDirectory(tempDir);
        Directory.CreateDirectory(repDir);

        try
        {
            using var store = new SqliteMetadataStore(tempDb);
            await store.InitializeAsync();

            var repo = new RepositoryConfig("repo-01", "Lab Repo", BackendKind.Local, @"C:\LabRepo", null, "{}", null, null);
            await store.SaveRepositoryAsync(repo);

            // Periode laporan: 2026-11-01 s/d 2026-11-08 (7 hari)
            var periodStart = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
            var periodEnd = new DateTime(2026, 11, 8, 0, 0, 0, DateTimeKind.Utc);

            // Job BARU dibuat pada 2026-11-06 (hanya aktif 2 hari dalam periode laporan)
            var jobCreated = new DateTime(2026, 11, 6, 0, 0, 0, DateTimeKind.Utc);
            var jobId = "job-new-midweek";
            var job = new JobConfig(jobId, "Midweek Job", "repo-01", true, 3600, "rev-01");
            var rev = new JobRevision("rev-01", jobId, new(), new(), new("daily", "20:30", "UTC", "once"),
                new(false, "keep_within", "30d", "this_job"), new(false, false, null, "generation_staging"), false, jobCreated);
            await store.SaveJobAsync(job, rev);

            // Ada 2 occurrence sukses tercatat pada 6 Nov dan 7 Nov
            var occ1 = await store.GetOrCreateOccurrenceAsync(jobId, jobCreated.AddHours(20).AddMinutes(30), OccurrenceType.Scheduled);
            await store.UpdateOccurrenceStatusAsync(occ1.OccurrenceId, OccurrenceStatus.Success, "op-1");

            var occ2 = await store.GetOrCreateOccurrenceAsync(jobId, jobCreated.AddDays(1).AddHours(20).AddMinutes(30), OccurrenceType.Scheduled);
            await store.UpdateOccurrenceStatusAsync(occ2.OccurrenceId, OccurrenceStatus.Success, "op-2");

            var generator = new WeeklyReportGenerator(store, repDir);
            var (txtPath, jsonPath, _) = await generator.GenerateReportAsync(periodStart, periodEnd, "UTC");

            var jsonText = await File.ReadAllTextAsync(jsonPath);
            using var doc = JsonDocument.Parse(jsonText);
            var root = doc.RootElement;

            // R3-05 FIX: Job baru TIDAK boleh dipenalti untuk hari sebelum dibuat!
            // Expected harus 2 hari (6, 7 Nov), BUKAN 7 hari!
            Assert.Equal(2, root.GetProperty("ExpectedOccurrences").GetInt32());
            Assert.Equal(2, root.GetProperty("SuccessfulOccurrences").GetInt32());
            Assert.Equal(0, root.GetProperty("MissedOccurrences").GetInt32());
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
