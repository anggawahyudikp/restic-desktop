using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ResticDesktop.Core.Enums;
using ResticDesktop.Core.Security;

namespace ResticDesktop.Engine;

public record ResticSnapshotNode(
    string Name,
    string Type,
    string Path,
    long? SizeBytes,
    DateTime? ModifiedAt
);

public interface IResticEngineAdapter
{
    string EnginePath { get; }
    string ExpectedSha256 { get; }
    bool VerifyEngineBinary(out string versionString, out string error);
    Task<ResticExecutionResult> InitRepositoryAsync(string repositoryUri, string password, Dictionary<string, string>? envVars = null, CancellationToken ct = default);
    Task<ResticExecutionResult> BackupAsync(string repositoryUri, string password, IEnumerable<string> sourcePaths, IEnumerable<string> tags, IEnumerable<string>? excludes = null, Dictionary<string, string>? envVars = null, Action<string>? onProgressJson = null, string? diskLogPath = null, string? diskStderrPath = null, CancellationToken ct = default);
    Task<ResticExecutionResult> BackupWithOptionsAsync(string repositoryUri, string password, IEnumerable<string> sourcePaths, IEnumerable<string> tags, IEnumerable<string>? excludes = null, Dictionary<string, string>? envVars = null, Action<string>? onProgressJson = null, string? diskLogPath = null, string? diskStderrPath = null, bool useVss = false, int? limitUploadKbps = null, string? compressionMode = null, CancellationToken ct = default)
        => BackupAsync(repositoryUri, password, sourcePaths, tags, excludes, envVars, onProgressJson, diskLogPath, diskStderrPath, ct);
    Task<List<ResticSnapshotItem>> ListSnapshotsAsync(string repositoryUri, string password, IEnumerable<string>? tags = null, Dictionary<string, string>? envVars = null, CancellationToken ct = default);
    Task<List<ResticSnapshotNode>> ListSnapshotFilesAsync(string repositoryUri, string password, string snapshotId, Dictionary<string, string>? envVars = null, CancellationToken ct = default);
    Task<ResticExecutionResult> RestoreSnapshotAsync(string repositoryUri, string password, string snapshotId, string targetDir, IEnumerable<string>? includePaths = null, Dictionary<string, string>? envVars = null, CancellationToken ct = default);
    Task<ResticExecutionResult> ForgetAndPruneAsync(string repositoryUri, string password, IEnumerable<string> snapshotIdsToForget, bool executePrune, Dictionary<string, string>? envVars = null, CancellationToken ct = default);
    Task<ResticExecutionResult> CheckRepositoryAsync(string repositoryUri, string password, bool readDataSubset = false, Dictionary<string, string>? envVars = null, CancellationToken ct = default);
    Task<ResticExecutionResult> UnlockRepositoryAsync(string repositoryUri, string password, Dictionary<string, string>? envVars = null, CancellationToken ct = default)
        => Task.FromResult(new ResticExecutionResult(-1, OperationState.Failed, null, 0, 0, 0, 0, 0, 0, string.Empty, string.Empty, "Unlock not implemented."));
}

public class ResticEngineAdapter : IResticEngineAdapter
{
    private readonly string _enginePath;
    private readonly string _expectedSha256;
    private readonly ISecretRedactor _redactor;

    public string EnginePath => _enginePath;
    public string ExpectedSha256 => _expectedSha256;

    public const string DefaultPinnedSha256 = "B0DD1FD21EEA5D8FE1325F55F7118213C21F36DE8A261E04C0624A5AB9FD7830";

    public static string? ResolveBundledEnginePath(string? startingDir = null)
    {
        var baseDir = startingDir ?? AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, "..", "engine", "restic.exe"),
            Path.Combine(baseDir, "engine", "restic.exe"),
            Path.Combine(baseDir, "restic.exe"),
            Path.Combine(baseDir, "tools", "engine", "restic.exe")
        };

        foreach (var c in candidates)
        {
            var full = Path.GetFullPath(c);
            if (File.Exists(full)) return full;
        }

        // Walk up parent directories (max 6 levels) for repo development/test builds
        var dir = new DirectoryInfo(baseDir);
        for (int i = 0; i < 6 && dir != null; i++)
        {
            var probe = Path.Combine(dir.FullName, "tools", "engine", "restic.exe");
            if (File.Exists(probe)) return probe;
            dir = dir.Parent;
        }

        return null;
    }

    public ResticEngineAdapter(string enginePath, string expectedSha256, ISecretRedactor? redactor = null)
    {
        _enginePath = enginePath ?? throw new ArgumentNullException(nameof(enginePath));
        _expectedSha256 = expectedSha256 ?? string.Empty;
        _redactor = redactor ?? new SecretRedactor();
    }

    public bool VerifyEngineBinary(out string versionString, out string error)
    {
        versionString = string.Empty;
        error = string.Empty;

        if (!File.Exists(_enginePath))
        {
            error = $"Restic engine binary not found at path: {_enginePath}";
            return false;
        }

        if (!string.IsNullOrWhiteSpace(_expectedSha256))
        {
            using var sha = SHA256.Create();
            using var stream = File.OpenRead(_enginePath);
            var hashBytes = sha.ComputeHash(stream);
            var actualHash = Convert.ToHexString(hashBytes);

            if (!actualHash.Equals(_expectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                error = $"Restic engine SHA256 mismatch! Expected: {_expectedSha256}, Actual: {actualHash}";
                return false;
            }
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = _enginePath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("version");

            using var proc = Process.Start(psi);
            if (proc == null)
            {
                error = "Failed to launch restic version verification process.";
                return false;
            }

            var output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(5000);
            versionString = output.Trim();
            return proc.ExitCode == 0;
        }
        catch (Exception ex)
        {
            error = $"Failed to verify restic version: {ex.Message}";
            return false;
        }
    }

    public async Task<ResticExecutionResult> InitRepositoryAsync(
        string repositoryUri,
        string password,
        Dictionary<string, string>? envVars = null,
        CancellationToken ct = default)
    {
        var args = new List<string> { "init", "--json" };
        return await ExecuteResticAsync(repositoryUri, password, args, envVars, null, ct);
    }

    public static List<string> BuildBackupCommandArgs(
        IEnumerable<string> sourcePaths,
        IEnumerable<string> tags,
        IEnumerable<string>? excludes = null,
        bool useVss = false,
        int? limitUploadKbps = null,
        string? compressionMode = null)
    {
        var args = new List<string> { "backup", "--json" };
        var sources = sourcePaths.Where(s => !string.IsNullOrWhiteSpace(s)).ToList();

        // VSS only applies when at least one local Windows drive is backed up (not pure UNC/SMB shares)
        bool hasLocalSource = sources.Any(s => !SmbNetworkHelper.IsUncPath(s));
        if (useVss && hasLocalSource && OperatingSystem.IsWindows())
        {
            args.Add("--use-fs-snapshot");
        }

        if (limitUploadKbps.HasValue && limitUploadKbps.Value > 0)
        {
            args.Add("--limit-upload");
            args.Add(limitUploadKbps.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (!string.IsNullOrWhiteSpace(compressionMode))
        {
            var mode = compressionMode.Trim().ToLowerInvariant();
            if (mode is "auto" or "max" or "off")
            {
                args.Add("--compression");
                args.Add(mode);
            }
        }

        foreach (var tag in tags)
        {
            args.Add("--tag");
            args.Add(tag);
        }

        if (excludes != null)
        {
            foreach (var exc in excludes)
            {
                args.Add("--exclude");
                args.Add(exc);
            }
        }

        foreach (var src in sources)
        {
            args.Add(src);
        }

        return args;
    }

    public Task<ResticExecutionResult> BackupAsync(
        string repositoryUri,
        string password,
        IEnumerable<string> sourcePaths,
        IEnumerable<string> tags,
        IEnumerable<string>? excludes = null,
        Dictionary<string, string>? envVars = null,
        Action<string>? onProgressJson = null,
        string? diskLogPath = null,
        string? diskStderrPath = null,
        CancellationToken ct = default)
        => BackupWithOptionsAsync(repositoryUri, password, sourcePaths, tags, excludes, envVars, onProgressJson, diskLogPath, diskStderrPath, false, null, null, ct);

    public async Task<ResticExecutionResult> BackupWithOptionsAsync(
        string repositoryUri,
        string password,
        IEnumerable<string> sourcePaths,
        IEnumerable<string> tags,
        IEnumerable<string>? excludes = null,
        Dictionary<string, string>? envVars = null,
        Action<string>? onProgressJson = null,
        string? diskLogPath = null,
        string? diskStderrPath = null,
        bool useVss = false,
        int? limitUploadKbps = null,
        string? compressionMode = null,
        CancellationToken ct = default)
    {
        var args = BuildBackupCommandArgs(sourcePaths, tags, excludes, useVss, limitUploadKbps, compressionMode);
        return await ExecuteResticAsync(repositoryUri, password, args, envVars, onProgressJson, ct, diskLogPath, diskStderrPath);
    }

    public async Task<List<ResticSnapshotItem>> ListSnapshotsAsync(
        string repositoryUri,
        string password,
        IEnumerable<string>? tags = null,
        Dictionary<string, string>? envVars = null,
        CancellationToken ct = default)
    {
        var args = new List<string> { "snapshots", "--json" };
        if (tags != null)
        {
            foreach (var tag in tags)
            {
                args.Add("--tag");
                args.Add(tag);
            }
        }

        var res = await ExecuteResticAsync(repositoryUri, password, args, envVars, null, ct);
        if (res.TerminalState != OperationState.Success)
        {
            throw new InvalidOperationException($"Failed to read snapshot list: {res.ErrorMessage}");
        }

        var list = new List<ResticSnapshotItem>();
        if (string.IsNullOrWhiteSpace(res.RawOutput))
            return list;

        try
        {
            using var doc = JsonDocument.Parse(res.RawOutput);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    var id = el.GetProperty("id").GetString() ?? string.Empty;
                    var shortId = el.TryGetProperty("short_id", out var sId) ? sId.GetString() ?? string.Empty : string.Empty;
                    var time = el.GetProperty("time").GetDateTime();
                    var host = el.TryGetProperty("hostname", out var h) ? h.GetString() ?? string.Empty : string.Empty;
                    var user = el.TryGetProperty("username", out var u) ? u.GetString() ?? string.Empty : string.Empty;

                    var paths = new List<string>();
                    if (el.TryGetProperty("paths", out var pArray) && pArray.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var p in pArray.EnumerateArray())
                            paths.Add(p.GetString() ?? string.Empty);
                    }

                    var tList = new List<string>();
                    if (el.TryGetProperty("tags", out var tArray) && tArray.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var t in tArray.EnumerateArray())
                            tList.Add(t.GetString() ?? string.Empty);
                    }

                    list.Add(new ResticSnapshotItem(id, shortId, time, paths, tList, host, user));
                }
            }
        }
        catch (Exception ex)
        {
            throw new FormatException($"Invalid snapshot JSON output format: {ex.Message}", ex);
        }

        return list;
    }

    public async Task<List<ResticSnapshotNode>> ListSnapshotFilesAsync(
        string repositoryUri,
        string password,
        string snapshotId,
        Dictionary<string, string>? envVars = null,
        CancellationToken ct = default)
    {
        var args = new List<string> { "ls", snapshotId, "--json", "--recursive" };
        var res = await ExecuteResticAsync(repositoryUri, password, args, envVars, null, ct);
        if (res.TerminalState != OperationState.Success)
        {
            throw new InvalidOperationException($"Failed to list snapshot entries: {res.ErrorMessage}");
        }

        var nodes = new List<ResticSnapshotNode>();
        if (string.IsNullOrWhiteSpace(res.RawOutput)) return nodes;

        using var reader = new StringReader(res.RawOutput);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            if (string.IsNullOrWhiteSpace(line) || !line.TrimStart().StartsWith("{")) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (!root.TryGetProperty("struct_type", out var st) || st.GetString() != "node") continue;

                var name = root.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? string.Empty : string.Empty;
                var type = root.TryGetProperty("type", out var tEl) ? tEl.GetString() ?? "file" : "file";
                var path = root.TryGetProperty("path", out var pEl) ? pEl.GetString() ?? string.Empty : string.Empty;
                long? size = root.TryGetProperty("size", out var sEl) && sEl.ValueKind == JsonValueKind.Number ? sEl.GetInt64() : null;
                DateTime? mtime = root.TryGetProperty("mtime", out var mEl) && DateTime.TryParse(mEl.GetString(), out var dt) ? dt : null;

                if (!string.IsNullOrEmpty(path))
                {
                    nodes.Add(new ResticSnapshotNode(name, type, path, size, mtime));
                    if (nodes.Count >= 5000) break; // Bounded UI browse safety
                }
            }
            catch
            {
                // Skip malformed NDJSON lines safely
            }
        }

        return nodes;
    }

    public async Task<ResticExecutionResult> RestoreSnapshotAsync(
        string repositoryUri,
        string password,
        string snapshotId,
        string targetDir,
        IEnumerable<string>? includePaths = null,
        Dictionary<string, string>? envVars = null,
        CancellationToken ct = default)
    {
        var args = new List<string> { "restore", snapshotId, "--target", targetDir };

        if (includePaths != null)
        {
            foreach (var inc in includePaths)
            {
                args.Add("--include");
                args.Add(inc);
            }
        }

        return await ExecuteResticAsync(repositoryUri, password, args, envVars, null, ct);
    }

    public async Task<ResticExecutionResult> ForgetAndPruneAsync(
        string repositoryUri,
        string password,
        IEnumerable<string> snapshotIdsToForget,
        bool executePrune,
        Dictionary<string, string>? envVars = null,
        CancellationToken ct = default)
    {
        var args = new List<string> { "forget" };
        if (executePrune)
        {
            args.Add("--prune");
        }

        foreach (var id in snapshotIdsToForget)
        {
            args.Add(id);
        }

        return await ExecuteResticAsync(repositoryUri, password, args, envVars, null, ct);
    }

    public async Task<ResticExecutionResult> CheckRepositoryAsync(
        string repositoryUri,
        string password,
        bool readDataSubset = false,
        Dictionary<string, string>? envVars = null,
        CancellationToken ct = default)
    {
        var args = new List<string> { "check" };
        if (readDataSubset)
        {
            args.Add("--read-data-subset=1/10");
        }

        return await ExecuteResticAsync(repositoryUri, password, args, envVars, null, ct);
    }

    public async Task<ResticExecutionResult> UnlockRepositoryAsync(
        string repositoryUri,
        string password,
        Dictionary<string, string>? envVars = null,
        CancellationToken ct = default)
    {
        var args = new List<string> { "unlock" };
        return await ExecuteResticAsync(repositoryUri, password, args, envVars, null, ct);
    }

    public static (OperationState State, string? ErrorMessage) ClassifyExecutionResult(
        int exitCode,
        bool isBackupCmd,
        string? snapshotId,
        string? summaryRaw,
        string? stderr)
    {
        OperationState state;
        string? errorMessage = null;

        if (exitCode == 0)
        {
            // For backup command, Exit 0 MUST have valid summary and snapshotId to be SUCCESS per AC-010!
            if (!string.IsNullOrEmpty(snapshotId) && !string.IsNullOrEmpty(summaryRaw))
            {
                state = OperationState.Success;
            }
            else
            {
                if (isBackupCmd)
                {
                    state = OperationState.Failed;
                    errorMessage = "Restic exited with code 0 but no JSON summary or Snapshot ID was emitted.";
                }
                else
                {
                    state = OperationState.Success;
                }
            }
        }
        else if (exitCode == 3)
        {
            // Exit 3 = PARTIAL per F-BKP-05 / AC-009
            state = OperationState.Partial;
            errorMessage = string.IsNullOrEmpty(stderr) ? "Backup completed with warnings: some files could not be read (Exit 3)." : stderr;
        }
        else
        {
            state = OperationState.Failed;
            errorMessage = string.IsNullOrEmpty(stderr) ? $"Restic exited with error code {exitCode}." : stderr;
        }

        return (state, errorMessage);
    }

    private async Task<ResticExecutionResult> ExecuteResticAsync(
        string repositoryUri,
        string password,
        List<string> commandArgs,
        Dictionary<string, string>? extraEnvVars,
        Action<string>? onProgressLine,
        CancellationToken ct = default,
        string? diskLogPath = null,
        string? diskStderrPath = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = _enginePath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        psi.ArgumentList.Add("--repo");
        psi.ArgumentList.Add(repositoryUri);

        foreach (var arg in commandArgs)
        {
            psi.ArgumentList.Add(arg);
        }

        // Environment variables isolation
        psi.Environment["RESTIC_PASSWORD"] = password;
        if (extraEnvVars != null)
        {
            foreach (var (k, v) in extraEnvVars)
            {
                psi.Environment[k] = v;
            }
        }

        var stdoutSb = new StringBuilder();
        var stderrSb = new StringBuilder();
        const int MaxBufferChars = 5 * 1024 * 1024; // 5 MB bounded memory limit per RD-009
        bool stdoutTruncated = false;
        bool stderrTruncated = false;
        string? snapshotId = null;
        string? summaryRaw = null;
        long filesNew = 0, filesChanged = 0, filesUnmod = 0, totalFiles = 0, totalBytes = 0, dataAdded = 0;

        StreamWriter? diskLogWriter = null;
        StreamWriter? diskStderrWriter = null;
        object diskLogLock = new();
        object diskStderrLock = new();

        try
        {
            if (!string.IsNullOrEmpty(diskLogPath))
            {
                var dir = Path.GetDirectoryName(diskLogPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                diskLogWriter = new StreamWriter(new FileStream(diskLogPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite), Encoding.UTF8)
                {
                    AutoFlush = true
                };
            }

            if (!string.IsNullOrEmpty(diskStderrPath))
            {
                var dir = Path.GetDirectoryName(diskStderrPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                diskStderrWriter = new StreamWriter(new FileStream(diskStderrPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite), Encoding.UTF8)
                {
                    AutoFlush = true
                };
            }

            using var proc = new Process { StartInfo = psi };

            proc.OutputDataReceived += (s, e) =>
            {
                if (e.Data == null) return;
                var sanitizedLine = _redactor.Redact(e.Data);

                if (diskLogWriter != null)
                {
                    lock (diskLogLock)
                    {
                        diskLogWriter.WriteLine(sanitizedLine);
                    }
                }

                if (stdoutSb.Length < MaxBufferChars)
                {
                    stdoutSb.AppendLine(e.Data);
                }
                else if (!stdoutTruncated)
                {
                    stdoutTruncated = true;
                    stdoutSb.AppendLine("[RESTIC DESKTOP NOTICE: Bounded memory limit reached. Output truncated in RAM.]");
                }

                if (onProgressLine != null)
                {
                    onProgressLine(e.Data);
                }

                // Stream parse JSON lines
                try
                {
                    if (e.Data.TrimStart().StartsWith('{'))
                    {
                        using var doc = JsonDocument.Parse(e.Data);
                        var root = doc.RootElement;
                        if (root.TryGetProperty("message_type", out var msgType))
                        {
                            var typeStr = msgType.GetString();
                            if (typeStr == "summary")
                            {
                                summaryRaw = e.Data;
                                if (root.TryGetProperty("snapshot_id", out var snapProp))
                                    snapshotId = snapProp.GetString();
                                if (root.TryGetProperty("files_new", out var fn)) filesNew = fn.GetInt64();
                                if (root.TryGetProperty("files_changed", out var fc)) filesChanged = fc.GetInt64();
                                if (root.TryGetProperty("files_unmodified", out var fu)) filesUnmod = fu.GetInt64();
                                if (root.TryGetProperty("total_files_processed", out var tf)) totalFiles = tf.GetInt64();
                                if (root.TryGetProperty("total_bytes_processed", out var tb)) totalBytes = tb.GetInt64();
                                if (root.TryGetProperty("data_added_packed", out var dap)) dataAdded = dap.GetInt64();
                            }
                        }
                    }
                }
                catch
                {
                    // Resilient against partial / unparseable JSON stream lines
                }
            };

            proc.ErrorDataReceived += (s, e) =>
            {
                if (e.Data == null) return;
                var sanitizedErr = _redactor.Redact(e.Data);

                if (diskStderrWriter != null)
                {
                    lock (diskStderrLock)
                    {
                        diskStderrWriter.WriteLine(sanitizedErr);
                    }
                }

                if (stderrSb.Length < MaxBufferChars)
                {
                    stderrSb.AppendLine(e.Data);
                }
                else if (!stderrTruncated)
                {
                    stderrTruncated = true;
                    stderrSb.AppendLine("[RESTIC DESKTOP NOTICE: Bounded stderr memory limit reached.]");
                }
            };

            if (ct.IsCancellationRequested)
            {
                return new ResticExecutionResult(
                    ExitCode: -1,
                    TerminalState: OperationState.Cancelled,
                    SnapshotId: null,
                    FilesNew: 0,
                    FilesChanged: 0,
                    FilesUnmodified: 0,
                    TotalFilesProcessed: 0,
                    TotalBytesProcessed: 0,
                    DataAddedPacked: 0,
                    SummaryRaw: string.Empty,
                    RawOutput: string.Empty,
                    ErrorMessage: "Operation cancelled before starting (Graceful Cancelled)."
                );
            }

            try
            {
                proc.Start();
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();

                using var reg = ct.Register(() =>
                {
                    try
                    {
                        if (!proc.HasExited)
                        {
                            proc.Kill(entireProcessTree: true);
                        }
                    }
                    catch
                    {
                        // Ignore process already dead errors
                    }
                });

                await proc.WaitForExitAsync(ct);
                proc.WaitForExit(); // Flushes all redirected stdout/stderr event queues per .NET Process contract
            }
            catch (OperationCanceledException)
            {
                return new ResticExecutionResult(
                    ExitCode: -1,
                    TerminalState: OperationState.Cancelled,
                    SnapshotId: snapshotId,
                    FilesNew: filesNew,
                    FilesChanged: filesChanged,
                    FilesUnmodified: filesUnmod,
                    TotalFilesProcessed: totalFiles,
                    TotalBytesProcessed: totalBytes,
                    DataAddedPacked: dataAdded,
                    SummaryRaw: summaryRaw ?? string.Empty,
                    RawOutput: _redactor.Redact(stdoutSb.ToString()),
                    ErrorMessage: "Operation cancelled by user (Graceful Cancelled).",
                    RawStderr: _redactor.Redact(stderrSb.ToString())
                );
            }

            var exitCode = proc.ExitCode;
            var stderr = stderrSb.ToString().Trim();
            var stdout = stdoutSb.ToString().Trim();

            if (ct.IsCancellationRequested)
            {
                return new ResticExecutionResult(
                    ExitCode: -1,
                    TerminalState: OperationState.Cancelled,
                    SnapshotId: snapshotId,
                    FilesNew: filesNew,
                    FilesChanged: filesChanged,
                    FilesUnmodified: filesUnmod,
                    TotalFilesProcessed: totalFiles,
                    TotalBytesProcessed: totalBytes,
                    DataAddedPacked: dataAdded,
                    SummaryRaw: summaryRaw ?? string.Empty,
                    RawOutput: _redactor.Redact(stdout),
                    ErrorMessage: "Operation cancelled by user (Graceful Cancelled).",
                    RawStderr: _redactor.Redact(stderr)
                );
            }

            // Exit Classification per PRD F-BKP-04, F-BKP-05, AC-010
            bool isBackupCmd = commandArgs.Contains("backup");
            var (state, errorMessage) = ClassifyExecutionResult(exitCode, isBackupCmd, snapshotId, summaryRaw, stderr);

            var sanitizedStdout = _redactor.Redact(stdout);
            var sanitizedStderr = _redactor.Redact(stderr);

            return new ResticExecutionResult(
                ExitCode: exitCode,
                TerminalState: state,
                SnapshotId: snapshotId,
                FilesNew: filesNew,
                FilesChanged: filesChanged,
                FilesUnmodified: filesUnmod,
                TotalFilesProcessed: totalFiles,
                TotalBytesProcessed: totalBytes,
                DataAddedPacked: dataAdded,
                SummaryRaw: summaryRaw ?? string.Empty,
                RawOutput: sanitizedStdout,
                ErrorMessage: errorMessage != null ? _redactor.Redact(errorMessage) : null,
                RawStderr: sanitizedStderr
            );
        }
        finally
        {
            diskLogWriter?.Dispose();
            diskStderrWriter?.Dispose();
        }
    }
}
