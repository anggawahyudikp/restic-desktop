using System.IO;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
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

public class AuditRemediationR4Tests : IDisposable
{
    private readonly string _testRoot;
    private readonly string _pinnedResticExe = ResticEngineAdapter.ResolveBundledEnginePath() ?? throw new FileNotFoundException("Bundled restic.exe not found.");
    private const string PinnedResticSha256 = "B0DD1FD21EEA5D8FE1325F55F7118213C21F36DE8A261E04C0624A5AB9FD7830";

    public AuditRemediationR4Tests()
    {
        _testRoot = Path.Combine(Path.GetTempPath(), $"r4_test_{Guid.NewGuid():N}");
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
            // Ignore cleanup failure
        }
    }

    private class LocalBridgeClient : IIpcClient
    {
        private readonly Worker.Worker _worker;
        private readonly MethodInfo _handleMethod;

        public LocalBridgeClient(Worker.Worker worker)
        {
            _worker = worker;
            _handleMethod = typeof(Worker.Worker).GetMethod("HandleIpcCommandAsync", BindingFlags.NonPublic | BindingFlags.Instance)
                           ?? throw new InvalidOperationException("HandleIpcCommandAsync not found");
        }

        public async Task<IpcResponseEnvelope> SendCommandAsync(string command, object? payload = null, string? idempotencyKey = null, CancellationToken ct = default)
        {
            var req = new IpcRequestEnvelope(
                ProtocolVersion: IpcCommands.CurrentProtocolVersion,
                RequestId: Guid.NewGuid().ToString("N"),
                ClientInstanceId: "client-r4-test",
                IdempotencyKey: idempotencyKey ?? Guid.NewGuid().ToString("N"),
                Command: command,
                PayloadJson: payload != null ? JsonSerializer.Serialize(payload) : "{}"
            );

            var task = (Task<IpcResponseEnvelope>)_handleMethod.Invoke(_worker, new object[] { req })!;
            return await task;
        }

        public Task<bool> PingAsync(CancellationToken ct = default) => Task.FromResult(true);
    }

    [Fact]
    public async Task R4_01_Fresh_Repository_Initialized_By_App_Flow_And_First_Backup_Succeeds()
    {
        var dbPath = Path.Combine(_testRoot, "metadata_r4_01.db");
        var repoPath = Path.Combine(_testRoot, "repo_fresh_r4");
        var sourcePath = Path.Combine(_testRoot, "source_fresh_r4");
        var mirrorRoot = Path.Combine(_testRoot, "mirrors_fresh_r4");
        var logsDir = Path.Combine(_testRoot, "logs_fresh_r4");
        var vaultDir = Path.Combine(_testRoot, "vault_fresh_r4");

        Directory.CreateDirectory(sourcePath);
        Directory.CreateDirectory(mirrorRoot);
        Directory.CreateDirectory(logsDir);
        File.WriteAllText(Path.Combine(sourcePath, "dokumen_penting.txt"), "Data awal sebelum backup pertama.");

        using var store = new SqliteMetadataStore(dbPath);
        await store.InitializeAsync();

        var vault = new DpapiCredentialVault(vaultDir);
        var redactor = new SecretRedactor();
        var adapter = new ResticEngineAdapter(_pinnedResticExe, PinnedResticSha256, redactor);
        var pathVal = new PathValidator();
        var auditWriter = new AuditLogWriter(logsDir, redactor);
        var mirrorMgr = new MirrorManager(mirrorRoot, "Inst-R4-01");
        var orchestrator = new BackupOrchestrator(store, vault, adapter, pathVal, auditWriter, mirrorMgr);

        var worker = new Worker.Worker(NullLogger<Worker.Worker>.Instance, store, vault, orchestrator, auditWriter, adapter);
        var bridgeClient = new LocalBridgeClient(worker);

        // 1. Simulasikan pembuatan repository baru melalui ViewModel & IPC (alurnya operator tanpa init manual)
        var repoId = "repo-fresh-01";
        var saveRepoPayload = new
        {
            repository = new
            {
                RepositoryId = repoId,
                Name = "Repositori Baru Otomatis",
                BackendKind = (int)BackendKind.Local,
                EndpointSecureUri = repoPath,
                CapabilitiesJson = "{}"
            },
            password = "PassphraseR4_Fresh2026!",
            init_repository = true
        };

        var repoResp = await bridgeClient.SendCommandAsync(IpcCommands.SaveRepository, saveRepoPayload);
        Assert.True(repoResp.Accepted, $"SaveRepository ditolak: {repoResp.Message}");

        // Verifikasi bahwa restic config benar-benar dibuat di disk oleh alur SaveRepository
        Assert.True(File.Exists(Path.Combine(repoPath, "config")), "Biner restic harus menginisialisasi repository di disk!");

        // 2. Simulasikan pembuatan Job melalui ViewModel & IPC
        var jobId = "job-fresh-01";
        var saveJobPayload = new
        {
            job = new JobConfig(jobId, "Pekerjaan Pertama Operator", repoId, true, 3600, "rev-01"),
            revision = new JobRevision("rev-01", jobId,
                new List<SourceRoot> { new SourceRoot("src-01", "local", sourcePath, "DokumenUtama", null) },
                new List<string>(), new ScheduleConfig("daily", "20:30:00", "UTC", "once"),
                new RetentionPolicy(false, "keep_within", "30d", "this_job"),
                new MirrorConfig(true, true, mirrorRoot, "generation_staging"), false, DateTime.UtcNow)
        };

        var jobResp = await bridgeClient.SendCommandAsync(IpcCommands.SaveJob, saveJobPayload);
        Assert.True(jobResp.Accepted, $"SaveJob ditolak: {jobResp.Message}");

        // 3. Eksekusi Backup Pertama melalui IPC QueueBackup (persis skenario auditor R4)
        var backupResp = await bridgeClient.SendCommandAsync(IpcCommands.QueueBackup, new { job_id = jobId });
        Assert.True(backupResp.Accepted, $"QueueBackup gagal: {backupResp.Message}");
        Assert.Null(backupResp.ErrorCode);

        // 4. Verifikasi snapshot dan mirror dihasilkan
        var snapshots = await adapter.ListSnapshotsAsync(repoPath, "PassphraseR4_Fresh2026!");
        Assert.Single(snapshots);
        Assert.True(File.Exists(Path.Combine(mirrorRoot, jobId, "Latest", "DokumenUtama", "dokumen_penting.txt")));
    }

    [Fact]
    public async Task R4_02_JobWizard_Loads_Available_Repositories_And_SaveJob_Rejects_NonExistent_Repo()
    {
        var dbPath = Path.Combine(_testRoot, "metadata_r4_02.db");
        var vaultDir = Path.Combine(_testRoot, "vault_r4_02");

        using var store = new SqliteMetadataStore(dbPath);
        await store.InitializeAsync();

        var existingRepo = new RepositoryConfig("repo-terdaftar-01", "Repo Sah", BackendKind.Local, @"C:\ValidRepo", null, "{}", null, null);
        await store.SaveRepositoryAsync(existingRepo);

        var vault = new DpapiCredentialVault(vaultDir);
        var redactor = new SecretRedactor();
        var adapter = new ResticEngineAdapter(_pinnedResticExe, PinnedResticSha256, redactor);
        var pathVal = new PathValidator();
        var auditWriter = new AuditLogWriter(_testRoot, redactor);
        var orchestrator = new BackupOrchestrator(store, vault, adapter, pathVal, auditWriter);

        var worker = new Worker.Worker(NullLogger<Worker.Worker>.Instance, store, vault, orchestrator, auditWriter, adapter);
        var bridgeClient = new LocalBridgeClient(worker);

        // 1. Verifikasi penolakan SaveJob jika RepositoryId tidak ditemukan
        var badJobPayload = new
        {
            job = new JobConfig("job-bad", "Bad Job", "repo-ghaib-999", true, 3600, "rev-01"),
            revision = new JobRevision("rev-01", "job-bad", new(), new(), new("daily", "20:30", "UTC", "once"),
                new(false, "keep_within", "30d", "this_job"), new(false, false, null, "generation_staging"), false, DateTime.UtcNow)
        };
        var badJobResp = await bridgeClient.SendCommandAsync(IpcCommands.SaveJob, badJobPayload);
        Assert.False(badJobResp.Accepted);
        Assert.Equal("REPO_NOT_FOUND", badJobResp.ErrorCode);

        // 2. Verifikasi JobWizardViewModel memuat repository melalui IPC ListRepositories
        var jobVm = new JobWizardViewModel(bridgeClient);
        await jobVm.LoadRepositoriesAsync();

        Assert.NotEmpty(jobVm.AvailableRepositories);
        var repoChoice = jobVm.AvailableRepositories.FirstOrDefault(r => r.RepositoryId == "repo-terdaftar-01");
        Assert.NotNull(repoChoice);
        Assert.Equal("repo-terdaftar-01", jobVm.RepositoryId);
    }

    [Fact]
    public async Task R4_04_GetAnalytics_Does_Not_Scan_Remote_Filesystem_And_Uses_Cached_Or_Unknown()
    {
        var dbPath = Path.Combine(_testRoot, "metadata_r4_04.db");
        var vaultDir = Path.Combine(_testRoot, "vault_r4_04");

        using var store = new SqliteMetadataStore(dbPath);
        await store.InitializeAsync();

        // Repositori belum diobservasi (ObservedSizeBytes = null)
        var unobservedRepo = new RepositoryConfig("repo-unobserved", "Unobserved Repo", BackendKind.Smb, @"\\server\share\remote_repo", null, "{}", null, null);
        await store.SaveRepositoryAsync(unobservedRepo);

        var vault = new DpapiCredentialVault(vaultDir);
        var redactor = new SecretRedactor();
        var adapter = new ResticEngineAdapter(_pinnedResticExe, PinnedResticSha256, redactor);
        var pathVal = new PathValidator();
        var auditWriter = new AuditLogWriter(_testRoot, redactor);
        var orchestrator = new BackupOrchestrator(store, vault, adapter, pathVal, auditWriter);

        var worker = new Worker.Worker(NullLogger<Worker.Worker>.Instance, store, vault, orchestrator, auditWriter, adapter);
        var bridgeClient = new LocalBridgeClient(worker);

        // Panggil GetAnalytics
        var analyticsResp = await bridgeClient.SendCommandAsync(IpcCommands.GetAnalytics);
        Assert.True(analyticsResp.Accepted);
        Assert.NotNull(analyticsResp.DetailsJson);

        using var doc = JsonDocument.Parse(analyticsResp.DetailsJson);
        var root = doc.RootElement;

        // Verifikasi tidak ada scan disk palsu dan status tampil sebagai Belum diobservasi
        Assert.False(root.GetProperty("HasObservedSize").GetBoolean());
        Assert.Equal("Not observed yet", root.GetProperty("FormattedRepositorySize").GetString());
        Assert.Equal("Baseline unavailable", root.GetProperty("NetDeltaFormatted").GetString());
    }

    [Fact]
    public async Task R4_06_Unsupported_Command_Rejected_With_Error_Contract()
    {
        var dbPath = Path.Combine(_testRoot, "metadata_r4_06.db");
        var vaultDir = Path.Combine(_testRoot, "vault_r4_06");

        using var store = new SqliteMetadataStore(dbPath);
        await store.InitializeAsync();

        var vault = new DpapiCredentialVault(vaultDir);
        var redactor = new SecretRedactor();
        var adapter = new ResticEngineAdapter(_pinnedResticExe, PinnedResticSha256, redactor);
        var pathVal = new PathValidator();
        var auditWriter = new AuditLogWriter(_testRoot, redactor);
        var orchestrator = new BackupOrchestrator(store, vault, adapter, pathVal, auditWriter);

        var worker = new Worker.Worker(NullLogger<Worker.Worker>.Instance, store, vault, orchestrator, auditWriter, adapter);
        var handleMethod = typeof(Worker.Worker).GetMethod("HandleIpcCommandAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;

        // 1. Kirim command yang tidak didukung (persis seperti skenario auditor R4: AuditUnsupportedCommand)
        var unsuppReq = new IpcRequestEnvelope(1, "req-1", "client-1", "idemp-1", "AuditUnsupportedCommand", "{}");
        var unsuppResp = await (Task<IpcResponseEnvelope>)handleMethod.Invoke(worker, new object[] { unsuppReq })!;
        Assert.False(unsuppResp.Accepted);
        Assert.Equal("UNSUPPORTED_COMMAND", unsuppResp.ErrorCode);
        Assert.Contains("not supported", unsuppResp.Message);

        // 2. Kirim versi protokol yang tidak didukung
        var badProtoReq = new IpcRequestEnvelope(99, "req-2", "client-1", "idemp-2", IpcCommands.GetOverview, "{}");
        var badProtoResp = await (Task<IpcResponseEnvelope>)handleMethod.Invoke(worker, new object[] { badProtoReq })!;
        Assert.False(badProtoResp.Accepted);
        Assert.Equal("INVALID_PROTOCOL_VERSION", badProtoResp.ErrorCode);

        // 3. Kirim Ping (harus sukses dengan status ONLINE)
        var pingReq = new IpcRequestEnvelope(1, "req-3", "client-1", "idemp-3", IpcCommands.Ping, "{}");
        var pingResp = await (Task<IpcResponseEnvelope>)handleMethod.Invoke(worker, new object[] { pingReq })!;
        Assert.True(pingResp.Accepted);
        Assert.Null(pingResp.ErrorCode);
        Assert.Contains("responsive", pingResp.Message);
    }
}
