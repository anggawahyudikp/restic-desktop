using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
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

public class V130FeaturesTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "restic-v130-" + Guid.NewGuid().ToString("N"));

    public V130FeaturesTests() => Directory.CreateDirectory(_tempRoot);

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); } catch { }
    }

    private sealed class FakeEngine : IResticEngineAdapter
    {
        public string EnginePath => "fake-restic.exe";
        public string ExpectedSha256 => "0";
        public int UnlockCalls { get; private set; }
        public List<ResticSnapshotItem> RemoteSnapshots { get; set; } = new();

        public bool VerifyEngineBinary(out string versionString, out string error)
        {
            versionString = "restic 0.17.0";
            error = string.Empty;
            return true;
        }

        public Task<ResticExecutionResult> InitRepositoryAsync(string repositoryUri, string password, Dictionary<string, string>? envVars = null, CancellationToken ct = default)
            => Task.FromResult(new ResticExecutionResult(0, OperationState.Success, null, 0, 0, 0, 0, 0, 0, "{}", "", null));

        public Task<ResticExecutionResult> BackupAsync(string repositoryUri, string password, IEnumerable<string> sourcePaths, IEnumerable<string> tags, IEnumerable<string>? excludes = null, Dictionary<string, string>? envVars = null, Action<string>? onProgressJson = null, string? diskLogPath = null, string? diskStderrPath = null, CancellationToken ct = default)
            => Task.FromResult(new ResticExecutionResult(0, OperationState.Success, "snap-1", 1, 0, 0, 1, 100, 100, "{}", "", null));

        public Task<List<ResticSnapshotItem>> ListSnapshotsAsync(string repositoryUri, string password, IEnumerable<string>? tags = null, Dictionary<string, string>? envVars = null, CancellationToken ct = default)
            => Task.FromResult(RemoteSnapshots);

        public Task<List<ResticSnapshotNode>> ListSnapshotFilesAsync(string repositoryUri, string password, string snapshotId, Dictionary<string, string>? envVars = null, CancellationToken ct = default)
            => Task.FromResult(new List<ResticSnapshotNode>());

        public Task<ResticExecutionResult> RestoreSnapshotAsync(string repositoryUri, string password, string snapshotId, string targetDir, IEnumerable<string>? includePaths = null, Dictionary<string, string>? envVars = null, CancellationToken ct = default)
            => Task.FromResult(new ResticExecutionResult(0, OperationState.Success, snapshotId, 0, 0, 0, 0, 0, 0, "{}", "", null));

        public Task<ResticExecutionResult> ForgetAndPruneAsync(string repositoryUri, string password, IEnumerable<string> snapshotIdsToForget, bool executePrune, Dictionary<string, string>? envVars = null, CancellationToken ct = default)
            => Task.FromResult(new ResticExecutionResult(0, OperationState.Success, null, 0, 0, 0, 0, 0, 0, "{}", "", null));

        public Task<ResticExecutionResult> CheckRepositoryAsync(string repositoryUri, string password, bool readDataSubset = false, Dictionary<string, string>? envVars = null, CancellationToken ct = default)
            => Task.FromResult(new ResticExecutionResult(0, OperationState.Success, null, 0, 0, 0, 0, 0, 0, "{}", "", null));

        public Task<ResticExecutionResult> UnlockRepositoryAsync(string repositoryUri, string password, Dictionary<string, string>? envVars = null, CancellationToken ct = default)
        {
            UnlockCalls++;
            return Task.FromResult(new ResticExecutionResult(0, OperationState.Success, null, 0, 0, 0, 0, 0, 0, "{}", "successfully removed locks", null));
        }
    }

    private sealed class DirectWorkerIpc : IIpcClient
    {
        private readonly ResticDesktop.Worker.Worker _worker;
        private readonly MethodInfo _handler;

        public DirectWorkerIpc(ResticDesktop.Worker.Worker worker)
        {
            _worker = worker;
            _handler = typeof(ResticDesktop.Worker.Worker).GetMethod("HandleIpcCommandAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        }

        public Task<IpcResponseEnvelope> SendCommandAsync(string command, object? payload = null, string? idempotencyKey = null, CancellationToken ct = default)
        {
            var req = new IpcRequestEnvelope(
                IpcCommands.CurrentProtocolVersion,
                Guid.NewGuid().ToString("N"),
                "test-ui",
                idempotencyKey ?? Guid.NewGuid().ToString("N"),
                command,
                JsonSerializer.Serialize(payload ?? new { }));
            return (Task<IpcResponseEnvelope>)_handler.Invoke(_worker, new object[] { req })!;
        }

        public Task<bool> PingAsync(CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class RecordingHttpHandler : HttpMessageHandler
    {
        public List<(Uri? Uri, string Body)> Posts { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content != null ? await request.Content.ReadAsStringAsync(cancellationToken) : string.Empty;
            Posts.Add((request.RequestUri, body));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok", Encoding.UTF8) };
        }
    }

    [Fact]
    public void EngineBackupArgs_AppliesVssForLocalOnly_AndAppliesBandwidthAndCompression()
    {
        var localArgs = ResticEngineAdapter.BuildBackupCommandArgs(
            new[] { @"D:\Data" },
            new[] { "job:j1" },
            excludes: new[] { "*.tmp" },
            useVss: true,
            limitUploadKbps: 2500,
            compressionMode: "max");

        Assert.Contains("--use-fs-snapshot", localArgs);
        Assert.Contains("--limit-upload", localArgs);
        Assert.Contains("2500", localArgs);
        Assert.Contains("--compression", localArgs);
        Assert.Contains("max", localArgs);

        // Pure UNC/NAS sources must NOT pass --use-fs-snapshot
        var uncArgs = ResticEngineAdapter.BuildBackupCommandArgs(
            new[] { @"\\192.168.1.50\TeamShare\Finance" },
            new[] { "job:j2" },
            useVss: true);
        Assert.DoesNotContain("--use-fs-snapshot", uncArgs);
    }

    [Fact]
    public void WeeklySchedule_RespectsExplicitDayOfWeek_AndFormatsLiveProgress()
    {
        // Monday 2026-12-14 02:00 UTC (09:00 +07) -> Weekly on Friday 20:30 +07 = 2026-12-18 13:30 UTC
        var nowUtc = new DateTime(2026, 12, 14, 2, 0, 0, DateTimeKind.Utc);
        var job = new JobConfig("j-wk", "Weekly Docs", "r1", true, 3600, "rev1");
        var rev = new JobRevision("rev1", "j-wk", new() { new("s1", "local", @"D:\Docs", "Docs", null) }, new(),
            new ScheduleConfig("weekly", "20:30:00", "Asia/Jakarta", "once", DayOfWeek: (int)DayOfWeek.Friday, UseVss: true, LimitUploadKbps: 1024, CompressionMode: "max"),
            new RetentionPolicy(true, "keep_within", "30d", "this_job"),
            new MirrorConfig(false, false, null, "generation_staging"),
            false, nowUtc.AddDays(-5));

        var nextUtc = AnalyticsAggregator.ComputeNextScheduledRunUtc(job, rev, nowUtc);
        Assert.Equal(new DateTime(2026, 12, 18, 13, 30, 0, DateTimeKind.Utc), nextUtc);

        // Live progress projection
        var repo = new RepositoryConfig("r1", "Local", BackendKind.Local, @"D:\Archive", "pass_r1", "{}", null, null);
        var active = new TaskBoardActiveRunInfo("op-1", OperationType.Backup, OperationState.Running, PhaseName.Backup,
            nowUtc.AddMinutes(-3), null, null,
            PercentDone: 48.2, BytesDone: 15_000_000_000, TotalBytes: 30_000_000_000, FilesDone: 120, TotalFiles: 250, SecondsRemaining: 300);
        var dto = new TaskBoardItemDto(job, rev, repo, nextUtc, active, null, null, null, new(), false,
            new TaskBoardMirrorInfo(false, false, null, null, null, null, null, null, false, false, null), null, 0, null);

        var card = TaskBoardProjectionBuilder.BuildCard(dto, nowUtc, new SecretRedactor());
        Assert.True(card.HasDeterminateProgress);
        Assert.Equal(48.2, card.ProgressPercent, 1);
        Assert.Contains("48%", card.RunningProgressDisplay);
        Assert.Contains("left", card.RunningProgressDisplay);
        Assert.Contains("Fri", card.ScheduleDetailSummary);
        Assert.Contains("VSS", card.ScheduleDetailSummary);
    }

    [Fact]
    public async Task Worker_Unlock_SyncSnapshots_Webhook_And_RecoveryKitWithPausedJobsAndNasSecrets()
    {
        var dbPath = Path.Combine(_tempRoot, "v130.db");
        var vaultDir = Path.Combine(_tempRoot, "vault");
        var auditDir = Path.Combine(_tempRoot, "audit");
        var repoDir = Path.Combine(_tempRoot, "repo");
        Directory.CreateDirectory(repoDir);

        using var store = new SqliteMetadataStore(dbPath);
        var vault = new DpapiCredentialVault(vaultDir);
        var engine = new FakeEngine
        {
            RemoteSnapshots = new List<ResticSnapshotItem>
            {
                new("snap-remote-001", "snap-rem", DateTime.UtcNow.AddHours(-4), new() { @"\\nas\share\Docs" }, new() { "job:job-nas" }, "PC1", "User"),
                new("snap-remote-002", "snap-re2", DateTime.UtcNow.AddHours(-1), new() { @"\\nas\share\Docs" }, new() { "job:job-nas" }, "PC1", "User")
            }
        };
        var audit = new AuditLogWriter(auditDir);
        var orch = new BackupOrchestrator(store, vault, engine, new PathValidator(), audit);
        var httpRecorder = new RecordingHttpHandler();
        using var worker = new ResticDesktop.Worker.Worker(NullLogger<ResticDesktop.Worker.Worker>.Instance, store, vault, orch, audit, engine)
        {
            WebhookHttpHandler = httpRecorder
        };
        var client = new DirectWorkerIpc(worker);

        await store.SaveRepositoryAsync(new RepositoryConfig("repo-1", "Vault", BackendKind.Local, repoDir, "pass_repo-1", "{}", null, null));
        vault.StoreSecret("repo-secret-pw", "pass_repo-1");

        // Save NAS task with credentials
        var jobPayload = UiFriendlyHelpers.CreateBackupJobPayload(
            "job-nas", "Team NAS", "repo-1", @"\\192.168.1.50\Share\Docs",
            "weekly", "21:00:00", "Asia/Jakarta", "30d", false, null, true,
            sourceCredentials: new SmbSourceCredentials("nas_reader", "SecretNasPw!"),
            dayOfWeek: (int)DayOfWeek.Friday, useVss: false, limitUploadKbps: 2048, compressionMode: "auto");
        Assert.True((await client.SendCommandAsync(IpcCommands.SaveJob, jobPayload)).Accepted);

        // 1. UnlockRepository
        var unlockResp = await client.SendCommandAsync(IpcCommands.UnlockRepository, new { repository_id = "repo-1" });
        Assert.True(unlockResp.Accepted, unlockResp.Message);
        Assert.Equal(1, engine.UnlockCalls);

        // 2. SyncSnapshots imports both snapshots from storage
        var syncResp = await client.SendCommandAsync(IpcCommands.SyncSnapshots, new { repository_id = "repo-1" });
        Assert.True(syncResp.Accepted, syncResp.Message);
        var storedSnaps = await store.ListSnapshotsAsync("repo-1");
        Assert.Equal(2, storedSnaps.Count);
        Assert.All(storedSnaps, s => Assert.Equal("job-nas", s.JobId));

        // 3. Transient failure classification
        var netFail = new OperationRecord("op-f", null, "job-nas", null, 1, OperationType.Backup, OperationState.Failed, DateTime.UtcNow, DateTime.UtcNow, 1, "Connection timed out to NAS");
        var emptyFail = new OperationRecord("op-e", null, "job-nas", null, 1, OperationType.Backup, OperationState.Failed, DateTime.UtcNow, DateTime.UtcNow, -1, "Source is empty while 'allow_empty' is disabled.");
        Assert.True(ResticDesktop.Worker.Worker.IsTransientBackupFailure(netFail));
        Assert.False(ResticDesktop.Worker.Worker.IsTransientBackupFailure(emptyFail));

        // 4. Webhook settings save + test delivery
        var whSave = await client.SendCommandAsync(IpcCommands.SaveWebhookSettings, new
        {
            enabled = true,
            url = "https://hooks.example.invalid/restic",
            notify_on_failure = true,
            notify_on_success = false
        });
        Assert.True(whSave.Accepted, whSave.Message);
        var whTest = await client.SendCommandAsync(IpcCommands.TestWebhook, new { url = "https://hooks.example.invalid/restic" });
        Assert.True(whTest.Accepted, whTest.Message);
        Assert.Single(httpRecorder.Posts);
        Assert.Contains("Restic Desktop", httpRecorder.Posts[0].Body);

        // 5. Recovery Kit export includes Jobs + NAS source secrets, and import on fresh PC restores tasks safely paused!
        var exportResp = await client.SendCommandAsync(IpcCommands.ExportRecoveryKit, new { export_password = "KitPassword123!" });
        Assert.True(exportResp.Accepted, exportResp.Message);
        using var exportDoc = JsonDocument.Parse(exportResp.DetailsJson!);
        var pkgJson = exportDoc.RootElement.GetProperty("PackageJson").GetString()!;

        // Simulate fresh PC import
        var db2Path = Path.Combine(_tempRoot, "fresh_pc.db");
        var vault2Dir = Path.Combine(_tempRoot, "vault2");
        using var store2 = new SqliteMetadataStore(db2Path);
        var vault2 = new DpapiCredentialVault(vault2Dir);
        var orch2 = new BackupOrchestrator(store2, vault2, engine, new PathValidator(), audit);
        using var worker2 = new ResticDesktop.Worker.Worker(NullLogger<ResticDesktop.Worker.Worker>.Instance, store2, vault2, orch2, audit, engine);
        var client2 = new DirectWorkerIpc(worker2);

        var importResp = await client2.SendCommandAsync(IpcCommands.ImportRecoveryKit, new
        {
            package_json = pkgJson,
            import_password = "KitPassword123!"
        });
        Assert.True(importResp.Accepted, importResp.Message);

        var restoredJob = Assert.Single(await store2.ListJobsAsync());
        Assert.Equal("job-nas", restoredJob.JobId);
        Assert.False(restoredJob.Enabled); // Restored safely paused!
        Assert.NotNull(vault2.RetrieveSecret("src_job-nas")); // NAS source credentials restored!
    }

    [Fact]
    public void JobWizardValidation_RejectsInvalidBandwidthLimit_AndTogglesWeeklyVisibility()
    {
        var vm = new JobWizardViewModel(null)
        {
            DisplayName = "Docs",
            RepositoryId = "repo-1",
            SourcePath = @"D:\Docs",
            ScheduleKind = "weekly",
            LimitUploadKbpsText = "-50"
        };
        Assert.True(vm.IsWeeklySchedule);
        vm.EnterReviewStepCommand.Execute(null);
        Assert.False(vm.IsReviewStep);
        Assert.Contains("Upload limit", vm.StatusMessage);

        vm.LimitUploadKbpsText = "1024";
        vm.EnterReviewStepCommand.Execute(null);
        Assert.True(vm.IsReviewStep);
    }
}
