using System.Globalization;
using ResticDesktop.Core.Enums;
using ResticDesktop.Core.Models;

namespace ResticDesktop.Storage;

public record AnalyticsQueryOptions(
    DateTime? PeriodStartUtc = null,
    DateTime? PeriodEndUtc = null,
    int RangeDays = 30,
    string? RepositoryId = null,
    string? JobId = null,
    string DisplayTimezoneId = "Asia/Jakarta",
    bool MeasureWholePipeline = false,
    bool IncludeManualAttempts = false
);

public record DailyAnalyticsBucket(
    string DateIso,
    string DisplayDateLabel,
    bool HasData,
    int ExpectedOccurrences,
    int SuccessCount,
    int PartialCount,
    int FailedCount,
    int MissedCount,
    int PendingOrActiveCount,
    int CancelledOrInterruptedCount,
    int UnknownCount
);

public record SizeObservationPoint(
    string DateIso,
    string DisplayLabel,
    bool HasObservation,
    long? Bytes,
    string FormattedSize,
    string QuantityType,
    string Method,
    DateTime? ObservedAtUtc
);

public record JobDurationMetrics(
    string JobId,
    string JobName,
    double AverageDurationSeconds,
    string FormattedDuration,
    int ValidSamplesCount,
    int EligibleCount,
    int ExcludedCount,
    string ScopeLabel
);

public record AnalyticsEvidenceRow(
    string OccurrenceOrOpId,
    string DateTimeLocal,
    string JobId,
    string JobName,
    string ModeLabel,
    string BackupResult,
    string MirrorResult,
    string RetentionResult,
    string SnapshotId,
    string DurationFormatted,
    string PackedAddedFormatted,
    string EvidencePath
);

public record JobOverviewHealthItem(
    string JobId,
    string DisplayName,
    string RepositoryId,
    bool Enabled,
    string LastBackupStatus,
    string SnapshotAge,
    double? SnapshotAgeHours,
    bool IsStale,
    string MirrorStatus,
    string RetentionStatus,
    string Health,
    string HealthBadgeColor
);

public record JobPeriodReportEntry(
    string JobId,
    string DisplayName,
    int ScheduledOccurrences,
    int SuccessCount,
    int PartialCount,
    int FailedCount,
    int MissedCount,
    int ManualCount,
    int PendingOrActiveCount,
    int CancelledOrInterruptedCount,
    int UnknownCount,
    string LastSnapshotId,
    DateTime? LastSnapshotTimeUtc
);

public record AnalyticsResultBundle(
    DateTime GeneratedAtUtc,
    DateTime PeriodStartUtc,
    DateTime PeriodEndUtc,
    string DisplayTimezoneId,
    bool HasObservedSize,
    string? ObservedRepositoryId,
    string? ObservedRepositoryName,
    long? TotalRepositorySizeBytes,
    string FormattedRepositorySize,
    string NetDeltaFormatted,
    long? NetDeltaBytes,
    string SizeMethodSummary,
    DateTime? SizeObservedAtUtc,
    long LocalCapacityBytes,
    string FormattedLocalCapacity,
    int ExpectedOccurrences,
    int ResolvedTrustedCount,
    int SuccessCount,
    int PartialCount,
    int FailedCount,
    int MissedCount,
    int PendingOrActiveCount,
    int CancelledOrInterruptedCount,
    int UnknownCount,
    int ManualRunsCount,
    string DurationScopeLabel,
    string LongestRpoSummary,
    int StaleJobsCount,
    List<DailyAnalyticsBucket> DailyBuckets,
    List<SizeObservationPoint> SizePoints,
    List<JobDurationMetrics> JobDurations,
    List<AnalyticsEvidenceRow> EvidenceRows,
    List<JobOverviewHealthItem> JobHealthItems,
    List<JobPeriodReportEntry>? JobPeriodEntries = null
);

public class AnalyticsAggregator
{
    private readonly IMetadataStore _store;

    public Func<DateTime> UtcNowProvider { get; set; } = () => DateTime.UtcNow;

    public AnalyticsAggregator(IMetadataStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    public async Task<AnalyticsResultBundle> ComputeAsync(AnalyticsQueryOptions options, CancellationToken ct = default)
    {
        var nowUtc = DateTime.SpecifyKind(UtcNowProvider(), DateTimeKind.Utc);
        var tz = ResolveTimeZone(options.DisplayTimezoneId);
        var localNow = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, tz);

        DateTime periodStartUtc;
        DateTime periodEndUtc;

        if (options.PeriodStartUtc.HasValue && options.PeriodEndUtc.HasValue)
        {
            periodStartUtc = DateTime.SpecifyKind(options.PeriodStartUtc.Value, DateTimeKind.Utc);
            periodEndUtc = DateTime.SpecifyKind(options.PeriodEndUtc.Value, DateTimeKind.Utc);
        }
        else
        {
            var rangeDays = Math.Clamp(options.RangeDays, 1, 90);
            var endLocalMidnightNext = localNow.Date.AddDays(1);
            var startLocalMidnight = endLocalMidnightNext.AddDays(-rangeDays);
            periodStartUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(startLocalMidnight, DateTimeKind.Unspecified), tz);
            periodEndUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(endLocalMidnightNext, DateTimeKind.Unspecified), tz);
        }

        var repos = await _store.ListRepositoriesAsync(ct);
        var allJobs = await _store.ListJobsAsync(ct);
        var filteredJobs = allJobs
            .Where(j => string.IsNullOrWhiteSpace(options.RepositoryId) || j.RepositoryId == options.RepositoryId)
            .Where(j => string.IsNullOrWhiteSpace(options.JobId) || j.JobId == options.JobId)
            .ToList();

        var filteredJobIds = filteredJobs.Select(j => j.JobId).ToHashSet(StringComparer.Ordinal);
        var jobRevisionHistory = new Dictionary<string, List<JobRevision>>();
        var jobRevisions = new Dictionary<string, JobRevision>();
        foreach (var j in allJobs)
        {
            var revs = await _store.ListJobRevisionsAsync(j.JobId, ct);
            if (revs.Count == 0)
            {
                var latestOnly = await _store.GetLatestJobRevisionAsync(j.JobId, ct);
                if (latestOnly != null) revs = new List<JobRevision> { latestOnly };
            }
            var orderedRevs = revs.OrderBy(r => r.EffectiveFromUtc).ToList();
            jobRevisionHistory[j.JobId] = orderedRevs;
            if (orderedRevs.Count > 0) jobRevisions[j.JobId] = orderedRevs[^1];
        }

        var occurrences = await _store.ListOccurrencesAsync(periodStartUtc.AddDays(-1), periodEndUtc.AddDays(1), options.JobId, ct);
        var operations = await _store.ListOperationsAsync(limit: 2000, ct);
        var phases = await _store.ListRecentOperationPhasesAsync(periodStartUtc.AddDays(-7), ct);
        var snapshots = await _store.ListSnapshotsAsync(options.RepositoryId, options.JobId, ct);

        var phasesByOp = phases
            .GroupBy(p => p.OperationId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var opsByOcc = operations
            .Where(o => !string.IsNullOrEmpty(o.OccurrenceId))
            .GroupBy(o => o.OccurrenceId!)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.AttemptNumber).ThenByDescending(x => x.StartedAtUtc).ToList());

        // 1. GRAFIK 1 & UNIFIED SCHEDULE COMPLIANCE (R6-03 Single Source of Truth)
        var startLocalDate = TimeZoneInfo.ConvertTimeFromUtc(periodStartUtc, tz).Date;
        var lastInstantInPeriodUtc = periodEndUtc > periodStartUtc ? periodEndUtc.AddTicks(-1) : periodStartUtc;
        var lastLocalDateInclusive = TimeZoneInfo.ConvertTimeFromUtc(lastInstantInPeriodUtc, tz).Date;
        if (lastLocalDateInclusive < startLocalDate) lastLocalDateInclusive = startLocalDate;

        var scheduledOccsInPeriod = occurrences
            .Where(o => o.OccurrenceType == OccurrenceType.Scheduled)
            .Where(o => filteredJobIds.Count == 0 ? allJobs.Count == 0 : filteredJobIds.Contains(o.JobId))
            .Where(o => o.ScheduledTimeUtc >= periodStartUtc && o.ScheduledTimeUtc < periodEndUtc)
            .ToList();

        var manualOccsInPeriod = occurrences
            .Where(o => o.OccurrenceType == OccurrenceType.Manual)
            .Where(o => filteredJobIds.Count == 0 ? allJobs.Count == 0 : filteredJobIds.Contains(o.JobId))
            .Where(o => o.ScheduledTimeUtc >= periodStartUtc && o.ScheduledTimeUtc < periodEndUtc)
            .ToList();

        var manualOpsInPeriod = operations
            .Where(o => o.OperationType == OperationType.Backup)
            .Where(o => filteredJobIds.Count == 0 ? allJobs.Count == 0 : filteredJobIds.Contains(o.JobId))
            .Where(o => o.StartedAtUtc >= periodStartUtc && o.StartedAtUtc < periodEndUtc)
            .Where(o => string.IsNullOrEmpty(o.OccurrenceId) || manualOccsInPeriod.Any(m => m.OccurrenceId == o.OccurrenceId))
            .ToList();

        // Batasi sintesis occurrence terlewat maksimal sampai saat ini (tidak menghitung jadwal masa depan yang belum tiba)
        var missedCutoffUtc = periodEndUtc < nowUtc ? periodEndUtc : nowUtc;
        var unifiedScheduledItems = new List<UnifiedScheduledItem>();
        var jobPeriodEntries = new List<JobPeriodReportEntry>();

        foreach (var j in filteredJobs)
        {
            var revs = jobRevisionHistory.TryGetValue(j.JobId, out var rList) ? rList : new List<JobRevision>();
            var jRecordedOccs = scheduledOccsInPeriod.Where(o => o.JobId == j.JobId).ToList();
            var jItems = BuildUnifiedScheduledItemsForJob(j, revs, jRecordedOccs, periodStartUtc, missedCutoffUtc, opsByOcc, phasesByOp);
            unifiedScheduledItems.AddRange(jItems);

            var jManualOccs = manualOccsInPeriod.Where(m => m.JobId == j.JobId).ToList();
            var jManualOps = manualOpsInPeriod.Where(o => o.JobId == j.JobId).ToList();
            int jManualCount = jManualOccs.Count + jManualOps.Count(o =>
                string.IsNullOrEmpty(o.OccurrenceId) || !jManualOccs.Any(m => m.OccurrenceId == o.OccurrenceId));

            var lastSnap = snapshots
                .Where(s => s.JobId == j.JobId && s.SnapshotTimeUtc <= periodEndUtc)
                .OrderByDescending(s => s.SnapshotTimeUtc)
                .FirstOrDefault();

            jobPeriodEntries.Add(new JobPeriodReportEntry(
                JobId: j.JobId,
                DisplayName: j.DisplayName,
                ScheduledOccurrences: jItems.Count,
                SuccessCount: jItems.Count(x => x.Outcome == "Success"),
                PartialCount: jItems.Count(x => x.Outcome == "Partial"),
                FailedCount: jItems.Count(x => x.Outcome == "Failed"),
                MissedCount: jItems.Count(x => x.Outcome == "Missed"),
                ManualCount: jManualCount,
                PendingOrActiveCount: jItems.Count(x => x.Outcome == "Pending"),
                CancelledOrInterruptedCount: jItems.Count(x => x.Outcome == "CancelledOrInterrupted"),
                UnknownCount: jItems.Count(x => x.Outcome == "Unknown"),
                LastSnapshotId: lastSnap?.SnapshotId ?? "N/A",
                LastSnapshotTimeUtc: lastSnap?.SnapshotTimeUtc
            ));
        }

        // Preserve orphaned scheduled occurrences only when no jobs exist
        if (filteredJobs.Count == 0 && allJobs.Count == 0 && scheduledOccsInPeriod.Count > 0)
        {
            foreach (var occ in scheduledOccsInPeriod)
            {
                unifiedScheduledItems.Add(new UnifiedScheduledItem(
                    JobId: occ.JobId,
                    ScheduledTimeUtc: DateTime.SpecifyKind(occ.ScheduledTimeUtc, DateTimeKind.Utc),
                    Outcome: ClassifyOccurrenceBackupPhase(occ, opsByOcc, phasesByOp),
                    Occurrence: occ,
                    IsSyntheticMissed: false
                ));
            }
        }

        var itemsByLocalDay = unifiedScheduledItems
            .GroupBy(i => TimeZoneInfo.ConvertTimeFromUtc(i.ScheduledTimeUtc, tz).Date)
            .ToDictionary(g => g.Key, g => g.ToList());

        var minEffectiveUtc = filteredJobs.Any(j => jobRevisionHistory.TryGetValue(j.JobId, out var rList) && rList.Count > 0)
            ? filteredJobs.Where(j => jobRevisionHistory[j.JobId].Count > 0).Min(j => jobRevisionHistory[j.JobId][0].EffectiveFromUtc)
            : DateTime.MaxValue;

        var dailyBuckets = new List<DailyAnalyticsBucket>();
        int totalExpected = 0, totalResolved = 0, totalSuccess = 0, totalPartial = 0, totalFailed = 0, totalMissed = 0;
        int totalPending = 0, totalCancelledOrInterrupted = 0, totalUnknown = 0;

        for (var d = startLocalDate; d <= lastLocalDateInclusive; d = d.AddDays(1))
        {
            var dayStartUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(d, DateTimeKind.Unspecified), tz);
            var dayEndUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(d.AddDays(1), DateTimeKind.Unspecified), tz);

            itemsByLocalDay.TryGetValue(d, out var dayItems);
            dayItems ??= new List<UnifiedScheduledItem>();

            bool anyActiveJobForDay = filteredJobs.Any(j =>
                jobRevisionHistory.TryGetValue(j.JobId, out var rList) && rList.Any(r => r.EffectiveFromUtc < dayEndUtc));

            int dSuccess = 0, dPartial = 0, dFailed = 0, dMissed = 0, dPending = 0, dCancelled = 0, dUnknown = 0;

            foreach (var item in dayItems)
            {
                switch (item.Outcome)
                {
                    case "Success":
                        dSuccess++;
                        totalResolved++;
                        break;
                    case "Partial":
                        dPartial++;
                        totalResolved++;
                        break;
                    case "Failed":
                        dFailed++;
                        totalResolved++;
                        break;
                    case "Missed":
                        dMissed++;
                        totalResolved++;
                        break;
                    case "Pending":
                        dPending++;
                        break;
                    case "CancelledOrInterrupted":
                        dCancelled++;
                        break;
                    default:
                        dUnknown++;
                        break;
                }
            }

            bool hasData = dayItems.Count > 0 || (anyActiveJobForDay && dayStartUtc >= minEffectiveUtc);

            dailyBuckets.Add(new DailyAnalyticsBucket(
                DateIso: d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                DisplayDateLabel: d.ToString("dd/MM", CultureInfo.InvariantCulture),
                HasData: hasData,
                ExpectedOccurrences: dayItems.Count,
                SuccessCount: dSuccess,
                PartialCount: dPartial,
                FailedCount: dFailed,
                MissedCount: dMissed,
                PendingOrActiveCount: dPending,
                CancelledOrInterruptedCount: dCancelled,
                UnknownCount: dUnknown
            ));

            totalExpected += dayItems.Count;
            totalSuccess += dSuccess;
            totalPartial += dPartial;
            totalFailed += dFailed;
            totalMissed += dMissed;
            totalPending += dPending;
            totalCancelledOrInterrupted += dCancelled;
            totalUnknown += dUnknown;
        }

        int totalManualRunsCount = jobPeriodEntries.Count > 0
            ? jobPeriodEntries.Sum(e => e.ManualCount)
            : manualOccsInPeriod.Count + manualOpsInPeriod.Count(o => string.IsNullOrEmpty(o.OccurrenceId));

        // 2. GRAFIK 2: Repository Size & Growth (Cached observations only — ZERO remote scan!)
        RepositoryConfig? targetRepo = null;
        if (!string.IsNullOrWhiteSpace(options.RepositoryId))
        {
            targetRepo = repos.FirstOrDefault(r => r.RepositoryId == options.RepositoryId);
        }
        else
        {
            targetRepo = repos.FirstOrDefault(r => r.ObservedSizeBytes.HasValue && r.ObservedSizeBytes.Value > 0)
                         ?? repos.FirstOrDefault();
        }

        var sizePoints = new List<SizeObservationPoint>();
        bool hasObservedSize = false;
        long? observedBytes = null;
        long? netDeltaBytes = null;
        string formattedRepoSize = "Not observed yet";
        string netDeltaFormatted = "Baseline unavailable";
        string sizeMethodSummary = "Not observed yet (UNKNOWN)";
        DateTime? lastObsAtUtc = null;

        if (targetRepo != null)
        {
            var allRepoObs = await _store.ListAnalyticsObservationsAsync(
                targetRepo.RepositoryId,
                DateTime.MinValue,
                periodEndUtc.AddDays(1),
                ct);

            var endObs = allRepoObs
                .Where(o => o.ObservedAtUtc <= periodEndUtc)
                .OrderByDescending(o => o.ObservedAtUtc)
                .FirstOrDefault();

            if (endObs != null)
            {
                hasObservedSize = true;
                observedBytes = endObs.ValueBytes;
                formattedRepoSize = FormatBytes(endObs.ValueBytes);
                sizeMethodSummary = $"{endObs.QuantityType} ({endObs.Method})";
                lastObsAtUtc = endObs.ObservedAtUtc;

                var baselineObs = allRepoObs
                    .Where(o => o.ObservedAtUtc <= periodStartUtc
                                && string.Equals(o.QuantityType, endObs.QuantityType, StringComparison.Ordinal)
                                && string.Equals(o.Method, endObs.Method, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(o => o.ObservedAtUtc)
                    .FirstOrDefault();

                if (baselineObs != null)
                {
                    netDeltaBytes = endObs.ValueBytes - baselineObs.ValueBytes;
                    netDeltaFormatted = FormatSignedBytes(netDeltaBytes.Value);
                }
                else
                {
                    var incompatibleBaseline = allRepoObs
                        .Where(o => o.ObservedAtUtc <= periodStartUtc)
                        .OrderByDescending(o => o.ObservedAtUtc)
                        .FirstOrDefault();
                    if (incompatibleBaseline != null)
                    {
                        netDeltaBytes = null;
                        netDeltaFormatted = $"Baseline unavailable (Method changed from '{incompatibleBaseline.Method}' to '{endObs.Method}')";
                    }
                }
            }
            else if (targetRepo.ObservedSizeBytes.HasValue)
            {
                hasObservedSize = true;
                observedBytes = targetRepo.ObservedSizeBytes.Value;
                formattedRepoSize = FormatBytes(observedBytes.Value);
                sizeMethodSummary = "CACHED_REPOSITORY_OBSERVATION";
                lastObsAtUtc = targetRepo.ObservedAtUtc;
            }

            // Map observations to calendar days cleanly (no fake interpolation for missing days!)
            var obsByLocalDay = allRepoObs
                .Where(o => o.ObservedAtUtc >= periodStartUtc && o.ObservedAtUtc < periodEndUtc)
                .GroupBy(o => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(o.ObservedAtUtc, DateTimeKind.Utc), tz).Date)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.ObservedAtUtc).First());

            for (var d = startLocalDate; d <= lastLocalDateInclusive; d = d.AddDays(1))
            {
                if (obsByLocalDay.TryGetValue(d, out var obs))
                {
                    sizePoints.Add(new SizeObservationPoint(
                        DateIso: d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        DisplayLabel: d.ToString("dd/MM", CultureInfo.InvariantCulture),
                        HasObservation: true,
                        Bytes: obs.ValueBytes,
                        FormattedSize: FormatBytes(obs.ValueBytes),
                        QuantityType: obs.QuantityType,
                        Method: obs.Method,
                        ObservedAtUtc: obs.ObservedAtUtc
                    ));
                }
                else
                {
                    sizePoints.Add(new SizeObservationPoint(
                        DateIso: d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        DisplayLabel: d.ToString("dd/MM", CultureInfo.InvariantCulture),
                        HasObservation: false,
                        Bytes: null,
                        FormattedSize: "No observation recorded",
                        QuantityType: "GAP",
                        Method: "-",
                        ObservedAtUtc: null
                    ));
                }
            }
        }

        // 3. GRAFIK 3: Job Duration (Default: BACKUP phase only; excludes queue wait & failed/cancelled ops)
        var durationScopeLabel = options.MeasureWholePipeline
            ? "Whole job execution (full pipeline)"
            : "Successful BACKUP phase only (queue wait excluded)";

        var jobDurations = new List<JobDurationMetrics>();
        foreach (var j in filteredJobs)
        {
            IEnumerable<OperationRecord> candidateOps;
            if (options.IncludeManualAttempts)
            {
                candidateOps = operations.Where(o =>
                    o.JobId == j.JobId &&
                    o.OperationType == OperationType.Backup &&
                    o.StartedAtUtc >= periodStartUtc && o.StartedAtUtc < periodEndUtc);
            }
            else
            {
                var jOccIds = scheduledOccsInPeriod.Where(o => o.JobId == j.JobId).Select(o => o.OccurrenceId).ToHashSet();
                var selectedAttemptOps = new List<OperationRecord>();
                foreach (var occId in jOccIds)
                {
                    if (opsByOcc.TryGetValue(occId, out var occOps) && occOps.Count > 0)
                    {
                        var terminalOp = occOps.FirstOrDefault(o =>
                            o.State == OperationState.Success || o.State == OperationState.Partial || o.State == OperationState.Failed);
                        if (terminalOp != null) selectedAttemptOps.Add(terminalOp);
                    }
                }

                // If job only has manual runs so far in period and user hasn't run scheduled yet,
                // keep strict separation when scheduled occurrences exist, else show valid backup samples if requested.
                candidateOps = selectedAttemptOps.Count > 0
                    ? selectedAttemptOps
                    : operations.Where(o => o.JobId == j.JobId && o.OperationType == OperationType.Backup && o.StartedAtUtc >= periodStartUtc && o.StartedAtUtc < periodEndUtc && !string.IsNullOrEmpty(o.OccurrenceId));
            }

            var candidateList = candidateOps.ToList();
            var durationsSec = new List<double>();
            int excluded = 0;

            foreach (var op in candidateList)
            {
                if (options.MeasureWholePipeline)
                {
                    if ((op.State == OperationState.Success || op.State == OperationState.Partial) && op.EndedAtUtc.HasValue)
                    {
                        var sec = Math.Max(0, (op.EndedAtUtc.Value - op.StartedAtUtc).TotalSeconds);
                        durationsSec.Add(sec);
                    }
                    else
                    {
                        excluded++;
                    }
                }
                else
                {
                    if (phasesByOp.TryGetValue(op.OperationId, out var opPhases))
                    {
                        var backupPhase = opPhases.FirstOrDefault(p => p.PhaseName == PhaseName.Backup);
                        if (backupPhase != null && backupPhase.Result == PhaseResult.Success && backupPhase.EndedAtUtc.HasValue)
                        {
                            var sec = Math.Max(0, (backupPhase.EndedAtUtc.Value - backupPhase.StartedAtUtc).TotalSeconds);
                            durationsSec.Add(sec);
                        }
                        else
                        {
                            excluded++;
                        }
                    }
                    else if (op.State == OperationState.Success && op.EndedAtUtc.HasValue)
                    {
                        var sec = Math.Max(0, (op.EndedAtUtc.Value - op.StartedAtUtc).TotalSeconds);
                        durationsSec.Add(sec);
                    }
                    else
                    {
                        excluded++;
                    }
                }
            }

            double avgSec = durationsSec.Count > 0 ? durationsSec.Average() : 0;
            jobDurations.Add(new JobDurationMetrics(
                JobId: j.JobId,
                JobName: j.DisplayName,
                AverageDurationSeconds: avgSec,
                FormattedDuration: durationsSec.Count > 0 ? FormatDuration(avgSec) : "No samples yet",
                ValidSamplesCount: durationsSec.Count,
                EligibleCount: candidateList.Count,
                ExcludedCount: excluded,
                ScopeLabel: durationScopeLabel
            ));
        }

        // 4. Evidence Table Rows (ANALYTICS_SPEC §6)
        var evidenceRows = new List<AnalyticsEvidenceRow>();
        var recentBackupOps = operations
            .Where(o => o.OperationType == OperationType.Backup)
            .Where(o => filteredJobIds.Count == 0 ? allJobs.Count == 0 : filteredJobIds.Contains(o.JobId))
            .Where(o => o.StartedAtUtc >= periodStartUtc && o.StartedAtUtc < periodEndUtc)
            .OrderByDescending(o => o.StartedAtUtc)
            .Take(100)
            .ToList();

        var jobNameLookup = allJobs.ToDictionary(j => j.JobId, j => j.DisplayName);
        foreach (var op in recentBackupOps)
        {
            phasesByOp.TryGetValue(op.OperationId, out var opPhases);
            var bPhase = opPhases?.FirstOrDefault(p => p.PhaseName == PhaseName.Backup);
            var mPhase = opPhases?.FirstOrDefault(p => p.PhaseName == PhaseName.Mirror);
            var rPhase = opPhases?.FirstOrDefault(p => p.PhaseName == PhaseName.Retention);

            var backupRes = bPhase?.Result.ToString() ?? op.State.ToString();
            var mirrorRes = mPhase?.Result.ToString() ?? "NotRequired";
            var retRes = rPhase?.Result.ToString() ?? "NotRequired";

            double? phaseDurSec = bPhase?.EndedAtUtc != null
                ? Math.Max(0, (bPhase.EndedAtUtc.Value - bPhase.StartedAtUtc).TotalSeconds)
                : (op.EndedAtUtc.HasValue ? Math.Max(0, (op.EndedAtUtc.Value - op.StartedAtUtc).TotalSeconds) : null);

            var opSnap = snapshots
                .Where(s => s.JobId == op.JobId && s.SnapshotTimeUtc >= op.StartedAtUtc.AddSeconds(-5) && s.SnapshotTimeUtc <= (op.EndedAtUtc ?? nowUtc).AddSeconds(10))
                .OrderByDescending(s => s.SnapshotTimeUtc)
                .FirstOrDefault();

            var localTime = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(op.StartedAtUtc, DateTimeKind.Utc), tz);
            var modeStr = string.IsNullOrEmpty(op.OccurrenceId) ? $"Manual #{op.AttemptNumber}" : $"Scheduled #{op.AttemptNumber}";

            evidenceRows.Add(new AnalyticsEvidenceRow(
                OccurrenceOrOpId: op.OperationId,
                DateTimeLocal: localTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                JobId: op.JobId,
                JobName: jobNameLookup.TryGetValue(op.JobId, out var jn) ? jn : op.JobId,
                ModeLabel: modeStr,
                BackupResult: backupRes,
                MirrorResult: mirrorRes,
                RetentionResult: retRes,
                SnapshotId: opSnap != null ? (opSnap.SnapshotId.Length > 8 ? opSnap.SnapshotId[..8] : opSnap.SnapshotId) : "-",
                DurationFormatted: phaseDurSec.HasValue ? FormatDuration(phaseDurSec.Value) : "-",
                PackedAddedFormatted: opSnap != null ? FormatBytes(opSnap.PackedAddedBytes) : "-",
                EvidencePath: op.OperationId
            ));
        }

        // 5. Job Health & Overview RPO (F-HLT-01..04: No hidden grace periods!)
        var jobHealthItems = new List<JobOverviewHealthItem>();
        double maxAgeHours = 0;
        int staleCount = 0;
        int noBackupCount = 0;

        foreach (var j in allJobs)
        {
            var latestSnap = snapshots
                .Where(s => s.JobId == j.JobId &&
                            !s.IsRemoved &&
                            !string.Equals(s.CompletenessStatus, "partial", StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(s.CompletenessStatus, "failed", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(s => s.SnapshotTimeUtc)
                .FirstOrDefault();

            var latestOp = operations
                .Where(o => o.JobId == j.JobId && o.OperationType == OperationType.Backup)
                .OrderByDescending(o => o.StartedAtUtc)
                .FirstOrDefault();

            string lastBackupStatus = latestOp?.State switch
            {
                OperationState.Success => "Success",
                OperationState.Partial => "Partial",
                OperationState.Failed => "Failed",
                OperationState.Cancelled => "Cancelled",
                OperationState.Interrupted => "Interrupted",
                OperationState.Running or OperationState.Preflight or OperationState.Finalizing => "Running...",
                _ => "No Backup Yet"
            };

            string mirrorStatus = "N/A";
            string retentionStatus = "Active";
            if (latestOp != null && phasesByOp.TryGetValue(latestOp.OperationId, out var lPhases))
            {
                var mp = lPhases.FirstOrDefault(p => p.PhaseName == PhaseName.Mirror);
                if (mp != null && mp.Result != PhaseResult.NotRequired)
                {
                    mirrorStatus = mp.Result switch
                    {
                        PhaseResult.Success => "Success",
                        PhaseResult.Failed => "Failed",
                        PhaseResult.Blocked => "Held",
                        _ => mp.Result.ToString()
                    };
                }

                var rp = lPhases.FirstOrDefault(p => p.PhaseName == PhaseName.Retention);
                if (rp != null && rp.Result != PhaseResult.NotRequired)
                {
                    retentionStatus = rp.Result == PhaseResult.Blocked ? "Held (Confirmation)" : rp.Result.ToString();
                }
            }

            string snapshotAgeStr = "NO_BACKUP";
            double? ageHours = null;
            bool isStale = false;
            string healthStr;
            string badgeColor;

            if (latestSnap != null)
            {
                var age = nowUtc - DateTime.SpecifyKind(latestSnap.SnapshotTimeUtc, DateTimeKind.Utc);
                ageHours = Math.Max(0, age.TotalHours);
                if (ageHours > maxAgeHours) maxAgeHours = ageHours.Value;
                snapshotAgeStr = FormatSnapshotAge(age);

                // F-HLT-01/03: Exact 24:00:00 threshold without rounding grace!
                isStale = age > TimeSpan.FromHours(24);
                if (isStale) staleCount++;
            }
            else
            {
                noBackupCount++;
            }

            if (!j.Enabled)
            {
                healthStr = "Paused";
                badgeColor = "#51697E";
            }
            else if (latestSnap == null)
            {
                healthStr = "No Backup Yet";
                badgeColor = "#8A5B00";
            }
            else if (latestOp?.State == OperationState.Failed || latestOp?.State == OperationState.Interrupted)
            {
                healthStr = "Failed";
                badgeColor = "#B4342F";
            }
            else if (isStale)
            {
                healthStr = "Stale RPO (>24h)";
                badgeColor = "#B4342F";
            }
            else if (latestOp?.State == OperationState.Partial || mirrorStatus == "Failed" || retentionStatus.StartsWith("Held"))
            {
                healthStr = "Needs Review";
                badgeColor = "#8A5B00";
            }
            else
            {
                healthStr = "Healthy";
                badgeColor = "#146C3E";
            }

            jobHealthItems.Add(new JobOverviewHealthItem(
                JobId: j.JobId,
                DisplayName: j.DisplayName,
                RepositoryId: j.RepositoryId,
                Enabled: j.Enabled,
                LastBackupStatus: lastBackupStatus,
                SnapshotAge: snapshotAgeStr,
                SnapshotAgeHours: ageHours,
                IsStale: isStale,
                MirrorStatus: mirrorStatus,
                RetentionStatus: retentionStatus,
                Health: healthStr,
                HealthBadgeColor: badgeColor
            ));
        }

        string longestRpoSummary;
        if (allJobs.Count == 0)
        {
            longestRpoSummary = "No backup jobs configured";
        }
        else if (noBackupCount == allJobs.Count)
        {
            longestRpoSummary = "NO_BACKUP (No snapshots yet)";
        }
        else if (staleCount > 0)
        {
            longestRpoSummary = $"Longest RPO: {(int)Math.Ceiling(maxAgeHours)}h ({staleCount} Stale)";
        }
        else
        {
            longestRpoSummary = $"Longest RPO: {Math.Max(1, (int)Math.Round(maxAgeHours))}h (Healthy)";
        }

        // Local capacity (OS volume)
        long localFreeBytes = 0;
        try
        {
            var root = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
            var drive = new DriveInfo(root);
            if (drive.IsReady) localFreeBytes = drive.AvailableFreeSpace;
        }
        catch { }

        return new AnalyticsResultBundle(
            GeneratedAtUtc: nowUtc,
            PeriodStartUtc: periodStartUtc,
            PeriodEndUtc: periodEndUtc,
            DisplayTimezoneId: tz.Id,
            HasObservedSize: hasObservedSize,
            ObservedRepositoryId: targetRepo?.RepositoryId,
            ObservedRepositoryName: targetRepo?.Name,
            TotalRepositorySizeBytes: observedBytes,
            FormattedRepositorySize: formattedRepoSize,
            NetDeltaFormatted: netDeltaFormatted,
            NetDeltaBytes: netDeltaBytes,
            SizeMethodSummary: sizeMethodSummary,
            SizeObservedAtUtc: lastObsAtUtc,
            LocalCapacityBytes: localFreeBytes,
            FormattedLocalCapacity: localFreeBytes > 0 ? $"{localFreeBytes / (1024.0 * 1024 * 1024):F1} GiB Available" : "Capacity N/A",
            ExpectedOccurrences: totalExpected,
            ResolvedTrustedCount: totalResolved,
            SuccessCount: totalSuccess,
            PartialCount: totalPartial,
            FailedCount: totalFailed,
            MissedCount: totalMissed,
            PendingOrActiveCount: totalPending,
            CancelledOrInterruptedCount: totalCancelledOrInterrupted,
            UnknownCount: totalUnknown,
            ManualRunsCount: totalManualRunsCount,
            DurationScopeLabel: durationScopeLabel,
            LongestRpoSummary: longestRpoSummary,
            StaleJobsCount: staleCount,
            DailyBuckets: dailyBuckets,
            SizePoints: sizePoints,
            JobDurations: jobDurations,
            EvidenceRows: evidenceRows,
            JobHealthItems: jobHealthItems,
            JobPeriodEntries: jobPeriodEntries
        );
    }

    private sealed record UnifiedScheduledItem(
        string JobId,
        DateTime ScheduledTimeUtc,
        string Outcome,
        ScheduleOccurrence? Occurrence,
        bool IsSyntheticMissed
    );

    private static bool IsNonScheduledKind(string? kind)
    {
        if (string.IsNullOrWhiteSpace(kind)) return true;
        return kind.Equals("paused", StringComparison.OrdinalIgnoreCase)
               || kind.Equals("disabled", StringComparison.OrdinalIgnoreCase)
               || kind.Equals("manual", StringComparison.OrdinalIgnoreCase)
               || kind.Equals("none", StringComparison.OrdinalIgnoreCase);
    }

    private static List<UnifiedScheduledItem> BuildUnifiedScheduledItemsForJob(
        JobConfig job,
        List<JobRevision> orderedRevs,
        List<ScheduleOccurrence> recordedScheduledOccs,
        DateTime periodStartUtc,
        DateTime missedCutoffUtc,
        Dictionary<string, List<OperationRecord>> opsByOcc,
        Dictionary<string, List<OperationPhaseRecord>> phasesByOp)
    {
        var items = new List<UnifiedScheduledItem>();
        var recordedTimesUtc = new List<DateTime>(recordedScheduledOccs.Count);

        foreach (var occ in recordedScheduledOccs)
        {
            var tUtc = DateTime.SpecifyKind(occ.ScheduledTimeUtc, DateTimeKind.Utc);
            recordedTimesUtc.Add(tUtc);
            items.Add(new UnifiedScheduledItem(
                JobId: job.JobId,
                ScheduledTimeUtc: tUtc,
                Outcome: ClassifyOccurrenceBackupPhase(occ, opsByOcc, phasesByOp),
                Occurrence: occ,
                IsSyntheticMissed: false
            ));
        }

        if (orderedRevs.Count == 0 || periodStartUtc >= missedCutoffUtc)
        {
            return items;
        }

        bool hasExplicitNonScheduledRev = orderedRevs.Any(r => IsNonScheduledKind(r.Schedule.Kind));
        if (!job.Enabled && !hasExplicitNonScheduledRev)
        {
            return items;
        }

        var candidateSlots = new List<(DateTime SlotUtc, TimeZoneInfo JobTz)>();
        for (int i = 0; i < orderedRevs.Count; i++)
        {
            var rev = orderedRevs[i];
            if (IsNonScheduledKind(rev.Schedule.Kind)) continue;

            var revStart = DateTime.SpecifyKind(rev.EffectiveFromUtc, DateTimeKind.Utc);
            var revEnd = i + 1 < orderedRevs.Count
                ? DateTime.SpecifyKind(orderedRevs[i + 1].EffectiveFromUtc, DateTimeKind.Utc)
                : DateTime.MaxValue;

            var winStart = revStart > periodStartUtc ? revStart : periodStartUtc;
            var winEnd = revEnd < missedCutoffUtc ? revEnd : missedCutoffUtc;
            if (winStart >= winEnd) continue;

            if (!TimeSpan.TryParse(rev.Schedule.LocalTime, CultureInfo.InvariantCulture, out var schedTime))
            {
                continue;
            }

            var jobTz = ResolveTimeZone(rev.Schedule.TimezoneId);
            bool isWeekly = rev.Schedule.Kind.Equals("weekly", StringComparison.OrdinalIgnoreCase);
            var targetDow = rev.Schedule.DayOfWeek.HasValue && rev.Schedule.DayOfWeek.Value is >= 0 and <= 6
                ? (DayOfWeek)rev.Schedule.DayOfWeek.Value
                : TimeZoneInfo.ConvertTimeFromUtc(revStart, jobTz).DayOfWeek;

            var firstDate = TimeZoneInfo.ConvertTimeFromUtc(winStart, jobTz).Date.AddDays(-1);
            var lastDate = TimeZoneInfo.ConvertTimeFromUtc(winEnd, jobTz).Date.AddDays(1);

            for (var d = firstDate; d <= lastDate; d = d.AddDays(1))
            {
                if (isWeekly && d.DayOfWeek != targetDow) continue;

                var localUnspec = DateTime.SpecifyKind(d.Date.Add(schedTime), DateTimeKind.Unspecified);
                if (jobTz.IsInvalidTime(localUnspec))
                {
                    localUnspec = localUnspec.AddHours(1);
                }

                var candidateUtc = TimeZoneInfo.ConvertTimeToUtc(localUnspec, jobTz);
                if (candidateUtc >= winStart && candidateUtc < winEnd)
                {
                    candidateSlots.Add((candidateUtc, jobTz));
                }
            }
        }

        if (candidateSlots.Count == 0)
        {
            return items;
        }

        var matchedSlots = new HashSet<int>();
        var matchedRecorded = new HashSet<int>();

        // Pass 1: Match near-time occurrences (+/- 120 minutes), closest pairs first
        var nearPairs = new List<(int SlotIdx, int RecIdx, double DiffMinutes)>();
        for (int sIdx = 0; sIdx < candidateSlots.Count; sIdx++)
        {
            for (int rIdx = 0; rIdx < recordedTimesUtc.Count; rIdx++)
            {
                var diff = Math.Abs((candidateSlots[sIdx].SlotUtc - recordedTimesUtc[rIdx]).TotalMinutes);
                if (diff <= 120.0)
                {
                    nearPairs.Add((sIdx, rIdx, diff));
                }
            }
        }

        foreach (var pair in nearPairs.OrderBy(p => p.DiffMinutes))
        {
            if (matchedSlots.Add(pair.SlotIdx))
            {
                if (!matchedRecorded.Add(pair.RecIdx))
                {
                    matchedSlots.Remove(pair.SlotIdx);
                }
            }
        }

        // Pass 2: Match remaining single slot/occurrence pairs on same local calendar day in job timezone
        for (int sIdx = 0; sIdx < candidateSlots.Count; sIdx++)
        {
            if (matchedSlots.Contains(sIdx)) continue;
            var (slotUtc, jobTz) = candidateSlots[sIdx];
            var slotLocalDate = TimeZoneInfo.ConvertTimeFromUtc(slotUtc, jobTz).Date;

            for (int rIdx = 0; rIdx < recordedTimesUtc.Count; rIdx++)
            {
                if (matchedRecorded.Contains(rIdx)) continue;
                var recLocalDate = TimeZoneInfo.ConvertTimeFromUtc(recordedTimesUtc[rIdx], jobTz).Date;
                if (recLocalDate == slotLocalDate)
                {
                    matchedSlots.Add(sIdx);
                    matchedRecorded.Add(rIdx);
                    break;
                }
            }
        }

        for (int sIdx = 0; sIdx < candidateSlots.Count; sIdx++)
        {
            if (!matchedSlots.Contains(sIdx))
            {
                items.Add(new UnifiedScheduledItem(
                    JobId: job.JobId,
                    ScheduledTimeUtc: candidateSlots[sIdx].SlotUtc,
                    Outcome: "Missed",
                    Occurrence: null,
                    IsSyntheticMissed: true
                ));
            }
        }

        return items;
    }

    private static string ClassifyOccurrenceBackupPhase(
        ScheduleOccurrence occ,
        Dictionary<string, List<OperationRecord>> opsByOcc,
        Dictionary<string, List<OperationPhaseRecord>> phasesByOp)
    {
        if (occ.Status == OccurrenceStatus.Missed) return "Missed";
        if (occ.Status == OccurrenceStatus.Deferred || occ.Status == OccurrenceStatus.Pending) return "Pending";

        if (!opsByOcc.TryGetValue(occ.OccurrenceId, out var occOps) || occOps.Count == 0)
        {
            return occ.Status switch
            {
                OccurrenceStatus.Success => "Success",
                OccurrenceStatus.Partial => "Partial",
                OccurrenceStatus.Failed => "Failed",
                OccurrenceStatus.Cancelled => "CancelledOrInterrupted",
                _ => "Unknown"
            };
        }

        // Select latest terminal attempt first; if none terminal, check active
        var terminalOp = occOps.FirstOrDefault(o =>
            o.State == OperationState.Success ||
            o.State == OperationState.Partial ||
            o.State == OperationState.Failed ||
            o.State == OperationState.Cancelled ||
            o.State == OperationState.Interrupted);

        if (terminalOp == null)
        {
            return "Pending";
        }

        if (terminalOp.State == OperationState.Cancelled || terminalOp.State == OperationState.Interrupted)
        {
            return "CancelledOrInterrupted";
        }

        if (phasesByOp.TryGetValue(terminalOp.OperationId, out var opPhases))
        {
            var backupPhase = opPhases.FirstOrDefault(p => p.PhaseName == PhaseName.Backup);
            if (backupPhase != null)
            {
                return backupPhase.Result switch
                {
                    PhaseResult.Success => "Success",
                    PhaseResult.Partial => "Partial",
                    PhaseResult.Failed => "Failed",
                    _ => "Unknown"
                };
            }
        }

        return terminalOp.State switch
        {
            OperationState.Success => "Success",
            OperationState.Partial => "Partial",
            OperationState.Failed => "Failed",
            _ => "Unknown"
        };
    }

    public static TimeZoneInfo ResolveTimeZone(string timezoneId)
    {
        if (string.IsNullOrWhiteSpace(timezoneId)) return TimeZoneInfo.Utc;
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(timezoneId);
        }
        catch
        {
            if (timezoneId.Equals("Asia/Jakarta", StringComparison.OrdinalIgnoreCase))
            {
                try { return TimeZoneInfo.FindSystemTimeZoneById("SE Asia Standard Time"); } catch { }
            }
            return TimeZoneInfo.Utc;
        }
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KiB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024):F1} MiB";
        return $"{bytes / (1024.0 * 1024 * 1024):F2} GiB";
    }

    public static string FormatSignedBytes(long deltaBytes)
    {
        var sign = deltaBytes > 0 ? "+" : deltaBytes < 0 ? "-" : "";
        return $"{sign}{FormatBytes(Math.Abs(deltaBytes))}";
    }

    public static string FormatDuration(double seconds)
    {
        if (seconds < 1.0) return $"{seconds:F1}s";
        if (seconds < 60.0) return $"{(int)Math.Round(seconds)}s";
        var mins = (int)(seconds / 60);
        var remSec = (int)Math.Round(seconds % 60);
        return $"{mins}m {remSec}s";
    }

    public static string FormatSnapshotAge(TimeSpan age)
    {
        if (age.TotalMinutes < 1) return "Just now";
        if (age.TotalMinutes < 60) return $"{(int)age.TotalMinutes}m ago";
        if (age.TotalHours < 48) return $"{(int)age.TotalHours}h ago";
        return $"{(int)age.TotalDays}d ago";
    }

    public static string FormatDetailedAge(TimeSpan age)
    {
        if (age < TimeSpan.Zero) return "Clock ahead";
        if (age.TotalMinutes < 1) return "Less than 1 min ago";
        if (age.TotalHours < 1) return $"{(int)age.TotalMinutes} min ago";
        if (age.TotalHours < 48)
        {
            int hours = (int)Math.Floor(age.TotalHours);
            int mins = age.Minutes;
            return mins > 0 ? $"{hours} h {mins} min ago" : $"{hours} h ago";
        }
        int days = (int)Math.Floor(age.TotalDays);
        int remHours = age.Hours;
        return remHours > 0 ? $"{days} d {remHours} h ago" : $"{days} d ago";
    }

    public static string FormatUtcOffsetLabel(TimeZoneInfo tz, DateTime utcTime)
    {
        var utc = DateTime.SpecifyKind(utcTime, DateTimeKind.Utc);
        var offset = tz.GetUtcOffset(utc);
        var sign = offset < TimeSpan.Zero ? "-" : "+";
        var abs = offset.Duration();
        return $"UTC{sign}{abs.Hours:00}:{abs.Minutes:00}";
    }

    public static DateTime? ComputeNextScheduledRunUtc(JobConfig job, JobRevision? rev, DateTime nowUtc)
    {
        if (!job.Enabled || rev == null) return null;
        var kind = rev.Schedule.Kind?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(kind) || string.Equals(kind, "paused", StringComparison.OrdinalIgnoreCase))
            return null;

        if (!TimeSpan.TryParse(rev.Schedule.LocalTime, CultureInfo.InvariantCulture, out var localTime))
            return null;

        var tz = ResolveTimeZone(rev.Schedule.TimezoneId);
        var utcNow = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        var effectiveUtc = rev.EffectiveFromUtc > DateTime.MinValue
            ? DateTime.SpecifyKind(rev.EffectiveFromUtc, DateTimeKind.Utc)
            : DateTime.MinValue;
        var anchorUtc = effectiveUtc > utcNow ? effectiveUtc : utcNow;
        var localAnchor = TimeZoneInfo.ConvertTimeFromUtc(anchorUtc, tz);

        if (string.Equals(kind, "daily", StringComparison.OrdinalIgnoreCase))
        {
            for (int dayOffset = 0; dayOffset <= 7; dayOffset++)
            {
                var candidateUtc = ConvertLocalWallTimeToUtcSafe(localAnchor.Date.AddDays(dayOffset).Add(localTime), tz);
                if (candidateUtc > utcNow && candidateUtc >= effectiveUtc)
                {
                    return candidateUtc;
                }
            }
            return null;
        }

        if (string.Equals(kind, "weekly", StringComparison.OrdinalIgnoreCase))
        {
            var effectiveLocalDay = rev.Schedule.DayOfWeek.HasValue && rev.Schedule.DayOfWeek.Value is >= 0 and <= 6
                ? (DayOfWeek)rev.Schedule.DayOfWeek.Value
                : (effectiveUtc > DateTime.MinValue
                    ? TimeZoneInfo.ConvertTimeFromUtc(effectiveUtc, tz).DayOfWeek
                    : DayOfWeek.Monday);
            for (int dayOffset = 0; dayOffset <= 14; dayOffset++)
            {
                var localDate = localAnchor.Date.AddDays(dayOffset);
                if (localDate.DayOfWeek != effectiveLocalDay) continue;
                var candidateUtc = ConvertLocalWallTimeToUtcSafe(localDate.Add(localTime), tz);
                if (candidateUtc > utcNow && candidateUtc >= effectiveUtc)
                {
                    return candidateUtc;
                }
            }
            return null;
        }

        return null;
    }

    public static DateTime ConvertLocalWallTimeToUtcSafe(DateTime localWallTime, TimeZoneInfo tz)
    {
        var unspec = DateTime.SpecifyKind(localWallTime, DateTimeKind.Unspecified);
        if (tz.IsInvalidTime(unspec))
        {
            // DST spring-forward gap: advance minute-by-minute until valid wall time
            var adjusted = unspec;
            for (int m = 0; m < 180 && tz.IsInvalidTime(adjusted); m++)
            {
                adjusted = adjusted.AddMinutes(1);
            }
            return TimeZoneInfo.ConvertTimeToUtc(adjusted, tz);
        }

        if (tz.IsAmbiguousTime(unspec))
        {
            // DST fall-back overlap: consistently select the earlier instant (larger UTC offset)
            var offsets = tz.GetAmbiguousTimeOffsets(unspec);
            var earliestOffset = offsets.OrderByDescending(o => o).First();
            return DateTime.SpecifyKind(unspec - earliestOffset, DateTimeKind.Utc);
        }

        return TimeZoneInfo.ConvertTimeToUtc(unspec, tz);
    }
}
