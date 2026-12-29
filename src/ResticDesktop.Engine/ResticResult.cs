using ResticDesktop.Core.Enums;

namespace ResticDesktop.Engine;

public record ResticExecutionResult(
    int ExitCode,
    OperationState TerminalState,
    string? SnapshotId,
    long FilesNew,
    long FilesChanged,
    long FilesUnmodified,
    long TotalFilesProcessed,
    long TotalBytesProcessed,
    long DataAddedPacked,
    string SummaryRaw,
    string RawOutput,
    string? ErrorMessage,
    string? RawStderr = null
);

public record ResticSnapshotItem(
    string Id,
    string ShortId,
    DateTime Time,
    List<string> Paths,
    List<string> Tags,
    string Hostname,
    string Username
);
