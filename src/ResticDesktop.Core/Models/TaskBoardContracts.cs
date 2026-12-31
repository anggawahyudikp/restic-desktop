using ResticDesktop.Core.Enums;

namespace ResticDesktop.Core.Models;

public record TaskBoardMirrorInfo(
    bool Enabled,
    bool Required,
    string? ConfiguredRootPath,
    string? PublishedLatestPath,
    string? CommittedGenerationId,
    string? CommittedSnapshotId,
    DateTime? CommittedSnapshotTimeUtc,
    DateTime? PromotedAtUtc,
    bool PathExists,
    bool IsUnsafeLink,
    string? ValidationMessage
);

public record TaskBoardActiveRunInfo(
    string OperationId,
    OperationType OperationType,
    OperationState State,
    PhaseName? CurrentPhase,
    DateTime StartedAtUtc,
    DateTime? BackupCompletedAtUtc,
    string? SavedSnapshotId,
    double? PercentDone = null,
    long? BytesDone = null,
    long? TotalBytes = null,
    long? FilesDone = null,
    long? TotalFiles = null,
    int? SecondsRemaining = null
);

public record TaskBoardSnapshotSummary(
    string SnapshotId,
    string RepositoryId,
    string JobId,
    DateTime RecordedAtUtc,
    DateTime? CapturedAtUtc,
    string TimeProvenance, // "engine_capture" or "worker_recorded"
    string CompletenessStatus, // "complete", "partial", "failed", "unknown"
    string? OperationId,
    string? ScopeRevisionId,
    bool IsManaged,
    bool IsRemoved,
    long LogicalBytes,
    long PackedAddedBytes,
    List<string> Paths
);

public record TaskBoardItemDto(
    JobConfig Job,
    JobRevision? Revision,
    RepositoryConfig? Repository,
    DateTime? NextScheduledRunUtc,
    TaskBoardActiveRunInfo? ActiveRun,
    TaskBoardSnapshotSummary? LastCompleteSnapshot,
    TaskBoardSnapshotSummary? LatestPartialSnapshot,
    OperationRecord? LatestBackupAttempt,
    List<OperationPhaseRecord> LatestBackupAttemptPhases,
    bool ScopeChangedSinceLastComplete,
    TaskBoardMirrorInfo Mirror,
    CleanupPlan? PendingOrHeldCleanupPlan,
    int MissedCountLast30Days,
    DateTime? LatestMissedScheduledUtc
);

public record TaskBoardResponseDto(
    DateTime GeneratedAtUtc,
    List<TaskBoardItemDto> Tasks,
    bool OwnerEnrolled,
    int TotalRepositories
);

public record TaskHistoryAttemptDto(
    string OperationId,
    int AttemptNumber,
    OperationType OperationType,
    OperationState State,
    DateTime StartedAtUtc,
    DateTime? EndedAtUtc,
    int? ExitCode,
    string? ErrorSummary,
    string? SnapshotId,
    string? SnapshotCompleteness,
    List<OperationPhaseRecord> Phases
);

public record TaskHistoryEntryDto(
    string EntryId,
    string? OccurrenceId,
    string JobId,
    string JobName,
    string RepositoryId,
    string RepositoryName,
    string TimezoneId,
    DateTime? ScheduledTimeUtc,
    DateTime? StartedTimeUtc,
    DateTime? EndedTimeUtc,
    string TriggerKind, // "Scheduled", "Catch-up", "Manual", "Restore", "Verification", "Maintenance"
    string ResultKind,  // "Success", "Partial", "Failed", "Missed", "Cancelled", "Interrupted", "Pending", "Deferred", "Running", "MirrorFailed", "RetentionBlocked", "Unknown"
    string ResultLabel,
    string Explanation,
    double? DurationSeconds,
    int? ExitCode,
    string? SnapshotId,
    string? SnapshotCompleteness,
    bool HasPendingCleanup,
    List<TaskHistoryAttemptDto> Attempts
);

public record TaskHistoryPageDto(
    DateTime GeneratedAtUtc,
    int Page,
    int PageSize,
    int TotalCount,
    bool HasMore,
    List<TaskHistoryEntryDto> Items
);
