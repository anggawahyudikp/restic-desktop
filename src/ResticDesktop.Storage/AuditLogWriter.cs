using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ResticDesktop.Core.Models;
using ResticDesktop.Core.Security;

namespace ResticDesktop.Storage;

public class AuditLogWriter
{
    private readonly string _logsRoot;
    private readonly ISecretRedactor _redactor;

    public AuditLogWriter(string logsRoot, ISecretRedactor? redactor = null)
    {
        _logsRoot = logsRoot;
        _redactor = redactor ?? new SecretRedactor();
        if (!Directory.Exists(_logsRoot))
        {
            Directory.CreateDirectory(_logsRoot);
        }
    }

    public string GetOperationLogDirectory(DateTime operationTime, string operationId)
    {
        var dir = Path.Combine(_logsRoot, operationTime.ToString("yyyy-MM"), operationId);
        if (!Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }
        return dir;
    }

    // Legacy snapshots have no operation_id. Read only the local, hash-checked
    // summary. Never infer associations from timestamps or create missing logs.
    public string? ReadLegacySnapshotId(OperationRecord op, OperationPhaseRecord phase)
    {
        if (op.OperationId.Length == 0 || op.OperationId.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_' && c != '-'))
            return null;
        try
        {
            var month = Path.Combine(_logsRoot, op.StartedAtUtc.ToString("yyyy-MM"));
            var dir = Path.Combine(month, op.OperationId);
            var summary = Path.Combine(dir, "summary.json");
            var manifest = Path.Combine(dir, "manifest.sha256");
            foreach (var path in new[] { _logsRoot, month, dir, summary, manifest })
                if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return null;
            if (new FileInfo(summary).Length > 262144 || new FileInfo(manifest).Length > 65536) return null;
            var bytes = File.ReadAllBytes(summary);
            var line = Convert.ToHexString(SHA256.HashData(bytes)) + " *summary.json";
            if (!File.ReadLines(manifest).Contains(line, StringComparer.OrdinalIgnoreCase)) return null;
            using var json = JsonDocument.Parse(Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'));
            var row = json.RootElement;
            if (row.GetProperty("operation_id").GetString() != op.OperationId ||
                row.GetProperty("job_id").GetString() != op.JobId ||
                row.GetProperty("operation_type").GetString() != "Backup" ||
                row.GetProperty("terminal_state").GetString() != op.State.ToString()) return null;
            var backups = row.GetProperty("phases").EnumerateArray()
                .Where(p => p.GetProperty("phase_name").GetString() == "Backup").ToList();
            if (backups.Count != 1 || backups[0].GetProperty("result").GetString() != phase.Result.ToString())
                return null;
            var id = row.GetProperty("snapshot_id").GetString();
            return id is { Length: 64 } && id.All(char.IsAsciiHexDigit) ? id : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                   or InvalidOperationException or KeyNotFoundException or ArgumentException)
        {
            return null;
        }
    }

    public void WritePreflightFailureLog(
        string opDir,
        OperationRecord op,
        string preflightError)
    {
        var sanitizedError = _redactor.Redact(preflightError);

        // 1. Raw Log
        var rawLogPath = Path.Combine(opDir, "engine_raw.log");
        File.WriteAllText(rawLogPath, $"[PREFLIGHT CHECK FAILED]: {sanitizedError}", Encoding.UTF8);

        // 2. Summary JSON
        var summaryObj = new
        {
            operation_id = op.OperationId,
            job_id = op.JobId,
            operation_type = op.OperationType.ToString(),
            terminal_state = op.State.ToString(),
            exit_code = op.ExitCode,
            snapshot_id = (string?)null,
            started_at_utc = op.StartedAtUtc,
            ended_at_utc = op.EndedAtUtc,
            error_summary = sanitizedError,
            phases = new[]
            {
                new
                {
                    phase_name = "PREFLIGHT",
                    result = "FAILED",
                    started_at_utc = op.StartedAtUtc,
                    ended_at_utc = op.EndedAtUtc,
                    error_details = sanitizedError
                }
            }
        };

        var summaryJsonPath = Path.Combine(opDir, "summary.json");
        File.WriteAllText(summaryJsonPath, JsonSerializer.Serialize(summaryObj, new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8);

        // 3. Summary TXT
        var sb = new StringBuilder();
        sb.AppendLine("================================================================================");
        sb.AppendLine($"RESTIC DESKTOP OPERATION REPORT - {op.JobId.ToUpperInvariant()} (PREFLIGHT FAILURE)");
        sb.AppendLine($"STATUS: {op.State}");
        sb.AppendLine("================================================================================");
        sb.AppendLine($"Operation ID : {op.OperationId}");
        sb.AppendLine($"Job ID        : {op.JobId}");
        sb.AppendLine($"Type          : {op.OperationType}");
        sb.AppendLine($"Started (UTC) : {op.StartedAtUtc:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"Ended (UTC)   : {op.EndedAtUtc:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"Exit Code     : {op.ExitCode}");
        sb.AppendLine("--------------------------------------------------------------------------------");
        sb.AppendLine($"ERROR SUMMARY : {sanitizedError}");
        sb.AppendLine("================================================================================");

        var summaryTxtPath = Path.Combine(opDir, "summary.txt");
        File.WriteAllText(summaryTxtPath, sb.ToString(), Encoding.UTF8);

        GenerateManifest(opDir);
    }

    public void WriteSummaryFiles(
        string opDir,
        OperationRecord op,
        List<OperationPhaseRecord> phases,
        string engineRawOutput,
        string? snapshotId,
        string? engineStderr = null)
    {
        // 1. Raw Output (sanitized with secret redactor)
        var rawLogPath = Path.Combine(opDir, "engine_raw.log");
        if (!File.Exists(rawLogPath) || new FileInfo(rawLogPath).Length == 0)
        {
            var sanitizedStdout = _redactor.Redact(engineRawOutput ?? string.Empty);
            File.WriteAllText(rawLogPath, sanitizedStdout, Encoding.UTF8);
        }

        if (!string.IsNullOrEmpty(engineStderr))
        {
            var stderrLogPath = Path.Combine(opDir, "engine_stderr.log");
            if (!File.Exists(stderrLogPath) || new FileInfo(stderrLogPath).Length == 0)
            {
                File.WriteAllText(stderrLogPath, _redactor.Redact(engineStderr), Encoding.UTF8);
            }
        }

        // 2. Summary JSON
        var summaryObj = new
        {
            operation_id = op.OperationId,
            job_id = op.JobId,
            operation_type = op.OperationType.ToString(),
            terminal_state = op.State.ToString(),
            exit_code = op.ExitCode,
            snapshot_id = snapshotId,
            started_at_utc = op.StartedAtUtc,
            ended_at_utc = op.EndedAtUtc,
            error_summary = op.ErrorSummary != null ? _redactor.Redact(op.ErrorSummary) : null,
            phases = phases.Select(p => new
            {
                phase_name = p.PhaseName.ToString(),
                result = p.Result.ToString(),
                started_at_utc = p.StartedAtUtc,
                ended_at_utc = p.EndedAtUtc,
                error_details = p.ErrorDetails != null ? _redactor.Redact(p.ErrorDetails) : null
            })
        };

        var summaryJsonPath = Path.Combine(opDir, "summary.json");
        File.WriteAllText(summaryJsonPath, JsonSerializer.Serialize(summaryObj, new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8);

        // 3. Summary TXT for human reading in Notepad (per PRD §16, AC-028)
        var sb = new StringBuilder();
        sb.AppendLine("================================================================================");
        sb.AppendLine($"RESTIC DESKTOP OPERATION REPORT - {op.JobId.ToUpperInvariant()}");
        sb.AppendLine($"STATUS: {op.State}");
        sb.AppendLine("================================================================================");
        sb.AppendLine($"Operation ID : {op.OperationId}");
        sb.AppendLine($"Job ID        : {op.JobId}");
        sb.AppendLine($"Type          : {op.OperationType}");
        sb.AppendLine($"Started (UTC) : {op.StartedAtUtc:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"Ended (UTC)   : {op.EndedAtUtc:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"Exit Code     : {op.ExitCode}");
        sb.AppendLine($"Snapshot ID   : {snapshotId ?? "N/A"}");
        sb.AppendLine("--------------------------------------------------------------------------------");
        sb.AppendLine("PHASES:");
        foreach (var p in phases)
        {
            var err = p.ErrorDetails != null ? _redactor.Redact(p.ErrorDetails) : "None";
            sb.AppendLine($"  - {p.PhaseName,-12} : {p.Result,-10} (Err: {err})");
        }
        sb.AppendLine("--------------------------------------------------------------------------------");
        if (!string.IsNullOrEmpty(op.ErrorSummary))
        {
            sb.AppendLine($"ERROR SUMMARY : {_redactor.Redact(op.ErrorSummary)}");
        }
        sb.AppendLine("================================================================================");

        var summaryTxtPath = Path.Combine(opDir, "summary.txt");
        File.WriteAllText(summaryTxtPath, sb.ToString(), Encoding.UTF8);

        // 4. Manifest SHA256 of all generated files (AC-028)
        GenerateManifest(opDir);
    }

    public void GenerateManifest(string opDir)
    {
        var manifestPath1 = Path.Combine(opDir, "manifest.sha256");
        var manifestPath2 = Path.Combine(opDir, "manifest_sha256.txt");
        var logFiles = Directory.GetFiles(opDir, "*.*", SearchOption.TopDirectoryOnly)
            .Where(f => !f.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase) && !f.EndsWith("manifest_sha256.txt", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f)
            .ToList();

        var sb = new StringBuilder();
        using var sha = SHA256.Create();
        foreach (var file in logFiles)
        {
            using var stream = File.OpenRead(file);
            var hashBytes = sha.ComputeHash(stream);
            var hashStr = Convert.ToHexStringLower(hashBytes);
            var fileName = Path.GetFileName(file);
            sb.AppendLine($"{hashStr} *{fileName}");
        }

        var content = sb.ToString();
        File.WriteAllText(manifestPath1, content, Encoding.UTF8);
        File.WriteAllText(manifestPath2, content, Encoding.UTF8);
    }
}
