using System.Text.Json.Serialization;
using ResticDesktop.Core.Enums;

namespace ResticDesktop.Core.Models;

public record InstallationInfo(
    string InstallationId,
    string OwnerSid,
    string Environment, // "LAB" or "PRODUCTION"
    int ProtocolVersion,
    DateTime CreatedAtUtc
);

public record RepositoryConfig(
    string RepositoryId,
    string Name,
    BackendKind BackendKind,
    string EndpointSecureUri,
    string? CredentialRef,
    string CapabilitiesJson,
    long? ObservedSizeBytes,
    DateTime? ObservedAtUtc
);

public record SourceRoot(
    string Id,
    string Kind, // "local" or "smb"
    string Path,
    string Alias,
    string? CredentialRef
);

public record ScheduleConfig(
    string Kind, // "daily", "weekly", "paused"
    string LocalTime, // e.g. "20:30:00"
    string TimezoneId,
    string CatchUpMode, // "once"
    int? DayOfWeek = null, // 0=Sunday..6=Saturday for weekly schedules
    bool UseVss = false, // Windows VSS (--use-fs-snapshot) for local sources
    int? LimitUploadKbps = null, // Optional --limit-upload KiB/s
    string? CompressionMode = null // Optional --compression: "auto", "max", "off"
);

public record WebhookNotificationConfig(
    bool Enabled,
    string Url,
    bool NotifyOnFailure = true,
    bool NotifyOnSuccess = false
);

public record RetentionPolicy(
    bool Enabled,
    string Kind, // "keep_within"
    string Duration, // "30d"
    string Ownership // "this_job"
);

public record MirrorConfig(
    bool Enabled,
    bool Required,
    string? RootPath,
    string Mode // "generation_staging"
);

public record JobConfig(
    string JobId,
    string DisplayName,
    string RepositoryId,
    bool Enabled,
    int TimeoutSeconds,
    string CurrentScopeRevisionId
);

public record JobRevision(
    string ScopeRevisionId,
    string JobId,
    List<SourceRoot> SourceRoots,
    List<string> Excludes,
    ScheduleConfig Schedule,
    RetentionPolicy Retention,
    MirrorConfig Mirror,
    bool AllowEmpty,
    DateTime EffectiveFromUtc
);

public record ScheduleOccurrence(
    string OccurrenceId,
    string JobId,
    DateTime ScheduledTimeUtc,
    OccurrenceType OccurrenceType,
    OccurrenceStatus Status,
    string? TerminalAttemptId,
    DateTime? ResolvedAtUtc
);

public record OperationRecord(
    string OperationId,
    string? BatchId,
    string JobId,
    string? OccurrenceId,
    int AttemptNumber,
    OperationType OperationType,
    OperationState State,
    DateTime StartedAtUtc,
    DateTime? EndedAtUtc,
    int? ExitCode,
    string? ErrorSummary
);

public record OperationPhaseRecord(
    string PhaseId,
    string OperationId,
    PhaseName PhaseName,
    PhaseResult Result,
    DateTime StartedAtUtc,
    DateTime? EndedAtUtc,
    string? ErrorDetails
);

public record SnapshotRecord(
    string SnapshotId,
    string RepositoryId,
    string JobId,
    DateTime SnapshotTimeUtc,
    List<string> Paths,
    List<string> Tags,
    string SummaryJson,
    bool IsManaged,
    long LogicalBytes,
    long PackedAddedBytes,
    string? OperationId = null,
    string? ScopeRevisionId = null,
    string? CompletenessStatus = null,
    DateTime? CapturedAtUtc = null,
    bool IsRemoved = false
);

public record RestorePlan(
    string PlanId,
    string SnapshotId,
    List<string> SelectedPaths,
    string TargetDirectory,
    long EstimatedBytes,
    string Status, // "PREVIEW", "EXECUTING", "SUCCESS", "FAILED"
    string? VerificationResult
);

public record MirrorGeneration(
    string GenerationId,
    string JobId,
    string SnapshotId,
    string GenerationPath,
    bool IsCommitted,
    DateTime? CommittedAtUtc
);

public record CleanupPlan(
    string PlanId,
    string RepositoryId,
    string JobId,
    List<string> TargetSnapshotIds,
    string Status, // "PROPOSED", "HELD_FOR_REVIEW", "COMMITTED", "REJECTED"
    string Reason,
    DateTime CreatedAtUtc,
    DateTime? ApprovedAtUtc
);

public record AnalyticsObservation(
    string ObservationId,
    string RepositoryId,
    string QuantityType, // "REPOSITORY_FILE_LENGTH_BYTES", "BACKEND_OBJECT_BYTES"
    long ValueBytes,
    string Method,
    DateTime ObservedAtUtc
);

public record EvidenceManifest(
    string ManifestId,
    string OperationId,
    string FilePath,
    string Sha256Hash,
    DateTime CreatedAtUtc
);
