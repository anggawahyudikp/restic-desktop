using System.IO;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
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

public class AuditRemediationR6Tests : IDisposable
{
    private readonly string _testRoot;
    private readonly string _pinnedResticExe = ResticEngineAdapter.ResolveBundledEnginePath()
                                                ?? throw new FileNotFoundException("Bundled restic.exe not found.");
    private const string PinnedResticSha256 = "B0DD1FD21EEA5D8FE1325F55F7118213C21F36DE8A261E04C0624A5AB9FD7830";

    public AuditRemediationR6Tests()
    {
        // Note: Path.GetTempPath() resides under C:\Users\<user>\AppData\Local\Temp\...,
        // exercising protected Windows OS ancestor directories (C\Users).
        _testRoot = Path.Combine(Path.GetTempPath(), $"r6_test_{Guid.NewGuid():N}");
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
            // Best-effort temp cleanup
        }
    }

    private sealed class LocalBridgeClient : IIpcClient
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
                ClientInstanceId: "client-r6-test",
                IdempotencyKey: idempotencyKey ?? Guid.NewGuid().ToString("N"),
                Command: command,
                PayloadJson: payload != null ? JsonSerializer.Serialize(payload) : "{}"
            );

            var task = (Task<IpcResponseEnvelope>)_handleMethod.Invoke(_worker, new object[] { req })!;
            return await task;
        }

        public Task<bool> PingAsync(CancellationToken ct = default) => Task.FromResult(true);
    }

    private (SqliteMetadataStore Store, DpapiCredentialVault Vault, ResticEngineAdapter Engine, AuditLogWriter Audit, BackupOrchestrator Orch, Worker.Worker Worker, LocalBridgeClient Client)
        CreateHarness(string subDirName, IResticEngineAdapter? customEngine = null, ICredentialVault? customVault = null)
    {
        var baseDir = Path.Combine(_testRoot, subDirName);
        var paths = new Worker.WorkerPathsOptions(
            Path.Combine(baseDir, "data"),
            Path.Combine(baseDir, "vault"),
            Path.Combine(baseDir, "reports"),
            Path.Combine(baseDir, "exports"));
        Directory.CreateDirectory(paths.DataDirectory);
        Directory.CreateDirectory(paths.VaultDirectory);
        Directory.CreateDirectory(paths.ReportsDirectory);
        Directory.CreateDirectory(paths.ExportsDirectory);

        var store = new SqliteMetadataStore(Path.Combine(paths.DataDirectory, "metadata.db"));
        store.InitializeAsync().GetAwaiter().GetResult();

        var redactor = new SecretRedactor();
        var engine = new ResticEngineAdapter(_pinnedResticExe, PinnedResticSha256, redactor);
        var effectiveEngine = customEngine ?? engine;
        var vault = customVault as DpapiCredentialVault ?? new DpapiCredentialVault(paths.VaultDirectory);
        var effectiveVault = customVault ?? vault;
        var audit = new AuditLogWriter(Path.Combine(baseDir, "logs"), redactor);
        var orch = new BackupOrchestrator(store, effectiveVault, effectiveEngine, new PathValidator(), audit);
        var worker = new Worker.Worker(NullLogger<Worker.Worker>.Instance, store, effectiveVault, orch, audit, effectiveEngine, null, paths);
        var client = new LocalBridgeClient(worker);
        return (store, vault, engine, audit, orch, worker, client);
    }

    private static string ComputeFileSha256(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(fs));
    }

    [Fact]
    public async Task R6_01_FullRestore_Through_ViewModel_And_Worker_Succeeds_Under_Users_Path()
    {
        var (store, _, _, _, _, worker, client) = CreateHarness("r6_01_single");
        using var _ = store;
        using var __ = worker;

        var repoDir = Path.Combine(_testRoot, "repo_r6_01");
        var sourceDir = Path.Combine(_testRoot, "src_r6_01");
        var subDir = Path.Combine(sourceDir, "nested");
        var targetDir = Path.Combine(_testRoot, "restore_out_r6_01");
        Directory.CreateDirectory(subDir);

        var file1 = Path.Combine(sourceDir, "dokumen_utama.txt");
        var file2 = Path.Combine(subDir, "catatan_r6_unicode_αβγ.txt");
        await File.WriteAllTextAsync(file1, "Konten penting R6-01 utama 2026.");
        await File.WriteAllTextAsync(file2, "Konten bersarang Unicode αβγ R6-01.");

        var repoVm = new RepositoryWizardViewModel(null, null, client)
        {
            RepositoryName = "Repo R6-01",
            LocalDirectoryPath = repoDir,
            RepositoryPassword = "PasswordR6_01!",
            RepositoryPasswordConfirm = "PasswordR6_01!",
            InitializeNewRepository = true
        };
        Assert.True(await repoVm.SaveRepositoryToStorageAsync());

        var savedRepo = (await store.ListRepositoriesAsync()).Single();
        var jobVm = new JobWizardViewModel(client)
        {
            DisplayName = "Job R6-01 Users Path",
            RepositoryId = savedRepo.RepositoryId,
            SourcePath = sourceDir,
            ScheduleTime = "20:30:00",
            TimezoneId = "UTC",
            EnableMirror = false
        };
        await jobVm.SaveJobAsync();

        var savedJob = (await store.ListJobsAsync()).Single();
        var bkpResp = await client.SendCommandAsync(IpcCommands.QueueBackup, new { job_id = savedJob.JobId });
        Assert.True(bkpResp.Accepted, bkpResp.Message);

        // Execute restore strictly through RestoreJobViewModel -> Worker IPC -> BackupOrchestrator
        var restoreVm = new RestoreJobViewModel(client, savedJob.JobId, savedJob.DisplayName);
        await restoreVm.LoadSnapshotsAsync();
        Assert.Single(restoreVm.Snapshots);

        restoreVm.SelectedSnapshot = restoreVm.Snapshots.First();
        restoreVm.TargetDirectory = targetDir;
        await restoreVm.ExecuteRestoreAsync();

        Assert.True(restoreVm.IsSuccess, restoreVm.StatusMessage);

        var restoreOps = (await store.ListOperationsAsync(10)).Where(o => o.OperationType == OperationType.Restore).ToList();
        Assert.Single(restoreOps);
        Assert.Equal(OperationState.Success, restoreOps[0].State);
        Assert.Equal(0, restoreOps[0].ExitCode);

        var restoredFile1 = Path.Combine(targetDir, "dokumen_utama.txt");
        var restoredFile2 = Path.Combine(targetDir, "nested", "catatan_r6_unicode_αβγ.txt");
        Assert.True(File.Exists(restoredFile1));
        Assert.True(File.Exists(restoredFile2));
        Assert.Equal(ComputeFileSha256(file1), ComputeFileSha256(restoredFile1));
        Assert.Equal(ComputeFileSha256(file2), ComputeFileSha256(restoredFile2));
        // Protected OS ancestor tree should NOT be recreated inside targetDirectory for single source root
        Assert.False(Directory.Exists(Path.Combine(targetDir, "C", "Users")));
    }

    [Fact]
    public async Task R6_01_MultiRoot_And_Subset_Selection_Restore_Maps_Correctly()
    {
        var (store, _, _, _, _, worker, client) = CreateHarness("r6_01_multi_subset");
        using var _ = store;
        using var __ = worker;

        var repoDir = Path.Combine(_testRoot, "repo_r6_multi");
        var srcA = Path.Combine(_testRoot, "src_A");
        var srcB = Path.Combine(_testRoot, "src_B");
        Directory.CreateDirectory(Path.Combine(srcA, "kept"));
        Directory.CreateDirectory(srcB);

        var a1 = Path.Combine(srcA, "kept", "only_me.txt");
        var a2 = Path.Combine(srcA, "skip_me.txt");
        var b1 = Path.Combine(srcB, "b_data.txt");
        await File.WriteAllTextAsync(a1, "Include target content");
        await File.WriteAllTextAsync(a2, "Should not be restored on subset");
        await File.WriteAllTextAsync(b1, "Root B content");

        var repoResp = await client.SendCommandAsync(IpcCommands.SaveRepository, new
        {
            repository = new
            {
                RepositoryId = "repo-multi-r6",
                Name = "Repo Multi",
                BackendKind = (int)BackendKind.Local,
                EndpointSecureUri = repoDir,
                CapabilitiesJson = "{}"
            },
            password = "PasswordMultiR6!",
            init_repository = true
        });
        Assert.True(repoResp.Accepted, repoResp.Message);

        var jobId = "job-multi-r6";
        var saveJobResp = await client.SendCommandAsync(IpcCommands.SaveJob, new
        {
            job = new JobConfig(jobId, "Job Multi Root", "repo-multi-r6", true, 3600, "rev-01"),
            revision = new JobRevision(
                "rev-01",
                jobId,
                new List<SourceRoot>
                {
                    new("s1", "local", srcA, "Kantor", null),
                    new("s2", "local", srcB, "Pribadi", null)
                },
                new List<string>(),
                new ScheduleConfig("daily", "20:30:00", "UTC", "once"),
                new RetentionPolicy(false, "keep_within", "30d", "this_job"),
                new MirrorConfig(false, false, null, "generation_staging"),
                false,
                DateTime.UtcNow)
        });
        Assert.True(saveJobResp.Accepted, saveJobResp.Message);

        var bkpResp = await client.SendCommandAsync(IpcCommands.QueueBackup, new { job_id = jobId });
        Assert.True(bkpResp.Accepted, bkpResp.Message);

        // 1. Full multi-root restore via ViewModel -> Target\Kantor & Target\Pribadi
        var targetFull = Path.Combine(_testRoot, "restore_multi_full");
        var vmFull = new RestoreJobViewModel(client, jobId, "Job Multi Root");
        await vmFull.LoadSnapshotsAsync();
        vmFull.TargetDirectory = targetFull;
        await vmFull.ExecuteRestoreAsync();
        Assert.True(vmFull.IsSuccess, vmFull.StatusMessage);
        Assert.True(File.Exists(Path.Combine(targetFull, "Kantor", "kept", "only_me.txt")));
        Assert.True(File.Exists(Path.Combine(targetFull, "Kantor", "skip_me.txt")));
        Assert.True(File.Exists(Path.Combine(targetFull, "Pribadi", "b_data.txt")));

        // 2. Subset restore targeting single specific file inside srcA via SelectedSubPathsText
        var targetSubset = Path.Combine(_testRoot, "restore_multi_subset");
        var vmSubset = new RestoreJobViewModel(client, jobId, "Job Multi Root");
        await vmSubset.LoadSnapshotsAsync();
        vmSubset.TargetDirectory = targetSubset;
        vmSubset.SelectedSubPathsText = a1;
        await vmSubset.ExecuteRestoreAsync();
        Assert.True(vmSubset.IsSuccess, vmSubset.StatusMessage);
        Assert.True(File.Exists(Path.Combine(targetSubset, "Kantor", "kept", "only_me.txt")));
        Assert.False(File.Exists(Path.Combine(targetSubset, "Kantor", "skip_me.txt")));
        Assert.False(File.Exists(Path.Combine(targetSubset, "Pribadi", "b_data.txt")));
    }

    [Fact]
    public async Task R6_01_Genuine_Restore_Failure_Never_Masked_As_Success()
    {
        var (store, _, _, _, _, worker, client) = CreateHarness("r6_01_fail");
        using var _ = store;
        using var __ = worker;

        var repoDir = Path.Combine(_testRoot, "repo_r6_fail");
        var srcDir = Path.Combine(_testRoot, "src_r6_fail");
        var targetDir = Path.Combine(_testRoot, "out_r6_fail");
        Directory.CreateDirectory(srcDir);
        await File.WriteAllTextAsync(Path.Combine(srcDir, "a.txt"), "hello");

        await client.SendCommandAsync(IpcCommands.SaveRepository, new
        {
            repository = new
            {
                RepositoryId = "repo-fail",
                Name = "Repo Fail",
                BackendKind = (int)BackendKind.Local,
                EndpointSecureUri = repoDir,
                CapabilitiesJson = "{}"
            },
            password = "PasswordR6Fail!",
            init_repository = true
        });
        await client.SendCommandAsync(IpcCommands.SaveJob, new
        {
            job = new JobConfig("job-fail", "Job Fail", "repo-fail", true, 3600, "rev-01"),
            revision = new JobRevision("rev-01", "job-fail",
                new List<SourceRoot> { new("s1", "local", srcDir, "Src", null) },
                new(), new("daily", "20:30:00", "UTC", "once"),
                new(false, "keep_within", "30d", "this_job"),
                new(false, false, null, "generation_staging"), false, DateTime.UtcNow)
        });

        var restoreVm = new RestoreJobViewModel(client, "job-fail", "Job Fail");
        restoreVm.Snapshots.Add(new SnapshotItemViewModel
        {
            SnapshotId = "deadbeef00000000",
            ShortId = "deadbeef",
            FormattedTime = "2026-11-23 12:00:00",
            PathsSummary = srcDir,
            SizeSummary = "10 B"
        });
        restoreVm.SelectedSnapshot = restoreVm.Snapshots.First();
        restoreVm.TargetDirectory = targetDir;
        await restoreVm.ExecuteRestoreAsync();

        Assert.False(restoreVm.IsSuccess);
        Assert.Contains("failed", restoreVm.StatusMessage, StringComparison.OrdinalIgnoreCase);

        var op = (await store.ListOperationsAsync(10)).Single();
        Assert.Equal(OperationState.Failed, op.State);
        Assert.NotEqual(0, op.ExitCode);
    }

    [Fact]
    public async Task R6_02_Concurrent_SameIdempotencyKey_Creates_Single_Backup_And_Rejects_Mismatched_Payload()
    {
        var (store, _, engine, _, _, worker, client) = CreateHarness("r6_02_conc");
        using var _ = store;
        using var __ = worker;

        var repoDir = Path.Combine(_testRoot, "repo_r6_02");
        var srcDir = Path.Combine(_testRoot, "src_r6_02");
        Directory.CreateDirectory(srcDir);
        await File.WriteAllTextAsync(Path.Combine(srcDir, "conc.txt"), "Concurrent idempotency payload");

        await client.SendCommandAsync(IpcCommands.SaveRepository, new
        {
            repository = new
            {
                RepositoryId = "repo-conc",
                Name = "Repo Conc",
                BackendKind = (int)BackendKind.Local,
                EndpointSecureUri = repoDir,
                CapabilitiesJson = "{}"
            },
            password = "PasswordConcR6!",
            init_repository = true
        });
        var saveJob1 = await client.SendCommandAsync(IpcCommands.SaveJob, new
        {
            job = new JobConfig("job-conc-1", "Job Conc 1", "repo-conc", true, 3600, "rev-conc-1"),
            revision = new JobRevision("rev-conc-1", "job-conc-1",
                new List<SourceRoot> { new("s1", "local", srcDir, "Src", null) },
                new(), new("daily", "20:30:00", "UTC", "once"),
                new(false, "keep_within", "30d", "this_job"),
                new(false, false, null, "generation_staging"), false, DateTime.UtcNow)
        });
        Assert.True(saveJob1.Accepted, saveJob1.Message);
        var saveJob2 = await client.SendCommandAsync(IpcCommands.SaveJob, new
        {
            job = new JobConfig("job-conc-2", "Job Conc 2", "repo-conc", true, 3600, "rev-conc-2"),
            revision = new JobRevision("rev-conc-2", "job-conc-2",
                new List<SourceRoot> { new("s1", "local", srcDir, "Src", null) },
                new(), new("daily", "20:30:00", "UTC", "once"),
                new(false, "keep_within", "30d", "this_job"),
                new(false, false, null, "generation_staging"), false, DateTime.UtcNow)
        });
        Assert.True(saveJob2.Accepted, saveJob2.Message);

        const string sharedKey = "r6-conc-key-001";
        var responses = await Task.WhenAll(
            Task.Run(() => client.SendCommandAsync(IpcCommands.QueueBackup, new { job_id = "job-conc-1" }, sharedKey)),
            Task.Run(() => client.SendCommandAsync(IpcCommands.QueueBackup, new { job_id = "job-conc-1" }, sharedKey)),
            Task.Run(() => client.SendCommandAsync(IpcCommands.QueueBackup, new { job_id = "job-conc-1" }, sharedKey)));

        Assert.All(responses, r => Assert.True(r.Accepted, r.Message));
        var opIds = responses.Select(r => r.OperationId).Distinct().ToList();
        Assert.Single(opIds);
        Assert.False(string.IsNullOrWhiteSpace(opIds[0]));

        var ops = await store.ListOperationsAsync(20);
        Assert.Single(ops);
        Assert.Equal(opIds[0], ops[0].OperationId);

        var snaps = await engine.ListSnapshotsAsync(repoDir, "PasswordConcR6!");
        Assert.Single(snaps);

        // Same key with DIFFERENT payload must be strictly rejected
        var mismatchResp = await client.SendCommandAsync(IpcCommands.QueueBackup, new { job_id = "job-conc-2" }, sharedKey);
        Assert.False(mismatchResp.Accepted);
        Assert.Equal("IDEMPOTENCY_PAYLOAD_MISMATCH", mismatchResp.ErrorCode);
    }

    private sealed class GatedEngineAdapter : IResticEngineAdapter
    {
        private readonly IResticEngineAdapter _inner;
        public TaskCompletionSource<bool> BackupEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> ReleaseBackup { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int BackupCalls { get; private set; }

        public GatedEngineAdapter(IResticEngineAdapter inner) => _inner = inner;
        public string EnginePath => _inner.EnginePath;
        public string ExpectedSha256 => _inner.ExpectedSha256;
        public bool VerifyEngineBinary(out string versionString, out string error) => _inner.VerifyEngineBinary(out versionString, out error);
        public Task<ResticExecutionResult> InitRepositoryAsync(string repositoryUri, string password, Dictionary<string, string>? envVars = null, CancellationToken ct = default)
            => _inner.InitRepositoryAsync(repositoryUri, password, envVars, ct);

        public async Task<ResticExecutionResult> BackupAsync(string repositoryUri, string password, IEnumerable<string> sourcePaths, IEnumerable<string> tags, IEnumerable<string>? excludes = null, Dictionary<string, string>? envVars = null, Action<string>? onProgressJson = null, string? diskLogPath = null, string? diskStderrPath = null, CancellationToken ct = default)
        {
            BackupCalls++;
            BackupEntered.TrySetResult(true);
            await ReleaseBackup.Task;
            return await _inner.BackupAsync(repositoryUri, password, sourcePaths, tags, excludes, envVars, onProgressJson, diskLogPath, diskStderrPath, ct);
        }

        public Task<List<ResticSnapshotItem>> ListSnapshotsAsync(string repositoryUri, string password, IEnumerable<string>? tags = null, Dictionary<string, string>? envVars = null, CancellationToken ct = default)
            => _inner.ListSnapshotsAsync(repositoryUri, password, tags, envVars, ct);
        public Task<List<ResticSnapshotNode>> ListSnapshotFilesAsync(string repositoryUri, string password, string snapshotId, Dictionary<string, string>? envVars = null, CancellationToken ct = default)
            => _inner.ListSnapshotFilesAsync(repositoryUri, password, snapshotId, envVars, ct);
        public Task<ResticExecutionResult> RestoreSnapshotAsync(string repositoryUri, string password, string snapshotId, string targetDir, IEnumerable<string>? includePaths = null, Dictionary<string, string>? envVars = null, CancellationToken ct = default)
            => _inner.RestoreSnapshotAsync(repositoryUri, password, snapshotId, targetDir, includePaths, envVars, ct);
        public Task<ResticExecutionResult> ForgetAndPruneAsync(string repositoryUri, string password, IEnumerable<string> snapshotIdsToForget, bool executePrune, Dictionary<string, string>? envVars = null, CancellationToken ct = default)
            => _inner.ForgetAndPruneAsync(repositoryUri, password, snapshotIdsToForget, executePrune, envVars, ct);
        public Task<ResticExecutionResult> CheckRepositoryAsync(string repositoryUri, string password, bool readDataSubset = false, Dictionary<string, string>? envVars = null, CancellationToken ct = default)
            => _inner.CheckRepositoryAsync(repositoryUri, password, readDataSubset, envVars, ct);
    }

    [Fact]
    public async Task R6_02_InProgress_Retry_And_CrashRecovery_Scenarios()
    {
        var realEngine = new ResticEngineAdapter(_pinnedResticExe, PinnedResticSha256, new SecretRedactor());
        var gatedEngine = new GatedEngineAdapter(realEngine);
        var (store, _, _, _, _, worker, client) = CreateHarness("r6_02_inflight", customEngine: gatedEngine);
        using var _ = store;
        using var __ = worker;

        var repoDir = Path.Combine(_testRoot, "repo_r6_inflight");
        var srcDir = Path.Combine(_testRoot, "src_r6_inflight");
        Directory.CreateDirectory(srcDir);
        await File.WriteAllTextAsync(Path.Combine(srcDir, "d.txt"), "Inflight & crash recovery");

        await client.SendCommandAsync(IpcCommands.SaveRepository, new
        {
            repository = new
            {
                RepositoryId = "repo-inf",
                Name = "Repo Inf",
                BackendKind = (int)BackendKind.Local,
                EndpointSecureUri = repoDir,
                CapabilitiesJson = "{}"
            },
            password = "PasswordInfR6!",
            init_repository = true
        });
        await client.SendCommandAsync(IpcCommands.SaveJob, new
        {
            job = new JobConfig("job-inf", "Job Inf", "repo-inf", true, 3600, "rev-01"),
            revision = new JobRevision("rev-01", "job-inf",
                new List<SourceRoot> { new("s1", "local", srcDir, "Src", null) },
                new(), new("daily", "20:30:00", "UTC", "once"),
                new(false, "keep_within", "30d", "this_job"),
                new(false, false, null, "generation_staging"), false, DateTime.UtcNow)
        });

        // A. Retry arriving while operation is IN_PROGRESS in engine
        const string inflightKey = "key-inflight-01";
        var task1 = client.SendCommandAsync(IpcCommands.QueueBackup, new { job_id = "job-inf" }, inflightKey);
        await gatedEngine.BackupEntered.Task;

        var task2 = client.SendCommandAsync(IpcCommands.QueueBackup, new { job_id = "job-inf" }, inflightKey);
        await Task.Delay(100);
        Assert.False(task2.IsCompleted, "Retry duplicate saat in-progress harus menunggu hasil operasi yang sama, bukan menghasilkan eksekusi baru.");

        gatedEngine.ReleaseBackup.TrySetResult(true);
        var res1 = await task1;
        var res2 = await task2;

        Assert.True(res1.Accepted);
        Assert.True(res2.Accepted);
        Assert.Equal(res1.OperationId, res2.OperationId);
        Assert.Equal(1, gatedEngine.BackupCalls);

        // B. Crash BEFORE OperationRecord was written (IN_PROGRESS claim with no matching OperationRecord)
        var crashPayloadJson = JsonSerializer.Serialize(new { job_id = "job-inf" });
        var hashMethod = typeof(Worker.Worker).GetMethod("ComputeCanonicalPayloadHash", BindingFlags.NonPublic | BindingFlags.Static)!;
        var payloadHash = (string)hashMethod.Invoke(null, new object?[] { crashPayloadJson })!;

        await store.TryClaimIdempotencyKeyAsync("key-crash-before-op", IpcCommands.QueueBackup, payloadHash, "op_ghost_crash");

        // C. Crash AFTER snapshot & OperationRecord Success saved, BEFORE idempotency COMPLETED saved
        var postSnapPayloadJson = JsonSerializer.Serialize(new { job_id = "job-inf" });
        var postSnapHash = (string)hashMethod.Invoke(null, new object?[] { postSnapPayloadJson })!;
        await store.TryClaimIdempotencyKeyAsync("key-crash-after-snap", IpcCommands.QueueBackup, postSnapHash, "op_snap_saved_crash");
        await store.SaveOperationAsync(new OperationRecord(
            "op_snap_saved_crash", null, "job-inf", null, 1, OperationType.Backup,
            OperationState.Success, DateTime.UtcNow.AddMinutes(-2), DateTime.UtcNow.AddMinutes(-1), 0, null));

        // D. Crash MID-OPERATION (OperationRecord stuck Running)
        await store.TryClaimIdempotencyKeyAsync("key-crash-mid-op", IpcCommands.QueueBackup, postSnapHash, "op_mid_running_crash");
        await store.SaveOperationAsync(new OperationRecord(
            "op_mid_running_crash", null, "job-inf", null, 1, OperationType.Backup,
            OperationState.Running, DateTime.UtcNow.AddMinutes(-2), null, null, null));

        // Simulate worker restart triggering Startup Reconciliation
        var baseDir = Path.Combine(_testRoot, "r6_02_inflight");
        var restartPaths = new Worker.WorkerPathsOptions(
            Path.Combine(baseDir, "data"),
            Path.Combine(baseDir, "vault"),
            Path.Combine(baseDir, "reports"),
            Path.Combine(baseDir, "exports"));
        var auditRestart = new AuditLogWriter(Path.Combine(baseDir, "logs"), new SecretRedactor());
        var orchRestart = new BackupOrchestrator(store, new DpapiCredentialVault(restartPaths.VaultDirectory), realEngine, new PathValidator(), auditRestart);
        using var restartedWorker = new Worker.Worker(
            NullLogger<Worker.Worker>.Instance, store, new DpapiCredentialVault(restartPaths.VaultDirectory),
            orchRestart, auditRestart, realEngine, null, restartPaths, "inst-r6-crash-rec");

        var reconcileMethod = typeof(Worker.Worker).GetMethod("PerformStartupReconciliationAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        await (Task)reconcileMethod.Invoke(restartedWorker, new object[] { CancellationToken.None })!;

        var restartClient = new LocalBridgeClient(restartedWorker);

        // Retry C (after snapshot/success): returns exact same OperationId without re-running backup!
        var retryAfterSnap = await restartClient.SendCommandAsync(IpcCommands.QueueBackup, new { job_id = "job-inf" }, "key-crash-after-snap");
        Assert.True(retryAfterSnap.Accepted);
        Assert.Equal("op_snap_saved_crash", retryAfterSnap.OperationId);

        // Retry D (mid-operation interrupted): returns honest Interrupted failure on exact same OperationId!
        var retryMidOp = await restartClient.SendCommandAsync(IpcCommands.QueueBackup, new { job_id = "job-inf" }, "key-crash-mid-op");
        Assert.False(retryMidOp.Accepted);
        Assert.Equal("OPERATION_INTERRUPTED", retryMidOp.ErrorCode);
        Assert.Equal("op_mid_running_crash", retryMidOp.OperationId);

        // Retry B (before any OperationRecord): lock released cleanly, retry runs once & succeeds!
        var opsBeforeB = (await store.ListOperationsAsync(50)).Count;
        var retryBeforeOp = await restartClient.SendCommandAsync(IpcCommands.QueueBackup, new { job_id = "job-inf" }, "key-crash-before-op");
        Assert.True(retryBeforeOp.Accepted, retryBeforeOp.Message);
        var opsAfterB = (await store.ListOperationsAsync(50)).Count;
        Assert.Equal(opsBeforeB + 1, opsAfterB);
    }

    [Fact]
    public async Task R6_03_Report_And_Analytics_Match_Across_All_Schedule_And_Outcome_Cases()
    {
        var dbPath = Path.Combine(_testRoot, "r6_03.db");
        var repDir = Path.Combine(_testRoot, "reports_r6_03");
        Directory.CreateDirectory(repDir);

        using var store = new SqliteMetadataStore(dbPath);
        await store.InitializeAsync();

        await store.SaveRepositoryAsync(new RepositoryConfig("repo-r6", "Repo R6", BackendKind.Local, @"C:\RepoR6", null, "{}", null, null));

        var pStart = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        var pEnd = new DateTime(2026, 11, 8, 0, 0, 0, DateTimeKind.Utc); // 7 days in UTC
        var fixedNow = new DateTime(2026, 11, 10, 0, 0, 0, DateTimeKind.Utc);

        // 1. Job dengan record hilang penuh selama 7 hari (0 occurrences tercatat -> 7 Missed)
        await store.SaveJobAsync(
            new JobConfig("job-missing", "Job Missing", "repo-r6", true, 3600, "rev-m1"),
            new JobRevision("rev-m1", "job-missing", new(), new(), new("daily", "10:00:00", "UTC", "once"),
                new(false, "keep_within", "30d", "this_job"), new(false, false, null, "generation_staging"), false, pStart));

        // 2. Job baru (effectiveFrom 2 hari sebelum periodEnd -> hanya 2 expected, 0 missed karena kedua hari sukses)
        var newStart = new DateTime(2026, 11, 6, 0, 0, 0, DateTimeKind.Utc);
        await store.SaveJobAsync(
            new JobConfig("job-new", "Job New", "repo-r6", true, 3600, "rev-n1"),
            new JobRevision("rev-n1", "job-new", new(), new(), new("daily", "10:00:00", "UTC", "once"),
                new(false, "keep_within", "30d", "this_job"), new(false, false, null, "generation_staging"), false, newStart));
        var n1 = await store.GetOrCreateOccurrenceAsync("job-new", new DateTime(2026, 11, 6, 10, 0, 0, DateTimeKind.Utc), OccurrenceType.Scheduled);
        await store.UpdateOccurrenceStatusAsync(n1.OccurrenceId, OccurrenceStatus.Success, "op-n1");
        var n2 = await store.GetOrCreateOccurrenceAsync("job-new", new DateTime(2026, 11, 7, 10, 0, 0, DateTimeKind.Utc), OccurrenceType.Scheduled);
        await store.UpdateOccurrenceStatusAsync(n2.OccurrenceId, OccurrenceStatus.Success, "op-n2");

        // 3. Job di-pause setelah 2 hari aktif: Nov 1-2 daily, Nov 3 dst paused -> expected hanya 2 (tidak ada miss selama pause)
        await store.SaveJobAsync(
            new JobConfig("job-paused", "Job Paused", "repo-r6", false, 3600, "rev-p1"),
            new JobRevision("rev-p1", "job-paused", new(), new(), new("daily", "10:00:00", "UTC", "once"),
                new(false, "keep_within", "30d", "this_job"), new(false, false, null, "generation_staging"), false, pStart));
        await store.SaveJobAsync(
            new JobConfig("job-paused", "Job Paused", "repo-r6", false, 3600, "rev-p2"),
            new JobRevision("rev-p2", "job-paused", new(), new(), new("paused", "10:00:00", "UTC", "once"),
                new(false, "keep_within", "30d", "this_job"), new(false, false, null, "generation_staging"), false, new DateTime(2026, 11, 3, 0, 0, 0, DateTimeKind.Utc)));
        var p1 = await store.GetOrCreateOccurrenceAsync("job-paused", new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc), OccurrenceType.Scheduled);
        await store.UpdateOccurrenceStatusAsync(p1.OccurrenceId, OccurrenceStatus.Success, "op-p1");

        // 4. Perubahan schedule + retry + mirror gagal (backup sukses) + manual run
        // Nov 1..4 08:00 UTC, mulai Nov 5 00:00 UTC berubah menjadi 20:00 UTC
        await store.SaveJobAsync(
            new JobConfig("job-complex", "Job Complex", "repo-r6", true, 3600, "rev-c1"),
            new JobRevision("rev-c1", "job-complex", new(), new(), new("daily", "08:00:00", "UTC", "once"),
                new(false, "keep_within", "30d", "this_job"), new(true, true, @"C:\MirrorC", "generation_staging"), false, pStart));
        await store.SaveJobAsync(
            new JobConfig("job-complex", "Job Complex", "repo-r6", true, 3600, "rev-c2"),
            new JobRevision("rev-c2", "job-complex", new(), new(), new("daily", "20:00:00", "UTC", "once"),
                new(false, "keep_within", "30d", "this_job"), new(true, true, @"C:\MirrorC", "generation_staging"), false, new DateTime(2026, 11, 5, 0, 0, 0, DateTimeKind.Utc)));

        // Nov 1 (08:00): Retry (attempt 1 failed -> attempt 2 success on same OccurrenceId) => Success!
        var c1 = await store.GetOrCreateOccurrenceAsync("job-complex", new DateTime(2026, 11, 1, 8, 0, 0, DateTimeKind.Utc), OccurrenceType.Scheduled);
        await store.SaveOperationAsync(new OperationRecord("op-c1-a1", null, "job-complex", c1.OccurrenceId, 1, OperationType.Backup, OperationState.Failed,
            new DateTime(2026, 11, 1, 8, 0, 0, DateTimeKind.Utc), new DateTime(2026, 11, 1, 8, 0, 10, DateTimeKind.Utc), 1, "Transient"));
        await store.SaveOperationPhaseAsync(new OperationPhaseRecord("ph-c1-a1", "op-c1-a1", PhaseName.Backup, PhaseResult.Failed,
            new DateTime(2026, 11, 1, 8, 0, 0, DateTimeKind.Utc), new DateTime(2026, 11, 1, 8, 0, 10, DateTimeKind.Utc), "Transient"));
        await store.SaveOperationAsync(new OperationRecord("op-c1-a2", null, "job-complex", c1.OccurrenceId, 2, OperationType.Backup, OperationState.Success,
            new DateTime(2026, 11, 1, 8, 5, 0, DateTimeKind.Utc), new DateTime(2026, 11, 1, 8, 5, 25, DateTimeKind.Utc), 0, null));
        await store.SaveOperationPhaseAsync(new OperationPhaseRecord("ph-c1-a2", "op-c1-a2", PhaseName.Backup, PhaseResult.Success,
            new DateTime(2026, 11, 1, 8, 5, 0, DateTimeKind.Utc), new DateTime(2026, 11, 1, 8, 5, 25, DateTimeKind.Utc), null));
        await store.UpdateOccurrenceStatusAsync(c1.OccurrenceId, OccurrenceStatus.Success, "op-c1-a2");

        // Nov 5 (20:00, new schedule): Backup SUKSES tapi Mirror GAGAL (Aggregate OperationState.Partial -> Backup Phase Success!)
        var c5 = await store.GetOrCreateOccurrenceAsync("job-complex", new DateTime(2026, 11, 5, 20, 0, 0, DateTimeKind.Utc), OccurrenceType.Scheduled);
        await store.SaveOperationAsync(new OperationRecord("op-c5", null, "job-complex", c5.OccurrenceId, 1, OperationType.Backup, OperationState.Partial,
            new DateTime(2026, 11, 5, 20, 0, 0, DateTimeKind.Utc), new DateTime(2026, 11, 5, 20, 1, 0, DateTimeKind.Utc), 0, "Mirror failed"));
        await store.SaveOperationPhaseAsync(new OperationPhaseRecord("ph-c5-bkp", "op-c5", PhaseName.Backup, PhaseResult.Success,
            new DateTime(2026, 11, 5, 20, 0, 0, DateTimeKind.Utc), new DateTime(2026, 11, 5, 20, 0, 30, DateTimeKind.Utc), null));
        await store.SaveOperationPhaseAsync(new OperationPhaseRecord("ph-c5-mir", "op-c5", PhaseName.Mirror, PhaseResult.Failed,
            new DateTime(2026, 11, 5, 20, 0, 30, DateTimeKind.Utc), new DateTime(2026, 11, 5, 20, 1, 0, DateTimeKind.Utc), "Mirror target offline"));
        await store.UpdateOccurrenceStatusAsync(c5.OccurrenceId, OccurrenceStatus.Partial, "op-c5");

        // Manual ad-hoc run pada job-complex (di luar jadwal resmi -> tidak mengurangi missed!)
        await store.SaveOperationAsync(new OperationRecord("op-c-manual", null, "job-complex", null, 1, OperationType.Backup, OperationState.Success,
            new DateTime(2026, 11, 4, 14, 0, 0, DateTimeKind.Utc), new DateTime(2026, 11, 4, 14, 0, 15, DateTimeKind.Utc), 0, null));

        var aggregator = new AnalyticsAggregator(store) { UtcNowProvider = () => fixedNow };
        var analytics = await aggregator.ComputeAsync(new AnalyticsQueryOptions(PeriodStartUtc: pStart, PeriodEndUtc: pEnd, DisplayTimezoneId: "UTC"));

        var reportGen = new WeeklyReportGenerator(store, repDir) { UtcNowProvider = () => fixedNow };
        var (_, jsonPath, _) = await reportGen.GenerateReportAsync(pStart, pEnd, "UTC");
        var reportSummary = JsonSerializer.Deserialize<WeeklyReportSummary>(await File.ReadAllTextAsync(jsonPath))!;

        // 1. Kesetaraan 100% antara Analytics (UI) dan Weekly Report untuk seluruh metrik
        Assert.Equal(analytics.ExpectedOccurrences, reportSummary.ExpectedOccurrences);
        Assert.Equal(analytics.SuccessCount, reportSummary.SuccessfulOccurrences);
        Assert.Equal(analytics.PartialCount, reportSummary.PartialOccurrences);
        Assert.Equal(analytics.FailedCount, reportSummary.FailedOccurrences);
        Assert.Equal(analytics.MissedCount, reportSummary.MissedOccurrences);
        Assert.Equal(analytics.ManualRunsCount, reportSummary.ManualRunsCount);

        // 2. Verifikasi angka absolut setiap kasus R6-03:
        // job-missing: 7 exp, 0 succ, 7 missed
        // job-new:     2 exp, 2 succ, 0 missed
        // job-paused:  2 exp (Nov 1, 2), 1 succ, 1 missed (Nov 3-7 paused!)
        // job-complex: 7 exp, 2 succ (retry Nov 1 + backup-succ/mirror-fail Nov 5), 5 missed, 1 manual
        Assert.Equal(18, analytics.ExpectedOccurrences);
        Assert.Equal(5, analytics.SuccessCount);
        Assert.Equal(0, analytics.PartialCount);
        Assert.Equal(0, analytics.FailedCount);
        Assert.Equal(13, analytics.MissedCount);
        Assert.Equal(1, analytics.ManualRunsCount);

        // Per-job projection check
        Assert.Equal(7, reportSummary.JobEntries.Single(j => j.JobId == "job-missing").MissedCount);
        Assert.Equal(2, reportSummary.JobEntries.Single(j => j.JobId == "job-new").ScheduledOccurrences);
        Assert.Equal(2, reportSummary.JobEntries.Single(j => j.JobId == "job-paused").ScheduledOccurrences);
        Assert.Equal(2, reportSummary.JobEntries.Single(j => j.JobId == "job-complex").SuccessCount);
        Assert.Equal(5, reportSummary.JobEntries.Single(j => j.JobId == "job-complex").MissedCount);
    }

    [Fact]
    public async Task R6_04_DpapiCredentialVault_FailClosed_On_AclFailure_InvalidSid_And_NonOwnerSid()
    {
        // 1. Invalid SID format must fail explicitly (never swallowed)
        var badSidDir = Path.Combine(_testRoot, "vault_bad_sid");
        Assert.ThrowsAny<Exception>(() => new DpapiCredentialVault(badSidDir, ownerSid: "not-a-valid-sid"));

        // 2. Overly broad non-owner SIDs (Everyone, BuiltinUsers, Authenticated Users) must be rejected fail-closed
        Assert.Throws<UnauthorizedAccessException>(() => new DpapiCredentialVault(Path.Combine(_testRoot, "vault_everyone"), ownerSid: "S-1-1-0"));
        Assert.Throws<UnauthorizedAccessException>(() => new DpapiCredentialVault(Path.Combine(_testRoot, "vault_users"), ownerSid: "S-1-5-32-545"));
        Assert.Throws<UnauthorizedAccessException>(() => new DpapiCredentialVault(Path.Combine(_testRoot, "vault_auth"), ownerSid: "S-1-5-11"));

        // 3. Injected ACL failure in ApplyStrictDirectoryAcl blocks construction & StoreSecret (no vault.dat written)
        var injectedFailDir = Path.Combine(_testRoot, "vault_injected_fail");
        Assert.Throws<UnauthorizedAccessException>(() =>
            new DpapiCredentialVault(injectedFailDir, aclEnforcer: (_, _) => throw new UnauthorizedAccessException("Simulated NTFS ACL failure")));

        // 4. Mid-operation ACL tamper (e.g. non-owner SID Users granted without strict lock restoration) blocks StoreSecret fail-closed
        var tamperDir = Path.Combine(_testRoot, "vault_tamper");
        bool dropAclLockOnNextStore = false;
        var guardedVault = new DpapiCredentialVault(tamperDir, aclEnforcer: (dir, sid) =>
        {
            if (!dropAclLockOnNextStore)
            {
                DpapiCredentialVault.ApplyStrictDirectoryAcl(dir, sid);
            }
            // Otherwise simulate failing/skipped ACL lock while directory carries Users Allow rule!
        });
        guardedVault.StoreSecret("first-secret", "k1");

        // Grant Builtin Users S-1-5-32-545 explicitly and re-arm failure mode
        var dInfo = new DirectoryInfo(tamperDir);
        var sec = dInfo.GetAccessControl();
        sec.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
            FileSystemRights.Read,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));
        dInfo.SetAccessControl(sec);
        dropAclLockOnNextStore = true;

        Assert.Throws<UnauthorizedAccessException>(() => guardedVault.StoreSecret("new-secret", "k2"));
        // Restore strict lock -> verify previous vault data intact & blocked secret k2 was NEVER persisted
        dropAclLockOnNextStore = false;
        Assert.Equal("first-secret", guardedVault.RetrieveSecret("k1"));
        Assert.Null(guardedVault.RetrieveSecret("k2"));

        // 5. Worker SaveRepository fails closed with ACL_ENFORCEMENT_FAILED and does NOT persist repository row
        var blockedVault = new RejectingVault();
        var (store, _, _, _, _, worker, client) = CreateHarness("r6_04_worker_block", customVault: blockedVault);
        using var _ = store;
        using var __ = worker;

        var repoResp = await client.SendCommandAsync(IpcCommands.SaveRepository, new
        {
            repository = new
            {
                RepositoryId = "repo-acl-blocked",
                Name = "Repo Blocked",
                BackendKind = (int)BackendKind.Local,
                EndpointSecureUri = Path.Combine(_testRoot, "repo_acl_blocked"),
                CapabilitiesJson = "{}"
            },
            password = "SecretAclBlocked!",
            init_repository = true
        });
        Assert.False(repoResp.Accepted);
        Assert.Equal("ACL_ENFORCEMENT_FAILED", repoResp.ErrorCode);
        Assert.Empty(await store.ListRepositoriesAsync());
    }

    private sealed class RejectingVault : ICredentialVault
    {
        public string StoreSecret(string secret, string? credentialRef = null) =>
            throw new UnauthorizedAccessException("ACL enforcement failed on vault directory.");
        public string? RetrieveSecret(string credentialRef) => null;
        public void DeleteSecret(string credentialRef) { }
    }

    [Fact]
    public async Task R6_05_AnalyticsAggregator_Rejects_Delta_Across_Incompatible_Methods_And_Keeps_Negative_SameMethod()
    {
        var dbPath = Path.Combine(_testRoot, "r6_05.db");
        using var store = new SqliteMetadataStore(dbPath);
        await store.InitializeAsync();

        var repo = new RepositoryConfig("repo-m", "Repo M", BackendKind.Local, @"C:\RepoM", null, "{}", null, null);
        await store.SaveRepositoryAsync(repo);

        var start = new DateTime(2026, 11, 10, 0, 0, 0, DateTimeKind.Utc);
        var end = new DateTime(2026, 11, 17, 0, 0, 0, DateTimeKind.Utc);

        // Baseline pakai method "filesystem_walk_v1" (100 MiB), akhir periode pakai method "restic_stats_v2" (150 MiB)
        await store.SaveAnalyticsObservationAsync(new AnalyticsObservation("o1", "repo-m", "REPOSITORY_FILE_LENGTH_BYTES", 100L * 1024 * 1024, "filesystem_walk_v1", start.AddDays(-1)));
        await store.SaveAnalyticsObservationAsync(new AnalyticsObservation("o2", "repo-m", "REPOSITORY_FILE_LENGTH_BYTES", 150L * 1024 * 1024, "restic_stats_v2", end.AddHours(-2)));

        var agg = new AnalyticsAggregator(store);
        var mismatchedBundle = await agg.ComputeAsync(new AnalyticsQueryOptions(PeriodStartUtc: start, PeriodEndUtc: end, DisplayTimezoneId: "UTC"));

        Assert.True(mismatchedBundle.HasObservedSize);
        Assert.Null(mismatchedBundle.NetDeltaBytes);
        Assert.Contains("Baseline unavailable", mismatchedBundle.NetDeltaFormatted);
        Assert.Contains("Method changed", mismatchedBundle.NetDeltaFormatted);

        // Sekarang tambahkan observasi baseline & akhir dengan metode SAMA "restic_stats_v2" (shrink pasca prune: 200 MiB -> 150 MiB = -50 MiB)
        await store.SaveAnalyticsObservationAsync(new AnalyticsObservation("o3", "repo-m", "REPOSITORY_FILE_LENGTH_BYTES", 200L * 1024 * 1024, "restic_stats_v2", start.AddHours(-1)));
        var matchedBundle = await agg.ComputeAsync(new AnalyticsQueryOptions(PeriodStartUtc: start, PeriodEndUtc: end, DisplayTimezoneId: "UTC"));

        Assert.Equal(-50L * 1024 * 1024, matchedBundle.NetDeltaBytes);
        Assert.StartsWith("-50.0 MiB", matchedBundle.NetDeltaFormatted);
    }
}
