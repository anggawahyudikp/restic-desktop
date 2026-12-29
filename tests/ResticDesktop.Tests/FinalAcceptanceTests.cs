using System.IO;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using ResticDesktop.Core.Enums;
using ResticDesktop.Core.Ipc;
using ResticDesktop.Core.Models;
using ResticDesktop.Core.Security;
using ResticDesktop.Engine;
using ResticDesktop.Storage;
using ResticDesktop.Worker;
using ResticDesktop.Worker.Services;
using Xunit;

namespace ResticDesktop.Tests;

public class FinalAcceptanceTests : IDisposable
{
    private readonly string _testRoot;
    private readonly string _pinnedResticExe;

    public FinalAcceptanceTests()
    {
        _testRoot = Path.Combine(Path.GetTempPath(), $"restic_final_ac_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_testRoot);
        _pinnedResticExe = ResticEngineAdapter.ResolveBundledEnginePath()
                           ?? throw new FileNotFoundException("Bundled restic.exe not found.");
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
        catch { }
    }

    private WorkerPathsOptions CreateIsolatedPaths(string sub)
    {
        var baseDir = Path.Combine(_testRoot, sub);
        return new WorkerPathsOptions(
            DataDirectory: Path.Combine(baseDir, "data"),
            VaultDirectory: Path.Combine(baseDir, "vault"),
            ReportsDirectory: Path.Combine(baseDir, "reports"),
            ExportsDirectory: Path.Combine(baseDir, "exports")
        );
    }

    [Fact]
    public async Task AC001_AC031_NamedPipe_PreEnrollment_Blocks_Mutations_Then_Enrolls_And_Applies_Strict_Acl()
    {
        var paths = CreateIsolatedPaths("pipe_acl");
        Directory.CreateDirectory(paths.DataDirectory);
        Directory.CreateDirectory(paths.VaultDirectory);

        // Simulasikan state fresh install oleh Admin: OwnerSid masih S-1-5-18 (belum terikat owner)
        var instId = $"test-inst-{Guid.NewGuid():N}"[..20];
        await File.WriteAllTextAsync(
            Path.Combine(paths.DataDirectory, "installation.json"),
            JsonSerializer.Serialize(new InstallationInfo(instId, "S-1-5-18", "LAB", 1, DateTime.UtcNow))
        );

        var dbPath = Path.Combine(paths.DataDirectory, "metadata.db");
        using var store = new SqliteMetadataStore(dbPath);
        var vault = new DpapiCredentialVault(paths.VaultDirectory);
        var redactor = new SecretRedactor();
        var engine = new ResticEngineAdapter(_pinnedResticExe, ResticEngineAdapter.DefaultPinnedSha256, redactor);
        var pathVal = new PathValidator();
        var logsDir = Path.Combine(_testRoot, "pipe_acl_logs");
        var auditWriter = new AuditLogWriter(logsDir, redactor);
        var orchestrator = new BackupOrchestrator(store, vault, engine, pathVal, auditWriter);

        using var worker = new Worker.Worker(
            NullLogger<Worker.Worker>.Instance,
            store,
            vault,
            orchestrator,
            auditWriter,
            engine,
            pathVal,
            paths,
            instId);

        await worker.StartAsync(CancellationToken.None);
        try
        {
            var client = new NamedPipeIpcClient(instId);

            // 1. Ping harus berhasil sebelum enrollment
            var pingResp = await client.SendCommandAsync(IpcCommands.Ping);
            Assert.True(pingResp.Accepted, $"Ping sebelum enrollment ditolak: {pingResp.ErrorCode} - {pingResp.Message}");

            // 2. GetOverview mengindikasikan OwnerEnrolled = false
            var ovPre = await client.SendCommandAsync(IpcCommands.GetOverview);
            Assert.True(ovPre.Accepted);
            using (var ovDoc = JsonDocument.Parse(ovPre.DetailsJson!))
            {
                Assert.False(ovDoc.RootElement.GetProperty("OwnerEnrolled").GetBoolean());
            }

            // 3. Mutasi sebelum enrollment WAJIB ditolak (R4-03 fail-closed)
            var preMutResp = await client.SendCommandAsync(IpcCommands.SaveRepository, new
            {
                repository = new { RepositoryId = "repo-x", Name = "X", BackendKind = 0, EndpointSecureUri = Path.Combine(_testRoot, "rx"), CapabilitiesJson = "{}" },
                password = "Secret!",
                init_repository = true
            });
            Assert.False(preMutResp.Accepted);
            Assert.Equal("OWNER_NOT_ENROLLED", preMutResp.ErrorCode);

            // 4. Lakukan enrollment eksplisit melalui Named Pipe terautentikasi
            var enrollResp = await client.SendCommandAsync(IpcCommands.EnrollOwner);
            Assert.True(enrollResp.Accepted, $"EnrollOwner gagal: {enrollResp.Message}");

            var expectedCurrentSid = WindowsIdentity.GetCurrent().User!.Value;
            Assert.Equal(expectedCurrentSid, worker.CurrentOwnerSid);

            // 5. Verifikasi NTFS Strict ACL pada direktori data dan vault (AC-031 / R4-03)
            foreach (var securedDir in new[] { paths.DataDirectory, paths.VaultDirectory })
            {
                var dInfo = new DirectoryInfo(securedDir);
                var acl = dInfo.GetAccessControl();
                Assert.True(acl.AreAccessRulesProtected, $"Inheritance harus diputus pada {securedDir}");

                var rules = acl.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
                    .Cast<FileSystemAccessRule>()
                    .ToList();

                var sids = rules.Select(r => r.IdentityReference.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
                Assert.Contains("S-1-5-18", sids); // SYSTEM
                Assert.Contains("S-1-5-32-544", sids); // BuiltinAdministrators
                Assert.Contains(expectedCurrentSid, sids); // Enrolled owner
                Assert.DoesNotContain("S-1-5-11", sids); // Authenticated Users dilarang!
                Assert.DoesNotContain("S-1-1-0", sids);  // Everyone dilarang!
                Assert.DoesNotContain("S-1-5-32-545", sids); // Builtin Users dilarang!
            }

            // 6. Setelah ter-enroll: Create Repo -> Save Job -> Queue Backup -> GetAnalytics -> ExportReport -> ExportDiagnostics
            var sourceDir = Path.Combine(_testRoot, "pipe_src");
            var repoDir = Path.Combine(_testRoot, "pipe_repo");
            Directory.CreateDirectory(sourceDir);
            await File.WriteAllTextAsync(Path.Combine(sourceDir, "kontrak.txt"), "Bukti E2E via real Named Pipe!");

            var saveRepoResp = await client.SendCommandAsync(IpcCommands.SaveRepository, new
            {
                repository = new { RepositoryId = "repo-pipe-01", Name = "Repo Real Pipe", BackendKind = 0, EndpointSecureUri = repoDir, CapabilitiesJson = "{}" },
                password = "PipePassphrase2026!",
                init_repository = true
            });
            Assert.True(saveRepoResp.Accepted, saveRepoResp.Message);

            var jobId = "job-pipe-01";
            var saveJobResp = await client.SendCommandAsync(IpcCommands.SaveJob, new
            {
                job = new JobConfig(jobId, "Job Real Pipe", "repo-pipe-01", true, 3600, "rev-p1"),
                revision = new JobRevision("rev-p1", jobId,
                    new List<SourceRoot> { new("s1", "local", sourceDir, "Src", null) },
                    new List<string>(), new ScheduleConfig("daily", "20:30:00", "UTC", "once"),
                    new RetentionPolicy(false, "keep_within", "30d", "this_job"),
                    new MirrorConfig(false, false, null, "generation_staging"), false, DateTime.UtcNow)
            });
            Assert.True(saveJobResp.Accepted, saveJobResp.Message);

            var backupResp = await client.SendCommandAsync(IpcCommands.QueueBackup, new { job_id = jobId });
            Assert.True(backupResp.Accepted, backupResp.Message);

            // Observasi ukuran fisik lokal tercatat secara otomatis pasca-backup (bukan scan di UI!)
            var analyticsResp = await client.SendCommandAsync(IpcCommands.GetAnalytics, new { range_days = 7 });
            Assert.True(analyticsResp.Accepted);
            var bundle = JsonSerializer.Deserialize<AnalyticsResultBundle>(analyticsResp.DetailsJson!);
            Assert.NotNull(bundle);
            Assert.True(bundle.HasObservedSize);
            Assert.True(bundle.TotalRepositorySizeBytes > 0);
            Assert.Contains("REPOSITORY_FILE_LENGTH_BYTES", bundle.SizeMethodSummary);

            // Export report & redacted diagnostics via Worker IPC (no UI DB bypass!)
            var repResp = await client.SendCommandAsync(IpcCommands.ExportReport, new { range_days = 7 });
            Assert.True(repResp.Accepted, repResp.Message);

            var diagResp = await client.SendCommandAsync(IpcCommands.ExportDiagnostics);
            Assert.True(diagResp.Accepted, diagResp.Message);
            var diagFiles = Directory.GetFiles(paths.ExportsDirectory, "diagnostics_*.json");
            Assert.Single(diagFiles);
            var diagContent = await File.ReadAllTextAsync(diagFiles[0]);
            Assert.DoesNotContain("PipePassphrase2026!", diagContent);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task AC003_Idempotency_Prevents_Duplicate_Operations_Across_NamedPipe_And_Restart()
    {
        var paths = CreateIsolatedPaths("idemp");
        var dbPath = Path.Combine(paths.DataDirectory, "metadata.db");
        Directory.CreateDirectory(paths.DataDirectory);
        Directory.CreateDirectory(paths.VaultDirectory);

        var currentSid = WindowsIdentity.GetCurrent().User!.Value;
        var instId = $"test-idemp-{Guid.NewGuid():N}"[..20];
        await File.WriteAllTextAsync(
            Path.Combine(paths.DataDirectory, "installation.json"),
            JsonSerializer.Serialize(new InstallationInfo(instId, currentSid, "LAB", 1, DateTime.UtcNow))
        );

        var sourceDir = Path.Combine(_testRoot, "idemp_src");
        var repoDir = Path.Combine(_testRoot, "idemp_repo");
        Directory.CreateDirectory(sourceDir);
        await File.WriteAllTextAsync(Path.Combine(sourceDir, "file.txt"), "Idempotency content");

        var vault = new DpapiCredentialVault(paths.VaultDirectory);
        var redactor = new SecretRedactor();
        var engine = new ResticEngineAdapter(_pinnedResticExe, ResticEngineAdapter.DefaultPinnedSha256, redactor);
        var auditWriter = new AuditLogWriter(Path.Combine(_testRoot, "idemp_logs"), redactor);

        string fixedIdempotencyKey = "idem-backup-key-unique-001";
        string firstOpId;

        // First worker lifecycle
        using (var store1 = new SqliteMetadataStore(dbPath))
        {
            var orch1 = new BackupOrchestrator(store1, vault, engine, new PathValidator(), auditWriter);
            using var worker1 = new Worker.Worker(NullLogger<Worker.Worker>.Instance, store1, vault, orch1, auditWriter, engine, null, paths, instId);
            await worker1.StartAsync(CancellationToken.None);
            try
            {
                var client = new NamedPipeIpcClient(instId);
                var repoResponse = await client.SendCommandAsync(IpcCommands.SaveRepository, new
                {
                    repository = new { RepositoryId = "repo-idemp", Name = "Repo Idemp", BackendKind = 0, EndpointSecureUri = repoDir, CapabilitiesJson = "{}" },
                    password = "IdempPassword2026!",
                    init_repository = true
                });

                Assert.True(repoResponse.Accepted, $"SaveRepository: {repoResponse.ErrorCode} {repoResponse.Message}");

                var jobResponse = await client.SendCommandAsync(IpcCommands.SaveJob, new
                {
                    job = new JobConfig("job-idemp", "Job Idemp", "repo-idemp", true, 3600, "rev-1"),
                    revision = new JobRevision("rev-1", "job-idemp",
                        new List<SourceRoot> { new("s1", "local", sourceDir, "Src", null) },
                        new(), new ScheduleConfig("daily", "20:30:00", "UTC", "once"),
                        new RetentionPolicy(false, "keep_within", "30d", "this_job"),
                        new MirrorConfig(false, false, null, "generation_staging"), false, DateTime.UtcNow)
                });

                Assert.True(jobResponse.Accepted, $"SaveJob: {jobResponse.ErrorCode} {jobResponse.Message}");

                var r1 = await client.SendCommandAsync(IpcCommands.QueueBackup, new { job_id = "job-idemp" }, idempotencyKey: fixedIdempotencyKey);
                Assert.True(r1.Accepted, $"QueueBackup: {r1.ErrorCode} {r1.Message} {r1.DetailsJson}");
                Assert.NotNull(r1.OperationId);
                firstOpId = r1.OperationId!;

                // Same key repeated immediately while running same worker
                var r2 = await client.SendCommandAsync(IpcCommands.QueueBackup, new { job_id = "job-idemp" }, idempotencyKey: fixedIdempotencyKey);
                Assert.True(r2.Accepted, $"QueueBackup retry: {r2.ErrorCode} {r2.Message}");
                Assert.Equal(firstOpId, r2.OperationId);

                var ops = await store1.ListOperationsAsync();
                Assert.Single(ops);
            }
            finally
            {
                await worker1.StopAsync(CancellationToken.None);
            }
        }

        // Second worker lifecycle (simulates restart + client retry with same key)
        using (var store2 = new SqliteMetadataStore(dbPath))
        {
            var orch2 = new BackupOrchestrator(store2, vault, engine, new PathValidator(), auditWriter);
            using var worker2 = new Worker.Worker(NullLogger<Worker.Worker>.Instance, store2, vault, orch2, auditWriter, engine, null, paths, instId);
            await worker2.StartAsync(CancellationToken.None);
            try
            {
                var client = new NamedPipeIpcClient(instId);
                var r3 = await client.SendCommandAsync(IpcCommands.QueueBackup, new { job_id = "job-idemp" }, idempotencyKey: fixedIdempotencyKey);
                Assert.True(r3.Accepted, $"QueueBackup after restart: {r3.ErrorCode} {r3.Message}");
                Assert.Equal(firstOpId, r3.OperationId);

                var ops = await store2.ListOperationsAsync();
                Assert.Single(ops);
                var snaps = await store2.ListSnapshotsAsync(jobId: "job-idemp");
                Assert.Single(snaps);
            }
            finally
            {
                await worker2.StopAsync(CancellationToken.None);
            }
        }
    }

    [Fact]
    public void UncTreePathMatchesResticWindowsSnapshot()
    {
        var mapper = typeof(BackupOrchestrator).GetMethod("MapHostPathToResticTreePath",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        Assert.Equal(@"/\\nas-test\Premix FTN", mapper.Invoke(null, [@"\\nas-test\Premix FTN"]));
        Assert.Equal(@"/\\nas-test\Premix FTN/Dokumen Form", mapper.Invoke(null, [@"\\nas-test\Premix FTN\Dokumen Form"]));
        Assert.Equal(@"/\\nas-test\Premix FTN/Dokumen Form", mapper.Invoke(null, ["//nas-test/Premix FTN/Dokumen Form"]));
    }

    [Fact]
    public async Task MetadataReads_StayAvailable_During_Concurrent_IdempotencyClaims()
    {
        using var store = new SqliteMetadataStore(Path.Combine(_testRoot, "concurrent_metadata.db"));
        var repo = new RepositoryConfig("read-repo", "Concurrent read fixture", BackendKind.Local,
            Path.Combine(_testRoot, "repository"), "test-credential", "{}", null, null);
        await store.SaveRepositoryAsync(repo);

        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = Enumerable.Range(0, 6).Select(async _ =>
        {
            await start.Task;
            for (var i = 0; i < 40; i++)
            {
                Assert.Equal(repo, Assert.Single(await store.ListRepositoriesAsync()));
                await store.ListJobsAsync();
            }
        }).ToArray();
        var writes = Enumerable.Range(0, 3).Select(async writer =>
        {
            await start.Task;
            for (var i = 0; i < 40; i++)
            {
                var key = $"claim-{writer}-{i}";
                var claim = await store.TryClaimIdempotencyKeyAsync(key, IpcCommands.QueueBackup, "test-payload-hash", key);
                Assert.Equal(IdempotencyClaimStatus.Acquired, claim.Status);
            }
        }).ToArray();

        start.SetResult();
        await Task.WhenAll(reads.Concat(writes));
        Assert.Equal(120, (await store.ListInProgressIdempotencyKeysAsync()).Count);
    }

    [Fact]
    public void AC033_DpapiVault_Migrates_Legacy_CurrentUser_Scope_To_LocalMachine_Explicitly()
    {
        var vaultDir = Path.Combine(_testRoot, "vault_migration");
        Directory.CreateDirectory(vaultDir);
        var vaultFile = Path.Combine(vaultDir, "vault.dat");

        // Tulis vault format lama terenkripsi CurrentUser
        var legacyDict = new Dictionary<string, string> { ["pass_legacy"] = "LegacySecret2026!" };
        var entropy = Encoding.UTF8.GetBytes("ResticDesktopEntropy2026");
        var plainBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(legacyDict));
        var legacyEncrypted = ProtectedData.Protect(plainBytes, entropy, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(vaultFile, legacyEncrypted);

        // Buka dengan DpapiCredentialVault scope LocalMachine
        var machineVault = new DpapiCredentialVault(vaultDir, scope: DataProtectionScope.LocalMachine);
        bool migrated = machineVault.MigrateLegacyScopeIfNeeded();

        Assert.True(migrated);
        Assert.True(machineVault.WasMigratedFromCurrentUser);
        Assert.Equal("LegacySecret2026!", machineVault.RetrieveSecret("pass_legacy"));

        // Pastikan blob di disk kini benar-benar terenkripsi dengan LocalMachine scope
        var newEncryptedOnDisk = File.ReadAllBytes(vaultFile);
        var decryptedAsMachine = ProtectedData.Unprotect(newEncryptedOnDisk, entropy, DataProtectionScope.LocalMachine);
        Assert.Contains("LegacySecret2026!", Encoding.UTF8.GetString(decryptedAsMachine));
    }

    [Fact]
    public async Task AC034_SqliteMigration_V1_To_V2_Preserves_Existing_Metadata_And_Adds_V2_Tables()
    {
        var dbPath = Path.Combine(_testRoot, "v1_legacy.db");

        // Buat schema v1 manual beserta 1 repository & 1 job eksisting
        using (var conn = new SqliteConnection($"Data Source={dbPath}"))
        {
            await conn.OpenAsync();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                CREATE TABLE installations (installation_id TEXT PRIMARY KEY, owner_sid TEXT NOT NULL, environment TEXT NOT NULL, protocol_version INTEGER NOT NULL, created_at_utc TEXT NOT NULL);
                CREATE TABLE repositories (repository_id TEXT PRIMARY KEY, name TEXT NOT NULL, backend_kind INTEGER NOT NULL, endpoint_secure_uri TEXT NOT NULL, credential_ref TEXT, capabilities_json TEXT NOT NULL, observed_size_bytes INTEGER, observed_at_utc TEXT);
                CREATE TABLE jobs (job_id TEXT PRIMARY KEY, display_name TEXT NOT NULL, repository_id TEXT NOT NULL, enabled INTEGER NOT NULL, timeout_seconds INTEGER NOT NULL, current_scope_revision_id TEXT NOT NULL);
                CREATE TABLE job_revisions (scope_revision_id TEXT PRIMARY KEY, job_id TEXT NOT NULL, source_roots_json TEXT NOT NULL, excludes_json TEXT NOT NULL, schedule_json TEXT NOT NULL, retention_json TEXT NOT NULL, mirror_json TEXT NOT NULL, allow_empty INTEGER NOT NULL, effective_from_utc TEXT NOT NULL);
                CREATE TABLE schedule_occurrences (occurrence_id TEXT PRIMARY KEY, job_id TEXT NOT NULL, scheduled_time_utc TEXT NOT NULL, occurrence_type INTEGER NOT NULL, status INTEGER NOT NULL, terminal_attempt_id TEXT, resolved_at_utc TEXT);
                CREATE TABLE operations (operation_id TEXT PRIMARY KEY, batch_id TEXT, job_id TEXT NOT NULL, occurrence_id TEXT, attempt_number INTEGER NOT NULL, operation_type INTEGER NOT NULL, state INTEGER NOT NULL, started_at_utc TEXT NOT NULL, ended_at_utc TEXT, exit_code INTEGER, error_summary TEXT);
                CREATE TABLE operation_phases (phase_id TEXT PRIMARY KEY, operation_id TEXT NOT NULL, phase_name INTEGER NOT NULL, result INTEGER NOT NULL, started_at_utc TEXT NOT NULL, ended_at_utc TEXT, error_details TEXT);
                CREATE TABLE snapshots (snapshot_id TEXT PRIMARY KEY, repository_id TEXT NOT NULL, job_id TEXT NOT NULL, snapshot_time_utc TEXT NOT NULL, paths_json TEXT NOT NULL, tags_json TEXT NOT NULL, summary_json TEXT NOT NULL, is_managed INTEGER NOT NULL, logical_bytes INTEGER NOT NULL, packed_added_bytes INTEGER NOT NULL);
                CREATE TABLE analytics_observations (observation_id TEXT PRIMARY KEY, repository_id TEXT NOT NULL, quantity_type TEXT NOT NULL, value_bytes INTEGER NOT NULL, method TEXT NOT NULL, observed_at_utc TEXT NOT NULL);
                INSERT INTO repositories VALUES ('repo-v1', 'Legacy Repo v1', 0, 'C:\\LegacyRepo', 'pass_v1', '{}', NULL, NULL);
                PRAGMA user_version = 1;
            ";
            await cmd.ExecuteNonQueryAsync();
        }

        // Buka via SqliteMetadataStore -> harus migrasi ke v2 dan mempertahankan repo-v1
        using var store = new SqliteMetadataStore(dbPath);
        await store.InitializeAsync();

        var existingRepo = await store.GetRepositoryAsync("repo-v1");
        Assert.NotNull(existingRepo);
        Assert.Equal("Legacy Repo v1", existingRepo!.Name);

        await store.SaveIdempotencyResponseAsync("k1", "QueueBackup", "{\"Accepted\":true}");
        var gotIdemp = await store.GetIdempotencyResponseAsync("k1", "QueueBackup");
        Assert.Equal("{\"Accepted\":true}", gotIdemp);
    }

    [Fact]
    public async Task AC042_AC043_AC044_AnalyticsAggregator_Adversarial_Contract_Test()
    {
        var dbPath = Path.Combine(_testRoot, "analytics_adversarial.db");
        using var store = new SqliteMetadataStore(dbPath);
        await store.InitializeAsync();

        var now = DateTime.UtcNow;
        var baseStart = now.AddDays(-7);

        // 1 Repository bersama dua job (ukuran tidak boleh double-count!)
        var sharedRepo = new RepositoryConfig("repo-shared", "Shared NAS", BackendKind.Local, @"C:\SharedRepo", null, "{}", 50 * 1024 * 1024, now);
        await store.SaveRepositoryAsync(sharedRepo);

        // Observasi baseline (-8d): 100 MiB, observasi akhir (-1d setelah prune!): 60 MiB -> Net Delta = -40.0 MiB (negatif sah!)
        await store.SaveAnalyticsObservationAsync(new AnalyticsObservation("obs-base", "repo-shared", "REPOSITORY_FILE_LENGTH_BYTES", 100L * 1024 * 1024, "safe_walk", baseStart.AddDays(-1)));
        await store.SaveAnalyticsObservationAsync(new AnalyticsObservation("obs-end", "repo-shared", "REPOSITORY_FILE_LENGTH_BYTES", 60L * 1024 * 1024, "safe_walk", now.AddHours(-2)));

        var job1 = new JobConfig("job-a", "Job A", "repo-shared", true, 3600, "rev-a");
        var rev1 = new JobRevision("rev-a", "job-a", new(), new(), new("manual", "20:30:00", "UTC", "once"),
            new(false, "keep_within", "30d", "this_job"), new(true, true, @"C:\MirrorA", "generation_staging"), false, baseStart);
        await store.SaveJobAsync(job1, rev1);

        var job2 = new JobConfig("job-b", "Job B", "repo-shared", true, 3600, "rev-b");
        var rev2 = new JobRevision("rev-b", "job-b", new(), new(), new("manual", "20:30:00", "UTC", "once"),
            new(false, "keep_within", "30d", "this_job"), new(false, false, null, "generation_staging"), false, baseStart);
        await store.SaveJobAsync(job2, rev2);

        // Skenario 1: Backup SUKSES tapi Mirror GAGAL -> Aggregate PARTIAL, tapi BACKUP phase = SUCCESS (durasi backup 40 detik, mirror gagal 200 detik tidak boleh merusak mean durasi backup!)
        var occ1 = await store.GetOrCreateOccurrenceAsync("job-a", now.AddDays(-2), OccurrenceType.Scheduled);
        var op1Start = now.AddDays(-2);
        await store.SaveOperationAsync(new OperationRecord("op-1", null, "job-a", occ1.OccurrenceId, 1, OperationType.Backup, OperationState.Partial, op1Start, op1Start.AddSeconds(240), 0, "Mirror fail"));
        await store.SaveOperationPhaseAsync(new OperationPhaseRecord("ph-1-bkp", "op-1", PhaseName.Backup, PhaseResult.Success, op1Start, op1Start.AddSeconds(40), null));
        await store.SaveOperationPhaseAsync(new OperationPhaseRecord("ph-1-mir", "op-1", PhaseName.Mirror, PhaseResult.Failed, op1Start.AddSeconds(40), op1Start.AddSeconds(240), "Disk full"));
        await store.UpdateOccurrenceStatusAsync(occ1.OccurrenceId, OccurrenceStatus.Partial, "op-1");

        // Skenario 2: Jadwal MISSED pada Job A kemarin, ditambah 1 Manual Run Sukses di hari yang sama -> Missed tetap 1!
        var occ2 = await store.GetOrCreateOccurrenceAsync("job-a", now.AddDays(-1), OccurrenceType.Scheduled);
        await store.UpdateOccurrenceStatusAsync(occ2.OccurrenceId, OccurrenceStatus.Missed, null);

        var manualStart = now.AddDays(-1).AddHours(2);
        await store.SaveOperationAsync(new OperationRecord("op-manual", null, "job-a", null, 1, OperationType.Backup, OperationState.Success, manualStart, manualStart.AddSeconds(15), 0, null));
        await store.SaveOperationPhaseAsync(new OperationPhaseRecord("ph-man-bkp", "op-manual", PhaseName.Backup, PhaseResult.Success, manualStart, manualStart.AddSeconds(15), null));

        // Skenario 3: Cancelled operation pada Job B -> masuk CancelledOrInterruptedCount dan TIDAK masuk Success atau durasi valid!
        var occ3 = await store.GetOrCreateOccurrenceAsync("job-b", now.AddDays(-1), OccurrenceType.Scheduled);
        await store.SaveOperationAsync(new OperationRecord("op-cancel", null, "job-b", occ3.OccurrenceId, 1, OperationType.Backup, OperationState.Cancelled, now.AddDays(-1), now.AddDays(-1).AddSeconds(300), -1, "Cancelled"));
        await store.UpdateOccurrenceStatusAsync(occ3.OccurrenceId, OccurrenceStatus.Cancelled, "op-cancel");

        var aggregator = new AnalyticsAggregator(store);
        var bundle = await aggregator.ComputeAsync(new AnalyticsQueryOptions(
            PeriodStartUtc: baseStart,
            PeriodEndUtc: now.AddMinutes(1),
            DisplayTimezoneId: "UTC",
            MeasureWholePipeline: false
        ));

        // Assertions sesuai ANALYTICS_SPEC §3, §4, §5
        Assert.Equal(1, bundle.SuccessCount); // occ1 fase BACKUP-nya sukses!
        Assert.Equal(1, bundle.MissedCount);  // occ2 tetap Missed walau ada op-manual!
        Assert.Equal(1, bundle.CancelledOrInterruptedCount); // occ3 terpisah jujur
        Assert.Equal(1, bundle.ManualRunsCount);

        // Negative delta after prune (-40 MiB)
        Assert.True(bundle.HasObservedSize);
        Assert.Equal(-40L * 1024 * 1024, bundle.NetDeltaBytes);
        Assert.StartsWith("-40.0 MiB", bundle.NetDeltaFormatted);

        // Duration BACKUP phase only on Job A = 40 detik (bukan 240 detik pipeline!)
        var jobADur = bundle.JobDurations.Single(d => d.JobId == "job-a");
        Assert.Equal(40.0, jobADur.AverageDurationSeconds, precision: 1);
        Assert.Equal(1, jobADur.ValidSamplesCount);

        // Compare WholePipeline toggle = true -> 240 detik
        var wholeBundle = await aggregator.ComputeAsync(new AnalyticsQueryOptions(
            PeriodStartUtc: baseStart,
            PeriodEndUtc: now.AddMinutes(1),
            DisplayTimezoneId: "UTC",
            MeasureWholePipeline: true
        ));
        Assert.Equal(240.0, wholeBundle.JobDurations.Single(d => d.JobId == "job-a").AverageDurationSeconds, precision: 1);
    }

    [Fact]
    public async Task R4_01_EdgeCases_And_CleanupPreview_And_CheckRepository_Contract()
    {
        var dbPath = Path.Combine(_testRoot, "edge_cases.db");
        var vaultDir = Path.Combine(_testRoot, "edge_vault");
        var repoDir = Path.Combine(_testRoot, "edge_repo");
        var srcDir = Path.Combine(_testRoot, "edge_src");
        Directory.CreateDirectory(srcDir);
        await File.WriteAllTextAsync(Path.Combine(srcDir, "a.txt"), "Snapshot edge data");

        using var store = new SqliteMetadataStore(dbPath);
        await store.InitializeAsync();
        var vault = new DpapiCredentialVault(vaultDir);
        var redactor = new SecretRedactor();
        var engine = new ResticEngineAdapter(_pinnedResticExe, ResticEngineAdapter.DefaultPinnedSha256, redactor);
        var pathVal = new PathValidator();
        var auditWriter = new AuditLogWriter(Path.Combine(_testRoot, "edge_logs"), redactor);
        var orch = new BackupOrchestrator(store, vault, engine, pathVal, auditWriter);
        using var worker = new Worker.Worker(NullLogger<Worker.Worker>.Instance, store, vault, orch, auditWriter, engine, pathVal);

        var handleMethod = typeof(Worker.Worker).GetMethod("HandleIpcCommandAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        Task<IpcResponseEnvelope> Send(string cmd, object payload) =>
            (Task<IpcResponseEnvelope>)handleMethod.Invoke(worker, new object[]
            {
                new IpcRequestEnvelope(1, Guid.NewGuid().ToString("N"), "test", Guid.NewGuid().ToString("N"), cmd, JsonSerializer.Serialize(payload))
            })!;

        // 1. Reject repository on non-existent drive letter (e.g. find first missing drive Z..Q)
        var missingDrive = Enumerable.Range('Q', 10).Select(c => $"{(char)c}:\\").FirstOrDefault(d => !Directory.Exists(d));
        if (missingDrive != null)
        {
            var badVolResp = await Send(IpcCommands.SaveRepository, new
            {
                repository = new { RepositoryId = "r-badvol", Name = "Bad Vol", BackendKind = 0, EndpointSecureUri = Path.Combine(missingDrive, "Repo"), CapabilitiesJson = "{}" },
                password = "Pass!",
                init_repository = true
            });
            Assert.False(badVolResp.Accepted);
            Assert.Equal("INVALID_REPOSITORY_PATH", badVolResp.ErrorCode);
        }

        // 2. Init real repo, then try SaveRepository with init_repository=true AGAIN -> must reject REPO_ALREADY_EXISTS
        var initOk = await Send(IpcCommands.SaveRepository, new
        {
            repository = new { RepositoryId = "r-real", Name = "Real Repo", BackendKind = 0, EndpointSecureUri = repoDir, CapabilitiesJson = "{}" },
            password = "EdgePassword2026!",
            init_repository = true
        });
        Assert.True(initOk.Accepted, initOk.Message);

        var dupInit = await Send(IpcCommands.SaveRepository, new
        {
            repository = new { RepositoryId = "r-dup", Name = "Dup Repo", BackendKind = 0, EndpointSecureUri = repoDir, CapabilitiesJson = "{}" },
            password = "EdgePassword2026!",
            init_repository = true
        });
        Assert.False(dupInit.Accepted);
        Assert.Equal("REPO_ALREADY_EXISTS", dupInit.ErrorCode);

        // 3. Test PreviewCleanup (safety threshold >50%) + CommitCleanup + CheckRepository
        var jobId = "job-edge";
        await Send(IpcCommands.SaveJob, new
        {
            job = new JobConfig(jobId, "Job Edge", "r-real", true, 3600, "rev-e1"),
            revision = new JobRevision("rev-e1", jobId, new List<SourceRoot> { new("s1", "local", srcDir, "Src", null) },
                new(), new("daily", "20:30:00", "UTC", "once"), new(true, "keep_within", "30d", "this_job"),
                new(false, false, null, "generation_staging"), false, DateTime.UtcNow)
        });

        await Send(IpcCommands.QueueBackup, new { job_id = jobId });

        // Inject 5 managed synthetic old snapshots so >50% exceed 30d threshold (for threshold hold check)
        for (int i = 1; i <= 5; i++)
        {
            await store.SaveSnapshotAsync(new SnapshotRecord($"oldsnap{i:D2}", "r-real", jobId, DateTime.UtcNow.AddDays(-(40 + i)), new(), new(), "{}", true, 100, 10));
        }

        var previewResp = await Send(IpcCommands.PreviewCleanup, new { job_id = jobId });
        Assert.True(previewResp.Accepted);
        var plan = JsonSerializer.Deserialize<CleanupPlan>(previewResp.DetailsJson!);
        Assert.NotNull(plan);
        Assert.Equal("HELD_FOR_REVIEW", plan!.Status);
        Assert.Equal(5, plan.TargetSnapshotIds.Count);

        // Commit without force_confirm -> blocked cleanly
        var commitNoConfirm = await Send(IpcCommands.CommitCleanup, new { plan_id = plan.PlanId, prune = false, force_confirm = false });
        Assert.False(commitNoConfirm.Accepted);
        Assert.Equal("CLEANUP_HELD_FOR_REVIEW", commitNoConfirm.ErrorCode);

        // CheckRepository (structural integrity)
        var checkResp = await Send(IpcCommands.CheckRepository, new { repository_id = "r-real", read_data_subset = false });
        Assert.True(checkResp.Accepted, checkResp.Message);
    }
}
