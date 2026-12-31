using System.Globalization;
using ResticDesktop.Core.Enums;
using ResticDesktop.Core.Models;
using ResticDesktop.Core.Security;
using ResticDesktop.Storage;

namespace ResticDesktop.UI.ViewModels;

public static class TaskBoardProjectionBuilder
{
    public static TaskCardViewModel BuildCard(
        TaskBoardItemDto item,
        DateTime nowUtc,
        ISecretRedactor redactor,
        bool preserveExpanded = false)
    {
        var tzId = item.Revision?.Schedule.TimezoneId ?? TimeZoneInfo.Local.Id;
        var tz = AnalyticsAggregator.ResolveTimeZone(tzId);
        var srcList = item.Revision?.SourceRoots ?? new List<SourceRoot>();
        var srcCount = srcList.Count;
        var srcCountStr = srcCount == 1 ? "1 folder" : $"{srcCount} folders";
        var repoName = item.Repository?.Name ?? item.Job.RepositoryId;
        var isPaused = !item.Job.Enabled ||
                       string.Equals(item.Revision?.Schedule.Kind, "paused", StringComparison.OrdinalIgnoreCase);
        var isNetwork = srcList.Any(s =>
            string.Equals(s.Kind, "smb", StringComparison.OrdinalIgnoreCase) ||
            s.Path.StartsWith(@"\\", StringComparison.Ordinal));

        var schedBrief = BuildScheduleBrief(item.Job, item.Revision, isPaused);
        var card = new TaskCardViewModel
        {
            JobId = item.Job.JobId,
            RepositoryId = item.Job.RepositoryId,
            ScopeRevisionId = item.Revision?.ScopeRevisionId ?? item.Job.CurrentScopeRevisionId,
            TimezoneId = tzId,
            RawJob = item.Job,
            RawRevision = item.Revision,
            RawRepository = item.Repository,
            RawDto = item,
            TaskName = item.Job.DisplayName,
            IsNetworkSource = isNetwork,
            SourceCount = srcCount,
            SourceCountSummary = srcCountStr,
            RepositoryName = repoName,
            ScheduleBrief = schedBrief,
            MetaLine = isPaused
                ? $"Paused, {repoName}"
                : (schedBrief.Equals("Manual", StringComparison.OrdinalIgnoreCase)
                    ? $"Manual, {repoName}"
                    : $"{schedBrief} to {repoName}"),
            IsPaused = isPaused,
            PauseMenuLabel = isPaused ? "Resume schedule" : "Pause schedule",
            IsExpanded = preserveExpanded,
            ExpanderHeaderText = $"{srcCountStr} and task settings",
            ExcludesSummary = item.Revision?.Excludes is { Count: > 0 }
                ? string.Join(", ", item.Revision.Excludes)
                : "None",
            StorageDetailSummary = item.Repository != null
                ? $"{item.Repository.Name} — {redactor.RedactUri(item.Repository.EndpointSecureUri)}"
                : item.Job.RepositoryId,
            ScheduleDetailSummary = BuildScheduleDetail(item.Job, item.Revision, tz, nowUtc, isPaused),
            RetentionDetailSummary = item.Revision?.Retention.Enabled == true
                ? $"Keep for {item.Revision.Retention.Duration}"
                : "Retention cleanup disabled"
        };

        for (int i = 0; i < srcList.Count; i++)
        {
            var s = srcList[i];
            card.Sources.Add(new TaskSourceFolderItem(i + 1, s.Alias, s.Path, s.Kind));
        }

        // Last complete snapshot (never populated from partial/failed/removed snapshots)
        if (item.LastCompleteSnapshot != null && !item.LastCompleteSnapshot.IsRemoved &&
            string.Equals(item.LastCompleteSnapshot.CompletenessStatus, "complete", StringComparison.OrdinalIgnoreCase))
        {
            card.LastCompleteTimeUtc = item.LastCompleteSnapshot.CapturedAtUtc ?? item.LastCompleteSnapshot.RecordedAtUtc;
            card.LastCompleteSnapshotId = item.LastCompleteSnapshot.SnapshotId;
            card.LastCompleteTimeProvenance = item.LastCompleteSnapshot.TimeProvenance;
        }

        if (item.LatestPartialSnapshot != null && !item.LatestPartialSnapshot.IsRemoved)
        {
            card.HasPartialSnapshotNewer = true;
            card.PartialSnapshotId = item.LatestPartialSnapshot.SnapshotId;
        }

        // Scope change warning
        if (item.ScopeChangedSinceLastComplete)
        {
            card.HasScopeChangeWarning = true;
            card.ScopeChangeWarningText = "Source folders changed. Back up the new selection.";
        }

        // Pending/held cleanup
        if (item.PendingOrHeldCleanupPlan is { TargetSnapshotIds.Count: > 0 } plan &&
            (string.Equals(plan.Status, "PROPOSED", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(plan.Status, "HELD_FOR_REVIEW", StringComparison.OrdinalIgnoreCase)))
        {
            card.HasPendingCleanup = true;
            card.PendingCleanupReason = redactor.Redact(item.PendingOrHeldCleanupPlan.Reason);
        }

        // Next scheduled run
        var nextUtc = item.NextScheduledRunUtc ?? AnalyticsAggregator.ComputeNextScheduledRunUtc(item.Job, item.Revision, nowUtc);
        card.NextRunTimeUtc = isPaused ? null : nextUtc;

        // Active run
        if (item.ActiveRun != null)
        {
            card.IsRunning = true;
            card.ActiveOperationId = item.ActiveRun.OperationId;
            card.ActiveRunStartedUtc = item.ActiveRun.StartedAtUtc;
            card.ActiveBackupCompletedUtc = item.ActiveRun.BackupCompletedAtUtc;
            card.ActiveRunPhase = item.ActiveRun.CurrentPhase;
            if (item.ActiveRun.PercentDone.HasValue)
            {
                card.HasDeterminateProgress = true;
                card.ProgressPercent = Math.Clamp(item.ActiveRun.PercentDone.Value, 0.0, 100.0);
                var pctStr = $"{Math.Round(card.ProgressPercent):0}%";
                var details = new List<string>();
                if (item.ActiveRun.BytesDone.HasValue && item.ActiveRun.TotalBytes is > 0)
                {
                    details.Add($"{AnalyticsAggregator.FormatBytes(item.ActiveRun.BytesDone.Value)} of {AnalyticsAggregator.FormatBytes(item.ActiveRun.TotalBytes.Value)}");
                }
                if (item.ActiveRun.SecondsRemaining is > 0)
                {
                    details.Add($"about {AnalyticsAggregator.FormatDuration(item.ActiveRun.SecondsRemaining.Value)} left");
                }
                card.RunningProgressSummary = details.Count > 0
                    ? $"{pctStr} — {string.Join(", ", details)}"
                    : pctStr;
            }
        }

        // Refresh clock first so IsOverdue is computed before projecting MirrorStatusLabel
        card.RefreshClock(nowUtc);

        // Mirror (mirror) projection from committed state
        PopulateMirrorProjection(card, item.Mirror, tz);

        card.CanRestore = item.Repository != null &&
                          (card.LastCompleteTimeUtc.HasValue || card.HasPartialSnapshotNewer || item.LatestBackupAttempt != null);

        // Recompute headline state after mirror projection
        card.RecomputeHeadlineState(tz);
        return card;
    }

    private static void PopulateMirrorProjection(TaskCardViewModel card, TaskBoardMirrorInfo mirror, TimeZoneInfo tz)
    {
        card.MirrorEnabled = mirror.Enabled;
        card.MirrorRequired = mirror.Required;
        card.MirrorConfiguredRootPath = mirror.ConfiguredRootPath;
        card.MirrorPublishedPath = mirror.PublishedLatestPath;
        card.MirrorCommittedSnapshotId = mirror.CommittedSnapshotId;
        card.MirrorCommittedSnapshotTimeUtc = mirror.CommittedSnapshotTimeUtc;
        card.MirrorPromotedAtUtc = mirror.PromotedAtUtc;
        card.IsMirrorUnsafe = mirror.IsUnsafeLink;
        card.MirrorUnavailableReason = mirror.ValidationMessage ?? string.Empty;

        if (!mirror.Enabled)
        {
            card.MirrorStatusLabel = "Off";
            card.MirrorStatusColor = "#556B80";
            card.MirrorVersionSubtext = "Disabled";
            card.MirrorPublicationSubtext = string.Empty;
            card.MirrorDetailSummary = "Mirror disabled";
            card.CanOpenCopy = false;
            card.OpenCopyButtonLabel = "Open mirror";
            card.OpenCopyToolTip = "Mirror disabled. Use Restore.";
            return;
        }

        var reqLabel = mirror.Required ? "Required mirror" : "Optional mirror";
        var displayPath = !string.IsNullOrWhiteSpace(mirror.PublishedLatestPath)
            ? mirror.PublishedLatestPath
            : (!string.IsNullOrWhiteSpace(mirror.ConfiguredRootPath) ? System.IO.Path.Combine(mirror.ConfiguredRootPath, card.JobId, "Latest") : "Not set");

        if (mirror.IsUnsafeLink)
        {
            card.MirrorStatusLabel = "Blocked";
            card.MirrorStatusColor = "#AE3439";
            card.MirrorVersionSubtext = "Unsafe folder link";
            card.MirrorDetailSummary = $"{reqLabel}: {displayPath}";
            card.CanOpenCopy = false;
            card.OpenCopyButtonLabel = "Open mirror";
            card.OpenCopyToolTip = mirror.ValidationMessage ?? "Published mirror failed safety validation.";
            return;
        }

        if (string.IsNullOrWhiteSpace(mirror.CommittedSnapshotId) || !mirror.PathExists)
        {
            card.MirrorStatusLabel = string.IsNullOrWhiteSpace(mirror.CommittedSnapshotId) ? "Not ready" : "Unavailable";
            card.MirrorStatusColor = "#965700";
            card.MirrorVersionSubtext = mirror.ValidationMessage ?? "No mirror yet";
            card.MirrorDetailSummary = $"{reqLabel}: {displayPath}";
            card.CanOpenCopy = false;
            card.OpenCopyButtonLabel = "Open mirror";
            card.OpenCopyToolTip = mirror.ValidationMessage ?? "Mirror unavailable.";
            return;
        }

        string versionDateStr = "Version time unknown";
        if (mirror.CommittedSnapshotTimeUtc.HasValue)
        {
            var verLocal = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(mirror.CommittedSnapshotTimeUtc.Value, DateTimeKind.Utc), tz);
            versionDateStr = verLocal.ToString("dd MMM yyyy, HH:mm", CultureInfo.InvariantCulture);
        }

        string pubSuffix = string.Empty;
        if (mirror.PromotedAtUtc.HasValue)
        {
            var pubLocal = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(mirror.PromotedAtUtc.Value, DateTimeKind.Utc), tz);
            var pubStr = pubLocal.ToString("dd MMM yyyy, HH:mm", CultureInfo.InvariantCulture);
            card.MirrorPublicationSubtext = $"Published {pubStr}";
            pubSuffix = $", published {pubStr}";
        }
        card.MirrorDetailSummary = $"{reqLabel}: {displayPath}{pubSuffix}";

        bool matchesLatestComplete = !string.IsNullOrWhiteSpace(card.LastCompleteSnapshotId) &&
                                     string.Equals(mirror.CommittedSnapshotId, card.LastCompleteSnapshotId, StringComparison.OrdinalIgnoreCase);

        if (matchesLatestComplete)
        {
            card.IsMirrorStale = false;
            card.MirrorStatusLabel = card.IsOverdue ? "Matches backup" : "Current";
            card.MirrorStatusColor = "#116F58";
            card.MirrorVersionSubtext = versionDateStr;
            card.CanOpenCopy = true;
            card.OpenCopyButtonLabel = "Open mirror";
            card.OpenCopyToolTip = "Open mirror in Explorer";
        }
        else
        {
            card.IsMirrorStale = true;
            card.MirrorStatusLabel = "Previous version";
            card.MirrorStatusColor = "#965700";
            card.MirrorVersionSubtext = versionDateStr;
            card.CanOpenCopy = true;
            card.OpenCopyButtonLabel = "Open older mirror";
            card.OpenCopyToolTip = $"Older mirror from {versionDateStr}";
        }
    }

    public static TaskHistoryRowViewModel BuildHistoryRow(TaskHistoryEntryDto entry, bool includeTaskNameInActivity = false)
    {
        var tz = AnalyticsAggregator.ResolveTimeZone(entry.TimezoneId);
        string FormatUtc(DateTime? dt)
        {
            if (!dt.HasValue) return "—";
            var utc = DateTime.SpecifyKind(dt.Value, DateTimeKind.Utc);
            var local = TimeZoneInfo.ConvertTimeFromUtc(utc, tz);
            return $"{local:dd MMM yyyy, HH:mm}";
        }

        string FormatCompactUtc(DateTime? dt)
        {
            if (!dt.HasValue) return "—";
            var utc = DateTime.SpecifyKind(dt.Value, DateTimeKind.Utc);
            var local = TimeZoneInfo.ConvertTimeFromUtc(utc, tz);
            return $"{local:dd MMM, HH:mm}";
        }

        string elapsed = entry.DurationSeconds.HasValue
            ? AnalyticsAggregator.FormatDuration(entry.DurationSeconds.Value)
            : "—";

        var primaryAttempt = entry.Attempts.LastOrDefault();
        var visiblePhases = primaryAttempt?.Phases?
            .Where(p => p.Result != PhaseResult.NotRequired)
            .Select(p =>
            {
                var stepName = p.PhaseName switch
                {
                    PhaseName.Preflight => "Check",
                    PhaseName.Backup => "Backup",
                    PhaseName.Mirror => "Mirror",
                    PhaseName.Retention => "Cleanup",
                    PhaseName.Restore => "Restore",
                    _ => p.PhaseName.ToString()
                };
                return p.Result == PhaseResult.Success ? stepName : $"{stepName}: {p.Result}";
            })
            .ToList();
        var orderedPhases = visiblePhases is { Count: > 0 }
            ? string.Join(", ", visiblePhases)
            : "—";

        var errorLines = entry.Attempts
            .SelectMany(a => new[] { a.ErrorSummary }.Concat(a.Phases.Select(p => p.ErrorDetails)))
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var (nextLabel, nextKey) = entry.ResultKind switch
        {
            "Missed" => ("Back up now", "BackupNow"),
            "MirrorFailed" => ("Restore", "RestoreVersion"),
            "RetentionBlocked" => ("Review", "ReviewCleanup"),
            "Partial" => ("Restore", "RestoreVersion"),
            "Failed" when entry.Explanation.Contains("source folder", StringComparison.OrdinalIgnoreCase) => ("View folders", "ViewFolders"),
            "Failed" or "Interrupted" or "Cancelled" => ("Back up now", "BackupNow"),
            "Success" when !string.IsNullOrWhiteSpace(entry.SnapshotId) => ("Restore", "RestoreVersion"),
            _ => (string.Empty, string.Empty)
        };

        var (resTone, resIcon) = entry.ResultKind switch
        {
            "Success" => ("Good", "Check"),
            "RetentionBlocked" => ("Good", "Check"), // backup saved; cleanup handled separately
            "Running" => ("Info", "Refresh"),
            "Failed" or "Missed" or "Interrupted" => ("Bad", "Alert"),
            "Partial" or "MirrorFailed" or "Cancelled" or "Deferred" or "Pending" => ("Warning", "Alert"),
            _ => ("Neutral", "Alert")
        };

        var baseActivity = entry.TriggerKind switch
        {
            "Scheduled" => "Scheduled backup",
            "Catch-up" => "Catch-up backup",
            "Manual" => "Manual backup",
            "Restore" => "File restore",
            "Verification" => "Storage check",
            _ => entry.TriggerKind
        };
        var activityLabel = includeTaskNameInActivity && !string.IsNullOrWhiteSpace(entry.JobName)
            ? $"{entry.JobName}: {baseActivity}"
            : baseActivity;

        return new TaskHistoryRowViewModel
        {
            RawEntry = entry,
            ScheduledDisplay = FormatUtc(entry.ScheduledTimeUtc),
            StartedDisplay = FormatUtc(entry.StartedTimeUtc),
            EndedDisplay = FormatUtc(entry.EndedTimeUtc),
            CompactTimeDisplay = FormatCompactUtc(entry.ScheduledTimeUtc ?? entry.StartedTimeUtc),
            ActivityLabel = activityLabel,
            ResultTone = resTone,
            ResultIconKind = resIcon,
            ElapsedDisplay = elapsed,
            ExitCodeDisplay = entry.ExitCode.HasValue ? entry.ExitCode.Value.ToString(CultureInfo.InvariantCulture) : "—",
            SnapshotRefDisplay = !string.IsNullOrWhiteSpace(entry.SnapshotId)
                ? (string.IsNullOrWhiteSpace(entry.SnapshotCompleteness) || string.Equals(entry.SnapshotCompleteness, "unknown", StringComparison.OrdinalIgnoreCase)
                    ? entry.SnapshotId[..Math.Min(10, entry.SnapshotId.Length)]
                    : $"{entry.SnapshotId[..Math.Min(10, entry.SnapshotId.Length)]}, {char.ToUpperInvariant(entry.SnapshotCompleteness[0]) + entry.SnapshotCompleteness[1..]}")
                : "—",
            AttemptsSummary = entry.Attempts.Count switch
            {
                0 => "No execution attempt",
                1 => "1 run",
                var n => $"{n} attempts"
            },
            OrderedPhasesSummary = orderedPhases,
            ErrorDetailText = errorLines.Count > 0 ? string.Join(Environment.NewLine, errorLines) : "None",
            PrimaryNextActionLabel = nextLabel,
            PrimaryNextActionKey = nextKey
        };
    }

    private static string BuildScheduleBrief(JobConfig job, JobRevision? rev, bool isPaused)
    {
        if (isPaused) return "Paused";
        if (rev == null) return "Manual";
        return rev.Schedule.Kind.ToLowerInvariant() switch
        {
            "daily" => "Daily",
            "weekly" => rev.Schedule.DayOfWeek.HasValue && rev.Schedule.DayOfWeek.Value is >= 0 and <= 6
                ? $"{(DayOfWeek)rev.Schedule.DayOfWeek.Value}s"
                : "Weekly",
            _ => rev.Schedule.Kind
        };
    }

    private static string BuildScheduleDetail(JobConfig job, JobRevision? rev, TimeZoneInfo tz, DateTime nowUtc, bool isPaused)
    {
        if (rev == null) return "Schedule configuration unavailable";
        var hhmm = rev.Schedule.LocalTime.Length >= 5 ? rev.Schedule.LocalTime[..5] : rev.Schedule.LocalTime;
        var offset = AnalyticsAggregator.FormatUtcOffsetLabel(tz, nowUtc);
        if (isPaused) return $"Paused, {rev.Schedule.TimezoneId} ({offset})";
        var baseText = $"{BuildScheduleBrief(job, rev, false)} at {hhmm}, {rev.Schedule.TimezoneId}";
        var extras = new List<string>();
        if (rev.Schedule.UseVss) extras.Add("VSS");
        if (rev.Schedule.LimitUploadKbps is > 0) extras.Add($"{rev.Schedule.LimitUploadKbps} KB/s limit");
        if (!string.IsNullOrWhiteSpace(rev.Schedule.CompressionMode) && !string.Equals(rev.Schedule.CompressionMode, "auto", StringComparison.OrdinalIgnoreCase))
            extras.Add($"Compression {rev.Schedule.CompressionMode}");
        return extras.Count > 0 ? $"{baseText}, {string.Join(", ", extras)}" : baseText;
    }
}
