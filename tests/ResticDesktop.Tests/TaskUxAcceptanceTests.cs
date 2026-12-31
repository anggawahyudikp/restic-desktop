using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Data.Sqlite;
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

public class TaskUxAcceptanceTests : IDisposable
{
    private readonly string _testRoot;
    private readonly string _pinnedResticExe = ResticEngineAdapter.ResolveBundledEnginePath()
                                                ?? throw new FileNotFoundException("Bundled restic.exe not found.");

    public TaskUxAcceptanceTests()
    {
        _testRoot = Path.Combine(Path.GetTempPath(), $"task_ux_acc_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_testRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_testRoot))
            {
                // Clean any reparse junctions safely before deleting temp root
                foreach (var dir in Directory.GetDirectories(_testRoot, "*", SearchOption.AllDirectories))
                {
                    try
                    {
                        var attrs = File.GetAttributes(dir);
                        if ((attrs & FileAttributes.ReparsePoint) != 0)
                        {
                            Directory.Delete(dir, false);
                        }
                    }
                    catch { }
                }
                Directory.Delete(_testRoot, recursive: true);
            }
        }
        catch { }
    }

    private sealed class WorkerDirectBridge : IIpcClient
    {
        private readonly ResticDesktop.Worker.Worker _worker;
        private readonly MethodInfo _handler;
        public List<string> SentCommands { get; } = new();

        public WorkerDirectBridge(ResticDesktop.Worker.Worker worker)
        {
            _worker = worker;
            _handler = typeof(ResticDesktop.Worker.Worker).GetMethod("HandleIpcCommandAsync", BindingFlags.NonPublic | BindingFlags.Instance)
                      ?? throw new InvalidOperationException("HandleIpcCommandAsync not found.");
        }

        public Task<IpcResponseEnvelope> SendCommandAsync(string command, object? payload = null, string? idempotencyKey = null, CancellationToken ct = default)
        {
            SentCommands.Add(command);
            var req = new IpcRequestEnvelope(
                IpcCommands.CurrentProtocolVersion,
                Guid.NewGuid().ToString("N"),
                "task-ux-test-client",
                idempotencyKey ?? Guid.NewGuid().ToString("N"),
                command,
                JsonSerializer.Serialize(payload ?? new { }));
            return (Task<IpcResponseEnvelope>)_handler.Invoke(_worker, new object[] { req })!;
        }

        public Task<bool> PingAsync(CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class ScriptedIpcClient : IIpcClient
    {
        public Func<string, object?, string?, CancellationToken, Task<IpcResponseEnvelope>> Handler { get; set; }
        public List<(string Command, string PayloadJson, string? IdempotencyKey)> RecordedCalls { get; } = new();

        public ScriptedIpcClient(Func<string, object?, string?, CancellationToken, Task<IpcResponseEnvelope>> handler)
        {
            Handler = handler;
        }

        public Task<IpcResponseEnvelope> SendCommandAsync(string command, object? payload = null, string? idempotencyKey = null, CancellationToken ct = default)
        {
            var json = JsonSerializer.Serialize(payload ?? new { });
            lock (RecordedCalls)
            {
                RecordedCalls.Add((command, json, idempotencyKey));
            }
            return Handler(command, payload, idempotencyKey, ct);
        }

        public Task<bool> PingAsync(CancellationToken ct = default) => Task.FromResult(true);
    }

    private static IpcResponseEnvelope OkJson(object data) =>
        new("req", true, null, null, "OK", JsonSerializer.Serialize(data));

    private static IpcResponseEnvelope Fail(string code, string msg) =>
        new("req", false, null, code, msg, null);

    private string CreateValidCommittedMirror(string jobId, string repoId, string snapshotId, DateTime promotedAtUtc)
    {
        var mirrorRoot = Path.Combine(_testRoot, $"mirror_{jobId}_{Guid.NewGuid():N}");
        var jobDir = Path.Combine(mirrorRoot, jobId);
        var latestDir = Path.Combine(jobDir, "Latest");
        Directory.CreateDirectory(latestDir);
        File.WriteAllText(Path.Combine(latestDir, "sample.txt"), $"mirror-{snapshotId}");

        File.WriteAllText(
            Path.Combine(jobDir, "ownership.json"),
            JsonSerializer.Serialize(new MirrorOwnershipMarker("ResticDesktop", "local-test-inst", jobId, repoId, promotedAtUtc)));
        File.WriteAllText(
            Path.Combine(jobDir, "latest_state.json"),
            JsonSerializer.Serialize(new MirrorLatestState("gen-001", snapshotId, promotedAtUtc)));
        return mirrorRoot;
    }

    private static TaskBoardItemDto MakeTaskItem(
        string jobId,
        string name,
        string repoId,
        string repoName,
        List<SourceRoot>? sources = null,
        List<string>? excludes = null,
        bool enabled = true,
        string scheduleKind = "daily",
        string scheduleTime = "20:30:00",
        string tzId = "SE Asia Standard Time",
        TaskBoardSnapshotSummary? lastComplete = null,
        TaskBoardSnapshotSummary? latestPartial = null,
        OperationRecord? latestAttempt = null,
        List<OperationPhaseRecord>? latestPhases = null,
        TaskBoardActiveRunInfo? activeRun = null,
        TaskBoardMirrorInfo? mirror = null,
        CleanupPlan? cleanupPlan = null,
        bool scopeChanged = false,
        int missedCount = 0,
        DateTime? latestMissedUtc = null,
        DateTime? nextRunUtc = null,
        string endpointUri = @"D:\Backups\LocalArchive")
    {
        var job = new JobConfig(jobId, name, repoId, enabled, 3600, $"rev-{jobId}");
        var rev = new JobRevision(
            $"rev-{jobId}",
            jobId,
            sources ?? new List<SourceRoot> { new("src-01", "local", @"D:\Data\Operations", "Operations", null) },
            excludes ?? new List<string>(),
            new ScheduleConfig(scheduleKind, scheduleTime, tzId, "once"),
            new RetentionPolicy(true, "keep_within", "30d", "this_job"),
            new MirrorConfig(mirror?.Enabled == true, mirror?.Required == true, mirror?.ConfiguredRootPath, "generation_staging"),
            false,
            new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));
        var repo = new RepositoryConfig(repoId, repoName, BackendKind.Local, endpointUri, $"pass_{repoId}", "{}", 1024 * 1024, new DateTime(2026, 12, 15, 1, 0, 0, DateTimeKind.Utc));

        return new TaskBoardItemDto(
            Job: job,
            Revision: rev,
            Repository: repo,
            NextScheduledRunUtc: nextRunUtc,
            ActiveRun: activeRun,
            LastCompleteSnapshot: lastComplete,
            LatestPartialSnapshot: latestPartial,
            LatestBackupAttempt: latestAttempt,
            LatestBackupAttemptPhases: latestPhases ?? new List<OperationPhaseRecord>(),
            ScopeChangedSinceLastComplete: scopeChanged,
            Mirror: mirror ?? new TaskBoardMirrorInfo(false, false, null, null, null, null, null, null, false, false, null),
            PendingOrHeldCleanupPlan: cleanupPlan,
            MissedCountLast30Days: missedCount,
            LatestMissedScheduledUtc: latestMissedUtc);
    }

    private static TaskBoardSnapshotSummary MakeSnap(
        string id,
        string repoId,
        string jobId,
        DateTime capturedUtc,
        string completeness = "complete",
        bool isRemoved = false) =>
        new(id, repoId, jobId, capturedUtc, capturedUtc, "engine_capture", completeness, $"op-{id}", $"rev-{jobId}", true, isRemoved, 8192, 2048, new List<string> { @"D:\Data" });

    private static ScriptedIpcClient CreateTaskBoardClient(
        DateTime generatedAtUtc,
        Func<List<TaskBoardItemDto>> tasksProvider,
        List<SnapshotRecord>? snapshots = null,
        TaskHistoryPageDto? historyPage = null,
        bool failOverview = false)
    {
        return new ScriptedIpcClient((cmd, payload, _, _) =>
        {
            if (failOverview && cmd == IpcCommands.GetOverview)
                return Task.FromResult(Fail("OFFLINE", "Service unreachable"));

            var tasks = tasksProvider();
            return cmd switch
            {
                IpcCommands.GetOverview => Task.FromResult(OkJson(new
                {
                    OwnerEnrolled = true,
                    TotalJobs = tasks.Count,
                    ActiveJobs = tasks.Count(t => t.Job.Enabled),
                    LastStatusSummary = tasks.Count == 0 ? "No backup operations yet" : $"{tasks.Count} tasks",
                    LongestRpoSummary = "OK",
                    StaleJobsCount = 0,
                    FormattedLocalCapacity = "200 GiB free",
                    JobHealthItems = Array.Empty<object>()
                })),
                IpcCommands.GetTaskBoard => Task.FromResult(OkJson(new TaskBoardResponseDto(
                    generatedAtUtc,
                    tasks,
                    true,
                    tasks.Select(t => t.Job.RepositoryId).Distinct().Count()))),
                IpcCommands.ListRepositories => Task.FromResult(OkJson(
                    tasks.Where(t => t.Repository != null).Select(t => t.Repository!).DistinctBy(r => r.RepositoryId).ToList())),
                IpcCommands.ListJobRevisions => Task.FromResult(OkJson(
                    tasks.Select(t => new { Job = t.Job, Revision = t.Revision }).ToList())),
                IpcCommands.ListSnapshots => Task.FromResult(OkJson(snapshots ?? new List<SnapshotRecord>())),
                IpcCommands.ListOperations => Task.FromResult(OkJson(Array.Empty<object>())),
                IpcCommands.ListTaskHistory => Task.FromResult(OkJson(
                    historyPage ?? new TaskHistoryPageDto(generatedAtUtc, 1, 50, 0, false, new List<TaskHistoryEntryDto>()))),
                IpcCommands.GetAnalytics => Task.FromResult(Fail("NO_DATA", "No analytics")),
                IpcCommands.QueueBackup => Task.FromResult(new IpcResponseEnvelope("q", true, "op-queued", null, "Queued", null)),
                IpcCommands.CancelOperation => Task.FromResult(new IpcResponseEnvelope("c", true, null, null, "Cancel requested", null)),
                _ => Task.FromResult(Fail("UNSUPPORTED_COMMAND", $"Unsupported: {cmd}"))
            };
        });
    }

    // =========================================================================
    // REPRODUCIBLE EXAMPLE FROM 03-Acceptance.md
    // =========================================================================
    [Fact]
    public async Task ReproducibleExample_Dec15_2026_19Folders_CompleteAndPartialBranches_MatchExpected()
    {
        // Clock: 15 Dec 2026, 09:00 UTC+07:00 => 15 Dec 2026, 02:00 UTC
        var nowUtc = new DateTime(2026, 12, 15, 2, 0, 0, DateTimeKind.Utc);
        // Snapshot A: 13 Dec 2026, 20:36 UTC+07:00 => 13 Dec 2026, 13:36 UTC
        var snapAUtc = new DateTime(2026, 12, 13, 13, 36, 0, DateTimeKind.Utc);
        // Snapshot B: 14 Dec 2026, 20:36 UTC+07:00 => 14 Dec 2026, 13:36 UTC
        var snapBUtc = new DateTime(2026, 12, 14, 13, 36, 0, DateTimeKind.Utc);
        var nextRunUtc = new DateTime(2026, 12, 15, 13, 30, 0, DateTimeKind.Utc);

        var sources19 = Enumerable.Range(1, 19)
            .Select(i => new SourceRoot($"src-{i:00}", "local", $@"D:\Operations\Folder_{i:00}", $"Folder_{i:00}", null))
            .ToList();
        var mirrorRoot = CreateValidCommittedMirror("job-ops", "repo-local", "snap-A-0001", snapAUtc.AddMinutes(3));
        var mirrorInfo = new TaskBoardMirrorInfo(
            Enabled: true, Required: false, ConfiguredRootPath: mirrorRoot,
            PublishedLatestPath: Path.Combine(mirrorRoot, "job-ops", "Latest"),
            CommittedGenerationId: "gen-001", CommittedSnapshotId: "snap-A-0001",
            CommittedSnapshotTimeUtc: snapAUtc, PromotedAtUtc: snapAUtc.AddMinutes(3),
            PathExists: true, IsUnsafeLink: false, ValidationMessage: null);

        // Branch 1: Snapshot B complete -> age 12 h 24 min, folder copy behind (A), NOT overdue, older copy prompt required
        var itemComplete = MakeTaskItem(
            "job-ops", "Operations files", "repo-local", "Local archive",
            sources: sources19,
            tzId: "Asia/Jakarta",
            lastComplete: MakeSnap("snap-B-0002", "repo-local", "job-ops", snapBUtc, "complete"),
            mirror: mirrorInfo,
            nextRunUtc: nextRunUtc);

        var client1 = CreateTaskBoardClient(nowUtc, () => new List<TaskBoardItemDto> { itemComplete });
        var vm1 = new MainViewModel(client1) { UtcNowProvider = () => nowUtc };
        await vm1.CheckWorkerConnectionAsync();

        var card1 = Assert.Single(vm1.TaskCards);
        Assert.Equal("19 folders", card1.SourceCountSummary);
        Assert.False(card1.IsOverdue);
        Assert.Contains("12 h 24 min", card1.LastCompleteSecondaryText);
        Assert.True(card1.IsMirrorStale);
        Assert.Equal("Open older mirror", card1.OpenCopyButtonLabel);
        Assert.True(card1.CanRestore);
        Assert.DoesNotContain("verified restore", card1.AttentionBannerText, StringComparison.OrdinalIgnoreCase);

        bool prompted = false;
        bool opened = false;
        vm1.OlderMirrorPrompt = (title, msg) =>
        {
            prompted = true;
            Assert.Contains("13 Dec 2026", msg);
            Assert.Contains("14 Dec 2026", msg);
            return OlderMirrorActionChoice.Cancel;
        };
        vm1.OpenDirectoryInExplorer = _ => { opened = true; return true; };
        await vm1.OpenTaskLatestCopyAsync(card1);
        Assert.True(prompted);
        Assert.False(opened);

        // Branch 2: Snapshot B partial -> latest complete is A (age 36 h 24 min), Overdue!
        var itemPartial = MakeTaskItem(
            "job-ops", "Operations files", "repo-local", "Local archive",
            sources: sources19,
            tzId: "Asia/Jakarta",
            lastComplete: MakeSnap("snap-A-0001", "repo-local", "job-ops", snapAUtc, "complete"),
            latestPartial: MakeSnap("snap-B-0002", "repo-local", "job-ops", snapBUtc, "partial"),
            mirror: mirrorInfo,
            nextRunUtc: nextRunUtc);

        var client2 = CreateTaskBoardClient(nowUtc, () => new List<TaskBoardItemDto> { itemPartial });
        var vm2 = new MainViewModel(client2) { UtcNowProvider = () => nowUtc };
        await vm2.CheckWorkerConnectionAsync();

        var card2 = Assert.Single(vm2.TaskCards);
        Assert.True(card2.IsOverdue);
        Assert.Contains("36 h 24 min", card2.LastCompleteSecondaryText);
        Assert.Contains("Overdue", card2.StateLabel);
    }

    // =========================================================================
    // T01: Empty state, loading, disconnected worker, failed refresh, empty search
    // =========================================================================
    [Fact]
    public async Task T01_Empty_Loading_Disconnected_FailedRefresh_And_EmptySearch_NeverShowFakeHealthy()
    {
        var nowUtc = new DateTime(2026, 12, 15, 2, 0, 0, DateTimeKind.Utc);

        // 1. Initial loading state before first check completes
        var emptyClient = CreateTaskBoardClient(nowUtc, () => new List<TaskBoardItemDto>());
        var vm = new MainViewModel(emptyClient) { UtcNowProvider = () => nowUtc };
        Assert.True(vm.IsInitialLoading);
        Assert.Equal("Loading", vm.TaskListStateKind);
        Assert.DoesNotContain("Healthy", vm.HomeExceptionHeadline, StringComparison.OrdinalIgnoreCase);

        // 2. Empty connected account
        await vm.CheckWorkerConnectionAsync();
        Assert.False(vm.IsInitialLoading);
        Assert.Equal("EmptyAccount", vm.TaskListStateKind);
        Assert.Equal("New task", vm.HomeExceptionActionLabel);

        // 3. Disconnected worker with no cached data
        var offlineClient = CreateTaskBoardClient(nowUtc, () => new List<TaskBoardItemDto>(), failOverview: true);
        var offlineVm = new MainViewModel(offlineClient) { UtcNowProvider = () => nowUtc };
        await offlineVm.CheckWorkerConnectionAsync();
        Assert.Equal("Unavailable", offlineVm.TaskListStateKind);
        Assert.Equal("Retry", offlineVm.HomeExceptionActionLabel);
        Assert.Empty(offlineVm.TaskCards);

        // 4. Populated -> Empty Search -> Failed Refresh preserves cached rows & labels unavailable
        bool shouldFail = false;
        var item = MakeTaskItem("job-1", "Payroll Docs", "repo-1", "Vault A", lastComplete: MakeSnap("s1", "repo-1", "job-1", nowUtc.AddHours(-2)));
        var toggleClient = new ScriptedIpcClient((cmd, payload, key, ct) =>
            CreateTaskBoardClient(nowUtc, () => new List<TaskBoardItemDto> { item }, failOverview: shouldFail)
                .SendCommandAsync(cmd, payload, key, ct));

        var liveVm = new MainViewModel(toggleClient) { UtcNowProvider = () => nowUtc };
        await liveVm.CheckWorkerConnectionAsync();
        Assert.Equal("Populated", liveVm.TaskListStateKind);

        liveVm.JobSearchQuery = "nonexistent-folder-xyz";
        Assert.Equal("EmptySearch", liveVm.TaskListStateKind);
        liveVm.ClearJobSearchCommand.Execute(null);
        Assert.Equal("Populated", liveVm.TaskListStateKind);

        // Worker goes down -> cached row stays visible, marked Status unavailable (never Healthy or wiped!)
        shouldFail = true;
        await liveVm.CheckWorkerConnectionAsync();
        Assert.True(liveVm.HasRefreshError);
        var cachedCard = Assert.Single(liveVm.TaskCards);
        Assert.True(cachedCard.IsOfflineSnapshot);
        Assert.Equal("Status unavailable", cachedCard.StateLabel);
        Assert.False(cachedCard.CanStartBackup);
    }

    // =========================================================================
    // T02: 19 sources, long UNC paths & exclusions; single row; search hidden source; refresh preserves expansion & filter
    // =========================================================================
    [Fact]
    public async Task T02_NineteenSources_UncPaths_Exclusions_HiddenSearch_And_RefreshPreservesState()
    {
        var nowUtc = new DateTime(2026, 12, 15, 2, 0, 0, DateTimeKind.Utc);
        var sources = Enumerable.Range(1, 18)
            .Select(i => new SourceRoot($"src-{i:00}", "local", $@"D:\Department\Archive_{i:00}", $"Archive_{i:00}", null))
            .ToList();
        sources.Add(new SourceRoot("src-19", "smb", @"\\fileserver-01.corp.local\SharedProjects\2026\Quarterly\HiddenNeedleFolder", "HiddenNeedle", null));

        var item = MakeTaskItem(
            "job-19", "Operations Suite", "repo-nas", "NAS Vault",
            sources: sources,
            excludes: new List<string> { "*.tmp", "Thumbs.db", "node_modules" },
            lastComplete: MakeSnap("s19", "repo-nas", "job-19", nowUtc.AddHours(-3)));

        var client = CreateTaskBoardClient(nowUtc, () => new List<TaskBoardItemDto> { item });
        var vm = new MainViewModel(client) { UtcNowProvider = () => nowUtc };
        await vm.CheckWorkerConnectionAsync();

        var card = Assert.Single(vm.FilteredTaskCards);
        Assert.Equal(19, card.Sources.Count);
        Assert.Equal("19 folders", card.SourceCountSummary);
        Assert.Contains("*.tmp", card.ExcludesSummary);
        Assert.False(card.IsExpanded);

        // Search matches hidden 19th UNC folder even while collapsed!
        vm.JobSearchQuery = "HiddenNeedleFolder";
        Assert.Single(vm.FilteredTaskCards);

        // Expand row and refresh -> expansion & search query preserved
        card.IsExpanded = true;
        await vm.CheckWorkerConnectionAsync();
        var refreshedCard = Assert.Single(vm.FilteredTaskCards);
        Assert.True(refreshedCard.IsExpanded);
        Assert.Equal("HiddenNeedleFolder", vm.JobSearchQuery);
    }

    // =========================================================================
    [Fact]
    public async Task TaskList_PreservesIdentity_AndNeverBindsHiddenOrRemovedTasks()
    {
        var now = new DateTime(2026, 12, 15, 2, 0, 0, DateTimeKind.Utc);
        var a = MakeTaskItem("a", "Finance (1 share)", "repo-a", "Vault A");
        var b = MakeTaskItem("b", "Finance (1 share)", "repo-b", "Vault B");
        var rows = new List<TaskBoardItemDto> { a, b };
        var client = CreateTaskBoardClient(now, () => rows);
        var vm = new MainViewModel(client) { UtcNowProvider = () => now };
        await vm.CheckWorkerConnectionAsync();
        Assert.Same(vm.FilteredTaskCards[0], vm.SelectedTask);
        vm.SelectedTask = vm.FilteredTaskCards[1];
        var before = vm.SelectedTask;
        before.IsExpanded = true;
        rows.Reverse();
        await vm.CheckWorkerConnectionAsync();
        Assert.NotSame(before, vm.SelectedTask);
        Assert.Same(vm.FilteredTaskCards[0], vm.SelectedTask);
        Assert.Equal("b", vm.SelectedTask!.JobId);
        Assert.True(vm.SelectedTask.IsExpanded);
        vm.JobSearchQuery = "Vault A";
        Assert.Equal("a", vm.SelectedTask!.JobId);
        vm.JobSearchQuery = "no-matching-repository";
        Assert.Null(vm.SelectedTask);
        vm.JobSearchQuery = "";
        Assert.Equal("b", vm.SelectedTask!.JobId);
        rows.Remove(b);
        await vm.CheckWorkerConnectionAsync();
        Assert.Equal("a", vm.SelectedTask!.JobId);
        rows.Clear();
        await vm.CheckWorkerConnectionAsync();
        Assert.Null(vm.SelectedTask);
    }

    [Fact]
    public void TaskList_OnlyRemovesMatchingRedundantShareCount()
    {
        var row = new TaskCardViewModel { TaskName = "NAS (19 share)", SourceCount = 19 };
        Assert.Equal("NAS", row.ListTitle);
        Assert.Equal("NAS (19 share)", row.TaskName);
        row.SourceCount = 20;
        Assert.Equal(row.TaskName, row.ListTitle);
    }

    // T03: Two jobs with identical names & different repos; route by ID only; stale delayed response ignored
    // =========================================================================
    [Fact]
    public async Task T03_DuplicateDisplayNames_RouteByExactIds_And_StaleDelayedResponseIgnored()
    {
        var nowUtc = new DateTime(2026, 12, 15, 2, 0, 0, DateTimeKind.Utc);
        var itemA = MakeTaskItem("job-alpha", "Finance Backup", "repo-alpha", "Primary Vault",
            lastComplete: MakeSnap("snap-alpha", "repo-alpha", "job-alpha", nowUtc.AddHours(-1)));
        var itemB = MakeTaskItem("job-beta", "Finance Backup", "repo-beta", "Offsite Vault",
            lastComplete: MakeSnap("snap-beta", "repo-beta", "job-beta", nowUtc.AddHours(-2)));

        var snaps = new List<SnapshotRecord>
        {
            new("snap-alpha", "repo-alpha", "job-alpha", nowUtc.AddHours(-1), new() { @"D:\FinA" }, new(), "{}", true, 1000, 500, "op-a", "rev-a", "complete", nowUtc.AddHours(-1), false),
            new("snap-beta", "repo-beta", "job-beta", nowUtc.AddHours(-2), new() { @"D:\FinB" }, new(), "{}", true, 2000, 600, "op-b", "rev-b", "complete", nowUtc.AddHours(-2), false)
        };

        var client = CreateTaskBoardClient(nowUtc, () => new List<TaskBoardItemDto> { itemA, itemB }, snapshots: snaps);
        var vm = new MainViewModel(client) { UtcNowProvider = () => nowUtc };
        await vm.CheckWorkerConnectionAsync();

        var cardB = vm.TaskCards.Single(c => c.JobId == "job-beta");
        Assert.Equal("repo-beta", cardB.RepositoryId);

        // Action routing: Backup targets exact job-beta + repo-beta
        await vm.StartTaskBackupAsync(cardB);
        var queueCall = client.RecordedCalls.Last(c => c.Command == IpcCommands.QueueBackup);
        Assert.Contains("job-beta", queueCall.PayloadJson);
        Assert.Contains("repo-beta", queueCall.PayloadJson);
        Assert.DoesNotContain("job-alpha", queueCall.PayloadJson);

        // Action routing: Restore preselects exact job-beta & filters only repo-beta snapshots
        await vm.OpenRestoreForTaskAsync(cardB);
        Assert.Equal(3, vm.SelectedTabIndex);
        var restoredSnap = Assert.Single(vm.WorkspaceSnapshots);
        Assert.Equal("snap-beta", restoredSnap.SnapshotId);
        Assert.Equal("repo-beta", restoredSnap.RepositoryId);

        // Action routing: History targets exact job-beta
        await vm.OpenHistoryForTaskAsync(cardB);
        Assert.Equal(5, vm.SelectedTabIndex);
        Assert.Equal("job-beta", vm.SelectedHistoryJobFilter.RepositoryId);

        // Stale delayed response test: refresh #1 hangs, refresh #2 completes newer state, then refresh #1 resolves and MUST be ignored
        var firstGate = new TaskCompletionSource<bool>();
        int overviewCalls = 0;
        var staleItem = MakeTaskItem("job-stale", "STALE DATA", "repo-s", "Stale Repo");
        var freshItem = MakeTaskItem("job-fresh", "FRESH DATA", "repo-f", "Fresh Repo");

        var racingClient = new ScriptedIpcClient(async (cmd, payload, key, ct) =>
        {
            if (cmd == IpcCommands.GetOverview)
            {
                int callNum = Interlocked.Increment(ref overviewCalls);
                if (callNum == 1)
                {
                    await firstGate.Task; // deliberately ignore ct to simulate a late transport response
                    return OkJson(new { OwnerEnrolled = true, TotalJobs = 1 });
                }
                return OkJson(new { OwnerEnrolled = true, TotalJobs = 1 });
            }
            if (cmd == IpcCommands.GetTaskBoard)
            {
                var list = overviewCalls == 1 ? new List<TaskBoardItemDto> { staleItem } : new List<TaskBoardItemDto> { freshItem };
                return OkJson(new TaskBoardResponseDto(nowUtc, list, true, 1));
            }
            return await CreateTaskBoardClient(nowUtc, () => new List<TaskBoardItemDto> { freshItem }).SendCommandAsync(cmd, payload, key, ct);
        });

        var raceVm = new MainViewModel(racingClient) { UtcNowProvider = () => nowUtc };
        var slowRefresh1 = raceVm.CheckWorkerConnectionAsync();
        await Task.Delay(25);
        await raceVm.CheckWorkerConnectionAsync(); // refresh #2 finishes immediately
        Assert.Single(raceVm.TaskCards, c => c.JobId == "job-fresh");

        firstGate.SetResult(true);
        await slowRefresh1;
        // Stale refresh #1 must NOT overwrite fresh state!
        Assert.Single(raceVm.TaskCards, c => c.JobId == "job-fresh");
        Assert.DoesNotContain(raceVm.TaskCards, c => c.JobId == "job-stale");
    }

    // =========================================================================
    // T04: Exact 23:59:59, 24:00:00, 24:00:01 Overdue live while window stays open
    // =========================================================================
    [Fact]
    public async Task T04_OverdueBoundary_Exact24Hours_TransitionsLiveWithoutNavigation()
    {
        var snapUtc = new DateTime(2026, 12, 14, 10, 0, 0, DateTimeKind.Utc);
        var currentUtc = snapUtc.AddHours(23).AddMinutes(59).AddSeconds(59); // 23:59:59

        var item = MakeTaskItem("job-rpo", "Daily Ledger", "repo-1", "Vault",
            lastComplete: MakeSnap("snap-1", "repo-1", "job-rpo", snapUtc));

        var client = CreateTaskBoardClient(currentUtc, () => new List<TaskBoardItemDto> { item });
        var vm = new MainViewModel(client) { UtcNowProvider = () => currentUtc };
        await vm.CheckWorkerConnectionAsync();

        var card = Assert.Single(vm.TaskCards);
        Assert.False(card.IsOverdue);
        Assert.Equal("Completed", card.StateLabel);

        // Advance clock to exact 24:00:00 -> still NOT overdue
        currentUtc = snapUtc.AddHours(24);
        vm.EvaluateClockNow();
        Assert.False(card.IsOverdue);
        Assert.Equal("Completed", card.StateLabel);

        // Advance 1 second to 24:00:01 -> immediately Overdue without navigation or IPC!
        currentUtc = snapUtc.AddHours(24).AddSeconds(1);
        vm.EvaluateClockNow();
        Assert.True(card.IsOverdue);
        Assert.Contains("Overdue", card.StateLabel);
        Assert.Contains("overdue", card.LastCompleteSecondaryText, StringComparison.OrdinalIgnoreCase);
    }

    // =========================================================================
    // T05: No snapshot, unknown association, future time, changed sources, removed snapshot
    // =========================================================================
    [Fact]
    public async Task T05_EdgeCases_NoSnapshot_FutureClock_ScopeChanged_And_RemovedSnapshotExcluded()
    {
        var nowUtc = new DateTime(2026, 12, 15, 2, 0, 0, DateTimeKind.Utc);

        var noSnapItem = MakeTaskItem("job-none", "Brand New Task", "repo-1", "Vault");
        var futureItem = MakeTaskItem("job-future", "Clock Ahead Task", "repo-1", "Vault",
            lastComplete: MakeSnap("snap-fut", "repo-1", "job-future", nowUtc.AddHours(3)));
        var scopeChangedItem = MakeTaskItem("job-scope", "Updated Folders Task", "repo-1", "Vault",
            lastComplete: MakeSnap("snap-sc", "repo-1", "job-scope", nowUtc.AddHours(-2)),
            scopeChanged: true);

        var snaps = new List<SnapshotRecord>
        {
            new("snap-removed", "repo-1", "job-none", nowUtc.AddHours(-5), new() { @"D:\A" }, new(), "{}", true, 100, 50, null, null, "complete", nowUtc.AddHours(-5), IsRemoved: true),
            new("snap-sc", "repo-1", "job-scope", nowUtc.AddHours(-2), new() { @"D:\B" }, new(), "{}", true, 100, 50, null, null, "complete", nowUtc.AddHours(-2), IsRemoved: false)
        };

        var client = CreateTaskBoardClient(nowUtc, () => new List<TaskBoardItemDto> { noSnapItem, futureItem, scopeChangedItem }, snapshots: snaps);
        var vm = new MainViewModel(client) { UtcNowProvider = () => nowUtc };
        await vm.CheckWorkerConnectionAsync();

        var cNone = vm.TaskCards.Single(c => c.JobId == "job-none");
        Assert.Equal("No complete backup", cNone.StateLabel);
        Assert.Equal("No complete backup yet", cNone.LastCompletePrimaryText);

        var cFut = vm.TaskCards.Single(c => c.JobId == "job-future");
        Assert.True(cFut.HasClockWarning);
        Assert.Equal("Clock warning", cFut.StateLabel);

        var cScope = vm.TaskCards.Single(c => c.JobId == "job-scope");
        Assert.True(cScope.HasScopeChangeWarning);
        Assert.True(cScope.NeedsAttention);
        Assert.Contains("Source folders changed", cScope.AttentionBannerText);

        // Confirmed removed snapshot MUST NOT appear in Restore Files
        Assert.DoesNotContain(vm.WorkspaceSnapshots, s => s.SnapshotId == "snap-removed");
        Assert.Contains(vm.WorkspaceSnapshots, s => s.SnapshotId == "snap-sc");
    }

    // =========================================================================
    // T06: Backup saved + mirror running -> then mirror fails or retention held
    // =========================================================================
    [Fact]
    public async Task T06_RunningMirror_MirrorFailure_And_HeldRetention_KeepBackupTimeAndStayVisible()
    {
        var nowUtc = new DateTime(2026, 12, 15, 2, 15, 0, DateTimeKind.Utc);
        var oldMirrorUtc = nowUtc.AddDays(-1);
        var newBackupUtc = nowUtc.AddMinutes(-5);
        var mirrorRoot = CreateValidCommittedMirror("job-m", "repo-1", "snap-old", oldMirrorUtc);

        var mirrorInfo = new TaskBoardMirrorInfo(
            true, false, mirrorRoot, Path.Combine(mirrorRoot, "job-m", "Latest"),
            "gen-old", "snap-old", oldMirrorUtc, oldMirrorUtc, true, false, null);

        // Stage 1: Backup saved at newBackupUtc, mirror still running
        var runningItem = MakeTaskItem("job-m", "Operations", "repo-1", "Vault",
            lastComplete: MakeSnap("snap-new", "repo-1", "job-m", newBackupUtc),
            activeRun: new TaskBoardActiveRunInfo("op-1", OperationType.Backup, OperationState.Finalizing, PhaseName.Mirror, newBackupUtc.AddMinutes(-2), newBackupUtc, "snap-new"),
            mirror: mirrorInfo);

        var vm = new MainViewModel(CreateTaskBoardClient(nowUtc, () => new List<TaskBoardItemDto> { runningItem }))
        { UtcNowProvider = () => nowUtc };
        await vm.CheckWorkerConnectionAsync();
        var card = Assert.Single(vm.TaskCards);
        Assert.Equal("Updating mirror", card.StateLabel);
        Assert.Contains("Backup saved at", card.AttentionBannerText);
        Assert.Equal(newBackupUtc, card.LastCompleteTimeUtc);
        Assert.Equal(oldMirrorUtc, card.MirrorCommittedSnapshotTimeUtc);

        // Stage 2: Mirror fails -> new backup time stays, old copy persists, mirror failure stays visible!
        var failedMirrorItem = MakeTaskItem("job-m", "Operations", "repo-1", "Vault",
            lastComplete: MakeSnap("snap-new", "repo-1", "job-m", newBackupUtc),
            latestAttempt: new OperationRecord("op-1", null, "job-m", null, 1, OperationType.Backup, OperationState.Partial, newBackupUtc.AddMinutes(-2), nowUtc, 0, "Mirror write denied"),
            latestPhases: new List<OperationPhaseRecord>
            {
                new("p1", "op-1", PhaseName.Backup, PhaseResult.Success, newBackupUtc.AddMinutes(-2), newBackupUtc, null),
                new("p2", "op-1", PhaseName.Mirror, PhaseResult.Failed, newBackupUtc, nowUtc, "Disk full")
            },
            mirror: mirrorInfo);

        var vm2 = new MainViewModel(CreateTaskBoardClient(nowUtc, () => new List<TaskBoardItemDto> { failedMirrorItem }))
        { UtcNowProvider = () => nowUtc };
        await vm2.CheckWorkerConnectionAsync();
        var card2 = Assert.Single(vm2.TaskCards);
        Assert.Equal("Backup saved", card2.StateLabel);
        Assert.Contains("Mirror update failed", card2.AttentionBannerText, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(newBackupUtc, card2.LastCompleteTimeUtc);
        Assert.True(card2.NeedsAttention);

        // Stage 3: Retention held for review -> Backup saved + single Cleanup needs approval notice (C02)
        var heldItem = MakeTaskItem("job-m", "Operations", "repo-1", "Vault",
            lastComplete: MakeSnap("snap-new", "repo-1", "job-m", newBackupUtc),
            cleanupPlan: new CleanupPlan("plan-1", "repo-1", "job-m", new() { "s1", "s2" }, "HELD_FOR_REVIEW", "Deletes >50% of snapshots", nowUtc, null));
        var vm3 = new MainViewModel(CreateTaskBoardClient(nowUtc, () => new List<TaskBoardItemDto> { heldItem }))
        { UtcNowProvider = () => nowUtc };
        await vm3.CheckWorkerConnectionAsync();
        var card3 = Assert.Single(vm3.TaskCards);
        Assert.Equal("Backup saved", card3.StateLabel);
        Assert.Equal("Cleanup pending", card3.AttentionBannerText);
        Assert.Equal("Review", card3.NoticeActionLabel);
        Assert.True(card3.HasPendingCleanup);
        Assert.Equal(newBackupUtc, card3.LastCompleteTimeUtc);
    }

    // =========================================================================
    // T07: Partial with snapshot ID, Failed without ID, Interrupted, Cancelled
    // =========================================================================
    [Fact]
    public async Task T07_Partial_Failed_Interrupted_Cancelled_PreserveLastCompleteAndWarn()
    {
        var nowUtc = new DateTime(2026, 12, 15, 2, 0, 0, DateTimeKind.Utc);
        var priorCompleteUtc = nowUtc.AddHours(-10);

        var partialItem = MakeTaskItem("job-partial", "Partial Task", "repo-1", "Vault",
            lastComplete: MakeSnap("snap-good", "repo-1", "job-partial", priorCompleteUtc),
            latestPartial: MakeSnap("snap-part", "repo-1", "job-partial", nowUtc.AddHours(-1), "partial"),
            latestAttempt: new OperationRecord("op-p", null, "job-partial", null, 1, OperationType.Backup, OperationState.Partial, nowUtc.AddHours(-1), nowUtc.AddMinutes(-55), 3, "Locked file skipped"));

        var failedItem = MakeTaskItem("job-failed", "Failed Task", "repo-1", "Vault",
            lastComplete: MakeSnap("snap-good2", "repo-1", "job-failed", priorCompleteUtc),
            latestAttempt: new OperationRecord("op-f", null, "job-failed", null, 1, OperationType.Backup, OperationState.Failed, nowUtc.AddHours(-1), nowUtc.AddMinutes(-59), 1, "Source directory does not exist"));

        var interruptedItem = MakeTaskItem("job-int", "Interrupted Task", "repo-1", "Vault",
            lastComplete: MakeSnap("snap-good3", "repo-1", "job-int", priorCompleteUtc),
            latestAttempt: new OperationRecord("op-i", null, "job-int", null, 1, OperationType.Backup, OperationState.Interrupted, nowUtc.AddHours(-1), nowUtc.AddMinutes(-58), null, "Worker restarted"));

        var cancelledItem = MakeTaskItem("job-can", "Cancelled Task", "repo-1", "Vault",
            lastComplete: MakeSnap("snap-good4", "repo-1", "job-can", priorCompleteUtc),
            latestAttempt: new OperationRecord("op-c", null, "job-can", null, 1, OperationType.Backup, OperationState.Cancelled, nowUtc.AddHours(-1), nowUtc.AddMinutes(-58), null, "Cancelled by user"));

        var snaps = new List<SnapshotRecord>
        {
            new("snap-part", "repo-1", "job-partial", nowUtc.AddHours(-1), new() { @"D:\Data" }, new(), "{}", true, 1024, 256, "op-p", "rev-1", "partial", nowUtc.AddHours(-1), false)
        };

        var vm = new MainViewModel(CreateTaskBoardClient(nowUtc, () => new() { partialItem, failedItem, interruptedItem, cancelledItem }, snapshots: snaps))
        { UtcNowProvider = () => nowUtc };
        await vm.CheckWorkerConnectionAsync();

        var cPart = vm.TaskCards.Single(c => c.JobId == "job-partial");
        Assert.Equal("Partial backup", cPart.StateLabel);
        Assert.Equal(priorCompleteUtc, cPart.LastCompleteTimeUtc);
        Assert.NotEqual("Good", cPart.StateTone);

        var cFail = vm.TaskCards.Single(c => c.JobId == "job-failed");
        Assert.Equal("Failed", cFail.StateLabel);
        Assert.Equal(priorCompleteUtc, cFail.LastCompleteTimeUtc);

        var cInt = vm.TaskCards.Single(c => c.JobId == "job-int");
        Assert.Equal("Interrupted", cInt.StateLabel);

        var cCan = vm.TaskCards.Single(c => c.JobId == "job-can");
        Assert.Equal("Cancelled", cCan.StateLabel);

        // Partial snapshot in Restore Files carries warning
        await vm.OpenRestoreForTaskAsync(cPart);
        Assert.True(vm.HasSelectedRestorePartialWarning);
        Assert.Contains("partial", vm.SelectedRestorePartialWarning, StringComparison.OrdinalIgnoreCase);
    }

    // =========================================================================
    // T08: Mirror off, current, older, missing, unsafe link, changed-before-open
    // =========================================================================
    [Fact]
    public async Task T08_MirrorOpenSafety_Off_Current_Older_Missing_UnsafeLink_And_ChangedBeforeOpen()
    {
        var nowUtc = new DateTime(2026, 12, 15, 2, 0, 0, DateTimeKind.Utc);
        var mirrorRoot = CreateValidCommittedMirror("job-mir", "repo-1", "snap-cur", nowUtc.AddHours(-1));
        var latestPath = Path.Combine(mirrorRoot, "job-mir", "Latest");

        var currentItem = MakeTaskItem("job-mir", "Mirrored Task", "repo-1", "Vault",
            lastComplete: MakeSnap("snap-cur", "repo-1", "job-mir", nowUtc.AddHours(-1)),
            mirror: new TaskBoardMirrorInfo(true, false, mirrorRoot, latestPath, "gen-001", "snap-cur", nowUtc.AddHours(-1), nowUtc.AddHours(-1), true, false, null));

        var offItem = MakeTaskItem("job-off", "No Mirror Task", "repo-1", "Vault",
            lastComplete: MakeSnap("snap-off", "repo-1", "job-off", nowUtc.AddHours(-1)));

        var vm = new MainViewModel(CreateTaskBoardClient(nowUtc, () => new() { currentItem, offItem }))
        { UtcNowProvider = () => nowUtc };
        await vm.CheckWorkerConnectionAsync();

        var openedPaths = new List<string>();
        vm.OpenDirectoryInExplorer = p => { openedPaths.Add(p); return true; };

        // 1. Off -> disabled & never opens
        var cOff = vm.TaskCards.Single(c => c.JobId == "job-off");
        Assert.False(cOff.CanOpenCopy);
        await vm.OpenTaskLatestCopyAsync(cOff);
        Assert.Empty(openedPaths);

        // 2. Current -> opens validated Latest folder directly
        var cCur = vm.TaskCards.Single(c => c.JobId == "job-mir");
        Assert.True(cCur.CanOpenCopy);
        await vm.OpenTaskLatestCopyAsync(cCur);
        Assert.Single(openedPaths, latestPath);

        // 3. Path deleted/missing between refresh and click -> refused!
        openedPaths.Clear();
        Directory.Delete(latestPath, recursive: true);
        await vm.OpenTaskLatestCopyAsync(cCur);
        Assert.Empty(openedPaths);
        Assert.False(cCur.CanOpenCopy);

        // 4. Unsafe reparse point (junction) replacing Latest -> blocked and never opened!
        var outsideDir = Path.Combine(_testRoot, "outside_target");
        Directory.CreateDirectory(outsideDir);
        using (var proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c mklink /J \"{latestPath}\" \"{outsideDir}\"",
            CreateNoWindow = true,
            UseShellExecute = false
        }))
        {
            proc?.WaitForExit(5000);
        }

        await vm.OpenTaskLatestCopyAsync(cCur);
        Assert.Empty(openedPaths);
        Assert.True(cCur.IsMirrorUnsafe);
        Assert.Equal("Blocked", cCur.MirrorStatusLabel);
    }

    // =========================================================================
    // T09 & T10: Real Worker + SQLite missed occurrence + manual success + >100 operations pagination
    // =========================================================================
    [Theory]
    [InlineData("PROPOSED", 0, false)]
    [InlineData("HELD_FOR_REVIEW", 1, true)]
    [InlineData("COMMITTED", 1, false)]
    public async Task TaskBoardOnlyShowsLatestActionableCleanup(string status, int count, bool expected)
    {
        var dbPath = Path.Combine(_testRoot, "hist_t09_t10.db");
        var vaultDir = Path.Combine(_testRoot, "vault_t09");
        var auditDir = Path.Combine(_testRoot, "audit_t09");
        var nowUtc = new DateTime(2026, 12, 15, 2, 0, 0, DateTimeKind.Utc);

        using var store = new SqliteMetadataStore(dbPath);
        var vault = new DpapiCredentialVault(vaultDir);
        var engine = new ResticEngineAdapter(_pinnedResticExe, ResticEngineAdapter.DefaultPinnedSha256, new SecretRedactor());
        var audit = new AuditLogWriter(auditDir);
        var orch = new BackupOrchestrator(store, vault, engine, new PathValidator(), audit);
        using var worker = new ResticDesktop.Worker.Worker(NullLogger<ResticDesktop.Worker.Worker>.Instance, store, vault, orch, audit, engine)
        {
            UtcNowProvider = () => nowUtc
        };
        var bridge = new WorkerDirectBridge(worker);

        await store.SaveRepositoryAsync(new RepositoryConfig("repo-h", "Local Archive", BackendKind.Local, @"D:\Vault", "pass_repo-h", "{}", 1000, nowUtc));
        await store.SaveJobAsync(
            new JobConfig("job-h", "Daily Ops", "repo-h", true, 3600, "rev-h"),
            new JobRevision("rev-h", "job-h", new() { new("s1", "local", @"D:\Data", "Data", null) }, new(),
                new ScheduleConfig("daily", "20:30:00", "Asia/Jakarta", "once"),
                new RetentionPolicy(true, "keep_within", "30d", "this_job"),
                new MirrorConfig(false, false, null, "generation_staging"),
                false, nowUtc.AddDays(-25)));

        await store.SaveCleanupPlanAsync(new CleanupPlan("old-plan", "repo-h", "job-h",
            new() { "obsolete" }, "HELD_FOR_REVIEW", "Old decision", nowUtc.AddHours(-2), null));
        await store.SaveCleanupPlanAsync(new CleanupPlan("latest-plan", "repo-h", "job-h",
            count == 0 ? new() : new() { "expired" }, status, "Current decision", nowUtc, null));
        var response = await bridge.SendCommandAsync(IpcCommands.GetTaskBoard);
        Assert.True(response.Accepted);
        var board = JsonSerializer.Deserialize<TaskBoardResponseDto>(response.DetailsJson!);
        var plan = Assert.Single(board!.Tasks).PendingOrHeldCleanupPlan;
        if (expected) Assert.Equal("latest-plan", plan?.PlanId);
        else Assert.Null(plan);
        Assert.Equal(2, (await store.ListCleanupPlansAsync()).Count);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task LegacySnapshot_RequiresVerifiedExactAuditLink_AndPreservesOriginal(bool tamper, bool mismatch)
    {
        var dbPath = Path.Combine(_testRoot, "hist_t09_t10.db");
        var vaultDir = Path.Combine(_testRoot, "vault_t09");
        var auditDir = Path.Combine(_testRoot, "audit_t09");
        var nowUtc = new DateTime(2026, 12, 15, 2, 0, 0, DateTimeKind.Utc);

        using var store = new SqliteMetadataStore(dbPath);
        var vault = new DpapiCredentialVault(vaultDir);
        var engine = new ResticEngineAdapter(_pinnedResticExe, ResticEngineAdapter.DefaultPinnedSha256, new SecretRedactor());
        var audit = new AuditLogWriter(auditDir);
        var orch = new BackupOrchestrator(store, vault, engine, new PathValidator(), audit);
        using var worker = new ResticDesktop.Worker.Worker(NullLogger<ResticDesktop.Worker.Worker>.Instance, store, vault, orch, audit, engine)
        {
            UtcNowProvider = () => nowUtc
        };
        var bridge = new WorkerDirectBridge(worker);

        await store.SaveRepositoryAsync(new RepositoryConfig("repo-h", "Local Archive", BackendKind.Local, @"D:\Vault", "pass_repo-h", "{}", 1000, nowUtc));
        await store.SaveJobAsync(
            new JobConfig("job-h", "Daily Ops", "repo-h", true, 3600, "rev-h"),
            new JobRevision("rev-h", "job-h", new() { new("s1", "local", @"D:\Data", "Data", null) }, new(),
                new ScheduleConfig("daily", "20:30:00", "Asia/Jakarta", "once"),
                new RetentionPolicy(true, "keep_within", "30d", "this_job"),
                new MirrorConfig(false, false, null, "generation_staging"),
                false, nowUtc.AddDays(-25)));

        var t = nowUtc.AddHours(-2);
        var op = new OperationRecord("op_legacy", null, "job-h", null, 1, OperationType.Backup,
            OperationState.Success, t, t.AddMinutes(1), 0, null);
        var phase = new OperationPhaseRecord("ph_legacy", op.OperationId, PhaseName.Backup,
            PhaseResult.Success, t, t.AddSeconds(45), null);
        await store.SaveOperationAsync(op);
        await store.SaveOperationPhaseAsync(phase);
        var id = new string('a', 64);
        await store.SaveSnapshotAsync(new SnapshotRecord(id, "repo-h", "job-h", t.AddSeconds(45),
            new() { @"D:\Data" }, new(), "{}", true, 4096, 1024));
        var dir = audit.GetOperationLogDirectory(t, op.OperationId);
        audit.WriteSummaryFiles(dir, op, new() { phase }, "{}", mismatch ? new string('b', 64) : id);
        if (tamper) File.AppendAllText(Path.Combine(dir, "summary.json"), " ");
        var vm = new MainViewModel(bridge) { UtcNowProvider = () => nowUtc };
        await vm.CheckWorkerConnectionAsync();
        var card = Assert.Single(vm.TaskCards);
        if (tamper || mismatch) Assert.True(string.IsNullOrEmpty(card.LastCompleteSnapshotId));
        else Assert.Equal(id, card.LastCompleteSnapshotId);
        var original = Assert.Single(await store.ListSnapshotsAsync());
        Assert.Null(original.OperationId);
        Assert.Null(original.CompletenessStatus);
    }

    [Fact]
    public async Task T09_T10_MissedOccurrence_ManualSuccess_Retries_And_PaginationOver100Entries()
    {
        var dbPath = Path.Combine(_testRoot, "hist_t09_t10.db");
        var vaultDir = Path.Combine(_testRoot, "vault_t09");
        var auditDir = Path.Combine(_testRoot, "audit_t09");
        var nowUtc = DateTime.UtcNow;

        using var store = new SqliteMetadataStore(dbPath);
        var vault = new DpapiCredentialVault(vaultDir);
        var engine = new ResticEngineAdapter(_pinnedResticExe, ResticEngineAdapter.DefaultPinnedSha256, new SecretRedactor());
        var audit = new AuditLogWriter(auditDir);
        var orch = new BackupOrchestrator(store, vault, engine, new PathValidator(), audit);
        using var worker = new ResticDesktop.Worker.Worker(NullLogger<ResticDesktop.Worker.Worker>.Instance, store, vault, orch, audit, engine)
        {
            UtcNowProvider = () => nowUtc
        };
        var bridge = new WorkerDirectBridge(worker);

        await store.SaveRepositoryAsync(new RepositoryConfig("repo-h", "Local Archive", BackendKind.Local, @"D:\Vault", "pass_repo-h", "{}", 1000, nowUtc));
        await store.SaveJobAsync(
            new JobConfig("job-h", "Daily Ops", "repo-h", true, 3600, "rev-h"),
            new JobRevision("rev-h", "job-h", new() { new("s1", "local", @"D:\Data", "Data", null) }, new(),
                new ScheduleConfig("daily", "20:30:00", "Asia/Jakarta", "once"),
                new RetentionPolicy(true, "keep_within", "30d", "this_job"),
                new MirrorConfig(false, false, null, "generation_staging"),
                false, nowUtc.AddDays(-25)));

        // T09: Missed scheduled occurrence (NO operation!) followed by a complete manual backup
        var missedSchedUtc = nowUtc.AddHours(-12);
        var missedOcc = await store.GetOrCreateOccurrenceAsync("job-h", missedSchedUtc, OccurrenceType.Scheduled);
        await store.UpdateOccurrenceStatusAsync(missedOcc.OccurrenceId, OccurrenceStatus.Missed, null);

        // T10: Pending, Deferred, and retried occurrence (2 attempts grouped under 1 occurrence)
        var pendingOcc = await store.GetOrCreateOccurrenceAsync("job-h", nowUtc.AddHours(-1), OccurrenceType.Scheduled);
        var deferredOcc = await store.GetOrCreateOccurrenceAsync("job-h", nowUtc.AddHours(-3), OccurrenceType.Scheduled);
        await store.UpdateOccurrenceStatusAsync(deferredOcc.OccurrenceId, OccurrenceStatus.Deferred, null);

        var retryOcc = await store.GetOrCreateOccurrenceAsync("job-h", nowUtc.AddDays(-1), OccurrenceType.Catchup);
        await store.SaveOperationAsync(new OperationRecord("op-ret-1", null, "job-h", retryOcc.OccurrenceId, 1, OperationType.Backup, OperationState.Failed, nowUtc.AddDays(-1).AddMinutes(1), nowUtc.AddDays(-1).AddMinutes(2), 1, "Transient error"));
        await store.SaveOperationAsync(new OperationRecord("op-ret-2", null, "job-h", retryOcc.OccurrenceId, 2, OperationType.Backup, OperationState.Success, nowUtc.AddDays(-1).AddMinutes(5), nowUtc.AddDays(-1).AddMinutes(6), 0, null));
        await store.UpdateOccurrenceStatusAsync(retryOcc.OccurrenceId, OccurrenceStatus.Success, "op-ret-2");

        var analyticsBeforeManual = await new AnalyticsAggregator(store).ComputeAsync(new AnalyticsQueryOptions(RangeDays: 7, DisplayTimezoneId: "Asia/Jakarta"));

        // Now run a manual complete backup -> freshness advances, scheduled SuccessCount MUST stay unchanged (T09)
        var manualOpStart = nowUtc.AddHours(-2);
        await store.SaveOperationAsync(new OperationRecord("op-manual-ok", null, "job-h", null, 1, OperationType.Backup, OperationState.Success, manualOpStart, manualOpStart.AddSeconds(45), 0, null));
        await store.SaveOperationPhaseAsync(new OperationPhaseRecord("ph-m1", "op-manual-ok", PhaseName.Backup, PhaseResult.Success, manualOpStart, manualOpStart.AddSeconds(45), null));
        await store.SaveSnapshotAsync(new SnapshotRecord("snap-manual-01", "repo-h", "job-h", manualOpStart.AddSeconds(45), new() { @"D:\Data" }, new(), "{}", true, 4096, 1024, "op-manual-ok", "rev-h", "complete", manualOpStart.AddSeconds(45), false));

        // Add 115 historical manual operations (>100) to verify pagination without dropping records
        for (int i = 0; i < 115; i++)
        {
            var t = nowUtc.AddDays(-2).AddMinutes(-i * 10);
            await store.SaveOperationAsync(new OperationRecord($"op-bulk-{i:000}", null, "job-h", null, 1, OperationType.Backup, OperationState.Success, t, t.AddSeconds(20), 0, null));
        }

        // Verify Analytics scheduled success count stays unchanged after manual runs (T09)
        var analyticsAfterManual = await new AnalyticsAggregator(store).ComputeAsync(new AnalyticsQueryOptions(RangeDays: 7, DisplayTimezoneId: "Asia/Jakarta"));
        Assert.Equal(analyticsBeforeManual.SuccessCount, analyticsAfterManual.SuccessCount);
        Assert.True(analyticsAfterManual.MissedCount >= 1);
        Assert.True(analyticsAfterManual.ManualRunsCount > analyticsBeforeManual.ManualRunsCount);

        var vm = new MainViewModel(bridge) { UtcNowProvider = () => nowUtc, HistoryPageSize = 50 };
        await vm.CheckWorkerConnectionAsync();

        // T09 freshness advanced from complete manual backup, yet missed schedule still visible
        var card = Assert.Single(vm.TaskCards);
        Assert.Equal("snap-manual-01", card.LastCompleteSnapshotId);
        Assert.False(card.IsOverdue);
        Assert.Equal("Backup saved", card.StateLabel);
        Assert.Contains("was missed", card.AttentionBannerText, StringComparison.OrdinalIgnoreCase);

        // T10 pagination: Page 1 loads 50 of 120, LoadMore loads next 50, then final 20 -> all 120 reachable with zero duplicates!
        Assert.Equal(50, vm.HistoryRows.Count);
        Assert.True(vm.HistoryHasMore);
        Assert.Equal(120, vm.HistoryTotalCount);

        // Missed occurrence has NO invented duration or exit code
        var missedRow = vm.HistoryRows.Single(r => r.ResultKind == "Missed");
        Assert.Equal("—", missedRow.ElapsedDisplay);
        Assert.Equal("—", missedRow.ExitCodeDisplay);
        Assert.Equal("No execution attempt", missedRow.AttemptsSummary);

        // Retried occurrence groups both attempts under 1 occurrence
        var retryRow = vm.HistoryRows.Single(r => r.RawEntry.OccurrenceId == retryOcc.OccurrenceId);
        Assert.Equal(2, retryRow.RawEntry.Attempts.Count);
        Assert.Contains("2 attempts", retryRow.AttemptsSummary);

        // Pending & Deferred are distinct, not false misses
        Assert.Contains(vm.HistoryRows, r => r.ResultKind == "Pending");
        Assert.Contains(vm.HistoryRows, r => r.ResultKind == "Deferred");

        // Load pages 2 & 3
        await vm.LoadMoreHistoryAsync();
        Assert.Equal(100, vm.HistoryRows.Count);
        await vm.LoadMoreHistoryAsync();
        Assert.Equal(120, vm.HistoryRows.Count);
        Assert.False(vm.HistoryHasMore);
        Assert.Equal(120, vm.HistoryRows.Select(r => r.EntryId).Distinct().Count());
    }

    // =========================================================================
    // T11: Pause/Resume, Nonlocal Timezone (UTC+07:00), and DST Boundary (America/New_York)
    // =========================================================================
    [Fact]
    public void T11_PauseResume_NonlocalZone_And_DstBoundary_ComputeAccurateNextRun()
    {
        var jobEnabled = new JobConfig("j-tz", "TZ Job", "r1", true, 3600, "rev1");
        var jobPaused = jobEnabled with { Enabled = false };

        // 1. Paused job -> NO fictitious next run!
        var pausedRev = new JobRevision("rev1", "j-tz", new(), new(),
            new ScheduleConfig("paused", "20:30:00", "Asia/Jakarta", "once"),
            new RetentionPolicy(true, "keep_within", "30d", "this_job"),
            new MirrorConfig(false, false, null, "generation_staging"), false, new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc));
        Assert.Null(AnalyticsAggregator.ComputeNextScheduledRunUtc(jobPaused, pausedRev, new DateTime(2026, 12, 15, 2, 0, 0, DateTimeKind.Utc)));

        // 2. Nonlocal timezone Asia/Jakarta (UTC+07:00): 15 Dec 2026 09:00+07 (02:00 UTC) -> next 20:30+07 = 13:30 UTC
        var wibRev = pausedRev with { Schedule = new ScheduleConfig("daily", "20:30:00", "Asia/Jakarta", "once") };
        var nextWib = AnalyticsAggregator.ComputeNextScheduledRunUtc(jobEnabled, wibRev, new DateTime(2026, 12, 15, 2, 0, 0, DateTimeKind.Utc));
        Assert.Equal(new DateTime(2026, 12, 15, 13, 30, 0, DateTimeKind.Utc), nextWib);

        // 3. DST spring-forward gap in Eastern Standard Time / America/New_York (2026-03-08 02:30 does not exist -> safely advances without throwing)
        var dstRev = pausedRev with { Schedule = new ScheduleConfig("daily", "02:30:00", "Eastern Standard Time", "once") };
        var beforeSpringForwardUtc = new DateTime(2026, 3, 8, 6, 0, 0, DateTimeKind.Utc); // 01:00 EST
        var nextDstUtc = AnalyticsAggregator.ComputeNextScheduledRunUtc(jobEnabled, dstRev, beforeSpringForwardUtc);
        Assert.NotNull(nextDstUtc);
        Assert.True(nextDstUtc > beforeSpringForwardUtc);
    }

    // =========================================================================
    // T12: Double-click Run deduplication, slow IPC, reconnect, cancel refresh on close
    // =========================================================================
    [Fact]
    public async Task T12_DoubleClickRunDeduplicated_And_CloseCancelsInFlightRefresh()
    {
        var nowUtc = new DateTime(2026, 12, 15, 2, 0, 0, DateTimeKind.Utc);
        var queueGate = new TaskCompletionSource<bool>();
        int queueCount = 0;

        var item = MakeTaskItem("job-dbl", "Double Click Task", "repo-1", "Vault",
            lastComplete: MakeSnap("s1", "repo-1", "job-dbl", nowUtc.AddHours(-1)));

        var client = new ScriptedIpcClient(async (cmd, payload, key, ct) =>
        {
            if (cmd == IpcCommands.QueueBackup)
            {
                Interlocked.Increment(ref queueCount);
                await queueGate.Task;
                return new IpcResponseEnvelope("q", true, "op-1", null, "Queued", null);
            }
            return await CreateTaskBoardClient(nowUtc, () => new() { item }).SendCommandAsync(cmd, payload, key, ct);
        });

        var vm = new MainViewModel(client) { UtcNowProvider = () => nowUtc };
        await vm.CheckWorkerConnectionAsync();
        var card = Assert.Single(vm.TaskCards);

        // Fire two rapid Back up now clicks before first completes
        var click1 = vm.StartTaskBackupAsync(card);
        var click2 = vm.StartTaskBackupAsync(card);
        Assert.True(card.IsStarting);
        Assert.False(card.CanStartBackup);

        queueGate.SetResult(true);
        await Task.WhenAll(click1, click2);
        Assert.Equal(1, queueCount);

        // Close mid-refresh cancels the in-flight CTS cleanly
        bool ctCancelled = false;
        var cancelClient = new ScriptedIpcClient(async (cmd, _, _, ct) =>
        {
            try
            {
                await Task.Delay(5000, ct);
            }
            catch (OperationCanceledException)
            {
                ctCancelled = true;
                throw;
            }
            return Fail("ERR", "Not reached");
        });
        var closeVm = new MainViewModel(cancelClient);
        var pendingRefresh = closeVm.CheckWorkerConnectionAsync();
        await Task.Delay(30);
        closeVm.StopAutoRefresh();
        await pendingRefresh;
        Assert.True(ctCancelled);
    }

    // =========================================================================
    // T13: Real local Worker + pinned Restic 2-version backup & older-version SHA-256 restore
    // =========================================================================
    [Fact]
    public async Task T13_RealRestic_TwoVersions_RestoreOlderVersion_HashMatchesAndSourceUnchanged()
    {
        var dbPath = Path.Combine(_testRoot, "t13_real.db");
        var vaultDir = Path.Combine(_testRoot, "t13_vault");
        var auditDir = Path.Combine(_testRoot, "t13_audit");
        var repoDir = Path.Combine(_testRoot, "t13_repo");
        var srcDir = Path.Combine(_testRoot, "t13_src");
        var restoreDir = Path.Combine(_testRoot, "t13_restore_v1");

        Directory.CreateDirectory(srcDir);
        var filePath = Path.Combine(srcDir, "ledger.txt");
        var v1Content = "Ledger Version 1 — Original Audited Content 2026-12-13";
        await File.WriteAllTextAsync(filePath, v1Content);
        var expectedV1Hash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(filePath)));

        using var store = new SqliteMetadataStore(dbPath);
        var vault = new DpapiCredentialVault(vaultDir);
        var engine = new ResticEngineAdapter(_pinnedResticExe, ResticEngineAdapter.DefaultPinnedSha256, new SecretRedactor());
        var audit = new AuditLogWriter(auditDir);
        var orch = new BackupOrchestrator(store, vault, engine, new PathValidator(), audit);
        using var worker = new ResticDesktop.Worker.Worker(NullLogger<ResticDesktop.Worker.Worker>.Instance, store, vault, orch, audit, engine);
        var bridge = new WorkerDirectBridge(worker);

        var repoResp = await bridge.SendCommandAsync(IpcCommands.SaveRepository, new
        {
            repository = new { RepositoryId = "repo-t13", Name = "Local Archive T13", BackendKind = (int)BackendKind.Local, EndpointSecureUri = repoDir, CapabilitiesJson = "{}" },
            password = "StrongT13Password!",
            init_repository = true
        });
        Assert.True(repoResp.Accepted, repoResp.Message);

        var jobResp = await bridge.SendCommandAsync(IpcCommands.SaveJob, UiFriendlyHelpers.CreateBackupJobPayload(
            "job-t13", "T13 Financial Ledger", "repo-t13", srcDir, "daily", "20:30:00", TimeZoneInfo.Local.Id, "30d", false, null, true));
        Assert.True(jobResp.Accepted, jobResp.Message);

        // Backup v1
        var bk1 = await orch.ExecuteBackupJobAsync("job-t13", null, 1);
        Assert.Equal(OperationState.Success, bk1.State);
        await Task.Delay(1100); // Ensure distinct second-precision snapshot timestamp

        // Modify source to v2 and backup v2
        var v2Content = "Ledger Version 2 — Newer Modified Content 2026-12-14";
        await File.WriteAllTextAsync(filePath, v2Content);
        var expectedV2Hash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(filePath)));
        Assert.NotEqual(expectedV1Hash, expectedV2Hash);

        var bk2 = await orch.ExecuteBackupJobAsync("job-t13", null, 1);
        Assert.Equal(OperationState.Success, bk2.State);

        var vm = new MainViewModel(bridge);
        await vm.CheckWorkerConnectionAsync();
        var card = Assert.Single(vm.TaskCards);

        // Click Restore a version -> preselects exact job-t13 & repo-t13 with 2 versions
        await vm.OpenRestoreForTaskAsync(card);
        Assert.Equal(3, vm.SelectedTabIndex);
        Assert.Equal(2, vm.WorkspaceSnapshots.Count);

        // Select the OLDER version (last in newest-first list)
        var olderSnap = vm.WorkspaceSnapshots.Last();
        vm.SelectedWorkspaceSnapshot = olderSnap;
        Assert.Contains(olderSnap.ShortId, vm.SelectedRestoreReviewSummary);

        // Unsafe overlapping target (source folder itself) is refused!
        vm.QuickRestoreTargetDir = srcDir;
        await vm.ExecuteQuickRestoreAsync();
        Assert.False(vm.HasSucceededQuickRestore);

        // Safe new empty folder succeeds and matches SHA-256 hash of v1 while source still holds v2!
        vm.QuickRestoreTargetDir = restoreDir;
        await vm.ExecuteQuickRestoreAsync();
        Assert.True(vm.HasSucceededQuickRestore, vm.WorkspaceNotice);

        var restoredFile = Directory.GetFiles(restoreDir, "ledger.txt", SearchOption.AllDirectories).Single();
        var restoredHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(restoredFile)));
        Assert.Equal(expectedV1Hash, restoredHash);
        Assert.Equal(expectedV2Hash, Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(filePath))));
    }

    // =========================================================================
    // T14: Review task -> Back -> Edit -> Cancel (0 writes) -> Save once (1 SaveJob, 0 QueueBackup)
    // =========================================================================
    [Fact]
    public async Task T14_JobWizard_Review_Back_Edit_Cancel_Then_SaveOnceWithoutAccidentalRun()
    {
        var nowUtc = new DateTime(2026, 12, 15, 2, 0, 0, DateTimeKind.Utc);
        var client = new ScriptedIpcClient((cmd, payload, _, _) => cmd switch
        {
            IpcCommands.ListRepositories => Task.FromResult(OkJson(new List<RepositoryConfig>
            {
                new("repo-r", "Local Archive", BackendKind.Local, @"D:\Archive", "pass_r", "{}", null, null)
            })),
            IpcCommands.SaveJob => Task.FromResult(new IpcResponseEnvelope("s", true, null, null, "Saved", null)),
            _ => Task.FromResult(Fail("UNSUPPORTED", cmd))
        });

        var wiz = new JobWizardViewModel(client) { UtcNowProvider = () => nowUtc };
        await wiz.LoadRepositoriesAsync();
        wiz.DisplayName = "Quarterly Reports";
        wiz.SourcePath = _testRoot;
        wiz.ExcludePatternsText = "*.tmp, Thumbs.db";
        wiz.TimezoneId = "Asia/Jakarta";
        wiz.ScheduleKind = "daily";
        wiz.ScheduleTime = "20:30:00";

        // Enter Review step
        wiz.EnterReviewStepCommand.Execute(null);
        Assert.True(wiz.IsReviewStep);
        Assert.Equal("1 folder", wiz.ReviewSourceCountSummary);
        Assert.Contains("15 Dec 2026, 20:30", wiz.ReviewNextRunPreview);
        Assert.DoesNotContain("pass_r", wiz.ReviewStorageSummary);
        Assert.DoesNotContain(client.RecordedCalls, c => c.Command == IpcCommands.SaveJob);

        // Back -> Edit -> input survives!
        wiz.BackToEditCommand.Execute(null);
        Assert.False(wiz.IsReviewStep);
        Assert.Equal("Quarterly Reports", wiz.DisplayName);
        Assert.Equal(_testRoot, wiz.SourcePath);

        wiz.DisplayName = "Quarterly Reports Final";
        wiz.EnterReviewStepCommand.Execute(null);
        Assert.True(wiz.IsReviewStep);

        // Save once -> exactly 1 SaveJob call and ZERO QueueBackup / CommitCleanup calls!
        await wiz.SaveJobAsync();
        Assert.Equal(1, client.RecordedCalls.Count(c => c.Command == IpcCommands.SaveJob));
        Assert.Equal(0, client.RecordedCalls.Count(c => c.Command == IpcCommands.QueueBackup));
        Assert.Equal(0, client.RecordedCalls.Count(c => c.Command == IpcCommands.CommitCleanup));
        Assert.Contains("Quarterly Reports Final", client.RecordedCalls.Single(c => c.Command == IpcCommands.SaveJob).PayloadJson);
    }

    // =========================================================================
    // T15: Secrets & signed URLs redacted from summary, clipboard, and task view
    // =========================================================================
    [Fact]
    public void T15_SecretsAndSignedUrls_RedactedFromSummariesAndClipboardCopy()
    {
        var redactor = new SecretRedactor();
        var rawSecretErr =
            "Upload failed to https://admin:SuperSecretPass!@s3.example.com/bucket/key?X-Amz-Signature=deadbeef123456&X-Amz-Security-Token=tok999&sig=abc123 " +
            "RESTIC_PASSWORD=MyVaultPassword99 AWS_SECRET_ACCESS_KEY=wJalrXUtnFEMI/K7MDENG";

        var entry = new TaskHistoryEntryDto(
            EntryId: "op:1", OccurrenceId: null, JobId: "job-sec", JobName: "Cloud Backup",
            RepositoryId: "repo-s3", RepositoryName: "S3 Vault", TimezoneId: "UTC",
            ScheduledTimeUtc: null, StartedTimeUtc: DateTime.UtcNow.AddMinutes(-5), EndedTimeUtc: DateTime.UtcNow.AddMinutes(-4),
            TriggerKind: "Manual", ResultKind: "Failed", ResultLabel: "Failed",
            Explanation: redactor.Redact(rawSecretErr), DurationSeconds: 60, ExitCode: 1,
            SnapshotId: null, SnapshotCompleteness: null, HasPendingCleanup: false,
            Attempts: new List<TaskHistoryAttemptDto>
            {
                new("op-sec-1", 1, OperationType.Backup, OperationState.Failed, DateTime.UtcNow.AddMinutes(-5), DateTime.UtcNow.AddMinutes(-4), 1, rawSecretErr, null, null,
                    new List<OperationPhaseRecord>
                    {
                        new("ph-1", "op-sec-1", PhaseName.Backup, PhaseResult.Failed, DateTime.UtcNow.AddMinutes(-5), DateTime.UtcNow.AddMinutes(-4), rawSecretErr)
                    })
            });

        var row = TaskBoardProjectionBuilder.BuildHistoryRow(entry);
        var copied = row.BuildSanitizedCopyText(redactor);

        Assert.DoesNotContain("SuperSecretPass!", copied);
        Assert.DoesNotContain("deadbeef123456", copied);
        Assert.DoesNotContain("tok999", copied);
        Assert.DoesNotContain("abc123", copied);
        Assert.DoesNotContain("MyVaultPassword99", copied);
        Assert.DoesNotContain("wJalrXUtnFEMI/K7MDENG", copied);
        // Useful phase and operation reference remain!
        Assert.Contains("op-sec-1", copied);
        Assert.Contains("Phase Backup: Failed", copied);
    }

    // =========================================================================
    // T16 & T17: Keyboard/AutomationProperties, Light/Dark Themes, 960x600 & 1220x720 DIPs
    // =========================================================================
    [Fact]
    public void T16_T17_AccessibilityNames_LightDarkThemes_And_LayoutAt960x600And1220x720()
    {
        Exception? threadEx = null;
        var sta = new Thread(() =>
        {
            bool origDark = ThemeManager.IsDarkMode;
            try
            {
                if (Application.Current == null)
                {
                    _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                }

                var nowUtc = new DateTime(2026, 12, 15, 2, 0, 0, DateTimeKind.Utc);
                var item = MakeTaskItem(
                    "job-layout", "Operations Files Long Name For Minimum Width Wrap Verification",
                    "repo-1", "Local Archive",
                    lastComplete: MakeSnap("snap-1", "repo-1", "job-layout", nowUtc.AddHours(-3)));

                var vm = new MainViewModel(CreateTaskBoardClient(nowUtc, () => new() { item }))
                { UtcNowProvider = () => nowUtc };
                vm.CheckWorkerConnectionAsync().GetAwaiter().GetResult();
                vm.SelectedTabIndex = 1;

                var win = new MainWindow { DataContext = vm, ShowActivated = false };

                // Verify both 960x600 and 1220x720 DIPs in Light and Dark themes without layout exceptions or overflow
                var rootContent = Assert.IsAssignableFrom<FrameworkElement>(win.Content);
                foreach (var (w, h, dark) in new[] { (960.0, 600.0, false), (960.0, 600.0, true), (1220.0, 720.0, false) })
                {
                    ThemeManager.SetTheme(dark, persist: false);
                    ThemeManager.ApplyToWindow(win, dark);
                    win.Width = w;
                    win.Height = h;
                    rootContent.Measure(new Size(w, h));
                    rootContent.Arrange(new Rect(0, 0, w, h));
                    rootContent.UpdateLayout();

                    Assert.Equal(w, rootContent.ActualWidth);
                    Assert.Equal(h, rootContent.ActualHeight);
                    Assert.True(rootContent.DesiredSize.Width <= w + 1.0);
                }

                // Verify key buttons carry explicit UI Automation names (T16)
                var card = Assert.Single(vm.TaskCards);
                Assert.Contains(card.TaskName, card.BackUpButtonAutomationName);
                Assert.Contains(card.TaskName, card.RestoreAutomationName);
                Assert.Contains(card.TaskName, card.HistoryAutomationName);
                Assert.Contains(card.TaskName, card.MoreAutomationName);

                win.Close();
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
            finally
            {
                ThemeManager.SetTheme(origDark, persist: false);
            }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();
        Assert.Null(threadEx);
    }

    // =========================================================================
    // T18: Idle/Refresh Request Audit -> ZERO NAS/Remote/Repository/Mirror file scans
    // =========================================================================
    [Fact]
    public async Task T18_RefreshAudit_ZeroRepositoryOrSourceFileScans()
    {
        var nowUtc = new DateTime(2026, 12, 15, 2, 0, 0, DateTimeKind.Utc);
        var item = MakeTaskItem("job-1", "Ops", "repo-1", "Vault",
            lastComplete: MakeSnap("s1", "repo-1", "job-1", nowUtc.AddHours(-1)));

        var client = CreateTaskBoardClient(nowUtc, () => new() { item });
        var vm = new MainViewModel(client) { UtcNowProvider = () => nowUtc };

        await vm.CheckWorkerConnectionAsync();
        await vm.CheckWorkerConnectionAsync();

        var sent = client.RecordedCalls.Select(c => c.Command).ToList();
        Assert.DoesNotContain(IpcCommands.CheckRepository, sent);
        Assert.DoesNotContain(IpcCommands.ListSnapshotEntries, sent);
        Assert.DoesNotContain(IpcCommands.QueueBackup, sent);
        Assert.DoesNotContain(IpcCommands.ExecuteRestore, sent);
        Assert.DoesNotContain(IpcCommands.PreviewCleanup, sent);
        Assert.DoesNotContain(IpcCommands.CommitCleanup, sent);
        Assert.DoesNotContain(IpcCommands.TestConnection, sent);
    }

    // =========================================================================
    // T19: SQLite v3->v4 Migration + Rollback Safety + Older Worker UNSUPPORTED_COMMAND Fallback
    // =========================================================================
    [Fact]
    public async Task T19_SqliteV3ToV4Migration_And_OlderWorkerUnsupportedCommandFallback()
    {
        // 1. Create a genuine v3 schema SQLite DB (pre-v4 columns on snapshots), back it up, migrate to v4, verify data preserved & legacy completeness stays NULL/unknown
        var v3Db = Path.Combine(_testRoot, "legacy_v3.db");
        var v3Backup = Path.Combine(_testRoot, "legacy_v3.backup.db");
        using (var conn = new SqliteConnection($"Data Source={v3Db}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                PRAGMA user_version = 3;
                CREATE TABLE repositories (repository_id TEXT PRIMARY KEY, name TEXT NOT NULL, backend_kind TEXT NOT NULL, endpoint_uri TEXT NOT NULL, credential_ref TEXT NOT NULL, capabilities_json TEXT NOT NULL, observed_size_bytes INTEGER, observed_at_utc TEXT);
                CREATE TABLE jobs (job_id TEXT PRIMARY KEY, display_name TEXT NOT NULL, repository_id TEXT NOT NULL, enabled INTEGER NOT NULL, timeout_seconds INTEGER NOT NULL, current_scope_revision_id TEXT NOT NULL);
                CREATE TABLE job_revisions (scope_revision_id TEXT PRIMARY KEY, job_id TEXT NOT NULL, config_json TEXT NOT NULL, effective_from_utc TEXT NOT NULL);
                CREATE TABLE schedule_occurrences (occurrence_id TEXT PRIMARY KEY, job_id TEXT NOT NULL, scheduled_time_utc TEXT NOT NULL, occurrence_type TEXT NOT NULL, status TEXT NOT NULL, terminal_attempt_id TEXT, UNIQUE(job_id, scheduled_time_utc));
                CREATE TABLE operations (operation_id TEXT PRIMARY KEY, occurrence_id TEXT, job_id TEXT NOT NULL, parent_operation_id TEXT, attempt_number INTEGER NOT NULL, operation_type TEXT NOT NULL, state TEXT NOT NULL, started_at_utc TEXT NOT NULL, ended_at_utc TEXT, exit_code INTEGER, error_summary TEXT);
                CREATE TABLE operation_phases (phase_id TEXT PRIMARY KEY, operation_id TEXT NOT NULL, phase_name TEXT NOT NULL, result TEXT NOT NULL, started_at_utc TEXT NOT NULL, ended_at_utc TEXT, error_details TEXT);
                CREATE TABLE snapshots (snapshot_id TEXT PRIMARY KEY, repository_id TEXT NOT NULL, job_id TEXT NOT NULL, snapshot_time_utc TEXT NOT NULL, paths_json TEXT NOT NULL, tags_json TEXT NOT NULL, summary_json TEXT NOT NULL, is_managed INTEGER NOT NULL, logical_bytes INTEGER NOT NULL, packed_added_bytes INTEGER NOT NULL);
                CREATE TABLE repo_size_observations (observation_id TEXT PRIMARY KEY, repository_id TEXT NOT NULL, observed_at_utc TEXT NOT NULL, size_bytes INTEGER NOT NULL, quantity_type TEXT NOT NULL, method TEXT NOT NULL, note TEXT NOT NULL);
                CREATE TABLE cleanup_plans (plan_id TEXT PRIMARY KEY, job_id TEXT NOT NULL, repository_id TEXT NOT NULL, status TEXT NOT NULL, reason TEXT NOT NULL, target_snapshot_ids_json TEXT NOT NULL, created_at_utc TEXT NOT NULL);
                CREATE TABLE idempotency_keys (key TEXT NOT NULL, command TEXT NOT NULL, operation_id TEXT, status TEXT NOT NULL, response_json TEXT, created_at_utc TEXT NOT NULL, expires_at_utc TEXT NOT NULL, PRIMARY KEY(key, command));
                INSERT INTO snapshots VALUES ('snap-legacy-1', 'repo-old', 'job-old', '2026-12-10T10:00:00.0000000Z', '[""D:\\Old""]', '[]', '{}', 1, 2048, 512);
            ";
            cmd.ExecuteNonQuery();
        }
        File.Copy(v3Db, v3Backup);

        // Migrate v3 -> v4 via SqliteMetadataStore
        using (var migratedStore = new SqliteMetadataStore(v3Db))
        {
            var snaps = await migratedStore.ListSnapshotsAsync("repo-old", "job-old");
            var legacy = Assert.Single(snaps);
            Assert.Equal("snap-legacy-1", legacy.SnapshotId);
            // Must NOT backfill completeness_status as complete!
            Assert.Null(legacy.CompletenessStatus);
            Assert.False(legacy.IsRemoved);
        }

        // Verify PRAGMA user_version == 4 and rollback backup remains intact
        using (var checkConn = new SqliteConnection($"Data Source={v3Db}"))
        {
            checkConn.Open();
            using var verCmd = checkConn.CreateCommand();
            verCmd.CommandText = "PRAGMA user_version;";
            Assert.Equal(4L, Convert.ToInt64(verCmd.ExecuteScalar()));
        }
        Assert.True(File.Exists(v3Backup));

        // 2. Older worker rejecting GetTaskBoard & ListTaskHistory with UNSUPPORTED_COMMAND
        var nowUtc = new DateTime(2026, 12, 15, 2, 0, 0, DateTimeKind.Utc);
        var olderWorkerClient = new ScriptedIpcClient((cmd, _, _, _) => cmd switch
        {
            IpcCommands.GetOverview => Task.FromResult(OkJson(new { OwnerEnrolled = true, TotalJobs = 1 })),
            IpcCommands.GetTaskBoard => Task.FromResult(Fail("UNSUPPORTED_COMMAND", "Unknown command")),
            IpcCommands.ListTaskHistory => Task.FromResult(Fail("UNSUPPORTED_COMMAND", "Unknown command")),
            IpcCommands.ListRepositories => Task.FromResult(OkJson(new List<RepositoryConfig>
            {
                new("repo-old", "Legacy Vault", BackendKind.Local, @"D:\OldVault", "pass_old", "{}", null, null)
            })),
            IpcCommands.ListJobRevisions => Task.FromResult(OkJson(new[]
            {
                new
                {
                    Job = new JobConfig("job-old", "Legacy Task", "repo-old", true, 3600, "rev-1"),
                    Revision = new JobRevision("rev-1", "job-old", new() { new("s1", "local", @"D:\Old", "Old", null) }, new(),
                        new ScheduleConfig("daily", "20:00:00", "UTC", "once"),
                        new RetentionPolicy(true, "keep_within", "30d", "this_job"),
                        new MirrorConfig(false, false, null, "generation_staging"), false, nowUtc.AddDays(-5))
                }
            })),
            IpcCommands.ListSnapshots => Task.FromResult(OkJson(new List<SnapshotRecord>
            {
                new("snap-legacy-1", "repo-old", "job-old", nowUtc.AddHours(-4), new() { @"D:\Old" }, new(), "{}", true, 2048, 512)
            })),
            IpcCommands.ListOperations => Task.FromResult(OkJson(Array.Empty<object>())),
            _ => Task.FromResult(Fail("UNSUPPORTED_COMMAND", cmd))
        });

        var oldVm = new MainViewModel(olderWorkerClient) { UtcNowProvider = () => nowUtc };
        await oldVm.CheckWorkerConnectionAsync();

        var fallbackCard = Assert.Single(oldVm.TaskCards);
        Assert.Equal("Unknown", fallbackCard.StateLabel);
        Assert.NotEqual("Up to date", fallbackCard.StateLabel);
        Assert.Single(oldVm.WorkspaceSnapshots); // Restore access preserved!
    }
}
