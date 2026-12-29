using System.Text.Json;
using System.Threading;
using System.Windows;
using ResticDesktop.Core.Enums;
using ResticDesktop.Core.Ipc;
using ResticDesktop.Core.Models;
using ResticDesktop.Engine;
using ResticDesktop.UI;
using ResticDesktop.UI.ViewModels;
using Xunit;

namespace ResticDesktop.Tests;

public class OptionCMinimalistPremiumTests
{
    [Theory]
    [InlineData("Current", "Last known")]
    [InlineData("Matches backup", "Last known")]
    [InlineData("Previous version", "Previous version")]
    [InlineData("Blocked", "Blocked")]
    public void OfflineCopyNeverClaimsCurrentAndPreservesWarnings(string original, string expected)
    {
        var card = new TaskCardViewModel
        {
            MirrorEnabled = true, MirrorStatusLabel = original, IsOfflineSnapshot = true,
            MirrorVersionSubtext = "14 Dec 2026, 20:36"
        };
        card.RecomputeHeadlineState();
        Assert.Equal(expected, card.MirrorStatusLabel);
        Assert.Equal("14 Dec 2026, 20:36", card.MirrorVersionSubtext);
        Assert.False(card.CanStartBackup);
        if (expected == "Last known") Assert.Equal("Open mirror", card.OpenCopyButtonLabel);
    }

    private sealed class RecordingIpcClient : IIpcClient
    {
        private readonly Func<string, object?, IpcResponseEnvelope> _handler;
        public List<(string Command, string PayloadJson)> Calls { get; } = new();

        public RecordingIpcClient(Func<string, object?, IpcResponseEnvelope> handler) => _handler = handler;

        public Task<IpcResponseEnvelope> SendCommandAsync(string command, object? payload = null, string? idempotencyKey = null, CancellationToken ct = default)
        {
            var json = JsonSerializer.Serialize(payload ?? new { });
            lock (Calls) Calls.Add((command, json));
            return Task.FromResult(_handler(command, payload));
        }

        public Task<bool> PingAsync(CancellationToken ct = default) => Task.FromResult(true);
    }

    private static IpcResponseEnvelope OkJson(object data) =>
        new("r", true, null, null, "OK", JsonSerializer.Serialize(data));

    private static TaskBoardItemDto MakeTask(
        string jobId,
        string name,
        string repoId,
        string repoName,
        DateTime snapUtc,
        DateTime nextRunUtc,
        CleanupPlan? cleanup = null,
        TaskBoardMirrorInfo? mirror = null,
        string tzId = "Asia/Jakarta",
        bool scopeChanged = false)
    {
        var sources = Enumerable.Range(1, 19)
            .Select(i => new SourceRoot($"s-{i:00}", "smb", $@"\\nas-lab.example.invalid\Team\Folder_{i:00}", $"Folder_{i:00}", null))
            .ToList();
        var job = new JobConfig(jobId, name, repoId, true, 3600, $"rev-{jobId}");
        var rev = new JobRevision($"rev-{jobId}", jobId, sources, new() { "*.tmp" },
            new ScheduleConfig("daily", "20:30:00", tzId, "once"),
            new RetentionPolicy(true, "keep_within", "30d", "this_job"),
            new MirrorConfig(mirror?.Enabled == true, false, mirror?.ConfiguredRootPath, "generation_staging"),
            false, snapUtc.AddDays(-10));
        var repo = new RepositoryConfig(repoId, repoName, BackendKind.Local, @"D:\Archive", $"pass_{repoId}", "{}", 10_000_000, snapUtc);
        var snap = new TaskBoardSnapshotSummary("snap-14", repoId, jobId, snapUtc, snapUtc, "engine_capture", "complete", "op-14", $"rev-{jobId}", true, false, 10_000, 1_000, new() { @"\\nas-lab.example.invalid\Team\Folder_01" });

        return new TaskBoardItemDto(job, rev, repo, nextRunUtc, null, snap, null, null, new(), scopeChanged,
            mirror ?? new TaskBoardMirrorInfo(true, false, @"D:\Copies", $@"D:\Copies\{jobId}\Latest", "gen-1", "snap-14", snapUtc, snapUtc.AddMinutes(2), true, false, null),
            cleanup, 0, null);
    }

    [Theory]
    [InlineData("PROPOSED", 0, false)]
    [InlineData("HELD_FOR_REVIEW", 0, false)]
    [InlineData("PROPOSED", 1, true)]
    [InlineData("HELD_FOR_REVIEW", 1, true)]
    [InlineData("COMMITTED", 1, false)]
    public async Task CleanupWithNoTargetsNeedsNoApproval(string status, int targets, bool pending)
    {
        var now = DateTime.UtcNow;
        var plan = new CleanupPlan("preview", "repo-1", "job-nas",
            targets == 0 ? new() : new() { "expired" }, status,
            targets == 0 ? "No snapshots exceed the 30-day retention window." : "Old backup",
            now, null);
        var item = MakeTask("job-nas", "Team NAS", "repo-1", "Local archive",
            now.AddHours(-2), now.AddHours(6), cleanup: plan);
        var card = TaskBoardProjectionBuilder.BuildCard(item, now, new ResticDesktop.Core.Security.SecretRedactor());
        Assert.Equal(pending, card.HasPendingCleanup);
        if (targets == 0)
        {
            Assert.DoesNotContain("Cleanup", card.AttentionBannerText);
            var client = new RecordingIpcClient((cmd, _) => cmd switch
            {
                IpcCommands.GetOverview => OkJson(new { OwnerEnrolled = true, TotalJobs = 1, ActiveJobs = 1 }),
                IpcCommands.GetTaskBoard => OkJson(new TaskBoardResponseDto(now, new() { item }, true, 1)),
                IpcCommands.ListRepositories => OkJson(new[] { item.Repository! }),
                IpcCommands.ListJobRevisions => OkJson(new[] { new { item.Job, item.Revision } }),
                IpcCommands.PreviewCleanup => OkJson(plan),
                _ => OkJson(Array.Empty<object>())
            });
            var vm = new MainViewModel(client);
            await vm.CheckWorkerConnectionAsync();
            await vm.ReviewCleanupForTaskAsync(Assert.Single(vm.TaskCards));
            Assert.False(vm.HasPendingCleanupPlan);
            Assert.Empty(vm.CleanupPlanId);
            Assert.Equal(0, vm.CleanupTargetCount);
            Assert.Contains("No snapshots", vm.WorkspaceNotice);
            await vm.CommitCleanupAsync();
            Assert.DoesNotContain(client.Calls, c => c.Command == IpcCommands.CommitCleanup);
        }
    }

    [Fact]
    public async Task C01_C02_SingleTaskApproval_BackupSavedAndCurrentCoexist_AndReviewNeverCommitsCleanup()
    {
        var nowUtc = new DateTime(2026, 12, 15, 4, 31, 0, DateTimeKind.Utc); // 11:31 +07
        var snapUtc = new DateTime(2026, 12, 14, 13, 36, 0, DateTimeKind.Utc); // 20:36 +07
        var nextUtc = new DateTime(2026, 12, 15, 13, 30, 0, DateTimeKind.Utc); // Today, 20:30 +07
        var heldPlan = new CleanupPlan("plan-99", "repo-1", "job-nas", new() { "snap-old-1" }, "HELD_FOR_REVIEW", "Cleanup exceeds threshold.", nowUtc.AddMinutes(-10), null);
        var item = MakeTask("job-nas", "Team NAS", "repo-1", "Local archive", snapUtc, nextUtc, cleanup: heldPlan);

        var history = new TaskHistoryPageDto(nowUtc, 1, 50, 3, false, new()
        {
            new("occ:1", "occ-1", "job-nas", "Team NAS", "repo-1", "Local archive", "Asia/Jakarta",
                snapUtc.AddMinutes(-6), snapUtc.AddMinutes(-5), snapUtc, "Scheduled", "RetentionBlocked", "Backup saved",
                "Backup saved. Cleanup needs approval.", 300, 0, "snap-14", "complete", true, new()),
            new("occ:2", "occ-2", "job-nas", "Team NAS", "repo-1", "Local archive", "Asia/Jakarta",
                snapUtc.AddDays(-1), snapUtc.AddDays(-1), snapUtc.AddDays(-1).AddMinutes(4), "Scheduled", "Success", "Completed",
                "Backup finished cleanly.", 240, 0, "snap-13", "complete", false, new()),
            new("occ:3", "occ-3", "job-nas", "Team NAS", "repo-1", "Local archive", "Asia/Jakarta",
                snapUtc.AddDays(-2), snapUtc.AddDays(-2), snapUtc.AddDays(-2).AddMinutes(4), "Scheduled", "Success", "Completed",
                "Backup finished cleanly.", 240, 0, "snap-12", "complete", false, new())
        });

        var client = new RecordingIpcClient((cmd, _) => cmd switch
        {
            IpcCommands.GetOverview => OkJson(new { OwnerEnrolled = true, TotalJobs = 1, ActiveJobs = 1 }),
            IpcCommands.GetTaskBoard => OkJson(new TaskBoardResponseDto(nowUtc, new() { item }, true, 1)),
            IpcCommands.ListRepositories => OkJson(new[] { item.Repository! }),
            IpcCommands.ListJobRevisions => OkJson(new[] { new { item.Job, item.Revision } }),
            IpcCommands.ListSnapshots => OkJson(Array.Empty<SnapshotRecord>()),
            IpcCommands.ListOperations => OkJson(Array.Empty<object>()),
            IpcCommands.ListTaskHistory => OkJson(history),
            IpcCommands.PreviewCleanup => OkJson(heldPlan),
            _ => new IpcResponseEnvelope("r", false, null, "NO_DATA", "No data", null)
        });

        var vm = new MainViewModel(client) { UtcNowProvider = () => nowUtc };
        await vm.CheckWorkerConnectionAsync();

        // C01: Single task hides permanent search/filter toolbar; Ctrl+F / OpenSearchFilterBar reveals it
        Assert.False(vm.HasMultipleTasks);
        Assert.False(vm.ShowTaskToolbar);
        vm.OpenSearchFilterBarCommand.Execute(null);
        vm.SelectedTabIndex = 1;
        vm.OpenSearchFilterBarCommand.Execute(null);
        Assert.True(vm.ShowTaskToolbar);

        // C02: Backup saved + Current coexist with ONE single amber approval notice line
        var card = Assert.Single(vm.TaskCards);
        Assert.Equal("Backup saved", card.StateLabel);
        Assert.Equal("Good", card.StateTone);
        Assert.Equal("Current", card.MirrorStatusLabel);
        Assert.Equal("Today, 20:30", card.NextRunPrimaryText);
        Assert.Equal("15 Dec 2026", card.NextRunSecondaryText);
        Assert.True(card.HasAttentionBanner);
        Assert.Equal("Cleanup pending", card.AttentionBannerText);
        Assert.Equal("Review", card.NoticeActionLabel);
        Assert.Equal("ReviewCleanup", card.NoticeActionKey);
        Assert.False(card.HasSecondaryIssues);

        // Clicking "Review" opens PreviewCleanup ONLY and NEVER calls CommitCleanup!
        await vm.ExecuteTaskNoticeActionCommand.ExecuteAsync(card);
        Assert.Equal(2, vm.SelectedTabIndex);
        Assert.True(vm.HasPendingCleanupPlan);
        Assert.Contains(client.Calls, c => c.Command == IpcCommands.PreviewCleanup);
        Assert.DoesNotContain(client.Calls, c => c.Command == IpcCommands.CommitCleanup);

        // C11: Recent activity populated from already-loaded history (up to 3 rows) with zero extra IPC
        Assert.True(vm.HasRecentActivity);
        Assert.Equal(3, vm.RecentActivityItems.Count);
        Assert.Equal("Backup saved", vm.RecentActivityItems[0].ResultLabel);

        vm.ViewAllHistoryCommand.Execute(null);
        Assert.Equal(5, vm.SelectedTabIndex);
        Assert.True(vm.HasHistoryReturnContext);
        vm.ReturnFromHistoryCommand.Execute(null);
        Assert.Equal(2, vm.SelectedTabIndex);
    }

    [Fact]
    public async Task C06_C08_MultiIssueDiscoverability_And_MultipleTasksToolbarShown()
    {
        var nowUtc = new DateTime(2026, 12, 15, 4, 31, 0, DateTimeKind.Utc);
        var overdueSnapUtc = nowUtc.AddHours(-30);
        var nextUtc = new DateTime(2026, 12, 15, 13, 30, 0, DateTimeKind.Utc);
        var heldPlan = new CleanupPlan("plan-1", "repo-1", "job-1", new() { "s0" }, "HELD_FOR_REVIEW", "Held.", nowUtc, null);

        var t1 = MakeTask("job-1", "Team NAS", "repo-1", "Local archive", overdueSnapUtc, nextUtc, cleanup: heldPlan, scopeChanged: true);
        var t2 = MakeTask("job-2", "Team NAS", "repo-2", "Offsite archive", nowUtc.AddHours(-2), nextUtc);

        var client = new RecordingIpcClient((cmd, _) => cmd switch
        {
            IpcCommands.GetOverview => OkJson(new { OwnerEnrolled = true, TotalJobs = 2, ActiveJobs = 2 }),
            IpcCommands.GetTaskBoard => OkJson(new TaskBoardResponseDto(nowUtc, new() { t1, t2 }, true, 2)),
            IpcCommands.ListRepositories => OkJson(new[] { t1.Repository!, t2.Repository! }),
            IpcCommands.ListJobRevisions => OkJson(new[] { new { t1.Job, t1.Revision }, new { t2.Job, t2.Revision } }),
            IpcCommands.ListSnapshots => OkJson(Array.Empty<SnapshotRecord>()),
            IpcCommands.ListOperations => OkJson(Array.Empty<object>()),
            IpcCommands.ListTaskHistory => OkJson(new TaskHistoryPageDto(nowUtc, 1, 50, 0, false, new())),
            _ => new IpcResponseEnvelope("r", false, null, "NO_DATA", "No data", null)
        });

        var vm = new MainViewModel(client) { UtcNowProvider = () => nowUtc };
        await vm.CheckWorkerConnectionAsync();

        // Multiple tasks exposes search & attention filter row automatically
        Assert.True(vm.HasMultipleTasks);
        Assert.True(vm.ShowTaskToolbar);

        // Task 1 has Overdue (primary priority) + Cleanup needs approval + Scope change -> secondary issues discoverable!
        var card1 = vm.TaskCards.Single(c => c.JobId == "job-1");
        Assert.Equal("Overdue", card1.StateLabel);
        Assert.Equal("Bad", card1.StateTone);
        Assert.Equal("Matches backup", card1.MirrorStatusLabel);
        Assert.True(card1.HasSecondaryIssues);
        Assert.Contains(card1.SecondaryIssues, s => s.Contains("Cleanup pending", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(card1.SecondaryIssues, s => s.Contains("Source folders changed", StringComparison.OrdinalIgnoreCase));
        Assert.False(card1.IsSecondaryIssuesExpanded);
        vm.ToggleSecondaryIssuesCommand.Execute(card1);
        Assert.True(card1.IsSecondaryIssuesExpanded);
    }

    [Fact]
    public void C03_C04_C12_C13_C15_AllSevenViewsRenderAt960x600And1220x720_LightAndDark_WithZeroExtraScans()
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

                var nowUtc = new DateTime(2026, 12, 15, 4, 31, 0, DateTimeKind.Utc);
                var item = MakeTask("job-1", "Team NAS", "repo-1", "Local archive", nowUtc.AddHours(-3), nowUtc.AddHours(8));
                var client = new RecordingIpcClient((cmd, _) => cmd switch
                {
                    IpcCommands.GetOverview => OkJson(new { OwnerEnrolled = true, TotalJobs = 1, ActiveJobs = 1 }),
                    IpcCommands.GetTaskBoard => OkJson(new TaskBoardResponseDto(nowUtc, new() { item }, true, 1)),
                    IpcCommands.ListRepositories => OkJson(new[] { item.Repository! }),
                    IpcCommands.ListJobRevisions => OkJson(new[] { new { item.Job, item.Revision } }),
                    IpcCommands.ListSnapshots => OkJson(Array.Empty<SnapshotRecord>()),
                    IpcCommands.ListOperations => OkJson(Array.Empty<object>()),
                    IpcCommands.ListTaskHistory => OkJson(new TaskHistoryPageDto(nowUtc, 1, 50, 0, false, new())),
                    _ => new IpcResponseEnvelope("r", false, null, "NO_DATA", "No data", null)
                });

                var vm = new MainViewModel(client) { UtcNowProvider = () => nowUtc };
                vm.CheckWorkerConnectionAsync().GetAwaiter().GetResult();
                int callsAfterLoad = client.Calls.Count;

                var win = new MainWindow { DataContext = vm, ShowActivated = false };
                var root = Assert.IsAssignableFrom<FrameworkElement>(win.Content);

                // Navigate all 7 views (Home, Backup Tasks, Storage, Restore, Reports, History, Settings) at 960x600 Dark & 1220x720 Light
                foreach (var (w, h, dark) in new[] { (960.0, 600.0, true), (960.0, 600.0, false), (1220.0, 720.0, false) })
                {
                    ThemeManager.SetTheme(dark, persist: false);
                    ThemeManager.ApplyToWindow(win, dark);
                    for (int tab = 0; tab <= 6; tab++)
                    {
                        vm.SelectedTabIndex = tab;
                        root.Measure(new Size(w, h));
                        root.Arrange(new Rect(0, 0, w, h));
                        root.UpdateLayout();
                        Assert.Equal(w, root.ActualWidth);
                        Assert.Equal(h, root.ActualHeight);
                    }
                }

                // C15: Navigating all 7 views in both themes triggers ZERO new IPC or source/repository scans!
                Assert.Equal(callsAfterLoad, client.Calls.Count);
                Assert.DoesNotContain(client.Calls, c => c.Command == IpcCommands.CheckRepository || c.Command == IpcCommands.QueueBackup);

                // C12: Footer & Task automation names present
                Assert.Equal("Connected", vm.ServiceConnectionFooterLabel);
                var card = Assert.Single(vm.TaskCards);
                Assert.Contains("Team NAS", card.FoldersToggleAutomationName);
                Assert.Contains("Team NAS", card.BackUpButtonAutomationName);
                Assert.Contains("Team NAS", card.MoreAutomationName);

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

    [Fact]
    public async Task UxPolish_QuickSetup_RejectsDestinationInsideSource_AndTogglesScheduleActive()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "restic-qs-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var client = new RecordingIpcClient((_, _) => OkJson(Array.Empty<object>()));
            var vm = new QuickSetupViewModel(client)
            {
                PlanName = "Docs",
                SourceFolderPath = tempRoot,
                UseNewLocalStorage = true,
                NewStorageName = "Nested",
                NewStorageFolderPath = Path.Combine(tempRoot, "Backups"),
                BackupPassword = "correct-horse-battery-staple"
            };

            // Schedule toggle: daily -> active, paused -> inactive
            Assert.True(vm.IsScheduleActive);
            vm.SelectedFrequency = vm.FrequencyOptions.Single(f => f.Kind == "paused");
            Assert.False(vm.IsScheduleActive);

            // Preventive validation: destination inside source folder must be blocked with 0 IPC calls
            await vm.FinishQuickSetupCommand.ExecuteAsync(null);
            Assert.Contains("inside", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(client.Calls, c => c.Command == IpcCommands.SaveRepository || c.Command == IpcCommands.SaveJob);
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void UxPolish_JobWizard_ScheduleActiveTogglesOnPaused()
    {
        var client = new RecordingIpcClient((_, _) => OkJson(Array.Empty<object>()));
        var vm = new JobWizardViewModel(client);
        Assert.True(vm.IsScheduleActive);
        vm.ScheduleKind = "paused";
        Assert.False(vm.IsScheduleActive);
        vm.ScheduleKind = "daily";
        Assert.True(vm.IsScheduleActive);
    }

    [Fact]
    public void UxPolish_SnapshotTreeFilter_FiltersNodesAndPreservesCheckedState()
    {
        var nodes = new List<ResticSnapshotNode>
        {
            new("Finance", "dir", "/Finance", null, DateTime.UtcNow),
            new("Q4-Ledger.xlsx", "file", "/Finance/Q4-Ledger.xlsx", 1024, DateTime.UtcNow),
            new("Contracts", "dir", "/Contracts", null, DateTime.UtcNow),
            new("Agreement.docx", "file", "/Contracts/Agreement.docx", 2048, DateTime.UtcNow),
            new("Notes.txt", "file", "/Contracts/Notes.txt", 512, DateTime.UtcNow)
        };
        var roots = SnapshotTreeBuilder.BuildTree(nodes);
        var contractsFile = roots.Single(r => r.Name == "Contracts").Children.Single(c => c.Name == "Agreement.docx");
        contractsFile.IsChecked = true;

        SnapshotTreeBuilder.ApplyFilter(roots, "ledger");
        Assert.True(roots.Single(r => r.Name == "Finance").IsVisibleInFilter);
        Assert.True(roots.Single(r => r.Name == "Finance").IsExpanded);
        Assert.False(roots.Single(r => r.Name == "Contracts").IsVisibleInFilter);

        // Hidden checked node remains checked!
        Assert.Contains("/Contracts/Agreement.docx", SnapshotTreeBuilder.CollectCheckedPaths(roots));

        // Clearing filter restores visibility
        SnapshotTreeBuilder.ApplyFilter(roots, string.Empty);
        Assert.True(roots.Single(r => r.Name == "Contracts").IsVisibleInFilter);
    }

    [Fact]
    public async Task UxPolish_CancelRunConfirmation_RecentActivityNavigation_RestoreReturn_CopyAndThemeSwitch()
    {
        var nowUtc = new DateTime(2026, 12, 15, 4, 31, 0, DateTimeKind.Utc);
        var item = MakeTask("job-nas", "Team NAS", "repo-1", "Local archive", nowUtc.AddHours(-2), nowUtc.AddHours(6));
        var history = new TaskHistoryPageDto(nowUtc, 1, 50, 2, false, new()
        {
            new("occ:1", "occ-1", "job-nas", "Team NAS", "repo-1", "Local archive", "Asia/Jakarta",
                nowUtc.AddHours(-2), nowUtc.AddHours(-2), nowUtc.AddHours(-2).AddMinutes(4), "Scheduled", "Success", "Completed",
                "Backup finished cleanly.", 240, 0, "snap-14", "complete", false, new()),
            new("occ:2", "occ-2", "job-nas", "Team NAS", "repo-1", "Local archive", "Asia/Jakarta",
                nowUtc.AddDays(-1), nowUtc.AddDays(-1), nowUtc.AddDays(-1).AddMinutes(4), "Scheduled", "Partial", "Partial",
                "1 file skipped.", 240, 3, "snap-13", "partial", false, new())
        });

        var client = new RecordingIpcClient((cmd, _) => cmd switch
        {
            IpcCommands.GetOverview => OkJson(new { OwnerEnrolled = true, TotalJobs = 1, ActiveJobs = 1 }),
            IpcCommands.GetTaskBoard => OkJson(new TaskBoardResponseDto(nowUtc, new() { item }, true, 1)),
            IpcCommands.ListRepositories => OkJson(new[] { item.Repository! }),
            IpcCommands.ListJobRevisions => OkJson(new[] { new { item.Job, item.Revision } }),
            IpcCommands.ListSnapshots => OkJson(Array.Empty<SnapshotRecord>()),
            IpcCommands.ListOperations => OkJson(Array.Empty<object>()),
            IpcCommands.ListTaskHistory => OkJson(history),
            IpcCommands.CancelOperation => OkJson(new { }),
            _ => new IpcResponseEnvelope("r", false, null, "NO_DATA", "No data", null)
        });

        string? lastCopied = null;
        var vm = new MainViewModel(client)
        {
            UtcNowProvider = () => nowUtc,
            CopyTextToClipboard = t => lastCopied = t
        };
        await vm.CheckWorkerConnectionAsync();
        vm.SelectedTabIndex = 1;
        var card = Assert.Single(vm.TaskCards);

        // 1. Cancel confirmation: declining sends 0 CancelOperation IPC calls
        vm.ConfirmPrompt = (_, _) => false;
        await vm.CancelTaskRunCommand.ExecuteAsync(card);
        Assert.DoesNotContain(client.Calls, c => c.Command == IpcCommands.CancelOperation);

        // Accepting sends CancelOperation and resets IsCancelling afterward
        vm.ConfirmPrompt = (_, _) => true;
        await vm.CancelTaskRunCommand.ExecuteAsync(card);
        Assert.Contains(client.Calls, c => c.Command == IpcCommands.CancelOperation);
        Assert.False(card.IsCancelling);
        Assert.Equal("Cancel run", card.CancelButtonLabel);

        // 2. Clicking Recent Activity entry navigates to History with exact entry selected & return context
        var secondEntry = vm.RecentActivityItems[1];
        vm.OpenRecentActivityEntryCommand.Execute(secondEntry);
        Assert.Equal(5, vm.SelectedTabIndex);
        Assert.True(vm.HasHistoryReturnContext);
        Assert.Equal("occ:2", vm.SelectedHistoryRow?.EntryId);
        vm.ReturnFromHistoryCommand.Execute(null);
        Assert.Equal(1, vm.SelectedTabIndex);

        // 3. Opening Restore from a task sets return context and returns cleanly
        await vm.OpenRestoreForTaskCommand.ExecuteAsync(card);
        Assert.Equal(3, vm.SelectedTabIndex);
        Assert.True(vm.HasRestoreReturnContext);
        Assert.Equal("Back to tasks", vm.RestoreReturnLabel);
        vm.ReturnFromRestoreCommand.Execute(null);
        Assert.Equal(1, vm.SelectedTabIndex);
        Assert.False(vm.HasRestoreReturnContext);

        // 4. Inline Copy feedback on source folder row
        var folderItem = card.Sources[0];
        var copyTask = vm.CopySourceFolderItemCommand.ExecuteAsync(folderItem);
        Assert.Equal(folderItem.Path, lastCopied);
        Assert.True(folderItem.JustCopied);
        Assert.Equal("Copied", folderItem.CopyButtonLabel);
        await copyTask;
        Assert.False(folderItem.JustCopied);
        Assert.Equal("Copy", folderItem.CopyButtonLabel);

        // 5. Segmented Light | Dark theme switch
        bool origDark = ThemeManager.IsDarkMode;
        try
        {
            vm.SetDarkThemeCommand.Execute(null);
            Assert.True(vm.IsDarkTheme);
            Assert.False(vm.IsLightTheme);
            vm.SetLightThemeCommand.Execute(null);
            Assert.False(vm.IsDarkTheme);
            Assert.True(vm.IsLightTheme);
        }
        finally
        {
            ThemeManager.SetTheme(origDark, persist: false);
        }
    }

    [Fact]
    public void UxPolish_OlderCopyDialog_ConstructsWithExplicitChoices()
    {
        Exception? threadEx = null;
        var sta = new Thread(() =>
        {
            try
            {
                if (Application.Current == null)
                {
                    _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                }
                var dlg = new ResticDesktop.UI.Views.OlderCopyDialog("Team NAS", "13 Dec 2026, 20:36", "14 Dec 2026, 20:36");
                Assert.Equal(OlderMirrorActionChoice.Cancel, dlg.Choice);
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();
        Assert.Null(threadEx);
    }

    [Fact]
    public async Task CopyPolish_HistoryLegacyFallback_ShowsCleanHumanCopyWithoutDebugPipesOrParentheses()
    {
        var nowUtc = new DateTime(2026, 12, 15, 4, 31, 0, DateTimeKind.Utc);
        var op = new OperationRecord("op-legacy-1", null, "job-nas", null, 1, OperationType.Backup, OperationState.Success,
            nowUtc.AddMinutes(-5), nowUtc.AddMinutes(-4), 0, null);
        var phases = new List<OperationPhaseRecord>
        {
            new("p1", "op-legacy-1", PhaseName.Preflight, PhaseResult.Success, nowUtc.AddMinutes(-5), nowUtc.AddMinutes(-5), null),
            new("p2", "op-legacy-1", PhaseName.Backup, PhaseResult.Success, nowUtc.AddMinutes(-5), nowUtc.AddMinutes(-4), null),
            new("p3", "op-legacy-1", PhaseName.Mirror, PhaseResult.NotRequired, nowUtc.AddMinutes(-4), nowUtc.AddMinutes(-4), null),
            new("p4", "op-legacy-1", PhaseName.Retention, PhaseResult.NotRequired, nowUtc.AddMinutes(-4), nowUtc.AddMinutes(-4), null)
        };
        var item = MakeTask("job-nas", "Team NAS", "repo-1", "Local archive", nowUtc.AddMinutes(-4), nowUtc.AddHours(6));

        var client = new RecordingIpcClient((cmd, _) => cmd switch
        {
            IpcCommands.GetOverview => OkJson(new { OwnerEnrolled = true, TotalJobs = 1, ActiveJobs = 1 }),
            IpcCommands.GetTaskBoard => OkJson(new TaskBoardResponseDto(nowUtc, new() { item }, true, 1)),
            IpcCommands.ListRepositories => OkJson(new[] { item.Repository! }),
            IpcCommands.ListJobRevisions => OkJson(new[] { new { item.Job, item.Revision } }),
            IpcCommands.ListSnapshots => OkJson(Array.Empty<SnapshotRecord>()),
            IpcCommands.ListOperations => OkJson(new[] { new { Operation = op, Phases = phases } }),
            // Simulate older worker without ListTaskHistory
            IpcCommands.ListTaskHistory => new IpcResponseEnvelope("r", false, null, "UNSUPPORTED", "Not supported", null),
            _ => new IpcResponseEnvelope("r", false, null, "NO_DATA", "No data", null)
        });

        var vm = new MainViewModel(client) { UtcNowProvider = () => nowUtc };
        await vm.CheckWorkerConnectionAsync();

        var row = Assert.Single(vm.HistoryRows);
        Assert.Equal("1 run", vm.HistoryPaginationSummary);
        Assert.DoesNotContain("legacy", vm.HistoryPaginationSummary, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Completed", row.ResultLabel);
        Assert.Equal("Backup completed", row.Explanation);
        Assert.Equal("1 run", row.AttemptsSummary);
        Assert.Equal("Check · Backup", row.OrderedPhasesSummary);
        Assert.DoesNotContain("NotRequired", row.OrderedPhasesSummary);
        Assert.Equal("No errors", row.ResultNoteDisplay);
        Assert.DoesNotContain("→ —", row.TimeRangeDisplay);
    }
}
