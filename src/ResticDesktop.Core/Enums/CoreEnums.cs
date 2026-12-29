namespace ResticDesktop.Core.Enums;

public enum BackendKind
{
    Local,
    Smb,
    Sftp,
    Rest,
    S3,
    B2,
    Azure,
    Gcs,
    Swift,
    Rclone
}

public enum OperationType
{
    Backup,
    Restore,
    Forget,
    Prune,
    Check,
    TestConnection
}

public enum OperationState
{
    Queued,
    Preflight,
    Running,
    Finalizing,
    Success,
    Partial,
    Failed,
    Cancelled,
    Interrupted
}

public enum PhaseName
{
    Preflight,
    Backup,
    Mirror,
    Retention,
    Check,
    Restore
}

public enum PhaseResult
{
    NotRun,
    Running,
    Success,
    Partial,
    Failed,
    SkippedPolicy,
    NotRequired,
    Blocked,
    Cancelled
}

public enum OccurrenceType
{
    Scheduled,
    Manual,
    Catchup
}

public enum OccurrenceStatus
{
    Pending,
    Success,
    Partial,
    Failed,
    Missed,
    Deferred,
    Cancelled
}

public enum HealthStatus
{
    Ok,
    Warning,
    Error,
    Unknown
}
