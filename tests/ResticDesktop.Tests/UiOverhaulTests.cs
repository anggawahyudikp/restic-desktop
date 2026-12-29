using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Windows;
using Microsoft.Extensions.Logging.Abstractions;
using ResticDesktop.Core.Enums;
using ResticDesktop.Core.Ipc;
using ResticDesktop.Core.Models;
using ResticDesktop.Core.Security;
using ResticDesktop.Engine;
using ResticDesktop.Storage;
using ResticDesktop.UI;
using ResticDesktop.UI.ViewModels;
using ResticDesktop.UI.Views;
using ResticDesktop.Worker.Services;
using Xunit;

namespace ResticDesktop.Tests;

public class UiOverhaulTests : IDisposable
{
    private readonly string _testRoot;
    private readonly string _pinnedResticExe = ResticEngineAdapter.ResolveBundledEnginePath()
                                                ?? throw new FileNotFoundException("Bundled restic.exe not found.");

    public UiOverhaulTests()
    {
        _testRoot = Path.Combine(Path.GetTempPath(), $"ui_overhaul_{Guid.NewGuid():N}");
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

    private sealed class WorkerDirectBridge : IIpcClient
    {
        private readonly ResticDesktop.Worker.Worker _worker;
        private readonly MethodInfo _handler;

        public WorkerDirectBridge(ResticDesktop.Worker.Worker worker)
        {
            _worker = worker;
            _handler = typeof(ResticDesktop.Worker.Worker).GetMethod("HandleIpcCommandAsync", BindingFlags.NonPublic | BindingFlags.Instance)
                      ?? throw new InvalidOperationException("HandleIpcCommandAsync method was not found.");
        }

        public Task<IpcResponseEnvelope> SendCommandAsync(string command, object? payload = null, string? idempotencyKey = null, CancellationToken ct = default)
        {
            var req = new IpcRequestEnvelope(
                IpcCommands.CurrentProtocolVersion,
                Guid.NewGuid().ToString("N"),
                "ui-overhaul-test-client",
                idempotencyKey ?? Guid.NewGuid().ToString("N"),
                command,
                JsonSerializer.Serialize(payload ?? new { }));
            return (Task<IpcResponseEnvelope>)_handler.Invoke(_worker, new object[] { req })!;
        }

        public Task<bool> PingAsync(CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class FakeWorkspaceIpcClient : IIpcClient
    {
        public string? LastSavedJobJson { get; private set; }
        public string? LastSavedRepositoryJson { get; private set; }
        public string? LastQueuedBackupJson { get; private set; }
        public string? LastCheckRepositoryPayloadJson { get; private set; }
        public string? LastExecuteRestorePayloadJson { get; private set; }
        public bool JobEnabledState { get; set; } = true;

        public Task<IpcResponseEnvelope> SendCommandAsync(string command, object? payload = null, string? idempotencyKey = null, CancellationToken ct = default)
        {
            var jsonPayload = JsonSerializer.Serialize(payload ?? new { });
            switch (command)
            {
                case IpcCommands.GetOverview:
                {
                    var overview = new
                    {
                        OwnerEnrolled = true,
                        TotalJobs = 2,
                        LastStatusSummary = "2 Success",
                        LongestRpo = "1h ago",
                        RpoColor = "#146C3E",
                        LocalCapacitySummary = "120 GiB free",
                        Jobs = new[]
                        {
                            new
                            {
                                JobId = "job-fin-01",
                                JobName = "Finance Vault",
                                LastBackupStatus = "Success",
                                SnapshotAge = "1h ago",
                                MirrorStatus = "Synced",
                                RetentionStatus = "30d",
                                Health = JobEnabledState ? "Healthy" : "Paused",
                                HealthBadgeColor = JobEnabledState ? "#146C3E" : "#51697E"
                            },
                            new
                            {
                                JobId = "job-eng-02",
                                JobName = "Engineering Docs",
                                LastBackupStatus = "Success",
                                SnapshotAge = "2h ago",
                                MirrorStatus = "Disabled",
                                RetentionStatus = "30d",
                                Health = "Healthy",
                                HealthBadgeColor = "#146C3E"
                            }
                        }
                    };
                    return Task.FromResult(new IpcResponseEnvelope("r1", true, null, null, "OK", JsonSerializer.Serialize(overview)));
                }

                case IpcCommands.ListRepositories:
                {
                    var repos = new List<RepositoryConfig>
                    {
                        new("repo-local-01", "Primary Vault", BackendKind.Local, @"C:\Vaults\Primary", "cred-1", "{\"IsAppendOnly\":true}", 512L * 1024 * 1024, DateTime.UtcNow.AddMinutes(-15))
                    };
                    return Task.FromResult(new IpcResponseEnvelope("r2", true, null, null, "OK", JsonSerializer.Serialize(repos)));
                }

                case IpcCommands.ListJobRevisions:
                {
                    var items = new[]
                    {
                        new
                        {
                            Job = new JobConfig("job-fin-01", "Finance Vault", "repo-local-01", JobEnabledState, 3600, "rev-fin-1"),
                            Revision = new JobRevision(
                                "rev-fin-1",
                                "job-fin-01",
                                new List<SourceRoot> { new("src-1", "local", @"C:\Data\Finance", "Finance", null) },
                                new List<string>(),
                                new ScheduleConfig("daily", "21:00:00", "UTC", "once"),
                                new RetentionPolicy(true, "keep_within", "30d", "this_job"),
                                new MirrorConfig(false, false, null, "generation_staging"),
                                false,
                                DateTime.UtcNow.AddDays(-2))
                        },
                        new
                        {
                            Job = new JobConfig("job-eng-02", "Engineering Docs", "repo-local-01", true, 3600, "rev-eng-1"),
                            Revision = new JobRevision(
                                "rev-eng-1",
                                "job-eng-02",
                                new List<SourceRoot> { new("src-2", "local", @"C:\Data\Engineering", "Eng", null) },
                                new List<string>(),
                                new ScheduleConfig("daily", "22:00:00", "UTC", "once"),
                                new RetentionPolicy(true, "keep_within", "30d", "this_job"),
                                new MirrorConfig(false, false, null, "generation_staging"),
                                false,
                                DateTime.UtcNow.AddDays(-2))
                        }
                    };
                    return Task.FromResult(new IpcResponseEnvelope("r3", true, null, null, "OK", JsonSerializer.Serialize(items)));
                }

                case IpcCommands.ListSnapshots:
                {
                    var snaps = new List<SnapshotRecord>
                    {
                        new("a1b2c3d4e5f60001", "repo-local-01", "job-fin-01", DateTime.UtcNow.AddHours(-1), new List<string> { @"C:\Data\Finance" }, new List<string> { "job:job-fin-01" }, "{}", true, 4096, 1024)
                    };
                    return Task.FromResult(new IpcResponseEnvelope("r4", true, null, null, "OK", JsonSerializer.Serialize(snaps)));
                }

                case IpcCommands.ListOperations:
                {
                    var ops = new[]
                    {
                        new
                        {
                            Operation = new OperationRecord("op-01", null, "job-fin-01", null, 1, OperationType.Backup, OperationState.Success, DateTime.UtcNow.AddHours(-1), DateTime.UtcNow.AddHours(-1).AddSeconds(25), 0, null),
                            Phases = new[]
                            {
                                new OperationPhaseRecord("ph-1", "op-01", PhaseName.Backup, PhaseResult.Success, DateTime.UtcNow.AddHours(-1), DateTime.UtcNow.AddHours(-1).AddSeconds(25), null)
                            }
                        }
                    };
                    return Task.FromResult(new IpcResponseEnvelope("r5", true, null, null, "OK", JsonSerializer.Serialize(ops)));
                }

                case IpcCommands.ListSnapshotEntries:
                {
                    var entries = new List<ResticSnapshotNode>
                    {
                        new("Reports", "dir", "/Reports", null, DateTime.UtcNow),
                        new("Q4-Summary.pdf", "file", "/Reports/Q4-Summary.pdf", 2048, DateTime.UtcNow),
                        new("Ledger.xlsx", "file", "/Ledger.xlsx", 1024, DateTime.UtcNow)
                    };
                    return Task.FromResult(new IpcResponseEnvelope("r6", true, null, null, "OK", JsonSerializer.Serialize(new { RootPath = @"C:\Data\Finance", Entries = entries })));
                }

                case IpcCommands.SaveJob:
                {
                    LastSavedJobJson = jsonPayload;
                    using var doc = JsonDocument.Parse(jsonPayload);
                    if (doc.RootElement.TryGetProperty("job", out var jobEl) && jobEl.TryGetProperty("Enabled", out var enEl))
                    {
                        JobEnabledState = enEl.GetBoolean();
                    }
                    return Task.FromResult(new IpcResponseEnvelope("r7", true, null, null, "Saved job configuration.", null));
                }

                case IpcCommands.CheckRepository:
                    LastCheckRepositoryPayloadJson = jsonPayload;
                    return Task.FromResult(new IpcResponseEnvelope("r8", true, "op-chk-01", null, "Repository check completed with zero errors.", null));

                case IpcCommands.ExecuteRestore:
                    LastExecuteRestorePayloadJson = jsonPayload;
                    return Task.FromResult(new IpcResponseEnvelope("r9", true, "op-rst-01", null, "Restore completed.", null));

                case IpcCommands.SaveRepository:
                    LastSavedRepositoryJson = jsonPayload;
                    return Task.FromResult(new IpcResponseEnvelope("r11", true, null, null, "Saved repository.", null));

                case IpcCommands.QueueBackup:
                    LastQueuedBackupJson = jsonPayload;
                    return Task.FromResult(new IpcResponseEnvelope("r12", true, "op-bk-01", null, "Backup completed.", null));

                case IpcCommands.GetAnalytics:
                    return Task.FromResult(new IpcResponseEnvelope("r10", false, null, "NO_DATA", "No analytics yet.", null));

                default:
                    return Task.FromResult(new IpcResponseEnvelope("r0", false, null, "UNSUPPORTED", "Unsupported", null));
            }
        }

        public Task<bool> PingAsync(CancellationToken ct = default) => Task.FromResult(true);
    }

    [Fact]
    public void SnapshotTreeBuilder_BuildTree_And_CascadingCheckboxes_WorkCorrectly()
    {
        var nodes = new List<ResticSnapshotNode>
        {
            new("readme.txt", "file", "/readme.txt", 512, DateTime.UtcNow),
            new("docs", "dir", "/docs/", null, DateTime.UtcNow),
            new("reports", "dir", "/docs/reports", null, DateTime.UtcNow),
            new("q4.pdf", "file", "/docs/reports/q4.pdf", 2048, DateTime.UtcNow),
            new("draft.txt", "file", "/docs/draft.txt", 256, DateTime.UtcNow)
        };

        var roots = SnapshotTreeBuilder.BuildTree(nodes);

        Assert.Equal(2, roots.Count);
        Assert.Equal("docs", roots[0].Name);
        Assert.True(roots[0].IsDirectory);
        Assert.Equal("Folder", roots[0].FormattedSize);
        Assert.Equal("readme.txt", roots[1].Name);
        Assert.False(roots[1].IsDirectory);

        // Checking directory cascades down to nested reports directory and files
        roots[0].IsChecked = true;
        var docsReports = roots[0].Children.Single(c => c.Name == "reports");
        var docsDraft = roots[0].Children.Single(c => c.Name == "draft.txt");
        Assert.True(docsReports.IsChecked);
        Assert.True(docsDraft.IsChecked);
        Assert.True(docsReports.Children.Single().IsChecked);

        // Unchecking a single file inside /docs unchecks /docs while keeping /docs/reports checked
        docsDraft.IsChecked = false;
        Assert.False(roots[0].IsChecked);
        Assert.True(docsReports.IsChecked);

        var selectedPaths = SnapshotTreeBuilder.CollectCheckedPaths(roots);
        Assert.Equal(new[] { "/docs/reports" }, selectedPaths);
    }

    [Fact]
    public async Task Worker_NewIpcCommands_ListJobRevisions_ListOperations_And_RealSnapshotEntries_Work()
    {
        var dbPath = Path.Combine(_testRoot, "worker_ui_ipc.db");
        var vaultDir = Path.Combine(_testRoot, "vault");
        var auditDir = Path.Combine(_testRoot, "audit");
        var repoDir = Path.Combine(_testRoot, "repo");
        var srcDir = Path.Combine(_testRoot, "src");
        var subDir = Path.Combine(srcDir, "Reports");
        Directory.CreateDirectory(subDir);
        await File.WriteAllTextAsync(Path.Combine(srcDir, "root-note.txt"), "Root backup file");
        await File.WriteAllTextAsync(Path.Combine(subDir, "monthly.csv"), "Month,Total\nNov,100\n");

        using var store = new SqliteMetadataStore(dbPath);
        var vault = new DpapiCredentialVault(vaultDir);
        var pathVal = new PathValidator();
        var engine = new ResticEngineAdapter(_pinnedResticExe, ResticEngineAdapter.DefaultPinnedSha256, new SecretRedactor());
        var auditWriter = new AuditLogWriter(auditDir);
        var orchestrator = new BackupOrchestrator(store, vault, engine, pathVal, auditWriter);
        using var worker = new ResticDesktop.Worker.Worker(
            NullLogger<ResticDesktop.Worker.Worker>.Instance, store, vault, orchestrator, auditWriter, engine);
        var bridge = new WorkerDirectBridge(worker);

        var saveRepoResp = await bridge.SendCommandAsync(IpcCommands.SaveRepository, new
        {
            repository = new
            {
                RepositoryId = "repo-ui-e2e",
                Name = "UI Overhaul Repo",
                BackendKind = (int)BackendKind.Local,
                EndpointSecureUri = repoDir,
                CapabilitiesJson = "{}"
            },
            password = "StrongUiTestPassword123!",
            init_repository = true
        });
        Assert.True(saveRepoResp.Accepted, saveRepoResp.Message);

        var job = new JobConfig("job-ui-e2e", "UI E2E Backup", "repo-ui-e2e", true, 1800, "rev-e2e-1");
        var rev = new JobRevision(
            "rev-e2e-1",
            "job-ui-e2e",
            new List<SourceRoot> { new("sr-1", "local", srcDir, "Source", null) },
            new List<string>(),
            new ScheduleConfig("daily", "20:00:00", TimeZoneInfo.Local.Id, "once"),
            new RetentionPolicy(true, "keep_within", "30d", "this_job"),
            new MirrorConfig(false, false, null, "generation_staging"),
            false,
            DateTime.UtcNow);
        var saveJobResp = await bridge.SendCommandAsync(IpcCommands.SaveJob, new { job, revision = rev });
        Assert.True(saveJobResp.Accepted, saveJobResp.Message);

        // Execute real local restic backup so snapshot + operation records exist in SQLite and repo
        var backupResult = await orchestrator.ExecuteBackupJobAsync(job.JobId, null, 1);
        Assert.Equal(OperationState.Success, backupResult.State);
        var recordedSnaps = await store.ListSnapshotsAsync("repo-ui-e2e", job.JobId);
        var recordedSnap = Assert.Single(recordedSnaps);
        Assert.False(string.IsNullOrWhiteSpace(recordedSnap.SnapshotId));

        // 1. Verify ListJobRevisions
        var revResp = await bridge.SendCommandAsync(IpcCommands.ListJobRevisions);
        Assert.True(revResp.Accepted);
        using (var revDoc = JsonDocument.Parse(revResp.DetailsJson!))
        {
            var first = revDoc.RootElement.EnumerateArray().Single();
            Assert.Equal("job-ui-e2e", first.GetProperty("Job").GetProperty("JobId").GetString());
            Assert.Equal("rev-e2e-1", first.GetProperty("Revision").GetProperty("ScopeRevisionId").GetString());
        }

        // 2. Verify ListOperations
        var opsResp = await bridge.SendCommandAsync(IpcCommands.ListOperations, new { limit = 20, job_id = job.JobId });
        Assert.True(opsResp.Accepted);
        using (var opsDoc = JsonDocument.Parse(opsResp.DetailsJson!))
        {
            var opItem = opsDoc.RootElement.EnumerateArray().Single();
            Assert.Equal(job.JobId, opItem.GetProperty("Operation").GetProperty("JobId").GetString());
            Assert.True(opItem.GetProperty("Phases").GetArrayLength() >= 1);
        }

        // 3. Verify ListSnapshotEntries uses real restic ls --json --recursive and returns archive tree
        var entriesResp = await bridge.SendCommandAsync(IpcCommands.ListSnapshotEntries, new
        {
            repository_id = "repo-ui-e2e",
            job_id = job.JobId,
            snapshot_id = recordedSnap.SnapshotId
        });
        Assert.True(entriesResp.Accepted, entriesResp.Message);
        using var entDoc = JsonDocument.Parse(entriesResp.DetailsJson!);
        var nodes = JsonSerializer.Deserialize<List<ResticSnapshotNode>>(entDoc.RootElement.GetProperty("Entries").GetRawText())!;
        Assert.Contains(nodes, n => n.Name == "Reports" && n.Type == "dir");
        Assert.Contains(nodes, n => n.Name == "monthly.csv" && n.Type == "file");
        Assert.Contains(nodes, n => n.Name == "root-note.txt" && n.Type == "file");

        var treeRoots = SnapshotTreeBuilder.BuildTree(nodes);
        Assert.Contains(treeRoots, r => r.Name == "Reports" && r.Children.Any(c => c.Name == "monthly.csv"));
    }

    [Fact]
    public async Task MainViewModel_WorkspaceNavigation_JobPause_BrowseSnapshot_And_Activity_WorkCorrectly()
    {
        var fakeClient = new FakeWorkspaceIpcClient();
        var vm = new MainViewModel(fakeClient);
        await vm.CheckWorkerConnectionAsync();

        Assert.False(vm.IsDemoMode);
        Assert.Equal("Connected", vm.WorkerStatus);
        Assert.Single(vm.Repositories);
        Assert.Equal("Append-Only Protected", vm.Repositories[0].CapabilitiesSummary);
        Assert.Equal(2, vm.JobDetails.Count);
        Assert.Equal(2, vm.FilteredJobDetails.Count);
        Assert.Single(vm.ActivityOperations);

        // Verify navigation tab page titles are cleanly localized in everyday English
        var expectedTitles = new[]
        {
            "Home",
            "Tasks",
            "Storage",
            "Restore",
            "Reports",
            "History",
            "Settings"
        };
        for (int idx = 0; idx < expectedTitles.Length; idx++)
        {
            vm.SelectedTabIndex = idx;
            Assert.Equal(expectedTitles[idx], vm.ActivePageTitle);
        }

        // Verify job search filter narrows FilteredJobDetails
        vm.JobSearchQuery = "Engineering";
        Assert.Single(vm.FilteredJobDetails);
        Assert.Equal("job-eng-02", vm.FilteredJobDetails[0].JobId);
        vm.JobSearchQuery = string.Empty;
        Assert.Equal(2, vm.FilteredJobDetails.Count);

        // Verify pause job toggle sends SaveJob with Enabled=false and Schedule.Kind=paused
        var financeJob = vm.JobDetails.First(j => j.JobId == "job-fin-01");
        await vm.ToggleJobPauseAsync(financeJob);
        Assert.False(fakeClient.JobEnabledState);
        Assert.Contains("paused.", vm.WorkspaceNotice, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"paused\"", fakeClient.LastSavedJobJson);

        // Verify snapshot browser populates SnapshotTreeRoots, selection counter, clear, and QuickRestore forwards selected path
        await vm.BrowseSelectedSnapshotAsync();
        Assert.True(vm.HasAnySnapshotTreeEntries);
        Assert.Equal(2, vm.SnapshotTreeRoots.Count);
        Assert.Contains("0 items checked", vm.SnapshotSelectionSummary);
        var reportsFolder = vm.SnapshotTreeRoots.First(r => r.Name == "Reports");
        reportsFolder.IsChecked = true;
        Assert.Equal("1 item checked", vm.SnapshotSelectionSummary);
        vm.QuickRestoreTargetDir = Path.Combine(_testRoot, "quick_restore_out");
        await vm.ExecuteQuickRestoreAsync();
        Assert.NotNull(fakeClient.LastExecuteRestorePayloadJson);
        Assert.Contains("/Reports", fakeClient.LastExecuteRestorePayloadJson);
        Assert.Contains("Restored to", vm.WorkspaceNotice);

        vm.ClearSnapshotSelectionCommand.Execute(null);
        Assert.Contains("0 items checked", vm.SnapshotSelectionSummary);

        // Verify search clear and notice dismissal commands
        vm.JobSearchQuery = "Engineering";
        vm.ClearJobSearchCommand.Execute(null);
        Assert.Equal(string.Empty, vm.JobSearchQuery);

        vm.ExportNotification = "Saved test report";
        vm.DismissWorkspaceNoticeCommand.Execute(null);
        vm.DismissExportNotificationCommand.Execute(null);
        Assert.Equal(string.Empty, vm.WorkspaceNotice);
        Assert.Equal(string.Empty, vm.ExportNotification);

        // Verify repository check dispatches CheckRepository
        await vm.CheckRepositoryMetadataAsync(vm.Repositories[0]);
        Assert.NotNull(fakeClient.LastCheckRepositoryPayloadJson);
        Assert.Contains("Repository check completed", vm.WorkspaceNotice);

        // Verify singular/plural job count display and English backend display names
        Assert.Equal("2 tasks", vm.TotalJobsDisplay);
        vm.TotalJobs = 1;
        Assert.Equal("1 task", vm.TotalJobsDisplay);
        var localCfg = new ResticDesktop.Core.Backends.LocalBackendConfig(@"C:\Backup");
        Assert.Equal("Local Folder / USB", localCfg.DisplayName);
        Assert.All(vm.Jobs, j => Assert.False(j.IsRunning));
    }

    [Fact]
    public void AllModernWpfWindows_ConstructCleanly_WithMyBcaDesignSystem()
    {
        Exception? threadEx = null;
        var staThread = new Thread(() =>
        {
            try
            {
                if (Application.Current == null)
                {
                    _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                }

                var mainWin = new MainWindow();
                Assert.NotNull(mainWin.Content);
                Assert.NotNull(mainWin.Icon);
                Assert.True(mainWin.Width <= 1220 && mainWin.Height <= 720);
                mainWin.Close();

                var repoWin = new RepositoryWizardDialog();
                Assert.NotNull(repoWin.Content);
                Assert.NotNull(repoWin.Icon);
                Assert.True(repoWin.Height <= 650);
                Assert.IsType<RepositoryWizardViewModel>(repoWin.DataContext);
                repoWin.Close();

                var jobCreateWin = new JobWizardDialog();
                Assert.NotNull(jobCreateWin.Content);
                Assert.NotNull(jobCreateWin.Icon);
                Assert.True(jobCreateWin.Height <= 640);
                var createVm = Assert.IsType<JobWizardViewModel>(jobCreateWin.DataContext);
                Assert.False(createVm.IsEditMode);
                jobCreateWin.Close();

                var existingJob = new JobConfig("job-ui", "Edit Target Job", "repo-1", true, 3600, "rev-1");
                var existingRev = new JobRevision(
                    "rev-1",
                    "job-ui",
                    new List<SourceRoot> { new("s1", "local", @"C:\Data", "Data", null) },
                    new List<string>(),
                    new ScheduleConfig("weekly", "22:15:00", "UTC", "once"),
                    new RetentionPolicy(true, "keep_within", "14d", "this_job"),
                    new MirrorConfig(false, false, null, "generation_staging"),
                    false,
                    DateTime.UtcNow);
                var jobEditVm = new JobWizardViewModel(null, existingJob, existingRev);
                var jobEditWin = new JobWizardDialog(jobEditVm);
                Assert.True(jobEditVm.IsEditMode);
                Assert.Contains("Edit task", jobEditVm.WizardHeaderTitle, StringComparison.OrdinalIgnoreCase);
                Assert.NotNull(jobEditWin.Icon);
                jobEditWin.Close();

                var restoreWin = new RestoreJobDialog();
                Assert.NotNull(restoreWin.Content);
                Assert.NotNull(restoreWin.Icon);
                Assert.True(restoreWin.Height <= 650);
                Assert.IsType<RestoreJobViewModel>(restoreWin.DataContext);
                restoreWin.Close();

                var quickWin = new QuickSetupDialog();
                Assert.NotNull(quickWin.Content);
                Assert.NotNull(quickWin.Icon);
                Assert.True(quickWin.Height <= 620);
                Assert.IsType<QuickSetupViewModel>(quickWin.DataContext);
                quickWin.Close();

                var rkWin = new RecoveryKitDialog();
                Assert.NotNull(rkWin.Content);
                Assert.NotNull(rkWin.Icon);
                Assert.True(rkWin.Height <= 560);
                Assert.IsType<RecoveryKitViewModel>(rkWin.DataContext);
                rkWin.Close();
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
        });
        staThread.SetApartmentState(ApartmentState.STA);
        staThread.Start();
        staThread.Join();

        Assert.Null(threadEx);
    }

    [Fact]
    public void FriendlyHelpers_And_Wizards_SupportHumanPickers_PasswordGen_And_SafeRestoreSubfolders()
    {
        var pass = UiFriendlyHelpers.GenerateReadablePassphrase();
        Assert.StartsWith("Vault-", pass);
        Assert.EndsWith("!", pass);
        Assert.True(pass.Length >= 20);

        var safePath = UiFriendlyHelpers.BuildSafeTimestampRestorePath(_testRoot);
        Assert.StartsWith(_testRoot.TrimEnd(Path.DirectorySeparatorChar), safePath);
        Assert.Contains("Restored_Backup_", safePath);

        var defaultSafePath = UiFriendlyHelpers.BuildSafeTimestampRestorePath();
        Assert.Contains("Restic_Restored", defaultSafePath);
        Assert.Contains("Restored_Backup_", defaultSafePath);

        var fakeClient = new FakeWorkspaceIpcClient();

        // JobWizardViewModel human pickers sync bidirectionally with ScheduleKind/ScheduleTime/RetentionDuration
        var jobVm = new JobWizardViewModel(fakeClient);
        Assert.Contains("New task", jobVm.WizardHeaderTitle, StringComparison.OrdinalIgnoreCase);
        jobVm.SelectedFrequencyOption = jobVm.FrequencyOptions.First(f => f.Kind == "weekly");
        jobVm.SelectedHour = "08";
        jobVm.SelectedMinute = "15";
        jobVm.SelectedRetentionOption = jobVm.RetentionOptions.First(r => r.Duration == "90d");

        Assert.Equal("weekly", jobVm.ScheduleKind);
        Assert.Equal("08:15:00", jobVm.ScheduleTime);
        Assert.Equal("90d", jobVm.RetentionDuration);

        jobVm.ScheduleTime = "14:45:00";
        Assert.Equal("14", jobVm.SelectedHour);
        Assert.Equal("45", jobVm.SelectedMinute);

        // RepositoryWizardViewModel password generator populates both password fields & notice
        var repoVm = new RepositoryWizardViewModel(null, null, fakeClient);
        string? generatedFromEvent = null;
        repoVm.PasswordGenerated += pwd => generatedFromEvent = pwd;
        repoVm.GeneratePasswordCommand.Execute(null);
        Assert.Equal(repoVm.RepositoryPassword, generatedFromEvent);
        Assert.StartsWith("Vault-", repoVm.RepositoryPassword);
        Assert.Equal(repoVm.RepositoryPassword, repoVm.RepositoryPasswordConfirm);
        Assert.False(string.IsNullOrWhiteSpace(repoVm.GeneratedPasswordNotice));

        // RestoreJobViewModel defaults to safe dated subfolder & formats FriendlyDisplay
        var rstVm = new RestoreJobViewModel(fakeClient, "job-fin-01", "Finance Vault");
        Assert.Contains("Restored_Backup_", rstVm.TargetDirectory);
        var previousTarget = rstVm.TargetDirectory;
        rstVm.PickSafeSubfolderCommand.Execute(null);
        Assert.Contains("Restored_Backup_", rstVm.TargetDirectory);
        Assert.False(string.IsNullOrWhiteSpace(previousTarget));

        var snap = new SnapshotItemViewModel
        {
            FormattedTime = "2026-11-25 08:00:00",
            SizeSummary = "4.0 KiB"
        };
        Assert.Contains("•", snap.FriendlyDisplay);
        Assert.Contains("2026-11-25 08:00:00", snap.FriendlyDisplay);
    }

    private sealed class EmptyConnectedIpcClient : IIpcClient
    {
        public Task<IpcResponseEnvelope> SendCommandAsync(string command, object? payload = null, string? idempotencyKey = null, CancellationToken ct = default)
        {
            return command switch
            {
                IpcCommands.GetOverview => Task.FromResult(new IpcResponseEnvelope("e1", true, null, null, "OK", JsonSerializer.Serialize(new
                {
                    OwnerEnrolled = false,
                    TotalJobs = 0,
                    LastStatusSummary = "No backups yet",
                    LongestRpo = "No backups yet",
                    RpoColor = "#51697E",
                    LocalCapacitySummary = "100 GiB free",
                    JobHealthItems = Array.Empty<object>()
                }))),
                IpcCommands.ListJobs => Task.FromResult(new IpcResponseEnvelope("e1b", true, null, null, "OK", "[]")),
                IpcCommands.ListRepositories => Task.FromResult(new IpcResponseEnvelope("e2", true, null, null, "OK", "[]")),
                IpcCommands.ListJobRevisions => Task.FromResult(new IpcResponseEnvelope("e3", true, null, null, "OK", "[]")),
                IpcCommands.ListSnapshots => Task.FromResult(new IpcResponseEnvelope("e4", true, null, null, "OK", "[]")),
                IpcCommands.ListOperations => Task.FromResult(new IpcResponseEnvelope("e5", true, null, null, "OK", "[]")),
                _ => Task.FromResult(new IpcResponseEnvelope("e0", false, null, "NO_DATA", "No data", null))
            };
        }

        public Task<bool> PingAsync(CancellationToken ct = default) => Task.FromResult(true);
    }

    [Fact]
    public async Task QuickSetup_And_OnboardingChecklist_GuideNewUsers_EndToEnd()
    {
        var fakeClient = new FakeWorkspaceIpcClient();
        var quickVm = new QuickSetupViewModel(fakeClient)
        {
            PlanName = "Protect Family Photos",
            SourceFolderPath = @"C:\Users\Public\Pictures",
            UseNewLocalStorage = true,
            NewStorageName = "USB Backup Drive",
            NewStorageFolderPath = Path.Combine(_testRoot, "usb_repo"),
            RunFirstBackupNow = true
        };

        await quickVm.FinishQuickSetupAsync();

        Assert.NotNull(fakeClient.LastSavedRepositoryJson);
        Assert.NotNull(fakeClient.LastSavedJobJson);
        Assert.NotNull(fakeClient.LastQueuedBackupJson);
        Assert.Contains("Protect Family Photos", fakeClient.LastSavedJobJson);
        Assert.NotNull(quickVm.CreatedRepositoryId);
        Assert.NotNull(quickVm.CreatedJobId);

        // Connected empty state -> onboarding checklist is active (0 of 3 steps complete)
        var emptyMain = new MainViewModel(new EmptyConnectedIpcClient());
        await emptyMain.CheckWorkerConnectionAsync();
        Assert.False(emptyMain.IsDemoMode);
        Assert.True(emptyMain.ShowOnboardingChecklist);
        Assert.False(emptyMain.StepStorageDone);
        Assert.False(emptyMain.StepPlanDone);
        Assert.False(emptyMain.StepFirstBackupDone);
        Assert.StartsWith("0 of 3", emptyMain.OnboardingSummaryText);

        emptyMain.DismissOnboardingCommand.Execute(null);
        Assert.False(emptyMain.ShowOnboardingChecklist);

        // Connected populated state -> all 3 steps complete, onboarding auto-hides
        var populatedMain = new MainViewModel(fakeClient);
        await populatedMain.CheckWorkerConnectionAsync();
        Assert.True(populatedMain.StepStorageDone);
        Assert.True(populatedMain.StepPlanDone);
        Assert.True(populatedMain.StepFirstBackupDone);
        Assert.False(populatedMain.ShowOnboardingChecklist);
    }

    [Fact]
    public async Task DesktopLifecycle_MultiRootExcludes_RecoveryKit_SafeDeletes_FiltersAndTheme_WorkEndToEnd()
    {
        var dbPath = Path.Combine(_testRoot, "lifecycle_r12.db");
        var vaultDir = Path.Combine(_testRoot, "vault");
        var auditDir = Path.Combine(_testRoot, "audit");
        var repoDir = Path.Combine(_testRoot, "repo");
        var srcPrimary = Path.Combine(_testRoot, "src_primary");
        var srcExtra = Path.Combine(_testRoot, "src_extra");
        var kitPath = Path.Combine(_testRoot, "backup_keys.rkit");

        Directory.CreateDirectory(srcPrimary);
        Directory.CreateDirectory(srcExtra);
        await File.WriteAllTextAsync(Path.Combine(srcPrimary, "important.txt"), "Primary data");
        await File.WriteAllTextAsync(Path.Combine(srcPrimary, "ignored.tmp"), "Should be skipped");
        await File.WriteAllTextAsync(Path.Combine(srcExtra, "extra_doc.txt"), "Extra folder data");

        using var store = new SqliteMetadataStore(dbPath);
        var vault = new DpapiCredentialVault(vaultDir);
        var pathVal = new PathValidator();
        var engine = new ResticEngineAdapter(_pinnedResticExe, ResticEngineAdapter.DefaultPinnedSha256, new SecretRedactor());
        var auditWriter = new AuditLogWriter(auditDir);
        var orchestrator = new BackupOrchestrator(store, vault, engine, pathVal, auditWriter);
        using var worker = new ResticDesktop.Worker.Worker(
            NullLogger<ResticDesktop.Worker.Worker>.Instance, store, vault, orchestrator, auditWriter, engine);
        var bridge = new WorkerDirectBridge(worker);

        var saveRepoResp = await bridge.SendCommandAsync(IpcCommands.SaveRepository, new
        {
            repository = new
            {
                RepositoryId = "repo-r12",
                Name = "Primary USB Repo",
                BackendKind = (int)BackendKind.Local,
                EndpointSecureUri = repoDir,
                CapabilitiesJson = "{}"
            },
            password = "SecretVaultKey2026!",
            init_repository = true
        });
        Assert.True(saveRepoResp.Accepted, saveRepoResp.Message);

        // 1. Multi-root folders + common exclude filters persisted via JobWizardViewModel
        var jobVm = new JobWizardViewModel(bridge);
        await jobVm.LoadRepositoriesAsync();
        jobVm.JobId = "job-r12-multi";
        jobVm.DisplayName = "Multi-Folder Plan";
        jobVm.RepositoryId = "repo-r12";
        jobVm.SourcePath = srcPrimary;
        jobVm.ExtraSourceFolders.Add(srcExtra);
        Assert.True(jobVm.HasExtraFolders);
        jobVm.ApplyCommonExcludesCommand.Execute(null);
        Assert.Contains("*.tmp", jobVm.ExcludePatternsText, StringComparison.OrdinalIgnoreCase);
        await jobVm.SaveJobAsync();

        // Create second single-root job so Restore Plan Filter filters across multiple jobs
        var jobBPayload = UiFriendlyHelpers.CreateBackupJobPayload(
            jobId: "job-r12-secondary",
            displayName: "Secondary Folder Plan",
            repositoryId: "repo-r12",
            sourcePath: srcExtra,
            scheduleKind: "daily",
            scheduleTime: "21:00:00",
            timezoneId: TimeZoneInfo.Local.Id,
            retentionDuration: "30d",
            enableMirror: false,
            mirrorPath: null,
            jobEnabled: true);
        var saveJobBResp = await bridge.SendCommandAsync(IpcCommands.SaveJob, jobBPayload);
        Assert.True(saveJobBResp.Accepted, saveJobBResp.Message);

        var revsResp = await bridge.SendCommandAsync(IpcCommands.ListJobRevisions);
        Assert.True(revsResp.Accepted);
        using (var doc = JsonDocument.Parse(revsResp.DetailsJson!))
        {
            var multiRev = doc.RootElement.EnumerateArray()
                .First(e => e.GetProperty("Job").GetProperty("JobId").GetString() == "job-r12-multi")
                .GetProperty("Revision");
            Assert.Equal(2, multiRev.GetProperty("SourceRoots").GetArrayLength());
            Assert.Contains(
                multiRev.GetProperty("Excludes").EnumerateArray().Select(x => x.GetString()),
                p => string.Equals(p, "*.tmp", StringComparison.OrdinalIgnoreCase));
        }

        // Run real backups for both plans to verify snapshots & multi-job Restore filters
        var bkA = await orchestrator.ExecuteBackupJobAsync("job-r12-multi", null, 1);
        var bkB = await orchestrator.ExecuteBackupJobAsync("job-r12-secondary", null, 1);
        Assert.Equal(OperationState.Success, bkA.State);
        Assert.Equal(OperationState.Success, bkB.State);

        // 2. Recovery Kit export encrypts keys without plaintext leak and rejects bad passwords
        var rkVm = new RecoveryKitViewModel(bridge)
        {
            ExportPassword = "KitMaster#2026!",
            ExportConfirmPassword = "KitMaster#2026!"
        };
        Assert.True(await rkVm.ExecuteExportToPathAsync(kitPath), rkVm.StatusMessage);
        Assert.True(File.Exists(kitPath));
        var rawKitText = await File.ReadAllTextAsync(kitPath);
        Assert.DoesNotContain("SecretVaultKey2026!", rawKitText, StringComparison.Ordinal);

        rkVm.ImportFilePath = kitPath;
        rkVm.ImportPassword = "WrongKitPassword!";
        Assert.False(await rkVm.ImportRecoveryKitAsync());

        // 3. Fail-closed DeleteRepository while jobs still reference it
        var blockedRepoDel = await bridge.SendCommandAsync(IpcCommands.DeleteRepository, new { repository_id = "repo-r12" });
        Assert.False(blockedRepoDel.Accepted);
        Assert.Equal("REPO_IN_USE", blockedRepoDel.ErrorCode);

        // 4. MainViewModel: Restore Plan Filter, snapshot search, Cancel-safe DeleteJob & DeleteRepository, Light/Dark toggle
        var mainVm = new MainViewModel(bridge);
        await mainVm.CheckWorkerConnectionAsync();
        Assert.True(mainVm.RestoreJobFilterOptions.Count >= 3);
        Assert.True(mainVm.WorkspaceSnapshots.Count >= 2);
        Assert.False(string.IsNullOrWhiteSpace(mainVm.DailyChartMaxLabel));
        Assert.False(string.IsNullOrWhiteSpace(mainVm.SizeChartMaxLabel));

        mainVm.SelectedRestoreJobFilter = mainVm.RestoreJobFilterOptions.First(x => x.RepositoryId == "job-r12-multi");
        Assert.NotEmpty(mainVm.WorkspaceSnapshots);
        Assert.All(mainVm.WorkspaceSnapshots, s => Assert.Equal("job-r12-multi", s.JobId));

        mainVm.SnapshotSearchQuery = "nonexistent-filter-match";
        Assert.Empty(mainVm.WorkspaceSnapshots);
        mainVm.ClearSnapshotSearchCommand.Execute(null);
        Assert.NotEmpty(mainVm.WorkspaceSnapshots);
        mainVm.SelectedRestoreJobFilter = mainVm.RestoreJobFilterOptions[0];

        // Decline confirmation keeps job intact
        mainVm.ConfirmPrompt = (_, _) => false;
        var firstJob = mainVm.JobDetails.First(j => j.JobId == "job-r12-multi");
        await mainVm.DeleteJobAsync(firstJob);
        Assert.Contains(mainVm.JobDetails, j => j.JobId == "job-r12-multi");

        // Confirm deletion removes both jobs while leaving physical backup files intact
        mainVm.ConfirmPrompt = (_, _) => true;
        foreach (var jRow in mainVm.JobDetails.ToList())
        {
            await mainVm.DeleteJobAsync(jRow);
        }
        Assert.Empty(mainVm.JobDetails);
        Assert.True(Directory.Exists(repoDir));

        // Now DeleteRepository succeeds and preserves external files
        var repoRow = mainVm.Repositories.Single(r => r.RepositoryId == "repo-r12");
        await mainVm.DeleteRepositoryAsync(repoRow);
        Assert.Empty(mainVm.Repositories);
        Assert.True(Directory.Exists(repoDir));
        Assert.Null(vault.RetrieveSecret("pass_repo-r12"));

        // 5. Recovery Kit import restores deleted repo record & DPAPI password
        rkVm.ImportPassword = "KitMaster#2026!";
        Assert.True(await rkVm.ImportRecoveryKitAsync(), rkVm.StatusMessage);
        Assert.True(rkVm.DidImportSucceed);
        Assert.Equal("SecretVaultKey2026!", vault.RetrieveSecret("pass_repo-r12"));

        var reposAfterImport = await bridge.SendCommandAsync(IpcCommands.ListRepositories);
        Assert.True(reposAfterImport.Accepted);
        Assert.Contains("repo-r12", reposAfterImport.DetailsJson ?? string.Empty, StringComparison.Ordinal);

        // 6. Copy Password helper actions & ThemeManager toggle (restore ui_settings cleanly afterward)
        var quickVm = new QuickSetupViewModel(bridge);
        quickVm.BackupPassword = string.Empty;
        quickVm.CopyPasswordCommand.Execute(null);
        Assert.Contains("Enter or generate", quickVm.PasswordCopiedNotice, StringComparison.OrdinalIgnoreCase);
        quickVm.GeneratePasswordCommand.Execute(null);
        quickVm.CopyPasswordCommand.Execute(null);
        Assert.False(string.IsNullOrWhiteSpace(quickVm.PasswordCopiedNotice));

        var repoWizVm = new RepositoryWizardViewModel(null, null, bridge);
        repoWizVm.CopyPasswordCommand.Execute(null);
        Assert.Contains("Enter or generate", repoWizVm.GeneratedPasswordNotice, StringComparison.OrdinalIgnoreCase);
        repoWizVm.GeneratePasswordCommand.Execute(null);
        repoWizVm.CopyPasswordCommand.Execute(null);
        Assert.False(string.IsNullOrWhiteSpace(repoWizVm.GeneratedPasswordNotice));

        var settingsFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ResticDesktop",
            "ui_settings.json");
        bool hadSettingsFile = File.Exists(settingsFile);
        string? priorSettingsText = hadSettingsFile ? await File.ReadAllTextAsync(settingsFile) : null;
        bool priorDark = ThemeManager.IsDarkMode;
        try
        {
            ThemeManager.SetTheme(false, persist: false);
            mainVm.IsDarkTheme = false;
            mainVm.ToggleThemeCommand.Execute(null);
            Assert.True(mainVm.IsDarkTheme);
            Assert.Equal("Light Mode", mainVm.ThemeButtonLabel);
        }
        finally
        {
            ThemeManager.SetTheme(priorDark, persist: false);
            if (hadSettingsFile && priorSettingsText != null)
            {
                await File.WriteAllTextAsync(settingsFile, priorSettingsText);
            }
            else if (File.Exists(settingsFile))
            {
                File.Delete(settingsFile);
            }
        }
    }

    [Fact]
    public async Task RecoveryKitImport_BlocksIdAndCredentialCollisions_BeforeMutatingVault_AndKeepsCheckRepositoryGreen()
    {
        var dbPath = Path.Combine(_testRoot, "rkit_conflict.db");
        var vaultDir = Path.Combine(_testRoot, "vault_conflict");
        var auditDir = Path.Combine(_testRoot, "audit_conflict");
        var activeRepoDir = Path.Combine(_testRoot, "active_repo");
        var otherRepoDir = Path.Combine(_testRoot, "other_repo");

        using var store = new SqliteMetadataStore(dbPath);
        var vault = new DpapiCredentialVault(vaultDir);
        var pathVal = new PathValidator();
        var engine = new ResticEngineAdapter(_pinnedResticExe, ResticEngineAdapter.DefaultPinnedSha256, new SecretRedactor());
        var auditWriter = new AuditLogWriter(auditDir);
        var orchestrator = new BackupOrchestrator(store, vault, engine, pathVal, auditWriter);
        using var worker = new ResticDesktop.Worker.Worker(
            NullLogger<ResticDesktop.Worker.Worker>.Instance, store, vault, orchestrator, auditWriter, engine);
        var bridge = new WorkerDirectBridge(worker);

        var saveActive = await bridge.SendCommandAsync(IpcCommands.SaveRepository, new
        {
            repository = new
            {
                RepositoryId = "repo-collide",
                Name = "Active Primary Repo",
                BackendKind = (int)BackendKind.Local,
                EndpointSecureUri = activeRepoDir,
                CapabilitiesJson = "{}"
            },
            password = "ActivePassword#1",
            init_repository = true
        });
        Assert.True(saveActive.Accepted, saveActive.Message);

        var checkBefore = await bridge.SendCommandAsync(IpcCommands.CheckRepository, new { repository_id = "repo-collide", read_data_subset = false });
        Assert.True(checkBefore.Accepted, checkBefore.Message);

        // 1. Colliding RepositoryConfig + colliding secret alongside a second non-conflicting repo must fail atomically before any write
        var conflictingData = new RecoveryKitData
        {
            InstallationId = "other-pc",
            ExportedAtUtc = DateTime.UtcNow,
            RepositoriesAndPassphrases = new Dictionary<string, string>
            {
                ["pass_repo-extra"] = "ExtraSecret#9",
                ["pass_repo-collide"] = "WrongOverwritingPassword#2"
            },
            Repositories = new List<RepositoryConfig>
            {
                new("repo-extra", "Non-Conflicting Repo", BackendKind.Local, otherRepoDir, "pass_repo-extra", "{}", null, null),
                new("repo-collide", "Spoofed Collision Repo", BackendKind.Local, Path.Combine(_testRoot, "spoofed_repo"), "pass_repo-collide", "{}", null, null)
            }
        };
        var conflictingPkg = RecoveryKitManager.ExportRecoveryKitJson(conflictingData, "KitPass!123");
        var importConflictResp = await bridge.SendCommandAsync(IpcCommands.ImportRecoveryKit, new
        {
            package_json = conflictingPkg,
            import_password = "KitPass!123"
        });
        Assert.False(importConflictResp.Accepted);
        Assert.Equal("RECOVERY_KIT_CONFLICT", importConflictResp.ErrorCode);

        // Neither the colliding key nor the non-colliding sibling entry was written
        Assert.Equal("ActivePassword#1", vault.RetrieveSecret("pass_repo-collide"));
        Assert.Null(vault.RetrieveSecret("pass_repo-extra"));
        Assert.Null(await store.GetRepositoryAsync("repo-extra"));

        // Active repository address and check integrity stay completely healthy
        var activeRepoAfter = await store.GetRepositoryAsync("repo-collide");
        Assert.NotNull(activeRepoAfter);
        Assert.Equal(activeRepoDir, activeRepoAfter!.EndpointSecureUri);
        var checkAfter = await bridge.SendCommandAsync(IpcCommands.CheckRepository, new { repository_id = "repo-collide", read_data_subset = false });
        Assert.True(checkAfter.Accepted, checkAfter.Message);

        // 2. Legacy-style kit without Repositories list still cannot overwrite existing vault key
        var legacyCollisionPkg = RecoveryKitManager.ExportRecoveryKitJson(new RecoveryKitData
        {
            RepositoriesAndPassphrases = new Dictionary<string, string>
            {
                ["pass_repo-collide"] = "StillWrong#3"
            }
        }, "KitPass!123");
        var legacyResp = await bridge.SendCommandAsync(IpcCommands.ImportRecoveryKit, new
        {
            package_json = legacyCollisionPkg,
            import_password = "KitPass!123"
        });
        Assert.False(legacyResp.Accepted);
        Assert.Equal("RECOVERY_KIT_CONFLICT", legacyResp.ErrorCode);
        Assert.Equal("ActivePassword#1", vault.RetrieveSecret("pass_repo-collide"));

        // 3. Unauthorized arbitrary vault key name is rejected atomically before any partial writes
        var arbitraryKeyPkg = RecoveryKitManager.ExportRecoveryKitJson(new RecoveryKitData
        {
            RepositoriesAndPassphrases = new Dictionary<string, string>
            {
                ["pass_repo-extra"] = "ExtraSecret#9",
                ["arbitrary_foreign_key"] = "SneakyValue"
            },
            Repositories = new List<RepositoryConfig>
            {
                new("repo-extra", "Clean Extra Repo", BackendKind.Local, otherRepoDir, "pass_repo-extra", "{}", null, null)
            }
        }, "KitPass!123");
        var arbitraryResp = await bridge.SendCommandAsync(IpcCommands.ImportRecoveryKit, new
        {
            package_json = arbitraryKeyPkg,
            import_password = "KitPass!123"
        });
        Assert.False(arbitraryResp.Accepted);
        Assert.Equal("INVALID_RECOVERY_KEY", arbitraryResp.ErrorCode);
        Assert.Null(vault.RetrieveSecret("pass_repo-extra"));
        Assert.Null(vault.RetrieveSecret("arbitrary_foreign_key"));
    }

    [Fact]
    public async Task HistoricalSnapshotBrowseAndRestore_SucceedsAfterBackupPlanDeleted()
    {
        var dbPath = Path.Combine(_testRoot, "hist_restore.db");
        var vaultDir = Path.Combine(_testRoot, "vault_hist");
        var auditDir = Path.Combine(_testRoot, "audit_hist");
        var decoyRepoDir = Path.Combine(_testRoot, "repo_decoy");
        var targetRepoDir = Path.Combine(_testRoot, "repo_target");
        var srcDir = Path.Combine(_testRoot, "src_hist");
        var subDir = Path.Combine(srcDir, "sub");
        var restoreOutDir = Path.Combine(_testRoot, "restore_after_delete");

        Directory.CreateDirectory(subDir);
        await File.WriteAllTextAsync(Path.Combine(srcDir, "contract.txt"), "Signed Contract 2026");
        await File.WriteAllTextAsync(Path.Combine(subDir, "notes.txt"), "Historical Snapshot Content");

        using var store = new SqliteMetadataStore(dbPath);
        var vault = new DpapiCredentialVault(vaultDir);
        var pathVal = new PathValidator();
        var engine = new ResticEngineAdapter(_pinnedResticExe, ResticEngineAdapter.DefaultPinnedSha256, new SecretRedactor());
        var auditWriter = new AuditLogWriter(auditDir);
        var orchestrator = new BackupOrchestrator(store, vault, engine, pathVal, auditWriter);
        using var worker = new ResticDesktop.Worker.Worker(
            NullLogger<ResticDesktop.Worker.Worker>.Instance, store, vault, orchestrator, auditWriter, engine);
        var bridge = new WorkerDirectBridge(worker);

        // Save decoy repo first so naive FirstOrDefault() would pick the wrong repository
        var saveDecoy = await bridge.SendCommandAsync(IpcCommands.SaveRepository, new
        {
            repository = new
            {
                RepositoryId = "repo-aaa-decoy",
                Name = "Decoy Storage",
                BackendKind = (int)BackendKind.Local,
                EndpointSecureUri = decoyRepoDir,
                CapabilitiesJson = "{}"
            },
            password = "DecoyPassword#1",
            init_repository = true
        });
        Assert.True(saveDecoy.Accepted, saveDecoy.Message);

        var saveTarget = await bridge.SendCommandAsync(IpcCommands.SaveRepository, new
        {
            repository = new
            {
                RepositoryId = "repo-zzz-target",
                Name = "Primary Archive",
                BackendKind = (int)BackendKind.Local,
                EndpointSecureUri = targetRepoDir,
                CapabilitiesJson = "{}"
            },
            password = "TargetPassword#2",
            init_repository = true
        });
        Assert.True(saveTarget.Accepted, saveTarget.Message);

        var saveJob = await bridge.SendCommandAsync(IpcCommands.SaveJob, UiFriendlyHelpers.CreateBackupJobPayload(
            jobId: "job-hist-delete",
            displayName: "Temporary Backup Plan",
            repositoryId: "repo-zzz-target",
            sourcePath: srcDir,
            scheduleKind: "daily",
            scheduleTime: "20:00:00",
            timezoneId: TimeZoneInfo.Local.Id,
            retentionDuration: "30d",
            enableMirror: false,
            mirrorPath: null,
            jobEnabled: true));
        Assert.True(saveJob.Accepted, saveJob.Message);

        var bk = await orchestrator.ExecuteBackupJobAsync("job-hist-delete", null, 1);
        Assert.Equal(OperationState.Success, bk.State);

        var mainVm = new MainViewModel(bridge) { ConfirmPrompt = (_, _) => true };
        await mainVm.CheckWorkerConnectionAsync();
        Assert.Single(mainVm.JobDetails);
        Assert.Single(mainVm.WorkspaceSnapshots);

        // Delete the backup plan while keeping the repository and historical snapshot
        await mainVm.DeleteJobAsync(mainVm.JobDetails.Single());
        Assert.Empty(mainVm.JobDetails);
        Assert.Null(await store.GetJobAsync("job-hist-delete"));
        Assert.Single(mainVm.WorkspaceSnapshots);
        Assert.Contains(mainVm.RestoreJobFilterOptions, o => o.RepositoryId == "job-hist-delete" && o.Label.Contains("Archived task"));

        // Browse archived snapshot even with zero active jobs & a decoy repository
        mainVm.SelectedWorkspaceSnapshot = mainVm.WorkspaceSnapshots[0];
        await mainVm.BrowseSelectedSnapshotAsync();
        Assert.True(mainVm.HasAnySnapshotTreeEntries, mainVm.SnapshotBrowserStatus);
        Assert.Contains(mainVm.SnapshotTreeRoots, n => n.Name == "contract.txt");

        // Restore full archived snapshot into clean directory
        mainVm.QuickRestoreTargetDir = restoreOutDir;
        await mainVm.ExecuteQuickRestoreAsync();
        Assert.True(mainVm.HasSucceededQuickRestore, mainVm.WorkspaceNotice);
        Assert.Equal("Signed Contract 2026", await File.ReadAllTextAsync(Path.Combine(restoreOutDir, "contract.txt")));
        Assert.Equal("Historical Snapshot Content", await File.ReadAllTextAsync(Path.Combine(restoreOutDir, "sub", "notes.txt")));

        // Safety guard still prevents restoring directly onto original source path even after plan deletion
        var unsafeOp = await orchestrator.ExecuteRestoreJobAsync(
            "job-hist-delete",
            mainVm.WorkspaceSnapshots[0].SnapshotId,
            srcDir);
        Assert.Equal(OperationState.Failed, unsafeOp.State);
    }

    [Fact]
    public void WindowBoundsHelper_ClampsToSmallLaptopWorkAreaAcrossDpiScales()
    {
        // Simulate 1920x1080 at 150% DPI scaling -> WorkArea 1280x680 DIPs
        var work150 = new Rect(0, 0, 1280, 680);
        var clampedMain = WindowBoundsHelper.ComputeClampedDimensions(1220, 720, 960, 600, work150);
        Assert.Equal(1220, clampedMain.Width);
        Assert.Equal(656, clampedMain.Height);
        Assert.True(clampedMain.Height <= work150.Height - 24);
        Assert.True(clampedMain.Top >= 0);

        // Simulate tight 1024x576 work area (e.g. 1366x768 @ 125% scaling)
        var workTight = new Rect(0, 0, 1024, 576);
        var clampedDialog = WindowBoundsHelper.ComputeClampedDimensions(900, 650, 740, 540, workTight);
        Assert.Equal(900, clampedDialog.Width);
        Assert.Equal(552, clampedDialog.Height);
        Assert.Equal(540, clampedDialog.MinHeight);
    }
}
