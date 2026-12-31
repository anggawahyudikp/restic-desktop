using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using ResticDesktop.Core.Enums;
using ResticDesktop.Core.Models;
using ResticDesktop.Core.Security;
using ResticDesktop.Storage;

namespace ResticDesktop.UI.ViewModels;

public enum OlderMirrorActionChoice
{
    Cancel,
    OpenOlderCopy,
    RestoreVersion
}

public partial class TaskSourceFolderItem : ObservableObject
{
    public int Index { get; }
    public string Alias { get; }
    public string Path { get; }
    public string Kind { get; }

    [ObservableProperty] private bool _justCopied;
    public string CopyButtonLabel => JustCopied ? "Copied" : "Copy";

    partial void OnJustCopiedChanged(bool value) => OnPropertyChanged(nameof(CopyButtonLabel));

    public TaskSourceFolderItem(int index, string alias, string path, string kind)
    {
        Index = index;
        Alias = alias;
        Path = path;
        Kind = kind;
    }

    public string DisplayLine => string.IsNullOrWhiteSpace(Alias) || Path.EndsWith(Alias, StringComparison.OrdinalIgnoreCase)
        ? Path
        : $"{Alias} — {Path}";
}

public partial class TaskCardViewModel : ObservableObject
{
    public string JobId { get; init; } = string.Empty;
    public string RepositoryId { get; init; } = string.Empty;
    public string ScopeRevisionId { get; init; } = string.Empty;
    public string TimezoneId { get; init; } = TimeZoneInfo.Local.Id;
    public JobConfig? RawJob { get; init; }
    public JobRevision? RawRevision { get; init; }
    public RepositoryConfig? RawRepository { get; init; }
    public TaskBoardItemDto? RawDto { get; init; }

    [ObservableProperty] private string _taskName = string.Empty;
    [ObservableProperty] private bool _isNetworkSource;
    [ObservableProperty] private string _stateLabel = "Unknown";
    [ObservableProperty] private string _stateTone = "Neutral"; // Good, Warning, Bad, Info, Neutral
    [ObservableProperty] private string _stateIconKind = "Alert"; // Check, Refresh, Alert
    [ObservableProperty] private string _stateColor = "#556B80";

    [ObservableProperty] private int _sourceCount;
    [ObservableProperty] private string _sourceCountSummary = "0 folders";
    [ObservableProperty] private string _repositoryName = string.Empty;
    [ObservableProperty] private string _scheduleBrief = "Manual";
    [ObservableProperty] private string _metaLine = string.Empty;

    // Metric 1: Last complete backup
    public DateTime? LastCompleteTimeUtc { get; set; }
    public string? LastCompleteSnapshotId { get; set; }
    public string LastCompleteTimeProvenance { get; set; } = "worker_recorded";
    [ObservableProperty] private string _lastCompletePrimaryText = "No complete backup yet";
    [ObservableProperty] private string _lastCompleteSecondaryText = string.Empty;
    [ObservableProperty] private bool _isOverdue;
    [ObservableProperty] private bool _hasClockWarning;

    // Metric 2: Next run
    public DateTime? NextRunTimeUtc { get; set; }
    [ObservableProperty] private string _nextRunPrimaryText = "Unknown";
    [ObservableProperty] private string _nextRunSecondaryText = string.Empty;
    [ObservableProperty] private bool _isPaused;

    // Metric 3: Mirror (Mirror)
    [ObservableProperty] private bool _mirrorEnabled;
    [ObservableProperty] private bool _mirrorRequired;
    public string? MirrorConfiguredRootPath { get; set; }
    public string? MirrorPublishedPath { get; set; }
    public string? MirrorCommittedSnapshotId { get; set; }
    public DateTime? MirrorCommittedSnapshotTimeUtc { get; set; }
    public DateTime? MirrorPromotedAtUtc { get; set; }
    [ObservableProperty] private string _mirrorStatusLabel = "Off";
    [ObservableProperty] private string _mirrorStatusColor = "#556B80";
    [ObservableProperty] private string _mirrorVersionSubtext = "Disabled";
    [ObservableProperty] private string _mirrorPublicationSubtext = string.Empty;
    [ObservableProperty] private bool _isMirrorStale;
    [ObservableProperty] private bool _isMirrorUnsafe;
    [ObservableProperty] private bool _canOpenCopy;
    [ObservableProperty] private string _openCopyButtonLabel = "Open mirror";
    [ObservableProperty] private string _openCopyToolTip = "Open mirror in Explorer";
    [ObservableProperty] private string _mirrorUnavailableReason = string.Empty;

    // Running state & progress
    public string? ActiveOperationId { get; set; }
    public DateTime? ActiveRunStartedUtc { get; set; }
    public DateTime? ActiveBackupCompletedUtc { get; set; }
    public PhaseName? ActiveRunPhase { get; set; }
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private bool _isStarting;
    [ObservableProperty] private bool _isCancelling;
    public string CancelButtonLabel => IsCancelling ? "Cancelling..." : "Cancel run";
    partial void OnIsCancellingChanged(bool value)
    {
        OnPropertyChanged(nameof(CancelButtonLabel));
        CanCancelRun = IsRunning && !IsOfflineSnapshot && !value;
    }
    [ObservableProperty] private string _activeStageText = string.Empty;
    [ObservableProperty] private string _runningElapsedText = string.Empty;
    [ObservableProperty] private bool _hasDeterminateProgress;
    [ObservableProperty] private double _progressPercent;
    [ObservableProperty] private string _runningProgressSummary = string.Empty;
    public string RunningProgressDisplay => !string.IsNullOrWhiteSpace(RunningProgressSummary) ? RunningProgressSummary : RunningElapsedText;
    partial void OnRunningElapsedTextChanged(string value) => OnPropertyChanged(nameof(RunningProgressDisplay));
    partial void OnRunningProgressSummaryChanged(string value) => OnPropertyChanged(nameof(RunningProgressDisplay));
    [ObservableProperty] private bool _isOfflineSnapshot;
    [ObservableProperty] private string _offlineUpdatedText = string.Empty;
    [ObservableProperty] private bool _canStartBackup = true;
    [ObservableProperty] private bool _canCancelRun;
    [ObservableProperty] private bool _canRestore = true;

    // Single contextual notice line + discoverable secondary issues (zero duplicates)
    [ObservableProperty] private bool _hasAttentionBanner;
    [ObservableProperty] private string _attentionBannerText = string.Empty;
    [ObservableProperty] private string _attentionBannerColor = "#965700";
    [ObservableProperty] private string _noticeTone = "Warning"; // Info, Warning, Bad, Neutral
    [ObservableProperty] private string _noticeIconKind = "Alert"; // Alert, Refresh
    [ObservableProperty] private string _noticeActionLabel = string.Empty;
    [ObservableProperty] private string _noticeActionKey = string.Empty; // ReviewCleanup, ViewHistory, RestoreVersion, Reconnect, BackupNow, ExpandDetails
    public bool HasNoticeAction => !string.IsNullOrWhiteSpace(NoticeActionLabel);

    public ObservableCollection<string> SecondaryIssues { get; } = new();
    [ObservableProperty] private bool _hasSecondaryIssues;
    [ObservableProperty] private string _secondaryIssuesSummary = string.Empty;
    [ObservableProperty] private bool _isSecondaryIssuesExpanded;

    [ObservableProperty] private bool _hasScopeChangeWarning;
    [ObservableProperty] private string _scopeChangeWarningText = string.Empty;
    [ObservableProperty] private bool _hasPendingCleanup;
    [ObservableProperty] private string _pendingCleanupReason = string.Empty;
    [ObservableProperty] private bool _hasPartialSnapshotNewer;
    [ObservableProperty] private string _partialSnapshotId = string.Empty;
    [ObservableProperty] private bool _needsAttention;
    [ObservableProperty] private string _pauseMenuLabel = "Pause schedule";

    // Expandable details (toggled via "19 folders" disclosure or card header double-click)
    [ObservableProperty] private bool _isExpanded;
    [ObservableProperty] private string _expanderHeaderText = "Folders and task settings";
    [ObservableProperty] private string _excludesSummary = "None";
    [ObservableProperty] private string _storageDetailSummary = string.Empty;
    [ObservableProperty] private string _scheduleDetailSummary = string.Empty;
    [ObservableProperty] private string _retentionDetailSummary = string.Empty;
    [ObservableProperty] private string _mirrorDetailSummary = "Mirror disabled";
    public ObservableCollection<TaskSourceFolderItem> Sources { get; } = new();

    // Keep the configured name intact for editing, history, search and automation.
    public string ListTitle
    {
        get
        {
            foreach (var suffix in new[] { $" ({SourceCount} share)", $" ({SourceCount} shares)" })
                if (SourceCount > 0 && TaskName.Length > suffix.Length && TaskName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    return TaskName[..^suffix.Length];
            return TaskName;
        }
    }

    public string ScheduleDisplay => !IsPaused && RawRevision?.Schedule.LocalTime is { Length: >= 5 } time
        && ScheduleBrief is "Daily" or "Weekly" ? $"{ScheduleBrief} at {time[..5]}" : ScheduleBrief;

    public string FoldersToggleAutomationName => $"Toggle {SourceCountSummary} and settings for {TaskName}";
    public string BackUpButtonAutomationName => $"Back up now for {TaskName}";
    public string CancelButtonAutomationName => $"Cancel run for {TaskName}";
    public string OpenCopyAutomationName => $"{OpenCopyButtonLabel} for {TaskName}";
    public string RestoreAutomationName => $"Restore for {TaskName}";
    public string HistoryAutomationName => $"View history for {TaskName}";
    public string MoreAutomationName => $"More actions for {TaskName}";
    public string NoticeActionAutomationName => string.IsNullOrWhiteSpace(NoticeActionLabel) ? TaskName : $"{NoticeActionLabel} for {TaskName}";

    partial void OnNoticeActionLabelChanged(string value) => OnPropertyChanged(nameof(HasNoticeAction));

    public bool MatchesSearch(string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        var q = query.Trim();
        if (TaskName.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
        if (RepositoryName.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
        if (StorageDetailSummary.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var src in Sources)
        {
            if (src.Path.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                src.Alias.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    public void RefreshClock(DateTime nowUtc)
    {
        var utcNow = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        var tz = AnalyticsAggregator.ResolveTimeZone(TimezoneId);
        var localNow = TimeZoneInfo.ConvertTimeFromUtc(utcNow, tz);
        var hostOffset = AnalyticsAggregator.FormatUtcOffsetLabel(TimeZoneInfo.Local, utcNow);
        var taskOffset = AnalyticsAggregator.FormatUtcOffsetLabel(tz, utcNow);
        bool showExplicitOffset = !string.Equals(hostOffset, taskOffset, StringComparison.OrdinalIgnoreCase);

        if (LastCompleteTimeUtc.HasValue)
        {
            var snapUtc = DateTime.SpecifyKind(LastCompleteTimeUtc.Value, DateTimeKind.Utc);
            var localSnap = TimeZoneInfo.ConvertTimeFromUtc(snapUtc, tz);
            var snapOffset = AnalyticsAggregator.FormatUtcOffsetLabel(tz, snapUtc);
            LastCompletePrimaryText = localSnap.ToString("dd MMM yyyy, HH:mm", CultureInfo.InvariantCulture);

            var age = utcNow - snapUtc;
            if (age < TimeSpan.FromMinutes(-1))
            {
                HasClockWarning = true;
                IsOverdue = false;
                LastCompleteSecondaryText = showExplicitOffset ? $"Clock ahead, {snapOffset}" : "Clock ahead";
            }
            else
            {
                HasClockWarning = false;
                // Exact 24:00:00 is within target; 24:00:01 is Overdue (T04 / C08)
                IsOverdue = age > TimeSpan.FromHours(24);
                var ageText = AnalyticsAggregator.FormatDetailedAge(age < TimeSpan.Zero ? TimeSpan.Zero : age);
                if (IsOverdue)
                {
                    LastCompleteSecondaryText = showExplicitOffset
                        ? $"{ageText}, overdue, {snapOffset}"
                        : $"{ageText}, overdue";
                }
                else
                {
                    LastCompleteSecondaryText = showExplicitOffset
                        ? $"{ageText}, {snapOffset}"
                        : ageText;
                }
            }
        }
        else
        {
            HasClockWarning = false;
            IsOverdue = false;
            LastCompletePrimaryText = "No complete backup yet";
            LastCompleteSecondaryText = HasPartialSnapshotNewer
                ? "Only a partial backup exists"
                : (showExplicitOffset ? taskOffset : "Not backed up yet");
        }

        // Next run display: Today / Tomorrow natural wording + explicit date below
        if (IsOfflineSnapshot)
        {
            NextRunPrimaryText = "Unavailable";
            NextRunSecondaryText = "Reconnect to check";
        }
        else if (IsPaused)
        {
            NextRunPrimaryText = "Paused";
            NextRunSecondaryText = "Schedule paused";
        }
        else if (NextRunTimeUtc.HasValue)
        {
            var nextUtc = DateTime.SpecifyKind(NextRunTimeUtc.Value, DateTimeKind.Utc);
            var nextLocal = TimeZoneInfo.ConvertTimeFromUtc(nextUtc, tz);
            var nextOffset = AnalyticsAggregator.FormatUtcOffsetLabel(tz, nextUtc);
            if (nextLocal.Date == localNow.Date)
            {
                NextRunPrimaryText = $"Today, {nextLocal:HH:mm}";
            }
            else if (nextLocal.Date == localNow.Date.AddDays(1))
            {
                NextRunPrimaryText = $"Tomorrow, {nextLocal:HH:mm}";
            }
            else
            {
                NextRunPrimaryText = nextLocal.ToString("dd MMM, HH:mm", CultureInfo.InvariantCulture);
            }
            var dateLine = nextLocal.ToString("dd MMM yyyy", CultureInfo.InvariantCulture);
            NextRunSecondaryText = showExplicitOffset ? $"{dateLine}, {nextOffset}" : dateLine;
        }
        else
        {
            NextRunPrimaryText = "Unknown";
            NextRunSecondaryText = "Schedule unavailable";
        }

        if (IsRunning && ActiveRunStartedUtc.HasValue)
        {
            var elapsed = utcNow - DateTime.SpecifyKind(ActiveRunStartedUtc.Value, DateTimeKind.Utc);
            if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
            RunningElapsedText = elapsed.TotalMinutes < 1
                ? $"{(int)elapsed.TotalSeconds}s elapsed"
                : $"{(int)elapsed.TotalMinutes} min elapsed";
        }
        else if (IsStarting)
        {
            RunningElapsedText = "Starting...";
        }
        else
        {
            RunningElapsedText = string.Empty;
        }

        if (IsOverdue && MirrorEnabled && !IsMirrorStale && !IsMirrorUnsafe && MirrorStatusLabel == "Current")
        {
            MirrorStatusLabel = "Matches backup";
        }
        else if (!IsOverdue && MirrorEnabled && !IsMirrorStale && !IsMirrorUnsafe && MirrorStatusLabel == "Matches backup")
        {
            MirrorStatusLabel = "Current";
        }

        RecomputeHeadlineState(tz);
    }

    public void RecomputeHeadlineState(TimeZoneInfo? resolvedTz = null)
    {
        var tz = resolvedTz ?? AnalyticsAggregator.ResolveTimeZone(TimezoneId);
        CanStartBackup = !IsRunning && !IsStarting && !IsOfflineSnapshot;
        CanCancelRun = IsRunning && !IsOfflineSnapshot && !IsCancelling;

        SecondaryIssues.Clear();
        HasSecondaryIssues = false;
        SecondaryIssuesSummary = string.Empty;

        var attempt = RawDto?.LatestBackupAttempt;
        var phases = RawDto?.LatestBackupAttemptPhases ?? new List<OperationPhaseRecord>();
        var backupPhase = phases.FirstOrDefault(p => p.PhaseName == PhaseName.Backup);
        var mirrorPhase = phases.FirstOrDefault(p => p.PhaseName == PhaseName.Mirror);
        var retPhase = phases.FirstOrDefault(p => p.PhaseName == PhaseName.Retention);

        if (IsOfflineSnapshot)
        {
            // Cached evidence cannot establish that the published copy is still current.
            if (MirrorEnabled && MirrorStatusLabel is "Current" or "Matches backup")
            {
                MirrorStatusLabel = "Last known";
                OpenCopyButtonLabel = "Open mirror";
            }
            SetState("Status unavailable", "Neutral", "Alert", "#556B80");
            NextRunPrimaryText = "Unavailable";
            NextRunSecondaryText = "Reconnect to check";
            var updatedNote = string.IsNullOrWhiteSpace(OfflineUpdatedText)
                ? "Cached data"
                : $"Cached data, {OfflineUpdatedText.ToLowerInvariant()}";
            SetNotice(updatedNote, "Neutral", "Alert", "#556B80", "Reconnect", "Reconnect");
            NeedsAttention = true;
            return;
        }

        if (IsStarting)
        {
            SetState("Starting", "Info", "Refresh", "#075AAB");
            ActiveStageText = "Starting backup...";
            SetNotice(ActiveStageText, "Info", "Refresh", "#075AAB", string.Empty, string.Empty);
            NeedsAttention = false;
            return;
        }

        if (IsRunning)
        {
            if (ActiveRunPhase == PhaseName.Mirror || ActiveBackupCompletedUtc.HasValue)
            {
                SetState("Updating mirror", "Info", "Refresh", "#075AAB");
                var savedTimeStr = ActiveBackupCompletedUtc.HasValue
                    ? TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(ActiveBackupCompletedUtc.Value, DateTimeKind.Utc), tz)
                        .ToString("HH:mm", CultureInfo.InvariantCulture)
                    : string.Empty;
                var prevAvail = CanOpenCopy ? " Previous mirror available." : " Updating mirror.";
                ActiveStageText = !string.IsNullOrEmpty(savedTimeStr)
                    ? $"Backup saved at {savedTimeStr}.{prevAvail}"
                    : $"Backup saved.{prevAvail}";
                SetNotice(ActiveStageText, "Info", "Refresh", "#075AAB", "View progress", "ViewHistory");
            }
            else
            {
                SetState("Running", "Info", "Refresh", "#075AAB");
                ActiveStageText = ActiveRunPhase == PhaseName.Preflight
                    ? "Checking folders and storage..."
                    : "Backing up files...";
                SetNotice(ActiveStageText, "Info", "Refresh", "#075AAB", "View progress", "ViewHistory");
            }
            NeedsAttention = false;
            return;
        }

        bool latestAttemptNewerThanComplete = attempt != null &&
            (!LastCompleteTimeUtc.HasValue || attempt.StartedAtUtc > LastCompleteTimeUtc.Value);

        if (RawDto == null && !LastCompleteTimeUtc.HasValue && attempt == null)
        {
            if (IsPaused)
            {
                SetState("Paused", "Neutral", "Alert", "#556B80");
                ClearNotice();
                NeedsAttention = false;
            }
            else
            {
                SetState("Unknown", "Neutral", "Alert", "#556B80");
                SetNotice("Check the service connection.", "Neutral", "Alert", "#556B80", "Reconnect", "Reconnect");
                NeedsAttention = true;
            }
            return;
        }

        // Collect all independent issues in strict priority order so multiple issues remain discoverable (C08 / 01-Design.md)
        var issues = new List<(string Text, string Tone, string Icon, string Color, string ActionLabel, string ActionKey)>();

        if (HasClockWarning)
        {
            issues.Add(("Backup time is in the future. Check the clock.", "Warning", "Alert", "#965700", "View history", "ViewHistory"));
        }

        bool failedOrInterrupted = latestAttemptNewerThanComplete && attempt != null &&
            (attempt.State == OperationState.Failed || attempt.State == OperationState.Interrupted);
        if (failedOrInterrupted && attempt != null)
        {
            issues.Add((BuildFriendlyFailureMessage(attempt), "Bad", "Alert", "#AE3439", "View history", "ViewHistory"));
        }

        if (IsOverdue)
        {
            string overdueMsg;
            if (RawDto?.LatestMissedScheduledUtc.HasValue == true)
            {
                var missedLocal = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(RawDto.LatestMissedScheduledUtc.Value, DateTimeKind.Utc), tz);
                overdueMsg = $"Missed {missedLocal:dd MMM, HH:mm}. Over 24 hours since last success.";
            }
            else if (HasPartialSnapshotNewer)
            {
                overdueMsg = "Last successful backup over 24 hours ago.";
            }
            else
            {
                overdueMsg = "Last successful backup over 24 hours ago.";
            }
            issues.Add((overdueMsg, "Bad", "Alert", "#AE3439", "View history", "ViewHistory"));
        }

        bool isPartial = HasPartialSnapshotNewer ||
            (latestAttemptNewerThanComplete && (attempt?.State == OperationState.Partial || backupPhase?.Result == PhaseResult.Partial));
        if (isPartial)
        {
            issues.Add(("Some files skipped", "Warning", "Alert", "#965700", "View history", "ViewHistory"));
        }

        bool isCancelled = latestAttemptNewerThanComplete && attempt?.State == OperationState.Cancelled;
        if (isCancelled)
        {
            issues.Add(("Backup cancelled", "Warning", "Alert", "#965700", "View history", "ViewHistory"));
        }

        bool mirrorFailed = mirrorPhase?.Result == PhaseResult.Failed;
        if (mirrorFailed)
        {
            issues.Add(("Mirror update failed", "Warning", "Alert", "#965700", "View history", "ViewHistory"));
        }

        bool cleanupPending = HasPendingCleanup || retPhase?.Result == PhaseResult.Blocked;
        if (cleanupPending)
        {
            issues.Add(("Cleanup pending", "Warning", "Alert", "#965700", "Review", "ReviewCleanup"));
        }

        if (IsMirrorUnsafe)
        {
            var reason = string.IsNullOrWhiteSpace(MirrorUnavailableReason)
                ? "Unsafe mirror link. Use Restore."
                : MirrorUnavailableReason;
            issues.Add((reason, "Bad", "Alert", "#AE3439", "Restore", "RestoreVersion"));
        }
        else if (IsMirrorStale && !mirrorFailed)
        {
            issues.Add(("Older mirror", "Warning", "Alert", "#965700", "Restore", "RestoreVersion"));
        }

        if (HasScopeChangeWarning && !string.IsNullOrWhiteSpace(ScopeChangeWarningText))
        {
            issues.Add((ScopeChangeWarningText, "Warning", "Alert", "#965700", "View folders", "ExpandDetails"));
        }

        if (!IsOverdue && RawDto != null && RawDto.MissedCountLast30Days > 0 && RawDto.LatestMissedScheduledUtc.HasValue &&
            LastCompleteTimeUtc.HasValue &&
            (DateTime.SpecifyKind(LastCompleteTimeUtc.Value, DateTimeKind.Utc) - DateTime.SpecifyKind(RawDto.LatestMissedScheduledUtc.Value, DateTimeKind.Utc)).TotalHours is >= 0 and < 24)
        {
            var missedLocal = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(RawDto.LatestMissedScheduledUtc.Value, DateTimeKind.Utc), tz);
            issues.Add(($"Scheduled run on {missedLocal:dd MMM} at {missedLocal:HH:mm} was missed.", "Warning", "Alert", "#965700", "View history", "ViewHistory"));
        }

        // Top-right backup phase outcome (strictly reflects backup phase truth, separated from secondary phase actions!)
        if (HasClockWarning)
        {
            SetState("Clock warning", "Warning", "Alert", "#965700");
        }
        else if (failedOrInterrupted && attempt != null)
        {
            SetState(attempt.State == OperationState.Interrupted ? "Interrupted" : "Failed", "Bad", "Alert", "#AE3439");
        }
        else if (IsOverdue)
        {
            SetState(IsPaused ? "Paused, overdue" : "Overdue", "Bad", "Alert", "#AE3439");
        }
        else if (isPartial)
        {
            SetState("Partial backup", "Warning", "Alert", "#965700");
        }
        else if (isCancelled)
        {
            SetState("Cancelled", "Warning", "Alert", "#965700");
        }
        else if (!LastCompleteTimeUtc.HasValue)
        {
            if (IsPaused)
            {
                SetState("Paused", "Neutral", "Alert", "#556B80");
            }
            else
            {
                SetState("No complete backup", "Warning", "Alert", "#965700");
                if (issues.Count == 0)
                {
                    issues.Add(("No complete backup has been saved yet.", "Warning", "Alert", "#965700", "Back up now", "BackupNow"));
                }
            }
        }
        else if (IsPaused)
        {
            SetState("Paused", "Neutral", "Alert", "#556B80");
        }
        else
        {
            // Complete backup proven and <= 24h! Even if cleanup needs approval or mirror is behind,
            // the backup phase outcome itself is truthfully "Backup saved" (C02 / 02-Implementation.md).
            SetState(issues.Count == 0 ? "Completed" : "Backup saved", "Good", "Check", "#116F58");
        }

        if (issues.Count > 0)
        {
            var primary = issues[0];
            SetNotice(primary.Text, primary.Tone, primary.Icon, primary.Color, primary.ActionLabel, primary.ActionKey);
            for (int i = 1; i < issues.Count; i++)
            {
                if (!string.Equals(issues[i].Text, primary.Text, StringComparison.OrdinalIgnoreCase))
                {
                    SecondaryIssues.Add(issues[i].Text);
                }
            }
            HasSecondaryIssues = SecondaryIssues.Count > 0;
            SecondaryIssuesSummary = SecondaryIssues.Count == 1
                ? "+1 more notice"
                : $"+{SecondaryIssues.Count} more notices";
            NeedsAttention = true;
        }
        else
        {
            ClearNotice();
            NeedsAttention = false;
        }
    }

    private void SetState(string label, string tone, string iconKind, string fallbackColor)
    {
        StateLabel = label;
        StateTone = tone;
        StateIconKind = iconKind;
        StateColor = fallbackColor;
    }

    private void SetNotice(string text, string tone, string iconKind, string fallbackColor, string actionLabel, string actionKey)
    {
        HasAttentionBanner = true;
        AttentionBannerText = text;
        NoticeTone = tone;
        NoticeIconKind = iconKind;
        AttentionBannerColor = fallbackColor;
        NoticeActionLabel = actionLabel;
        NoticeActionKey = actionKey;
    }

    private void ClearNotice()
    {
        HasAttentionBanner = false;
        AttentionBannerText = string.Empty;
        NoticeActionLabel = string.Empty;
        NoticeActionKey = string.Empty;
        IsSecondaryIssuesExpanded = false;
    }

    private static string BuildFriendlyFailureMessage(OperationRecord attempt)
    {
        var err = attempt.ErrorSummary ?? string.Empty;
        if (err.Contains("does not exist", StringComparison.OrdinalIgnoreCase) ||
            err.Contains("cannot be reached", StringComparison.OrdinalIgnoreCase) ||
            err.Contains("Source", StringComparison.OrdinalIgnoreCase))
        {
            return "Source unavailable";
        }
        if (attempt.State == OperationState.Interrupted)
        {
            return "Backup interrupted";
        }
        return string.IsNullOrWhiteSpace(err) ? "Backup failed" : err;
    }
}

public partial class TaskHistoryRowViewModel : ObservableObject
{
    public TaskHistoryEntryDto RawEntry { get; init; } = null!;
    public string EntryId => RawEntry.EntryId;
    public string JobId => RawEntry.JobId;
    public string RepositoryId => RawEntry.RepositoryId;
    public string TaskName => RawEntry.JobName;
    public string TriggerKind => RawEntry.TriggerKind;
    public string ResultKind => RawEntry.ResultKind;
    public string ResultLabel => RawEntry.ResultLabel switch
    {
        "Success" => "Completed",
        "Folder copy failed" => "Mirror failed",
        "Updating folder copy" => "Updating mirror",
        "Cleanup needs approval" => "Cleanup pending",
        _ => RawEntry.ResultLabel
    };
    public string Explanation => RawEntry.Explanation switch
    {
        "Backup saved. The folder copy is being updated." => "Backup saved. Updating mirror.",
        "Backup saved. The folder copy could not be updated." => "Backup saved. Mirror update failed.",
        "Backup saved. Cleanup needs approval." => "Backup saved. Cleanup pending approval.",
        "Some files were skipped. The last complete backup is still shown." => "Files skipped. Showing last successful backup.",
        "Backup finished cleanly." => "Backup complete",
        "Files were restored to the chosen empty folder." => "Files restored to the selected folder.",
        "Backup is currently running." => "Backup running",
        "Run was cancelled before finishing." => "Run cancelled",
        "Run was interrupted before finishing." => "Run interrupted",
        "The source folder could not be reached." => "Source unavailable",
        "Run outcome could not be confirmed." => "Result unknown",
        _ => RawEntry.Explanation
    };

    public string ScheduledDisplay { get; init; } = "—";
    public string StartedDisplay { get; init; } = "—";
    public string EndedDisplay { get; init; } = "—";
    public string TimeRangeDisplay =>
        string.IsNullOrWhiteSpace(EndedDisplay) || EndedDisplay == "—"
            ? StartedDisplay
            : $"{StartedDisplay} → {EndedDisplay}";
    public string CompactTimeDisplay { get; init; } = "—";
    public string ActivityLabel { get; init; } = "Backup";
    public string ResultTone { get; init; } = "Neutral"; // Good, Warning, Bad, Info, Neutral
    public string ResultIconKind { get; init; } = "Check"; // Check, Refresh, Alert
    public string ElapsedDisplay { get; init; } = "—";
    public string ExitCodeDisplay { get; init; } = "—";
    public string SnapshotRefDisplay { get; init; } = "—";
    public string AttemptsSummary { get; init; } = "0 attempts";
    public string OrderedPhasesSummary { get; init; } = "—";
    public string ErrorDetailText { get; init; } = "None";
    public string ResultNoteDisplay
    {
        get
        {
            bool hasError = !string.IsNullOrWhiteSpace(ErrorDetailText) &&
                            !string.Equals(ErrorDetailText, "None", StringComparison.OrdinalIgnoreCase);
            bool hasNonZeroExit = !string.IsNullOrWhiteSpace(ExitCodeDisplay) &&
                                  ExitCodeDisplay != "—" &&
                                  ExitCodeDisplay != "0";
            if (!hasError && !hasNonZeroExit) return "No errors";
            if (!hasError) return $"Exit code {ExitCodeDisplay}";
            return hasNonZeroExit ? $"{ErrorDetailText}, exit {ExitCodeDisplay}" : ErrorDetailText;
        }
    }
    public string PrimaryNextActionLabel { get; init; } = string.Empty;
    public string PrimaryNextActionKey { get; init; } = string.Empty;
    public bool HasNextAction => !string.IsNullOrWhiteSpace(PrimaryNextActionLabel);

    public string BuildSanitizedCopyText(ISecretRedactor redactor)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Task: {TaskName} [{JobId}]");
        sb.AppendLine($"Trigger: {TriggerKind}");
        sb.AppendLine($"Result: {ResultLabel}");
        sb.AppendLine($"Scheduled: {ScheduledDisplay}");
        sb.AppendLine($"Started: {StartedDisplay}");
        sb.AppendLine($"Ended: {EndedDisplay}");
        sb.AppendLine($"Elapsed: {ElapsedDisplay}");
        if (!string.IsNullOrWhiteSpace(RawEntry.SnapshotId))
        {
            sb.AppendLine($"Snapshot: {RawEntry.SnapshotId} ({RawEntry.SnapshotCompleteness ?? "unknown"})");
        }
        sb.AppendLine($"Summary: {Explanation}");
        if (RawEntry.Attempts.Count > 0)
        {
            sb.AppendLine($"Attempts: {RawEntry.Attempts.Count}");
            foreach (var att in RawEntry.Attempts)
            {
                sb.AppendLine($"  - Attempt #{att.AttemptNumber}: {att.State}, ExitCode={att.ExitCode?.ToString() ?? "—"}, OpId={att.OperationId}");
                foreach (var ph in att.Phases)
                {
                    sb.AppendLine($"      Phase {ph.PhaseName}: {ph.Result}" +
                                  (string.IsNullOrWhiteSpace(ph.ErrorDetails) ? "" : $" — {ph.ErrorDetails}"));
                }
            }
        }
        if (!string.IsNullOrWhiteSpace(ErrorDetailText) && ErrorDetailText != "None")
        {
            sb.AppendLine($"Details: {ErrorDetailText}");
        }
        return redactor.Redact(sb.ToString().TrimEnd());
    }
}
