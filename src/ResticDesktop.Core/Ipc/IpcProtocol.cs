namespace ResticDesktop.Core.Ipc;

public record IpcRequestEnvelope(
    int ProtocolVersion,
    string RequestId,
    string ClientInstanceId,
    string IdempotencyKey,
    string Command,
    string PayloadJson
);

public record IpcResponseEnvelope(
    string RequestId,
    bool Accepted,
    string? OperationId,
    string? ErrorCode,
    string Message,
    string? DetailsJson
);

public static class IpcCommands
{
    public const int CurrentProtocolVersion = 1;

    public const string Ping = "Ping";
    public const string EnrollOwner = "EnrollOwner";
    public const string ListRepositories = "ListRepositories";
    public const string GetOverview = "GetOverview";
    public const string GetAnalytics = "GetAnalytics";
    public const string ListJobs = "ListJobs";
    public const string ListJobRevisions = "ListJobRevisions";
    public const string ListOperations = "ListOperations";
    public const string SaveJob = "SaveJob";
    public const string SaveRepository = "SaveRepository";
    public const string QueueBackup = "QueueBackup";
    public const string CancelOperation = "CancelOperation";
    public const string ListSnapshots = "ListSnapshots";
    public const string ListSnapshotEntries = "ListSnapshotEntries";
    public const string CreateRestorePlan = "CreateRestorePlan";
    public const string ExecuteRestore = "ExecuteRestore";
    public const string PreviewCleanup = "PreviewCleanup";
    public const string CommitCleanup = "CommitCleanup";
    public const string CheckRepository = "CheckRepository";
    public const string UnlockRepository = "UnlockRepository";
    public const string SyncSnapshots = "SyncSnapshots";
    public const string TestConnection = "TestConnection";
    public const string TestSourceAccess = "TestSourceAccess";
    public const string GetWebhookSettings = "GetWebhookSettings";
    public const string SaveWebhookSettings = "SaveWebhookSettings";
    public const string TestWebhook = "TestWebhook";
    public const string ExportReport = "ExportReport";
    public const string ExportDiagnostics = "ExportDiagnostics";
    public const string DeleteJob = "DeleteJob";
    public const string DeleteRepository = "DeleteRepository";
    public const string ExportRecoveryKit = "ExportRecoveryKit";
    public const string ImportRecoveryKit = "ImportRecoveryKit";
    public const string GetTaskBoard = "GetTaskBoard";
    public const string ListTaskHistory = "ListTaskHistory";
}
