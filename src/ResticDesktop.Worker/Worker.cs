using System.Collections.Concurrent;
using System.Net.Http;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ResticDesktop.Core.Backends;
using ResticDesktop.Core.Enums;
using ResticDesktop.Core.Ipc;
using ResticDesktop.Core.Models;
using ResticDesktop.Core.Security;
using ResticDesktop.Engine;
using ResticDesktop.Engine.Backends;
using ResticDesktop.Storage;
using ResticDesktop.Worker.Ipc;
using ResticDesktop.Worker.Services;

namespace ResticDesktop.Worker;

public record WorkerPathsOptions(
    string DataDirectory,
    string VaultDirectory,
    string ReportsDirectory,
    string ExportsDirectory
);

public class Worker : BackgroundService
{
    private static readonly HashSet<string> IdempotentMutatingCommands = new(StringComparer.Ordinal)
    {
        IpcCommands.SaveRepository,
        IpcCommands.SaveJob,
        IpcCommands.QueueBackup,
        IpcCommands.ExecuteRestore,
        IpcCommands.CommitCleanup,
        IpcCommands.CheckRepository,
        IpcCommands.DeleteJob,
        IpcCommands.DeleteRepository,
        IpcCommands.ImportRecoveryKit
    };

    private readonly ILogger<Worker> _logger;
    private readonly IMetadataStore _store;
    private readonly ICredentialVault _vault;
    private readonly BackupOrchestrator _orchestrator;
    private readonly AuditLogWriter _auditWriter;
    private readonly IResticEngineAdapter _engine;
    private readonly IPathValidator _pathValidator;
    private readonly ISecretRedactor _redactor;
    private readonly WorkerPathsOptions _paths;
    private sealed record LiveBackupProgress(
        double? PercentDone,
        long? BytesDone,
        long? TotalBytes,
        long? FilesDone,
        long? TotalFiles,
        int? SecondsRemaining
    );

    private const string WebhookConfigVaultKey = "sys_webhook_config";

    private readonly SemaphoreSlim _orchestratorLock = new(1, 1);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _activeOperations = new();
    private readonly ConcurrentDictionary<string, LiveBackupProgress> _liveProgress = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _queuedOccurrences = new();
    private readonly SemaphoreSlim _idempotencyClaimGate = new(1, 1);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<IpcResponseEnvelope>> _inFlightIdempotencyTasks = new();

    private NamedPipeIpcServer? _ipcServer;
    private string _ownerSid = "S-1-5-18"; // Default LocalSystem (unbound)
    private string _installationId = "local-installation-01";

    public string CurrentOwnerSid => _ownerSid;
    public string PipeInstallationId => _installationId;
    public Func<DateTime> UtcNowProvider { get; set; } = () => DateTime.UtcNow;
    public int MaxScheduledRetries { get; set; } = 2;
    public TimeSpan ScheduledRetryDelay { get; set; } = TimeSpan.FromMinutes(5);
    public HttpMessageHandler? WebhookHttpHandler { get; set; }

    public Worker(
        ILogger<Worker> logger,
        IMetadataStore store,
        ICredentialVault vault,
        BackupOrchestrator orchestrator,
        AuditLogWriter auditWriter,
        IResticEngineAdapter engine,
        IPathValidator? pathValidator = null,
        WorkerPathsOptions? pathsOptions = null,
        string? installationId = null)
    {
        _logger = logger;
        _store = store;
        _vault = vault;
        _orchestrator = orchestrator;
        _auditWriter = auditWriter;
        _engine = engine;
        _pathValidator = pathValidator ?? new PathValidator();
        _redactor = new SecretRedactor();

        if (!string.IsNullOrWhiteSpace(installationId))
        {
            _installationId = installationId;
        }

        if (pathsOptions != null)
        {
            _paths = pathsOptions;
        }
        else
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            var root = Path.Combine(appData, "ResticDesktop");
            _paths = new WorkerPathsOptions(
                DataDirectory: Path.Combine(root, "data"),
                VaultDirectory: Path.Combine(root, "vault"),
                ReportsDirectory: Path.Combine(root, "reports"),
                ExportsDirectory: Path.Combine(root, "exports")
            );
        }
    }

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Starting Restic Desktop Worker Service...");

        // 1. Inisialisasi Database sebagai First Gate (R2-02)
        await _store.InitializeAsync(cancellationToken);

        // 2. Pastikan direktori persisten ada & muat Owner SID / Installation ID (ADR-002, R4-03)
        Directory.CreateDirectory(_paths.DataDirectory);
        Directory.CreateDirectory(_paths.VaultDirectory);
        Directory.CreateDirectory(_paths.ReportsDirectory);
        Directory.CreateDirectory(_paths.ExportsDirectory);

        var installJsonFile = Path.Combine(_paths.DataDirectory, "installation.json");
        bool loadedFromInstallJson = false;

        if (File.Exists(installJsonFile))
        {
            try
            {
                var jsonText = await File.ReadAllTextAsync(installJsonFile, cancellationToken);
                var info = JsonSerializer.Deserialize<InstallationInfo>(jsonText);
                if (info != null)
                {
                    _installationId = info.InstallationId;
                    _ownerSid = info.OwnerSid;
                    loadedFromInstallJson = true;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to read installation.json; falling back to SQLite database.");
            }
        }

        if (_ownerSid == "S-1-5-18" || string.IsNullOrEmpty(_ownerSid))
        {
            var dbInfo = await _store.GetInstallationInfoAsync(cancellationToken);
            if (dbInfo != null)
            {
                _installationId = dbInfo.InstallationId;
                _ownerSid = dbInfo.OwnerSid;
            }
            else if (!loadedFromInstallJson)
            {
                // Tetap unbound ("S-1-5-18") sampai explicit EnrollOwner dijalankan oleh setup/UI terotorisasi (R4-03 fail-closed)
                var newInfo = new InstallationInfo(_installationId, _ownerSid, "LAB", IpcCommands.CurrentProtocolVersion, DateTime.UtcNow);
                await _store.SetInstallationInfoAsync(newInfo, cancellationToken);
                await File.WriteAllTextAsync(installJsonFile, JsonSerializer.Serialize(newInfo, new JsonSerializerOptions { WriteIndented = true }), cancellationToken);
            }
            else
            {
                var syncedInfo = new InstallationInfo(_installationId, _ownerSid, "LAB", IpcCommands.CurrentProtocolVersion, DateTime.UtcNow);
                await _store.SetInstallationInfoAsync(syncedInfo, cancellationToken);
            }
        }

        _logger.LogInformation("Worker active with Installation ID '{InstId}', Owner SID '{OwnerSid}'.", _installationId, _ownerSid);

        // 3. Migrasi eksplisit vault bila masih menggunakan scope lama (R4-03)
        if (_vault is DpapiCredentialVault dpapiVault)
        {
            try
            {
                dpapiVault.MigrateLegacyScopeIfNeeded();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Warning while checking DPAPI vault scope migration.");
            }
        }

        // 4. Rekonsiliasi Startup (ADR-005, ADR-007, RD-001)
        await PerformStartupReconciliationAsync(cancellationToken);

        // 5. Terapkan ACL NTFS ketat pada folder data dan vault (R4-03)
        DpapiCredentialVault.ApplyStrictDirectoryAcl(_paths.DataDirectory, _ownerSid);
        DpapiCredentialVault.ApplyStrictDirectoryAcl(_paths.VaultDirectory, _ownerSid);

        // 6. Inisialisasi dan jalankan IPC Server
        _ipcServer = new NamedPipeIpcServer(_installationId, _ownerSid, HandleIpcCommandAsync);
        _ipcServer.OnOwnerEnrolled = async (enrolledSid) => await PersistOwnerBindingAsync(enrolledSid, installJsonFile);
        _ipcServer.Start();
        _logger.LogInformation("IPC Server active on pipe 'ResticDesktop-IPC-{InstallationId}'.", _installationId);

        await base.StartAsync(cancellationToken);
    }

    private async Task PersistOwnerBindingAsync(string enrolledSid, string installJsonFile)
    {
        if (string.IsNullOrWhiteSpace(enrolledSid) || enrolledSid.Equals("S-1-5-18", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Enrolled Owner SID is invalid.");
        }

        var updatedInfo = new InstallationInfo(_installationId, enrolledSid, "LAB", IpcCommands.CurrentProtocolVersion, DateTime.UtcNow);
        await _store.SetInstallationInfoAsync(updatedInfo);
        await File.WriteAllTextAsync(installJsonFile, JsonSerializer.Serialize(updatedInfo, new JsonSerializerOptions { WriteIndented = true }));

        DpapiCredentialVault.ApplyStrictDirectoryAcl(_paths.DataDirectory, enrolledSid);
        DpapiCredentialVault.ApplyStrictDirectoryAcl(_paths.VaultDirectory, enrolledSid);
        _ownerSid = enrolledSid;
        _logger.LogInformation("Owner binding persisted successfully: {OwnerSid}", _ownerSid);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Restic Desktop Worker scheduler loop active.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await CheckAndTriggerScheduledJobsAsync(stoppingToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in worker scheduler loop.");
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Menghentikan Restic Desktop Worker Service...");
        foreach (var cts in _activeOperations.Values)
        {
            try { cts.Cancel(); } catch { }
        }
        _ipcServer?.Stop();
        await base.StopAsync(cancellationToken);
    }

    private async Task PerformStartupReconciliationAsync(CancellationToken ct)
    {
        try
        {
            _logger.LogInformation("Running startup reconciliation...");

            // A. Rekonsiliasi Operasi yang Terinterupsi oleh Restart/Crash
            var recentOps = await _store.ListOperationsAsync(limit: 50, ct: ct);
            foreach (var op in recentOps.Where(o => o.State == OperationState.Running || o.State == OperationState.Preflight || o.State == OperationState.Finalizing))
            {
                _logger.LogWarning("Operation {OpId} remained in non-terminal state ({State}) across restart; marking as Interrupted.", op.OperationId, op.State);
                var reconciledOp = op with
                {
                    State = OperationState.Interrupted,
                    EndedAtUtc = DateTime.UtcNow,
                    ExitCode = -99,
                    ErrorSummary = "Operation was unexpectedly interrupted due to worker service restart (Startup Reconciliation per ADR-005/007)."
                };
                await _store.SaveOperationAsync(reconciledOp, ct);

                var opDir = _auditWriter.GetOperationLogDirectory(op.StartedAtUtc, op.OperationId);
                _auditWriter.WritePreflightFailureLog(opDir, reconciledOp, "Operation interrupted by worker service crash/restart.");
            }

            // B. Rekonsiliasi Publikasi Mirror
            var jobs = await _store.ListJobsAsync(ct);
            foreach (var job in jobs)
            {
                var rev = await _store.GetLatestJobRevisionAsync(job.JobId, ct);
                if (rev != null && rev.Mirror.Enabled && !string.IsNullOrEmpty(rev.Mirror.RootPath))
                {
                    var mirrorMgr = new MirrorManager(rev.Mirror.RootPath, _installationId);
                    mirrorMgr.ReconcileStartup(job.JobId);
                }
            }

            // C. Rekonsiliasi Klaim Idempotensi Tertunda akibat Crash Worker (R6-02)
            var inProgressKeys = await _store.ListInProgressIdempotencyKeysAsync(ct);
            foreach (var (key, cmd, opId, _) in inProgressKeys)
            {
                var existingOp = !string.IsNullOrWhiteSpace(opId) ? await _store.GetOperationAsync(opId, ct) : null;
                if (existingOp == null)
                {
                    await _store.ReleaseOrFailIdempotencyKeyAsync(key, cmd, ct);
                    _logger.LogInformation("Startup reconciliation: releasing orphan idempotency claim '{Key}' ({Cmd}).", key, cmd);
                }
                else if (existingOp.State == OperationState.Success)
                {
                    var reconciledResp = new IpcResponseEnvelope(
                        RequestId: "reconciled",
                        Accepted: true,
                        OperationId: existingOp.OperationId,
                        ErrorCode: null,
                        Message: $"Operation {existingOp.OperationId} completed ({existingOp.State}) prior to worker restart.",
                        DetailsJson: JsonSerializer.Serialize(existingOp)
                    );
                    await _store.CompleteIdempotencyKeyAsync(key, cmd, existingOp.OperationId, JsonSerializer.Serialize(reconciledResp), ct);
                    _logger.LogInformation("Startup reconciliation: finalized successful idempotency claim '{Key}' -> {OpId}.", key, existingOp.OperationId);
                }
                else
                {
                    var errCode = existingOp.State == OperationState.Interrupted
                        ? "OPERATION_INTERRUPTED"
                        : existingOp.State == OperationState.Cancelled
                            ? "OPERATION_CANCELLED"
                            : "OPERATION_FAILED";
                    var reconciledResp = new IpcResponseEnvelope(
                        RequestId: "reconciled",
                        Accepted: false,
                        OperationId: existingOp.OperationId,
                        ErrorCode: errCode,
                        Message: $"Operation {existingOp.OperationId} reconciled with state {existingOp.State} after worker restart.",
                        DetailsJson: JsonSerializer.Serialize(existingOp)
                    );
                    await _store.CompleteIdempotencyKeyAsync(key, cmd, existingOp.OperationId, JsonSerializer.Serialize(reconciledResp), ct);
                    _logger.LogWarning("Startup reconciliation: finalized interrupted idempotency claim '{Key}' -> {OpId} ({State}).", key, existingOp.OperationId, existingOp.State);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed running startup reconciliation.");
        }
    }

    private async Task CheckAndTriggerScheduledJobsAsync(CancellationToken ct)
    {
        var jobs = await _store.ListJobsAsync(ct);
        var nowUtc = UtcNowProvider();

        foreach (var job in jobs.Where(j => j.Enabled))
        {
            var rev = await _store.GetLatestJobRevisionAsync(job.JobId, ct);
            if (rev == null) continue;
            var isDaily = string.Equals(rev.Schedule.Kind, "daily", StringComparison.OrdinalIgnoreCase);
            var isWeekly = string.Equals(rev.Schedule.Kind, "weekly", StringComparison.OrdinalIgnoreCase);
            if (!isDaily && !isWeekly) continue;

            if (!TimeSpan.TryParse(rev.Schedule.LocalTime, out var localScheduledTime)) continue;

            var tz = AnalyticsAggregator.ResolveTimeZone(rev.Schedule.TimezoneId);
            var localNow = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, tz);
            var weeklyTargetDow = rev.Schedule.DayOfWeek.HasValue && rev.Schedule.DayOfWeek.Value is >= 0 and <= 6
                ? (DayOfWeek)rev.Schedule.DayOfWeek.Value
                : (rev.EffectiveFromUtc > DateTime.MinValue
                    ? TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(rev.EffectiveFromUtc, DateTimeKind.Utc), tz).DayOfWeek
                    : DayOfWeek.Monday);

            // Evaluasi multi-hari dari batas revisi efektif (hingga 7 hari ke belakang per R3-03)
            var minDate = localNow.Date.AddDays(-7);
            if (rev.EffectiveFromUtc > DateTime.MinValue)
            {
                var effectiveUtc = DateTime.SpecifyKind(rev.EffectiveFromUtc, DateTimeKind.Utc);
                var localEffectiveDate = TimeZoneInfo.ConvertTimeFromUtc(effectiveUtc, tz).Date;
                if (localEffectiveDate > minDate) minDate = localEffectiveDate;
            }

            bool catchUpTriggeredForJob = false;

            for (var currDate = minDate; currDate <= localNow.Date; currDate = currDate.AddDays(1))
            {
                if (isWeekly && currDate.DayOfWeek != weeklyTargetDow) continue;
                var localScheduled = currDate.Add(localScheduledTime);
                var scheduledUtc = AnalyticsAggregator.ConvertLocalWallTimeToUtcSafe(localScheduled, tz);

                if (scheduledUtc < rev.EffectiveFromUtc || scheduledUtc > nowUtc)
                {
                    continue;
                }

                var occurrences = await _store.ListOccurrencesAsync(scheduledUtc.AddHours(-1), scheduledUtc.AddHours(1), job.JobId, ct);
                var existingOcc = occurrences.FirstOrDefault(o => Math.Abs((o.ScheduledTimeUtc - scheduledUtc).TotalMinutes) < 15);
                var ageHours = (nowUtc - scheduledUtc).TotalHours;

                if (existingOcc == null)
                {
                    if (ageHours <= 24)
                    {
                        var occ = await _store.GetOrCreateOccurrenceAsync(job.JobId, scheduledUtc, OccurrenceType.Scheduled, ct);
                        _logger.LogInformation("Scheduled/catch-up occurrence detected for job {JobId} (Occurrence {OccId}, Scheduled UTC: {Time:o}, Age: {AgeHours:F1}h).",
                            job.JobId, occ.OccurrenceId, scheduledUtc, ageHours);

                        if (!catchUpTriggeredForJob)
                        {
                            catchUpTriggeredForJob = true;
                            DispatchScheduledOccurrence(job.JobId, occ.OccurrenceId, ct);
                        }
                    }
                    else
                    {
                        var occ = await _store.GetOrCreateOccurrenceAsync(job.JobId, scheduledUtc, OccurrenceType.Scheduled, ct);
                        await _store.UpdateOccurrenceStatusAsync(occ.OccurrenceId, OccurrenceStatus.Missed, null, ct);
                        _logger.LogWarning("Job {JobId} schedule for {ScheduledUtc:o} missed the 24h catch-up window (Age: {AgeHours:F1}h); marking Missed.",
                            job.JobId, scheduledUtc, ageHours);
                    }
                }
                else if (existingOcc.Status == OccurrenceStatus.Pending)
                {
                    // Resume persistent Pending queue item if still within 24h window and not currently queued in RAM
                    if (ageHours > 24)
                    {
                        await _store.UpdateOccurrenceStatusAsync(existingOcc.OccurrenceId, OccurrenceStatus.Missed, existingOcc.TerminalAttemptId, ct);
                    }
                    else if (!catchUpTriggeredForJob && _queuedOccurrences.TryAdd(existingOcc.OccurrenceId, 1))
                    {
                        catchUpTriggeredForJob = true;
                        _logger.LogInformation("Resuming persistent Pending occurrence after restart: {OccId} for job {JobId}.", existingOcc.OccurrenceId, job.JobId);
                        DispatchScheduledOccurrence(job.JobId, existingOcc.OccurrenceId, ct);
                    }
                }
            }
        }
    }

    private void UpdateLiveProgressFromJson(string? opId, string jsonLine)
    {
        if (string.IsNullOrWhiteSpace(opId) || string.IsNullOrWhiteSpace(jsonLine)) return;
        if (!jsonLine.TrimStart().StartsWith("{")) return;
        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            if (!root.TryGetProperty("message_type", out var mt) ||
                !string.Equals(mt.GetString(), "status", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            double? pct = root.TryGetProperty("percent_done", out var pEl) && pEl.ValueKind == JsonValueKind.Number
                ? Math.Clamp(pEl.GetDouble() * 100.0, 0.0, 100.0)
                : null;
            long? bytesDone = root.TryGetProperty("bytes_done", out var bdEl) && bdEl.ValueKind == JsonValueKind.Number
                ? bdEl.GetInt64()
                : null;
            long? totalBytes = root.TryGetProperty("total_bytes", out var tbEl) && tbEl.ValueKind == JsonValueKind.Number
                ? tbEl.GetInt64()
                : null;
            long? filesDone = root.TryGetProperty("files_done", out var fdEl) && fdEl.ValueKind == JsonValueKind.Number
                ? fdEl.GetInt64()
                : null;
            long? totalFiles = root.TryGetProperty("total_files", out var tfEl) && tfEl.ValueKind == JsonValueKind.Number
                ? tfEl.GetInt64()
                : null;
            int? secsRem = root.TryGetProperty("seconds_remaining", out var srEl) && srEl.ValueKind == JsonValueKind.Number
                ? Math.Max(0, srEl.GetInt32())
                : null;

            _liveProgress[opId] = new LiveBackupProgress(pct, bytesDone, totalBytes, filesDone, totalFiles, secsRem);
        }
        catch { }
    }

    public static bool IsTransientBackupFailure(OperationRecord op)
    {
        if (op.State != OperationState.Failed) return false;
        var err = op.ErrorSummary ?? string.Empty;
        if (string.IsNullOrWhiteSpace(err)) return false;

        // Never auto-retry invalid configuration or empty-source safety blocks
        if (err.Contains("allow_empty", StringComparison.OrdinalIgnoreCase) ||
            err.Contains("Protected operating system", StringComparison.OrdinalIgnoreCase) ||
            err.Contains("not allowed as a backup source", StringComparison.OrdinalIgnoreCase) ||
            err.Contains("Access denied", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return err.Contains("network", StringComparison.OrdinalIgnoreCase) ||
               err.Contains("timeout", StringComparison.OrdinalIgnoreCase) ||
               err.Contains("timed out", StringComparison.OrdinalIgnoreCase) ||
               err.Contains("connection", StringComparison.OrdinalIgnoreCase) ||
               err.Contains("lock", StringComparison.OrdinalIgnoreCase) ||
               err.Contains("unreachable", StringComparison.OrdinalIgnoreCase) ||
               err.Contains("Source directory not found: \\\\", StringComparison.OrdinalIgnoreCase) ||
               err.Contains("Could not connect to \\\\", StringComparison.OrdinalIgnoreCase);
    }

    private void DispatchScheduledOccurrence(string jobId, string occurrenceId, CancellationToken ct)
    {
        _queuedOccurrences.TryAdd(occurrenceId, 1);
        _ = Task.Run(async () =>
        {
            try
            {
                int maxAttempts = 1 + Math.Max(0, MaxScheduledRetries);
                OperationRecord? finalOp = null;

                for (int attempt = 1; attempt <= maxAttempts && !ct.IsCancellationRequested; attempt++)
                {
                    using var opCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    string? startedOpId = null;
                    await _orchestratorLock.WaitAsync(ct);
                    try
                    {
                        finalOp = await _orchestrator.ExecuteBackupJobAsync(
                            jobId,
                            occurrenceId,
                            attemptNumber: attempt,
                            onProgress: line => UpdateLiveProgressFromJson(startedOpId, line),
                            ct: opCts.Token,
                            onOperationStarted: opId =>
                            {
                                startedOpId = opId;
                                _activeOperations[opId] = opCts;
                            });

                        if (finalOp.State == OperationState.Success)
                        {
                            await RefreshRepoSizeObservationForJobAsync(jobId, ct);
                            break;
                        }
                    }
                    finally
                    {
                        if (startedOpId != null)
                        {
                            _activeOperations.TryRemove(startedOpId, out _);
                            _liveProgress.TryRemove(startedOpId, out _);
                        }
                        _orchestratorLock.Release();
                    }

                    if (attempt < maxAttempts && finalOp != null && IsTransientBackupFailure(finalOp))
                    {
                        _logger.LogWarning(
                            "Scheduled backup for {JobId} failed transiently on attempt {Attempt}/{Max}; retrying in {Delay}.",
                            jobId, attempt, maxAttempts, ScheduledRetryDelay);
                        if (ScheduledRetryDelay > TimeSpan.Zero)
                        {
                            await Task.Delay(ScheduledRetryDelay, ct);
                        }
                    }
                    else
                    {
                        break;
                    }
                }

                if (finalOp != null)
                {
                    await TrySendBackupWebhookAsync(jobId, finalOp, ct);
                }
            }
            catch (OperationCanceledException)
            {
                // Worker shutting down
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Scheduled/catch-up backup execution failed for job {JobId}.", jobId);
            }
            finally
            {
                _queuedOccurrences.TryRemove(occurrenceId, out _);
            }
        }, ct);
    }

    private WebhookNotificationConfig LoadWebhookConfig()
    {
        var raw = _vault.RetrieveSecret(WebhookConfigVaultKey);
        if (!string.IsNullOrWhiteSpace(raw))
        {
            try
            {
                var cfg = JsonSerializer.Deserialize<WebhookNotificationConfig>(raw);
                if (cfg != null) return cfg;
            }
            catch { }
        }
        return new WebhookNotificationConfig(false, string.Empty, true, false);
    }

    public static bool IsAllowedWebhookUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return false;
        if (string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase)) return true;
        return string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase) &&
               (uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || uri.Host == "127.0.0.1");
    }

    private async Task<(bool Ok, string Message)> PostWebhookPayloadAsync(string url, object payload, CancellationToken ct)
    {
        if (!IsAllowedWebhookUrl(url))
        {
            return (false, "Use a valid https:// webhook URL.");
        }

        try
        {
            using var client = WebhookHttpHandler != null
                ? new HttpClient(WebhookHttpHandler, disposeHandler: false)
                : new HttpClient();
            client.Timeout = TimeSpan.FromSeconds(10);
            var json = JsonSerializer.Serialize(payload);
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var resp = await client.PostAsync(url.Trim(), content, ct);
            return resp.IsSuccessStatusCode
                ? (true, "Webhook delivered.")
                : (false, $"Webhook returned HTTP {(int)resp.StatusCode}.");
        }
        catch (Exception ex)
        {
            return (false, $"Webhook failed: {_redactor.Redact(ex.Message)}");
        }
    }

    private async Task TrySendBackupWebhookAsync(string jobId, OperationRecord op, CancellationToken ct)
    {
        try
        {
            var cfg = LoadWebhookConfig();
            if (!cfg.Enabled || string.IsNullOrWhiteSpace(cfg.Url)) return;

            bool isIssue = op.State is OperationState.Failed or OperationState.Partial or OperationState.Interrupted;
            bool isOk = op.State == OperationState.Success;
            if ((isIssue && !cfg.NotifyOnFailure) || (isOk && !cfg.NotifyOnSuccess) || (!isIssue && !isOk))
            {
                return;
            }

            var job = await _store.GetJobAsync(jobId, ct);
            var payload = new
            {
                app = "Restic Desktop",
                @event = isOk ? "backup_completed" : "backup_issue",
                task = job?.DisplayName ?? jobId,
                job_id = jobId,
                status = op.State.ToString(),
                summary = string.IsNullOrWhiteSpace(op.ErrorSummary) ? "Backup completed." : _redactor.Redact(op.ErrorSummary),
                timestamp_utc = (op.EndedAtUtc ?? DateTime.UtcNow).ToString("o")
            };
            await PostWebhookPayloadAsync(cfg.Url, payload, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Non-fatal error dispatching webhook for job {JobId}.", jobId);
        }
    }

    private async Task RefreshRepoSizeObservationForJobAsync(string jobId, CancellationToken ct)
    {
        var job = await _store.GetJobAsync(jobId, ct);
        if (job == null) return;
        var repo = await _store.GetRepositoryAsync(job.RepositoryId, ct);
        if (repo == null) return;
        await RecordRepositorySizeObservationAsync(repo, ct);
    }

    private async Task RecordRepositorySizeObservationAsync(RepositoryConfig repo, CancellationToken ct)
    {
        if (repo.BackendKind != BackendKind.Local)
        {
            // Jangan melakukan full scan remote SMB/Cloud secara otomatis bila belum tersedia metode terukur
            return;
        }

        try
        {
            if (!Directory.Exists(repo.EndpointSecureUri)) return;

            long totalBytes = ComputeSafeLocalDirectoryFileBytes(repo.EndpointSecureUri);
            var now = DateTime.UtcNow;

            var obs = new AnalyticsObservation(
                ObservationId: $"obs_{now:yyyyMMddHHmmss}_{Guid.NewGuid().ToString("N")[..6]}",
                RepositoryId: repo.RepositoryId,
                QuantityType: "REPOSITORY_FILE_LENGTH_BYTES",
                ValueBytes: totalBytes,
                Method: "safe_local_file_walk_v1",
                ObservedAtUtc: now
            );
            await _store.SaveAnalyticsObservationAsync(obs, ct);

            var updatedRepo = repo with { ObservedSizeBytes = totalBytes, ObservedAtUtc = now };
            await _store.SaveRepositoryAsync(updatedRepo, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed recording local size observation for repository {RepoId}.", repo.RepositoryId);
        }
    }

    private static long ComputeSafeLocalDirectoryFileBytes(string rootPath)
    {
        long total = 0;
        var stack = new Stack<string>();
        stack.Push(rootPath);

        while (stack.Count > 0)
        {
            var current = stack.Pop();
            try
            {
                var dirAttr = File.GetAttributes(current);
                if ((dirAttr & FileAttributes.ReparsePoint) != 0) continue;

                foreach (var file in Directory.EnumerateFiles(current))
                {
                    try
                    {
                        var fi = new FileInfo(file);
                        if ((fi.Attributes & FileAttributes.ReparsePoint) == 0)
                        {
                            total += fi.Length;
                        }
                    }
                    catch { }
                }

                foreach (var subDir in Directory.EnumerateDirectories(current))
                {
                    stack.Push(subDir);
                }
            }
            catch { }
        }

        return total;
    }

    internal static string ComputeCanonicalPayloadHash(string? payloadJson)
    {
        string canonical;
        if (string.IsNullOrWhiteSpace(payloadJson))
        {
            canonical = "{}";
        }
        else
        {
            try
            {
                using var doc = JsonDocument.Parse(payloadJson);
                canonical = SerializeCanonicalElement(doc.RootElement);
            }
            catch
            {
                canonical = payloadJson.Trim();
            }
        }

        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return Convert.ToHexStringLower(bytes);
    }

    private static string SerializeCanonicalElement(JsonElement el)
    {
        switch (el.ValueKind)
        {
            case JsonValueKind.Object:
                var props = el.EnumerateObject()
                    .OrderBy(p => p.Name, StringComparer.Ordinal)
                    .Select(p => $"{JsonSerializer.Serialize(p.Name)}:{SerializeCanonicalElement(p.Value)}");
                return "{" + string.Join(",", props) + "}";
            case JsonValueKind.Array:
                var items = el.EnumerateArray().Select(SerializeCanonicalElement);
                return "[" + string.Join(",", items) + "]";
            default:
                return el.GetRawText();
        }
    }

    private static string GenerateProposedOperationId(string command)
    {
        var prefix = command == IpcCommands.ExecuteRestore ? "op_restore" : "op";
        return $"{prefix}_{DateTime.UtcNow:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}";
    }

    private async Task<IpcResponseEnvelope> HandleIpcCommandAsync(IpcRequestEnvelope request)
    {
        try
        {
            // Validasi versi protokol IPC (R4-06 FIX)
            if (request.ProtocolVersion != IpcCommands.CurrentProtocolVersion)
            {
                return new IpcResponseEnvelope(
                    RequestId: request.RequestId,
                    Accepted: false,
                    OperationId: null,
                    ErrorCode: "INVALID_PROTOCOL_VERSION",
                    Message: $"IPC protocol version ({request.ProtocolVersion}) does not match worker ({IpcCommands.CurrentProtocolVersion}).",
                    DetailsJson: null
                );
            }

            // Klaim transaksional idempotensi atomik sebelum side effect apa pun (R6-02 FIX)
            if (IdempotentMutatingCommands.Contains(request.Command) && !string.IsNullOrWhiteSpace(request.IdempotencyKey))
            {
                var flightKey = $"{request.Command}::{request.IdempotencyKey}";
                var payloadFingerprint = ComputeCanonicalPayloadHash(request.PayloadJson);
                var proposedOpId = (request.Command == IpcCommands.QueueBackup || request.Command == IpcCommands.ExecuteRestore)
                    ? GenerateProposedOperationId(request.Command)
                    : string.Empty;

                IdempotencyClaimResult claim;
                TaskCompletionSource<IpcResponseEnvelope>? leaderTcs = null;

                await _idempotencyClaimGate.WaitAsync();
                try
                {
                    claim = await _store.TryClaimIdempotencyKeyAsync(
                        request.IdempotencyKey,
                        request.Command,
                        payloadFingerprint,
                        proposedOpId);

                    if (claim.Status == IdempotencyClaimStatus.Acquired)
                    {
                        leaderTcs = new TaskCompletionSource<IpcResponseEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);
                        _inFlightIdempotencyTasks[flightKey] = leaderTcs;
                    }
                }
                finally
                {
                    _idempotencyClaimGate.Release();
                }

                if (claim.Status == IdempotencyClaimStatus.PayloadMismatch)
                {
                    return new IpcResponseEnvelope(
                        RequestId: request.RequestId,
                        Accepted: false,
                        OperationId: null,
                        ErrorCode: "IDEMPOTENCY_PAYLOAD_MISMATCH",
                        Message: $"Idempotency key '{request.IdempotencyKey}' was already used with a different payload.",
                        DetailsJson: null
                    );
                }

                if (claim.Status == IdempotencyClaimStatus.Completed)
                {
                    if (!string.IsNullOrEmpty(claim.CachedResponseJson))
                    {
                        var cachedResp = JsonSerializer.Deserialize<IpcResponseEnvelope>(claim.CachedResponseJson);
                        if (cachedResp != null)
                        {
                            return cachedResp with { RequestId = request.RequestId };
                        }
                    }

                    return new IpcResponseEnvelope(
                        RequestId: request.RequestId,
                        Accepted: true,
                        OperationId: claim.AssignedOperationId,
                        ErrorCode: null,
                        Message: $"Duplicate request with idempotency key '{request.IdempotencyKey}' routed to operation {claim.AssignedOperationId}.",
                        DetailsJson: null
                    );
                }

                if (claim.Status == IdempotencyClaimStatus.InProgress)
                {
                    if (_inFlightIdempotencyTasks.TryGetValue(flightKey, out var activeTcs))
                    {
                        var sharedResult = await activeTcs.Task;
                        return sharedResult with { RequestId = request.RequestId };
                    }

                    var finishedJson = await _store.GetIdempotencyResponseAsync(request.IdempotencyKey, request.Command);
                    if (!string.IsNullOrEmpty(finishedJson))
                    {
                        var finishedResp = JsonSerializer.Deserialize<IpcResponseEnvelope>(finishedJson);
                        if (finishedResp != null)
                        {
                            return finishedResp with { RequestId = request.RequestId };
                        }
                    }

                    var staleOp = !string.IsNullOrWhiteSpace(claim.AssignedOperationId)
                        ? await _store.GetOperationAsync(claim.AssignedOperationId)
                        : null;

                    return new IpcResponseEnvelope(
                        RequestId: request.RequestId,
                        Accepted: false,
                        OperationId: claim.AssignedOperationId,
                        ErrorCode: "IDEMPOTENCY_IN_PROGRESS_STALE",
                        Message: $"Previous request for idempotency key '{request.IdempotencyKey}' is still pending or interrupted.",
                        DetailsJson: staleOp != null ? JsonSerializer.Serialize(staleOp) : null
                    );
                }

                // claim.Status == Acquired (Leader)
                try
                {
                    var assignedOpId = string.IsNullOrEmpty(claim.AssignedOperationId) ? null : claim.AssignedOperationId;
                    var response = await DispatchIpcCommandAsync(request, assignedOpId);

                    if (response.ErrorCode == "INTERNAL_ERROR" || response.ErrorCode == "ACL_ENFORCEMENT_FAILED")
                    {
                        await _store.ReleaseOrFailIdempotencyKeyAsync(request.IdempotencyKey, request.Command);
                    }
                    else
                    {
                        try
                        {
                            var finalOpId = response.OperationId ?? assignedOpId;
                            await _store.CompleteIdempotencyKeyAsync(
                                request.IdempotencyKey,
                                request.Command,
                                finalOpId,
                                JsonSerializer.Serialize(response));
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "Failed to persist idempotency record for key {Key}.", request.IdempotencyKey);
                        }
                    }

                    leaderTcs?.TrySetResult(response);
                    return response;
                }
                catch (UnauthorizedAccessException aclEx)
                {
                    _logger.LogError(aclEx, "Vault ACL enforcement failed during command {Command}. Fail-closed.", request.Command);
                    await _store.ReleaseOrFailIdempotencyKeyAsync(request.IdempotencyKey, request.Command);
                    var aclResp = new IpcResponseEnvelope(
                        RequestId: request.RequestId,
                        Accepted: false,
                        OperationId: claim.AssignedOperationId,
                        ErrorCode: "ACL_ENFORCEMENT_FAILED",
                        Message: $"Vault ACL enforcement failed (fail-closed): {aclEx.Message}",
                        DetailsJson: null
                    );
                    leaderTcs?.TrySetResult(aclResp);
                    return aclResp;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed handling idempotent IPC command {Command}.", request.Command);
                    await _store.ReleaseOrFailIdempotencyKeyAsync(request.IdempotencyKey, request.Command);
                    var errResp = new IpcResponseEnvelope(
                        RequestId: request.RequestId,
                        Accepted: false,
                        OperationId: claim.AssignedOperationId,
                        ErrorCode: "INTERNAL_ERROR",
                        Message: $"Internal worker error: {ex.Message}",
                        DetailsJson: null
                    );
                    leaderTcs?.TrySetResult(errResp);
                    return errResp;
                }
                finally
                {
                    if (leaderTcs != null)
                    {
                        _inFlightIdempotencyTasks.TryRemove(
                            new KeyValuePair<string, TaskCompletionSource<IpcResponseEnvelope>>(flightKey, leaderTcs));
                    }
                }
            }

            return await DispatchIpcCommandAsync(request, null);
        }
        catch (UnauthorizedAccessException aclEx)
        {
            _logger.LogError(aclEx, "Vault ACL enforcement failed during command {Command}. Fail-closed.", request.Command);
            return new IpcResponseEnvelope(
                RequestId: request.RequestId,
                Accepted: false,
                OperationId: null,
                ErrorCode: "ACL_ENFORCEMENT_FAILED",
                Message: $"Vault ACL enforcement failed (fail-closed): {aclEx.Message}",
                DetailsJson: null
            );
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed handling IPC command {Command}.", request.Command);
            return new IpcResponseEnvelope(
                RequestId: request.RequestId,
                Accepted: false,
                OperationId: null,
                ErrorCode: "INTERNAL_ERROR",
                Message: $"Internal worker error: {ex.Message}",
                DetailsJson: null
            );
        }
    }

    private async Task<IpcResponseEnvelope> DispatchIpcCommandAsync(IpcRequestEnvelope request, string? assignedOperationId = null)
    {
        switch (request.Command)
        {
            case IpcCommands.EnrollOwner:
            {
                // Hanya percayai SID hasil autentikasi OS kernel NamedPipe (bukan payload JSON!)
                var authenticatedSid = NamedPipeIpcServer.CurrentAuthenticatedClientSid.Value ?? _ownerSid;
                if (string.IsNullOrWhiteSpace(authenticatedSid) || authenticatedSid.Equals("S-1-5-18", StringComparison.OrdinalIgnoreCase))
                {
                    var currentIdentity = WindowsIdentity.GetCurrent();
                    if (currentIdentity.User != null && !currentIdentity.User.IsWellKnown(WellKnownSidType.LocalSystemSid))
                    {
                        authenticatedSid = currentIdentity.User.Value;
                    }
                }

                if (string.IsNullOrWhiteSpace(authenticatedSid) || authenticatedSid.Equals("S-1-5-18", StringComparison.OrdinalIgnoreCase))
                {
                    return new IpcResponseEnvelope(request.RequestId, false, null, "ENROLLMENT_FAILED",
                        "Unable to resolve a valid non-SYSTEM owner SID for enrollment.", null);
                }

                var installJsonFile = Path.Combine(_paths.DataDirectory, "installation.json");
                await PersistOwnerBindingAsync(authenticatedSid, installJsonFile);
                if (_ipcServer != null) _ipcServer.OwnerSid = authenticatedSid;

                return new IpcResponseEnvelope(
                    RequestId: request.RequestId,
                    Accepted: true,
                    OperationId: null,
                    ErrorCode: null,
                    Message: $"Owner SID '{authenticatedSid}' bound and secured with strict NTFS ACL.",
                    DetailsJson: JsonSerializer.Serialize(new { OwnerSid = authenticatedSid, InstallationId = _installationId })
                );
            }

            case IpcCommands.GetOverview:
            {
                var bundle = await new AnalyticsAggregator(_store).ComputeAsync(new AnalyticsQueryOptions(RangeDays: 30));
                var jobs = await _store.ListJobsAsync();
                var ops = await _store.ListOperationsAsync(limit: 10);
                var successCount = ops.Count(o => o.State == OperationState.Success);
                var partialCount = ops.Count(o => o.State == OperationState.Partial);
                var failedCount = ops.Count(o => o.State == OperationState.Failed);

                bool ownerEnrolled = !string.IsNullOrWhiteSpace(_ownerSid) && !_ownerSid.Equals("S-1-5-18", StringComparison.OrdinalIgnoreCase);

                var overviewData = new
                {
                    TotalJobs = jobs.Count,
                    ActiveJobs = jobs.Count(j => j.Enabled),
                    LastStatusSummary = ops.Count == 0
                        ? "No backup operations yet"
                        : $"{successCount} Success, {partialCount} Partial, {failedCount} Failed",
                    WorkerStatus = "Connected (Windows Service Active)",
                    OwnerEnrolled = ownerEnrolled,
                    OwnerSid = _ownerSid,
                    LongestRpoSummary = bundle.LongestRpoSummary,
                    StaleJobsCount = bundle.StaleJobsCount,
                    FormattedLocalCapacity = bundle.FormattedLocalCapacity,
                    JobHealthItems = bundle.JobHealthItems,
                    TimestampUtc = DateTime.UtcNow
                };

                return new IpcResponseEnvelope(
                    RequestId: request.RequestId,
                    Accepted: true,
                    OperationId: null,
                    ErrorCode: null,
                    Message: "Overview retrieved successfully.",
                    DetailsJson: JsonSerializer.Serialize(overviewData)
                );
            }

            case IpcCommands.ListJobs:
            {
                var jobs = await _store.ListJobsAsync();
                return new IpcResponseEnvelope(
                    RequestId: request.RequestId,
                    Accepted: true,
                    OperationId: null,
                    ErrorCode: null,
                    Message: $"Loaded {jobs.Count} backup jobs.",
                    DetailsJson: JsonSerializer.Serialize(jobs)
                );
            }

            case IpcCommands.ListJobRevisions:
            {
                var jobs = await _store.ListJobsAsync();
                var result = new List<object>(jobs.Count);
                foreach (var j in jobs)
                {
                    var rev = await _store.GetLatestJobRevisionAsync(j.JobId);
                    result.Add(new { Job = j, Revision = rev });
                }

                return new IpcResponseEnvelope(
                    RequestId: request.RequestId,
                    Accepted: true,
                    OperationId: null,
                    ErrorCode: null,
                    Message: $"Loaded {result.Count} job configurations.",
                    DetailsJson: JsonSerializer.Serialize(result)
                );
            }

            case IpcCommands.ListOperations:
            {
                int limit = 100;
                string? jobIdFilter = null;
                if (!string.IsNullOrWhiteSpace(request.PayloadJson) && request.PayloadJson.TrimStart().StartsWith("{"))
                {
                    using var doc = JsonDocument.Parse(request.PayloadJson);
                    if (doc.RootElement.TryGetProperty("limit", out var lEl) && lEl.ValueKind == JsonValueKind.Number)
                        limit = Math.Clamp(lEl.GetInt32(), 1, 500);
                    if (doc.RootElement.TryGetProperty("job_id", out var jEl) && jEl.ValueKind == JsonValueKind.String)
                        jobIdFilter = jEl.GetString();
                }

                var ops = await _store.ListOperationsAsync(limit: limit);
                if (!string.IsNullOrWhiteSpace(jobIdFilter))
                {
                    ops = ops.Where(o => o.JobId == jobIdFilter).ToList();
                }

                var result = new List<object>(ops.Count);
                foreach (var op in ops)
                {
                    var phases = await _store.ListOperationPhasesAsync(op.OperationId);
                    result.Add(new { Operation = op, Phases = phases });
                }

                return new IpcResponseEnvelope(
                    RequestId: request.RequestId,
                    Accepted: true,
                    OperationId: null,
                    ErrorCode: null,
                    Message: $"Loaded {result.Count} operations.",
                    DetailsJson: JsonSerializer.Serialize(result)
                );
            }

            case IpcCommands.ListRepositories:
            {
                var repos = await _store.ListRepositoriesAsync();
                return new IpcResponseEnvelope(
                    RequestId: request.RequestId,
                    Accepted: true,
                    OperationId: null,
                    ErrorCode: null,
                    Message: $"Loaded {repos.Count} repositories.",
                    DetailsJson: JsonSerializer.Serialize(repos)
                );
            }

            case IpcCommands.GetAnalytics:
            {
                int rangeDays = 30;
                string? repoId = null;
                string? jobId = null;
                string timezoneId = "Asia/Jakarta";
                bool measureWholePipeline = false;
                bool includeManual = false;

                if (!string.IsNullOrWhiteSpace(request.PayloadJson) && request.PayloadJson.TrimStart().StartsWith("{"))
                {
                    using var doc = JsonDocument.Parse(request.PayloadJson);
                    var r = doc.RootElement;
                    if (r.TryGetProperty("range_days", out var rd) && rd.ValueKind == JsonValueKind.Number) rangeDays = rd.GetInt32();
                    if (r.TryGetProperty("repository_id", out var rp) && rp.ValueKind == JsonValueKind.String) repoId = rp.GetString();
                    if (r.TryGetProperty("job_id", out var jp) && jp.ValueKind == JsonValueKind.String) jobId = jp.GetString();
                    if (r.TryGetProperty("timezone_id", out var tz) && tz.ValueKind == JsonValueKind.String) timezoneId = tz.GetString() ?? "Asia/Jakarta";
                    if (r.TryGetProperty("measure_whole_pipeline", out var mp) && (mp.ValueKind == JsonValueKind.True || mp.ValueKind == JsonValueKind.False))
                        measureWholePipeline = mp.GetBoolean();
                    if (r.TryGetProperty("include_manual", out var im) && (im.ValueKind == JsonValueKind.True || im.ValueKind == JsonValueKind.False))
                        includeManual = im.GetBoolean();
                }

                var bundle = await new AnalyticsAggregator(_store).ComputeAsync(new AnalyticsQueryOptions(
                    RangeDays: rangeDays,
                    RepositoryId: repoId,
                    JobId: jobId,
                    DisplayTimezoneId: timezoneId,
                    MeasureWholePipeline: measureWholePipeline,
                    IncludeManualAttempts: includeManual
                ));

                return new IpcResponseEnvelope(
                    RequestId: request.RequestId,
                    Accepted: true,
                    OperationId: null,
                    ErrorCode: null,
                    Message: "Analytics bundle retrieved successfully.",
                    DetailsJson: JsonSerializer.Serialize(bundle)
                );
            }

            case IpcCommands.ListSnapshots:
            {
                string? repoId = null;
                string? jobId = null;
                if (!string.IsNullOrWhiteSpace(request.PayloadJson) && request.PayloadJson.Trim().StartsWith("{"))
                {
                    using var doc = JsonDocument.Parse(request.PayloadJson);
                    if (doc.RootElement.TryGetProperty("repository_id", out var rProp)) repoId = rProp.GetString();
                    if (doc.RootElement.TryGetProperty("job_id", out var jProp)) jobId = jProp.GetString();
                }

                var snapshots = (await ReadSnapshotViewAsync(repoId, jobId))
                    .Where(s => !s.IsRemoved)
                    .ToList();
                return new IpcResponseEnvelope(
                    RequestId: request.RequestId,
                    Accepted: true,
                    OperationId: null,
                    ErrorCode: null,
                    Message: $"Loaded {snapshots.Count} snapshots.",
                    DetailsJson: JsonSerializer.Serialize(snapshots)
                );
            }

            case IpcCommands.ListSnapshotEntries:
            {
                using var doc = JsonDocument.Parse(request.PayloadJson);
                var snapshotId = doc.RootElement.GetProperty("snapshot_id").GetString() ?? "";
                string? jobId = doc.RootElement.TryGetProperty("job_id", out var jProp) ? jProp.GetString() : null;
                string? repoId = doc.RootElement.TryGetProperty("repository_id", out var rProp) ? rProp.GetString() : null;
                string? subfolder = doc.RootElement.TryGetProperty("subfolder", out var sProp) ? sProp.GetString() : null;

                RepositoryConfig? repo = null;
                if (!string.IsNullOrWhiteSpace(repoId))
                {
                    repo = await _store.GetRepositoryAsync(repoId);
                }
                else if (!string.IsNullOrWhiteSpace(jobId))
                {
                    var job = await _store.GetJobAsync(jobId);
                    if (job != null) repo = await _store.GetRepositoryAsync(job.RepositoryId);
                }

                if (repo == null && !string.IsNullOrWhiteSpace(snapshotId))
                {
                    var fallbackSnap = (await _store.ListSnapshotsAsync(null, string.IsNullOrWhiteSpace(jobId) ? null : jobId))
                        .FirstOrDefault(s => string.Equals(s.SnapshotId, snapshotId, StringComparison.OrdinalIgnoreCase)
                                          || s.SnapshotId.StartsWith(snapshotId, StringComparison.OrdinalIgnoreCase))
                        ?? (await _store.ListSnapshotsAsync(null, null))
                        .FirstOrDefault(s => string.Equals(s.SnapshotId, snapshotId, StringComparison.OrdinalIgnoreCase)
                                          || s.SnapshotId.StartsWith(snapshotId, StringComparison.OrdinalIgnoreCase));
                    if (fallbackSnap != null)
                    {
                        repo = await _store.GetRepositoryAsync(fallbackSnap.RepositoryId);
                    }
                }

                if (repo == null)
                {
                    return new IpcResponseEnvelope(request.RequestId, false, null, "REPO_NOT_FOUND",
                        "Repository could not be resolved for snapshot file inspection.", null);
                }

                var snapRecord = (await _store.ListSnapshotsAsync(repo.RepositoryId, jobId))
                    .FirstOrDefault(s => string.Equals(s.SnapshotId, snapshotId, StringComparison.OrdinalIgnoreCase)
                                      || s.SnapshotId.StartsWith(snapshotId, StringComparison.OrdinalIgnoreCase));

                string snapTarget = snapshotId;
                string? baseHostRoot = null;
                if (!string.IsNullOrWhiteSpace(subfolder))
                {
                    snapTarget = $"{snapshotId}:{BackupOrchestrator.MapHostPathToResticTreePath(subfolder)}";
                }
                else if (snapRecord?.Paths.Count == 1)
                {
                    baseHostRoot = snapRecord.Paths[0];
                    snapTarget = $"{snapshotId}:{BackupOrchestrator.MapHostPathToResticTreePath(baseHostRoot)}";
                }

                var (password, envVars) = _orchestrator.ResolveRepositorySecrets(repo);
                var entries = await _engine.ListSnapshotFilesAsync(repo.EndpointSecureUri, password, snapTarget, envVars);
                return new IpcResponseEnvelope(
                    RequestId: request.RequestId,
                    Accepted: true,
                    OperationId: null,
                    ErrorCode: null,
                    Message: $"Loaded {entries.Count} snapshot entries.",
                    DetailsJson: JsonSerializer.Serialize(new { RootPath = baseHostRoot, Entries = entries })
                );
            }

            case IpcCommands.SaveRepository:
            {
                using var doc = JsonDocument.Parse(request.PayloadJson);
                var repoElem = doc.RootElement.GetProperty("repository");
                var password = doc.RootElement.TryGetProperty("password", out var passElem) ? passElem.GetString() ?? "" : "";
                bool initRepo = !doc.RootElement.TryGetProperty("init_repository", out var initElem) || initElem.GetBoolean();

                var repoId = repoElem.GetProperty("RepositoryId").GetString()!;
                var name = repoElem.GetProperty("Name").GetString()!;
                var backendKind = (BackendKind)repoElem.GetProperty("BackendKind").GetInt32();
                var endpointUri = repoElem.GetProperty("EndpointSecureUri").GetString()!;
                var capabilitiesJson = repoElem.GetProperty("CapabilitiesJson").GetString()!;

                // Validasi keselamatan jalur & volume lokal (R4-01)
                if (backendKind == BackendKind.Local)
                {
                    if (!_pathValidator.IsPathSafeForRepository(endpointUri, out var pathReason))
                    {
                        return new IpcResponseEnvelope(request.RequestId, false, null, "INVALID_REPOSITORY_PATH", pathReason, null);
                    }

                    if (initRepo && File.Exists(Path.Combine(endpointUri, "config")))
                    {
                        return new IpcResponseEnvelope(request.RequestId, false, null, "REPO_ALREADY_EXISTS",
                            $"Directory '{endpointUri}' already contains a Restic repository configuration. Use 'Attach Existing Repository' mode instead.", null);
                    }
                }

                var passRef = $"pass_{repoId}";
                string? credRef = null;
                _vault.StoreSecret(password, passRef);

                string finalCapabilities = capabilitiesJson;
                if (doc.RootElement.TryGetProperty("credentials", out var credElem) && credElem.ValueKind == JsonValueKind.Object)
                {
                    credRef = $"cred_{repoId}";
                    _vault.StoreSecret(credElem.GetRawText(), credRef);

                    var capDict = JsonSerializer.Deserialize<Dictionary<string, object>>(capabilitiesJson) ?? new();
                    capDict["backend_credentials_ref"] = credRef;
                    finalCapabilities = JsonSerializer.Serialize(capDict);
                }

                var repoConfig = new RepositoryConfig(
                    RepositoryId: repoId,
                    Name: name,
                    BackendKind: backendKind,
                    EndpointSecureUri: endpointUri,
                    CredentialRef: passRef,
                    CapabilitiesJson: finalCapabilities,
                    ObservedSizeBytes: null,
                    ObservedAtUtc: null
                );

                var (_, resolvedEnvVars) = _orchestrator.ResolveRepositorySecrets(repoConfig);

                if (initRepo)
                {
                    if (backendKind == BackendKind.Local && !Directory.Exists(endpointUri))
                    {
                        Directory.CreateDirectory(endpointUri);
                    }

                    _logger.LogInformation("Initializing new Restic repository at {Uri}...", endpointUri);
                    var initRes = await _engine.InitRepositoryAsync(endpointUri, password, resolvedEnvVars);
                    if (initRes.TerminalState != OperationState.Success)
                    {
                        _logger.LogError("Restic repository initialization failed: {Error}", initRes.ErrorMessage);
                        _vault.DeleteSecret(passRef);
                        if (credRef != null) _vault.DeleteSecret(credRef);
                        return new IpcResponseEnvelope(
                            RequestId: request.RequestId,
                            Accepted: false,
                            OperationId: null,
                            ErrorCode: "REPO_INIT_FAILED",
                            Message: $"Failed to initialize Restic repository: {initRes.ErrorMessage}",
                            DetailsJson: JsonSerializer.Serialize(initRes)
                        );
                    }

                    // Verify immediate read access after init (R4-01)
                    await _engine.ListSnapshotsAsync(endpointUri, password, envVars: resolvedEnvVars);
                }
                else
                {
                    try
                    {
                        await _engine.ListSnapshotsAsync(endpointUri, password, envVars: resolvedEnvVars);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Failed to verify existing repository at {Uri}.", endpointUri);
                        _vault.DeleteSecret(passRef);
                        if (credRef != null) _vault.DeleteSecret(credRef);
                        return new IpcResponseEnvelope(
                            RequestId: request.RequestId,
                            Accepted: false,
                            OperationId: null,
                            ErrorCode: "REPO_ATTACH_FAILED",
                            Message: $"Failed to verify existing repository: {ex.Message}",
                            DetailsJson: null
                        );
                    }
                }

                await _store.SaveRepositoryAsync(repoConfig);
                await RecordRepositorySizeObservationAsync(repoConfig, CancellationToken.None);
                _logger.LogInformation("Repository {RepoId} ({Name}) saved via IPC.", repoId, name);

                var savedRepo = await _store.GetRepositoryAsync(repoId) ?? repoConfig;
                return new IpcResponseEnvelope(
                    RequestId: request.RequestId,
                    Accepted: true,
                    OperationId: null,
                    ErrorCode: null,
                    Message: $"Repository {repoId} saved successfully.",
                    DetailsJson: JsonSerializer.Serialize(savedRepo)
                );
            }

            case IpcCommands.SaveJob:
            {
                using var doc = JsonDocument.Parse(request.PayloadJson);
                var job = JsonSerializer.Deserialize<JobConfig>(doc.RootElement.GetProperty("job").GetRawText())!;
                var rev = JsonSerializer.Deserialize<JobRevision>(doc.RootElement.GetProperty("revision").GetRawText())!;

                var targetRepo = await _store.GetRepositoryAsync(job.RepositoryId);
                if (targetRepo == null)
                {
                    _logger.LogWarning("Rejected SaveJob: Repository {RepoId} not found.", job.RepositoryId);
                    return new IpcResponseEnvelope(
                        RequestId: request.RequestId,
                        Accepted: false,
                        OperationId: null,
                        ErrorCode: "REPO_NOT_FOUND",
                        Message: $"Target repository '{job.RepositoryId}' was not found. Create or select a valid repository first.",
                        DetailsJson: null
                    );
                }

                // Server-side source path validation
                var restrictedRoots = new List<string> { targetRepo.EndpointSecureUri };
                if (rev.Mirror.Enabled && !string.IsNullOrWhiteSpace(rev.Mirror.RootPath))
                {
                    restrictedRoots.Add(rev.Mirror.RootPath);
                }
                foreach (var src in rev.SourceRoots)
                {
                    if (!_pathValidator.IsPathSafeForSource(src.Path, restrictedRoots, out var reason))
                    {
                        return new IpcResponseEnvelope(request.RequestId, false, null, "UNSAFE_SOURCE_PATH", reason, null);
                    }
                }

                // Store, preserve, or clear encrypted SMB source credentials in DPAPI vault
                var srcCredKey = $"src_{job.JobId}";
                bool clearSrcCreds = doc.RootElement.TryGetProperty("clear_source_credentials", out var clearEl) &&
                                     clearEl.ValueKind == JsonValueKind.True;
                string? effectiveSrcCredRef = null;

                if (clearSrcCreds)
                {
                    _vault.DeleteSecret(srcCredKey);
                    effectiveSrcCredRef = null;
                }
                else if (doc.RootElement.TryGetProperty("source_credentials", out var srcCredEl) &&
                         srcCredEl.ValueKind == JsonValueKind.Object)
                {
                    var u = srcCredEl.TryGetProperty("Username", out var uEl) ? uEl.GetString() :
                            srcCredEl.TryGetProperty("username", out var uEl2) ? uEl2.GetString() : null;
                    var p = srcCredEl.TryGetProperty("Password", out var pEl) ? pEl.GetString() :
                            srcCredEl.TryGetProperty("password", out var pEl2) ? pEl2.GetString() : null;
                    var d = srcCredEl.TryGetProperty("Domain", out var dEl) ? dEl.GetString() :
                            srcCredEl.TryGetProperty("domain", out var dEl2) ? dEl2.GetString() : null;

                    if (!string.IsNullOrWhiteSpace(u) && !string.IsNullOrEmpty(p))
                    {
                        var normalizedCreds = new SmbSourceCredentials(u.Trim(), p, string.IsNullOrWhiteSpace(d) ? null : d.Trim());
                        _vault.StoreSecret(JsonSerializer.Serialize(normalizedCreds), srcCredKey);
                        effectiveSrcCredRef = srcCredKey;
                    }
                }

                if (effectiveSrcCredRef == null && !clearSrcCreds && !string.IsNullOrEmpty(_vault.RetrieveSecret(srcCredKey)))
                {
                    // Preserve existing saved SMB credentials when editing other fields (schedule, excludes, etc.)
                    effectiveSrcCredRef = srcCredKey;
                }

                bool hasAnySmbRoot = rev.SourceRoots.Any(s => SmbNetworkHelper.IsUncPath(s.Path));
                if (!hasAnySmbRoot && !string.IsNullOrEmpty(_vault.RetrieveSecret(srcCredKey)))
                {
                    _vault.DeleteSecret(srcCredKey);
                    effectiveSrcCredRef = null;
                }

                var finalRoots = rev.SourceRoots
                    .Select(s => SmbNetworkHelper.IsUncPath(s.Path)
                        ? s with { Kind = "smb", CredentialRef = effectiveSrcCredRef }
                        : s with { Kind = "local", CredentialRef = null })
                    .ToList();
                rev = rev with { SourceRoots = finalRoots };

                await _store.SaveJobAsync(job, rev);
                _logger.LogInformation("Job {JobId} ({Name}) saved via IPC.", job.JobId, job.DisplayName);

                return new IpcResponseEnvelope(
                    RequestId: request.RequestId,
                    Accepted: true,
                    OperationId: null,
                    ErrorCode: null,
                    Message: $"Job {job.JobId} saved successfully.",
                    DetailsJson: JsonSerializer.Serialize(job)
                );
            }

            case IpcCommands.TestSourceAccess:
            {
                using var doc = JsonDocument.Parse(request.PayloadJson);
                var path = doc.RootElement.TryGetProperty("path", out var pEl) ? pEl.GetString()?.Trim() ?? "" : "";
                if (string.IsNullOrWhiteSpace(path))
                {
                    return new IpcResponseEnvelope(request.RequestId, false, null, "INVALID_SOURCE_PATH", "Enter a folder path first.", null);
                }

                var jobId = doc.RootElement.TryGetProperty("job_id", out var jidEl) ? jidEl.GetString() : null;
                var username = doc.RootElement.TryGetProperty("username", out var uEl) ? uEl.GetString() : null;
                var password = doc.RootElement.TryGetProperty("password", out var pwEl) ? pwEl.GetString() : null;
                var domain = doc.RootElement.TryGetProperty("domain", out var dEl) ? dEl.GetString() : null;

                SmbSourceCredentials? creds = null;
                if (!string.IsNullOrWhiteSpace(username) && !string.IsNullOrEmpty(password))
                {
                    creds = new SmbSourceCredentials(username.Trim(), password, string.IsNullOrWhiteSpace(domain) ? null : domain.Trim());
                }
                else if (!string.IsNullOrWhiteSpace(jobId))
                {
                    var stored = _vault.RetrieveSecret($"src_{jobId}");
                    if (!string.IsNullOrWhiteSpace(stored))
                    {
                        try { creds = JsonSerializer.Deserialize<SmbSourceCredentials>(stored); } catch { }
                    }
                }

                var (ok, msg) = _orchestrator.TestSourceAccess(path, creds);
                return new IpcResponseEnvelope(
                    RequestId: request.RequestId,
                    Accepted: ok,
                    OperationId: null,
                    ErrorCode: ok ? null : "SOURCE_ACCESS_FAILED",
                    Message: _redactor.Redact(msg),
                    DetailsJson: null
                );
            }

            case IpcCommands.QueueBackup:
            {
                using var doc = JsonDocument.Parse(request.PayloadJson);
                var jobId = doc.RootElement.GetProperty("job_id").GetString()
                            ?? throw new ArgumentException("Required parameter 'job_id' is missing.");

                _logger.LogInformation("Received QueueBackup command via IPC for job {JobId}.", jobId);

                using var opCts = new CancellationTokenSource();
                _activeOperations[$"job:{jobId}"] = opCts;
                if (!string.IsNullOrWhiteSpace(assignedOperationId))
                {
                    _activeOperations[assignedOperationId] = opCts;
                }
                string? startedOpId = assignedOperationId;

                OperationRecord opRecord;
                await _orchestratorLock.WaitAsync(opCts.Token);
                try
                {
                    opRecord = await _orchestrator.ExecuteBackupJobAsync(
                        jobId,
                        null,
                        1,
                        onProgress: line => UpdateLiveProgressFromJson(startedOpId, line),
                        ct: opCts.Token,
                        onOperationStarted: opId =>
                        {
                            startedOpId = opId;
                            _activeOperations[opId] = opCts;
                        },
                        overrideOperationId: assignedOperationId);
                }
                finally
                {
                    if (startedOpId != null)
                    {
                        _activeOperations.TryRemove(startedOpId, out _);
                        _liveProgress.TryRemove(startedOpId, out _);
                    }
                    _activeOperations.TryRemove($"job:{jobId}", out _);
                    _orchestratorLock.Release();
                }

                if (opRecord.State == OperationState.Success)
                {
                    await RefreshRepoSizeObservationForJobAsync(jobId, CancellationToken.None);
                }
                await TrySendBackupWebhookAsync(jobId, opRecord, CancellationToken.None);

                return new IpcResponseEnvelope(
                    RequestId: request.RequestId,
                    Accepted: opRecord.State == OperationState.Success,
                    OperationId: opRecord.OperationId,
                    ErrorCode: opRecord.State == OperationState.Cancelled ? "OPERATION_CANCELLED" :
                               opRecord.State != OperationState.Success ? "BACKUP_FAILED" : null,
                    Message: $"Backup operation {opRecord.OperationId} finished with status {opRecord.State}.",
                    DetailsJson: JsonSerializer.Serialize(opRecord)
                );
            }

            case IpcCommands.CancelOperation:
            {
                using var doc = JsonDocument.Parse(request.PayloadJson);
                string? targetId = null;
                if (doc.RootElement.TryGetProperty("operation_id", out var opProp)) targetId = opProp.GetString();
                if (string.IsNullOrEmpty(targetId) && doc.RootElement.TryGetProperty("job_id", out var jProp))
                    targetId = $"job:{jProp.GetString()}";

                if (string.IsNullOrWhiteSpace(targetId))
                {
                    return new IpcResponseEnvelope(request.RequestId, false, null, "MISSING_TARGET_ID",
                        "Parameter 'operation_id' or 'job_id' is required.", null);
                }

                if (_activeOperations.TryGetValue(targetId, out var cts))
                {
                    cts.Cancel();
                    _logger.LogInformation("Isolated cancellation dispatched to {TargetId}.", targetId);
                    return new IpcResponseEnvelope(request.RequestId, true, targetId, null,
                        $"Cancellation signal dispatched for '{targetId}'.", null);
                }

                return new IpcResponseEnvelope(request.RequestId, false, targetId, "OPERATION_NOT_ACTIVE",
                    $"No active running operation found matching ID '{targetId}'.", null);
            }

            case IpcCommands.CreateRestorePlan:
            {
                using var doc = JsonDocument.Parse(request.PayloadJson);
                var jobId = doc.RootElement.TryGetProperty("job_id", out var jEl) ? jEl.GetString() ?? "" : "";
                var repositoryId = doc.RootElement.TryGetProperty("repository_id", out var rEl) ? rEl.GetString() ?? "" : "";
                var snapshotId = doc.RootElement.GetProperty("snapshot_id").GetString() ?? "";
                var targetDir = doc.RootElement.GetProperty("target_directory").GetString() ?? "";

                var job = !string.IsNullOrWhiteSpace(jobId) ? await _store.GetJobAsync(jobId) : null;
                var rev = job != null ? await _store.GetLatestJobRevisionAsync(jobId) : null;

                var candidateRepoId = !string.IsNullOrWhiteSpace(repositoryId) ? repositoryId : job?.RepositoryId;
                var snap = (await _store.ListSnapshotsAsync(candidateRepoId, string.IsNullOrWhiteSpace(jobId) ? null : jobId))
                    .FirstOrDefault(s => string.Equals(s.SnapshotId, snapshotId, StringComparison.OrdinalIgnoreCase)
                                      || s.SnapshotId.StartsWith(snapshotId, StringComparison.OrdinalIgnoreCase))
                    ?? (await _store.ListSnapshotsAsync(candidateRepoId, null))
                    .FirstOrDefault(s => string.Equals(s.SnapshotId, snapshotId, StringComparison.OrdinalIgnoreCase)
                                      || s.SnapshotId.StartsWith(snapshotId, StringComparison.OrdinalIgnoreCase));

                var effectiveRepoId = !string.IsNullOrWhiteSpace(candidateRepoId) ? candidateRepoId : snap?.RepositoryId;
                var repo = !string.IsNullOrWhiteSpace(effectiveRepoId) ? await _store.GetRepositoryAsync(effectiveRepoId) : null;
                if (repo == null || (job == null && snap == null))
                {
                    return new IpcResponseEnvelope(request.RequestId, false, null, "JOB_NOT_FOUND", $"Backup plan or snapshot record for '{jobId}' not found.", null);
                }

                var restrictedRoots = new List<string> { repo.EndpointSecureUri };
                if (rev != null)
                {
                    if (rev.Mirror.Enabled && !string.IsNullOrEmpty(rev.Mirror.RootPath)) restrictedRoots.Add(rev.Mirror.RootPath);
                    foreach (var src in rev.SourceRoots) restrictedRoots.Add(src.Path);
                }
                if (snap != null)
                {
                    foreach (var p in snap.Paths.Where(x => !string.IsNullOrWhiteSpace(x))) restrictedRoots.Add(p);
                }

                if (!_pathValidator.IsPathSafeForRestoreTarget(targetDir, restrictedRoots, out var reason))
                {
                    return new IpcResponseEnvelope(request.RequestId, false, null, "UNSAFE_RESTORE_TARGET", reason, null);
                }

                var plan = new RestorePlan(
                    PlanId: $"rplan_{Guid.NewGuid().ToString("N")[..8]}",
                    SnapshotId: snapshotId,
                    SelectedPaths: snap?.Paths ?? new List<string>(),
                    TargetDirectory: targetDir,
                    EstimatedBytes: snap?.LogicalBytes ?? 0,
                    Status: "PREVIEW",
                    VerificationResult: null
                );

                return new IpcResponseEnvelope(request.RequestId, true, null, null, "Restore plan verified successfully.", JsonSerializer.Serialize(plan));
            }

            case IpcCommands.ExecuteRestore:
            {
                using var doc = JsonDocument.Parse(request.PayloadJson);
                var jobId = doc.RootElement.TryGetProperty("job_id", out var jEl) ? jEl.GetString() ?? "" : "";
                var repositoryId = doc.RootElement.TryGetProperty("repository_id", out var rEl) ? rEl.GetString() : null;
                var snapshotId = doc.RootElement.GetProperty("snapshot_id").GetString()
                                 ?? throw new ArgumentException("Required parameter 'snapshot_id' is missing.");
                var targetDir = doc.RootElement.GetProperty("target_directory").GetString()
                                ?? throw new ArgumentException("Required parameter 'target_directory' is missing.");

                if (string.IsNullOrWhiteSpace(jobId) && string.IsNullOrWhiteSpace(repositoryId) && string.IsNullOrWhiteSpace(snapshotId))
                {
                    throw new ArgumentException("Either 'job_id' or 'repository_id' with 'snapshot_id' is required.");
                }

                List<string>? selectedPaths = null;
                if (doc.RootElement.TryGetProperty("selected_paths", out var spEl) && spEl.ValueKind == JsonValueKind.Array)
                {
                    selectedPaths = spEl.EnumerateArray()
                        .Select(e => e.GetString() ?? string.Empty)
                        .Where(s => !string.IsNullOrWhiteSpace(s))
                        .ToList();
                }
                else if (doc.RootElement.TryGetProperty("include_paths", out var ipEl) && ipEl.ValueKind == JsonValueKind.Array)
                {
                    selectedPaths = ipEl.EnumerateArray()
                        .Select(e => e.GetString() ?? string.Empty)
                        .Where(s => !string.IsNullOrWhiteSpace(s))
                        .ToList();
                }

                var opKey = !string.IsNullOrWhiteSpace(jobId) ? jobId : (repositoryId ?? snapshotId);
                _logger.LogInformation("Received ExecuteRestore command via IPC for job {JobId}, repo {RepoId}, target {TargetDir}.", jobId, repositoryId ?? "-", targetDir);

                using var opCts = new CancellationTokenSource();
                _activeOperations[$"restore:{opKey}"] = opCts;
                if (!string.IsNullOrWhiteSpace(assignedOperationId))
                {
                    _activeOperations[assignedOperationId] = opCts;
                }
                string? startedOpId = assignedOperationId;

                OperationRecord opRecord;
                await _orchestratorLock.WaitAsync(opCts.Token);
                try
                {
                    opRecord = await _orchestrator.ExecuteRestoreJobAsync(
                        jobId,
                        snapshotId,
                        targetDir,
                        onProgress: null,
                        ct: opCts.Token,
                        onOperationStarted: opId =>
                        {
                            startedOpId = opId;
                            _activeOperations[opId] = opCts;
                        },
                        includePaths: selectedPaths,
                        overrideOperationId: assignedOperationId,
                        repositoryId: repositoryId);
                }
                finally
                {
                    if (startedOpId != null) _activeOperations.TryRemove(startedOpId, out _);
                    _activeOperations.TryRemove($"restore:{opKey}", out _);
                    _orchestratorLock.Release();
                }

                return new IpcResponseEnvelope(
                    RequestId: request.RequestId,
                    Accepted: opRecord.State == OperationState.Success,
                    OperationId: opRecord.OperationId,
                    ErrorCode: opRecord.State == OperationState.Cancelled ? "OPERATION_CANCELLED" :
                               opRecord.State != OperationState.Success ? "RESTORE_FAILED" : null,
                    Message: $"Restore operation {opRecord.OperationId} finished with status {opRecord.State}.",
                    DetailsJson: JsonSerializer.Serialize(opRecord)
                );
            }

            case IpcCommands.TestConnection:
            {
                using var doc = JsonDocument.Parse(request.PayloadJson);
                var kindInt = doc.RootElement.GetProperty("backend_kind").GetInt32();
                var backendKind = (BackendKind)kindInt;
                var configJson = doc.RootElement.GetProperty("backend_config_json").GetRawText();
                var cfg = BackendConfigJsonHelper.DeserializeConfig(backendKind, configJson);
                if (cfg == null)
                {
                    return new IpcResponseEnvelope(request.RequestId, false, null, "INVALID_BACKEND_CONFIG", "Invalid backend configuration.", null);
                }

                var creds = new Dictionary<string, string>();
                if (doc.RootElement.TryGetProperty("credentials", out var cEl) && cEl.ValueKind == JsonValueKind.Object)
                {
                    creds = JsonSerializer.Deserialize<Dictionary<string, string>>(cEl.GetRawText()) ?? new();
                }

                var wizardSvc = new BackendWizardService(new BackendUriBuilder());
                var testRes = await wizardSvc.TestConnectionAsync(cfg, creds);
                return new IpcResponseEnvelope(
                    RequestId: request.RequestId,
                    Accepted: testRes.Status == BackendTestStatus.Success,
                    OperationId: null,
                    ErrorCode: testRes.Status == BackendTestStatus.PendingExternalValidation ? "PENDING_EXTERNAL_VALIDATION" :
                               testRes.Status == BackendTestStatus.Failed ? "CONNECTION_TEST_FAILED" : null,
                    Message: testRes.Message,
                    DetailsJson: JsonSerializer.Serialize(testRes)
                );
            }

            case IpcCommands.PreviewCleanup:
            {
                using var doc = JsonDocument.Parse(request.PayloadJson);
                var jobId = doc.RootElement.GetProperty("job_id").GetString() ?? "";
                var job = await _store.GetJobAsync(jobId);
                var rev = await _store.GetLatestJobRevisionAsync(jobId);
                var repo = job != null ? await _store.GetRepositoryAsync(job.RepositoryId) : null;

                if (job == null || rev == null || repo == null)
                {
                    return new IpcResponseEnvelope(request.RequestId, false, null, "JOB_NOT_FOUND", $"Job '{jobId}' not found.", null);
                }

                var plan = await _orchestrator.PreviewRetentionPolicyAsync(repo, jobId, rev.Retention);
                return new IpcResponseEnvelope(request.RequestId, true, null, null, plan.Reason, JsonSerializer.Serialize(plan));
            }

            case IpcCommands.CommitCleanup:
            {
                using var doc = JsonDocument.Parse(request.PayloadJson);
                var planId = doc.RootElement.GetProperty("plan_id").GetString() ?? "";
                bool executePrune = doc.RootElement.TryGetProperty("prune", out var prEl) && prEl.GetBoolean();
                bool forceConfirm = doc.RootElement.TryGetProperty("force_confirm", out var fcEl) && fcEl.GetBoolean();

                var plan = await _store.GetCleanupPlanAsync(planId);
                if (plan == null)
                {
                    return new IpcResponseEnvelope(request.RequestId, false, null, "PLAN_NOT_FOUND", $"Cleanup plan '{planId}' not found.", null);
                }

                if (plan.Status == "HELD_FOR_REVIEW" && !forceConfirm)
                {
                    return new IpcResponseEnvelope(request.RequestId, false, null, "CLEANUP_HELD_FOR_REVIEW",
                        "Cleanup held (>50% of snapshots). Pass explicit confirmation 'force_confirm=true' to proceed.", null);
                }

                var repo = await _store.GetRepositoryAsync(plan.RepositoryId);
                if (repo == null)
                {
                    return new IpcResponseEnvelope(request.RequestId, false, null, "REPO_NOT_FOUND", "Associated repository not found.", null);
                }

                if (repo.CapabilitiesJson.Contains("\"IsAppendOnly\":true", StringComparison.OrdinalIgnoreCase))
                {
                    return new IpcResponseEnvelope(request.RequestId, false, null, "APPEND_ONLY_FORBIDDEN",
                        "Repository is in Append-Only mode: snapshot deletion is prohibited.", null);
                }

                var (password, envVars) = _orchestrator.ResolveRepositorySecrets(repo);
                await _orchestratorLock.WaitAsync();
                try
                {
                    if (plan.TargetSnapshotIds.Count > 0)
                    {
                        var forgetRes = await _engine.ForgetAndPruneAsync(repo.EndpointSecureUri, password, plan.TargetSnapshotIds, executePrune, envVars);
                        if (forgetRes.TerminalState != OperationState.Success)
                        {
                            return new IpcResponseEnvelope(request.RequestId, false, null, "CLEANUP_FAILED",
                                forgetRes.ErrorMessage ?? "Failed to execute forget/prune.", JsonSerializer.Serialize(forgetRes));
                        }

                        foreach (var sid in plan.TargetSnapshotIds)
                        {
                            await _store.DeleteSnapshotAsync(sid);
                        }
                    }

                    var committed = plan with { Status = "COMMITTED", ApprovedAtUtc = DateTime.UtcNow };
                    await _store.SaveCleanupPlanAsync(committed);
                    await RecordRepositorySizeObservationAsync(repo, CancellationToken.None);

                    return new IpcResponseEnvelope(request.RequestId, true, null, null,
                        $"Cleanup completed for {plan.TargetSnapshotIds.Count} snapshot(s).", JsonSerializer.Serialize(committed));
                }
                finally
                {
                    _orchestratorLock.Release();
                }
            }

            case IpcCommands.CheckRepository:
            {
                using var doc = JsonDocument.Parse(request.PayloadJson);
                var repoId = doc.RootElement.GetProperty("repository_id").GetString() ?? "";
                bool readSubset = doc.RootElement.TryGetProperty("read_data_subset", out var rsEl) && rsEl.GetBoolean();

                var repo = await _store.GetRepositoryAsync(repoId);
                if (repo == null)
                {
                    return new IpcResponseEnvelope(request.RequestId, false, null, "REPO_NOT_FOUND", $"Repository '{repoId}' not found.", null);
                }

                await _orchestratorLock.WaitAsync();
                try
                {
                    var opRec = await _orchestrator.ExecuteCheckRepositoryAsync(repo, readSubset);
                    return new IpcResponseEnvelope(
                        RequestId: request.RequestId,
                        Accepted: opRec.State == OperationState.Success,
                        OperationId: opRec.OperationId,
                        ErrorCode: opRec.State != OperationState.Success ? "CHECK_FAILED" : null,
                        Message: $"Repository integrity check finished with status {opRec.State}.",
                        DetailsJson: JsonSerializer.Serialize(opRec)
                    );
                }
                finally
                {
                    _orchestratorLock.Release();
                }
            }

            case IpcCommands.ExportReport:
            {
                int rangeDays = 7;
                string timezoneId = "Asia/Jakarta";
                if (!string.IsNullOrWhiteSpace(request.PayloadJson) && request.PayloadJson.TrimStart().StartsWith("{"))
                {
                    using var doc = JsonDocument.Parse(request.PayloadJson);
                    if (doc.RootElement.TryGetProperty("range_days", out var rd) && rd.ValueKind == JsonValueKind.Number) rangeDays = rd.GetInt32();
                    if (doc.RootElement.TryGetProperty("timezone_id", out var tz) && tz.ValueKind == JsonValueKind.String) timezoneId = tz.GetString() ?? "Asia/Jakarta";
                }

                Directory.CreateDirectory(_paths.ReportsDirectory);
                var generator = new WeeklyReportGenerator(_store, _paths.ReportsDirectory);
                var endUtc = DateTime.UtcNow;
                var startUtc = endUtc.AddDays(-Math.Clamp(rangeDays, 1, 90));
                var (txtPath, jsonPath, sha256) = await generator.GenerateReportAsync(startUtc, endUtc, timezoneId);

                return new IpcResponseEnvelope(
                    RequestId: request.RequestId,
                    Accepted: true,
                    OperationId: null,
                    ErrorCode: null,
                    Message: $"Report exported to '{Path.GetFileName(txtPath)}'.",
                    DetailsJson: JsonSerializer.Serialize(new { TxtPath = txtPath, JsonPath = jsonPath, Sha256 = sha256 })
                );
            }

            case IpcCommands.ExportDiagnostics:
            {
                Directory.CreateDirectory(_paths.ExportsDirectory);
                var bundle = await new AnalyticsAggregator(_store).ComputeAsync(new AnalyticsQueryOptions(RangeDays: 30));
                var repos = await _store.ListRepositoriesAsync();
                var scrubbedRepos = repos.Select(r => new
                {
                    r.RepositoryId,
                    r.Name,
                    BackendKind = r.BackendKind.ToString(),
                    EndpointSecureUri = _redactor.RedactUri(r.EndpointSecureUri),
                    r.ObservedSizeBytes,
                    r.ObservedAtUtc
                }).ToList();

                var diagObj = new
                {
                    ExportedAtUtc = DateTime.UtcNow,
                    InstallationId = _installationId,
                    OwnerSid = _ownerSid,
                    EnginePath = _redactor.Redact(_engine.EnginePath),
                    ExpectedEngineSha256 = _engine.ExpectedSha256,
                    Repositories = scrubbedRepos,
                    AnalyticsSummary = new
                    {
                        bundle.ExpectedOccurrences,
                        bundle.SuccessCount,
                        bundle.PartialCount,
                        bundle.FailedCount,
                        bundle.MissedCount,
                        bundle.LongestRpoSummary
                    }
                };

                var diagPath = Path.Combine(_paths.ExportsDirectory, $"diagnostics_{DateTime.UtcNow:yyyyMMdd_HHmmss}.json");
                var jsonText = _redactor.Redact(JsonSerializer.Serialize(diagObj, new JsonSerializerOptions { WriteIndented = true }));
                await File.WriteAllTextAsync(diagPath, jsonText);

                return new IpcResponseEnvelope(
                    RequestId: request.RequestId,
                    Accepted: true,
                    OperationId: null,
                    ErrorCode: null,
                    Message: $"Redacted diagnostics bundle exported to '{Path.GetFileName(diagPath)}'.",
                    DetailsJson: JsonSerializer.Serialize(new { DiagnosticsPath = diagPath })
                );
            }

            case IpcCommands.DeleteJob:
            {
                using var doc = JsonDocument.Parse(request.PayloadJson);
                var jobId = doc.RootElement.TryGetProperty("job_id", out var jidEl) ? jidEl.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(jobId))
                {
                    return new IpcResponseEnvelope(request.RequestId, false, null, "INVALID_JOB_ID", "Backup plan ID cannot be empty.", null);
                }

                var ops = await _store.ListOperationsAsync(100);
                bool hasRunningOp = ops.Any(o => o.JobId == jobId && o.State == OperationState.Running);
                if (hasRunningOp)
                {
                    return new IpcResponseEnvelope(request.RequestId, false, null, "JOB_IN_USE",
                        "Cannot delete this backup plan while a backup or restore operation is currently running.", null);
                }

                var removed = await _store.DeleteJobAsync(jobId);
                if (!removed)
                {
                    return new IpcResponseEnvelope(request.RequestId, false, null, "JOB_NOT_FOUND", $"Backup plan '{jobId}' was not found.", null);
                }

                _vault.DeleteSecret($"src_{jobId}");

                _logger.LogInformation("Backup plan {JobId} deleted via IPC (historical snapshots remain preserved in storage).", jobId);
                return new IpcResponseEnvelope(request.RequestId, true, null, null,
                    "Backup plan removed from schedule. Existing snapshots in storage remain untouched.", null);
            }

            case IpcCommands.DeleteRepository:
            {
                using var doc = JsonDocument.Parse(request.PayloadJson);
                var repoId = doc.RootElement.TryGetProperty("repository_id", out var ridEl) ? ridEl.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(repoId))
                {
                    return new IpcResponseEnvelope(request.RequestId, false, null, "INVALID_REPO_ID", "Storage location ID cannot be empty.", null);
                }

                var repo = await _store.GetRepositoryAsync(repoId);
                if (repo == null)
                {
                    return new IpcResponseEnvelope(request.RequestId, false, null, "REPO_NOT_FOUND", $"Storage location '{repoId}' was not found.", null);
                }

                try
                {
                    var deleted = await _store.DeleteRepositoryAsync(repoId);
                    if (!deleted)
                    {
                        return new IpcResponseEnvelope(request.RequestId, false, null, "REPO_NOT_FOUND", $"Storage location '{repoId}' was not found.", null);
                    }
                }
                catch (InvalidOperationException inUseEx)
                {
                    return new IpcResponseEnvelope(request.RequestId, false, null, "REPO_IN_USE", inUseEx.Message, null);
                }

                if (!string.IsNullOrWhiteSpace(repo.CredentialRef))
                {
                    _vault.DeleteSecret(repo.CredentialRef);
                }
                _vault.DeleteSecret($"pass_{repoId}");
                _vault.DeleteSecret($"cred_{repoId}");

                _logger.LogInformation("Storage location {RepoId} unlinked via IPC (backup data files on disk preserved).", repoId);
                return new IpcResponseEnvelope(request.RequestId, true, null, null,
                    $"Storage location '{repo.Name}' removed from configuration. Your backup files on disk/cloud were not deleted.", null);
            }

            case IpcCommands.UnlockRepository:
            {
                using var doc = JsonDocument.Parse(request.PayloadJson);
                var repoId = doc.RootElement.TryGetProperty("repository_id", out var rEl) ? rEl.GetString() ?? "" : "";
                var repo = await _store.GetRepositoryAsync(repoId);
                if (repo == null)
                {
                    return new IpcResponseEnvelope(request.RequestId, false, null, "REPO_NOT_FOUND", $"Storage '{repoId}' was not found.", null);
                }

                if (!_activeOperations.IsEmpty)
                {
                    return new IpcResponseEnvelope(request.RequestId, false, null, "OPERATION_IN_PROGRESS",
                        "Wait for active backups to finish before unlocking storage.", null);
                }

                var (password, envVars) = _orchestrator.ResolveRepositorySecrets(repo);
                var unlockRes = await _engine.UnlockRepositoryAsync(repo.EndpointSecureUri, password, envVars);
                return new IpcResponseEnvelope(
                    RequestId: request.RequestId,
                    Accepted: unlockRes.TerminalState == OperationState.Success,
                    OperationId: null,
                    ErrorCode: unlockRes.TerminalState == OperationState.Success ? null : "UNLOCK_FAILED",
                    Message: unlockRes.TerminalState == OperationState.Success
                        ? $"Stale locks cleared on '{repo.Name}'."
                        : $"Unlock failed: {_redactor.Redact(unlockRes.ErrorMessage ?? "Unknown error")}",
                    DetailsJson: null
                );
            }

            case IpcCommands.SyncSnapshots:
            {
                using var doc = JsonDocument.Parse(request.PayloadJson);
                var repoId = doc.RootElement.TryGetProperty("repository_id", out var rEl) ? rEl.GetString() ?? "" : "";
                var repo = await _store.GetRepositoryAsync(repoId);
                if (repo == null)
                {
                    return new IpcResponseEnvelope(request.RequestId, false, null, "REPO_NOT_FOUND", $"Storage '{repoId}' was not found.", null);
                }

                var (password, envVars) = _orchestrator.ResolveRepositorySecrets(repo);
                var remoteSnaps = await _engine.ListSnapshotsAsync(repo.EndpointSecureUri, password, envVars: envVars);
                var existingIds = (await _store.ListSnapshotsAsync(repo.RepositoryId))
                    .Select(s => s.SnapshotId)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var repoJobs = (await _store.ListJobsAsync())
                    .Where(j => string.Equals(j.RepositoryId, repo.RepositoryId, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                int addedCount = 0;
                foreach (var rs in remoteSnaps)
                {
                    if (existingIds.Contains(rs.Id)) continue;
                    var tagJob = rs.Tags
                        .FirstOrDefault(t => t.StartsWith("job:", StringComparison.OrdinalIgnoreCase))?[4..]
                        ?? (repoJobs.Count == 1 ? repoJobs[0].JobId : string.Empty);

                    var rec = new SnapshotRecord(
                        SnapshotId: rs.Id,
                        RepositoryId: repo.RepositoryId,
                        JobId: tagJob,
                        SnapshotTimeUtc: rs.Time.ToUniversalTime(),
                        Paths: rs.Paths,
                        Tags: rs.Tags,
                        SummaryJson: "{}",
                        IsManaged: true,
                        LogicalBytes: 0,
                        PackedAddedBytes: 0,
                        OperationId: null,
                        ScopeRevisionId: null,
                        CompletenessStatus: "complete",
                        CapturedAtUtc: rs.Time.ToUniversalTime(),
                        IsRemoved: false);
                    await _store.SaveSnapshotAsync(rec);
                    addedCount++;
                }

                await RecordRepositorySizeObservationAsync(repo, CancellationToken.None);
                var syncMsg = addedCount == 0
                    ? $"Storage '{repo.Name}' is up to date ({remoteSnaps.Count} versions)."
                    : $"Synced {addedCount} {(addedCount == 1 ? "version" : "versions")} from '{repo.Name}'.";
                return new IpcResponseEnvelope(
                    RequestId: request.RequestId,
                    Accepted: true,
                    OperationId: null,
                    ErrorCode: null,
                    Message: syncMsg,
                    DetailsJson: JsonSerializer.Serialize(new { Added = addedCount, Total = remoteSnaps.Count })
                );
            }

            case IpcCommands.GetWebhookSettings:
            {
                var cfg = LoadWebhookConfig();
                return new IpcResponseEnvelope(request.RequestId, true, null, null, "OK", JsonSerializer.Serialize(cfg));
            }

            case IpcCommands.SaveWebhookSettings:
            {
                using var doc = JsonDocument.Parse(request.PayloadJson);
                var enabled = doc.RootElement.TryGetProperty("enabled", out var eEl) && eEl.ValueKind == JsonValueKind.True;
                var url = doc.RootElement.TryGetProperty("url", out var uEl) ? uEl.GetString()?.Trim() ?? "" : "";
                var onFail = !doc.RootElement.TryGetProperty("notify_on_failure", out var fEl) || fEl.ValueKind == JsonValueKind.True;
                var onSuccess = doc.RootElement.TryGetProperty("notify_on_success", out var sEl) && sEl.ValueKind == JsonValueKind.True;

                if (enabled && !IsAllowedWebhookUrl(url))
                {
                    return new IpcResponseEnvelope(request.RequestId, false, null, "INVALID_WEBHOOK_URL",
                        "Enter a valid https:// webhook URL.", null);
                }

                var cfg = new WebhookNotificationConfig(enabled, url, onFail, onSuccess);
                _vault.StoreSecret(JsonSerializer.Serialize(cfg), WebhookConfigVaultKey);
                return new IpcResponseEnvelope(request.RequestId, true, null, null,
                    enabled ? "Webhook notifications saved." : "Webhook notifications disabled.",
                    JsonSerializer.Serialize(cfg));
            }

            case IpcCommands.TestWebhook:
            {
                using var doc = JsonDocument.Parse(request.PayloadJson);
                var url = doc.RootElement.TryGetProperty("url", out var uEl) ? uEl.GetString()?.Trim() ?? "" : "";
                if (string.IsNullOrWhiteSpace(url)) url = LoadWebhookConfig().Url;
                var (ok, msg) = await PostWebhookPayloadAsync(url, new
                {
                    app = "Restic Desktop",
                    @event = "test",
                    task = "Test notification",
                    status = "OK",
                    summary = "Webhook test from Restic Desktop.",
                    timestamp_utc = DateTime.UtcNow.ToString("o")
                }, CancellationToken.None);
                return new IpcResponseEnvelope(request.RequestId, ok, null, ok ? null : "WEBHOOK_FAILED", msg, null);
            }

            case IpcCommands.ExportRecoveryKit:
            {
                using var doc = JsonDocument.Parse(request.PayloadJson);
                var exportPassword = doc.RootElement.TryGetProperty("export_password", out var pwdEl) ? pwdEl.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(exportPassword) || exportPassword.Length < 4)
                {
                    return new IpcResponseEnvelope(request.RequestId, false, null, "INVALID_RECOVERY_PASSWORD",
                        "Please provide a recovery kit protection password (at least 4 characters).", null);
                }

                var repos = await _store.ListRepositoriesAsync();
                var jobs = await _store.ListJobsAsync();
                var revisions = new List<JobRevision>();
                var passDict = new Dictionary<string, string>();
                var providerDict = new Dictionary<string, string>();
                var sourceDict = new Dictionary<string, string>();

                foreach (var repo in repos)
                {
                    var passKey = !string.IsNullOrWhiteSpace(repo.CredentialRef) ? repo.CredentialRef : $"pass_{repo.RepositoryId}";
                    var passVal = _vault.RetrieveSecret(passKey);
                    if (!string.IsNullOrEmpty(passVal))
                    {
                        passDict[passKey] = passVal;
                    }

                    var credKey = ExtractBackendCredentialsRef(repo.CapabilitiesJson) ?? $"cred_{repo.RepositoryId}";
                    var credVal = _vault.RetrieveSecret(credKey);
                    if (!string.IsNullOrEmpty(credVal))
                    {
                        providerDict[credKey] = credVal;
                    }
                }

                foreach (var job in jobs)
                {
                    var rev = await _store.GetLatestJobRevisionAsync(job.JobId);
                    if (rev != null) revisions.Add(rev);

                    var srcKey = $"src_{job.JobId}";
                    var srcVal = _vault.RetrieveSecret(srcKey);
                    if (!string.IsNullOrEmpty(srcVal))
                    {
                        sourceDict[srcKey] = srcVal;
                    }
                }

                var kitData = new RecoveryKitData
                {
                    InstallationId = _installationId,
                    ExportedAtUtc = DateTime.UtcNow,
                    RepositoriesAndPassphrases = passDict,
                    ProviderSecrets = providerDict,
                    Repositories = repos,
                    Jobs = jobs,
                    JobRevisions = revisions,
                    SourceSecrets = sourceDict
                };

                var packageJson = RecoveryKitManager.ExportRecoveryKitJson(kitData, exportPassword);
                _logger.LogInformation("Encrypted Recovery Kit generated for {RepoCount} storage location(s) and {JobCount} task(s).", repos.Count, jobs.Count);

                return new IpcResponseEnvelope(
                    RequestId: request.RequestId,
                    Accepted: true,
                    OperationId: null,
                    ErrorCode: null,
                    Message: $"Recovery Kit ready · {repos.Count} storage · {jobs.Count} tasks",
                    DetailsJson: JsonSerializer.Serialize(new { PackageJson = packageJson, RepositoryCount = repos.Count, JobCount = jobs.Count })
                );
            }

            case IpcCommands.ImportRecoveryKit:
            {
                using var doc = JsonDocument.Parse(request.PayloadJson);
                var packageJson = doc.RootElement.TryGetProperty("package_json", out var pkgEl) ? pkgEl.GetString() ?? "" : "";
                var importPassword = doc.RootElement.TryGetProperty("import_password", out var pwdEl) ? pwdEl.GetString() ?? "" : "";

                if (string.IsNullOrWhiteSpace(packageJson) || string.IsNullOrWhiteSpace(importPassword))
                {
                    return new IpcResponseEnvelope(request.RequestId, false, null, "INVALID_RECOVERY_KIT",
                        "Recovery Kit file content and password are required.", null);
                }

                RecoveryKitData restored;
                try
                {
                    restored = RecoveryKitManager.ImportRecoveryKitJson(packageJson, importPassword);
                }
                catch (Exception ex) when (ex is CryptographicException or FormatException or JsonException or ArgumentException)
                {
                    return new IpcResponseEnvelope(request.RequestId, false, null, "INVALID_RECOVERY_KIT",
                        "Could not unlock Recovery Kit. Verify the password is correct and the file is intact.", null);
                }

                // Preflight 1: Inspect existing repositories & protected credential keys BEFORE modifying vault or DB.
                var existingRepos = await _store.ListRepositoriesAsync();
                var existingRepoById = existingRepos.ToDictionary(r => r.RepositoryId, StringComparer.OrdinalIgnoreCase);
                var activeProtectedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var existing in existingRepos)
                {
                    activeProtectedKeys.Add($"pass_{existing.RepositoryId}");
                    activeProtectedKeys.Add($"cred_{existing.RepositoryId}");
                    if (!string.IsNullOrWhiteSpace(existing.CredentialRef))
                    {
                        activeProtectedKeys.Add(existing.CredentialRef);
                    }
                    var credRef = ExtractBackendCredentialsRef(existing.CapabilitiesJson);
                    if (!string.IsNullOrWhiteSpace(credRef))
                    {
                        activeProtectedKeys.Add(credRef);
                    }
                }

                // Preflight 2: Reject any repository ID collisions in the kit.
                var reposToImport = restored.Repositories ?? new List<RepositoryConfig>();
                var kitRepoIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var kitReferencedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var repo in reposToImport)
                {
                    if (string.IsNullOrWhiteSpace(repo.RepositoryId) || !kitRepoIds.Add(repo.RepositoryId))
                    {
                        return new IpcResponseEnvelope(request.RequestId, false, null, "INVALID_RECOVERY_KIT",
                            "Recovery Kit contains an empty or duplicate repository identifier.", null);
                    }

                    if (existingRepoById.TryGetValue(repo.RepositoryId, out var existing))
                    {
                        return new IpcResponseEnvelope(request.RequestId, false, null, "RECOVERY_KIT_CONFLICT",
                            $"Import blocked: storage location '{repo.RepositoryId}' ({existing.Name}) already exists on this PC. Vault keys were not modified.", null);
                    }

                    kitReferencedKeys.Add($"pass_{repo.RepositoryId}");
                    kitReferencedKeys.Add($"cred_{repo.RepositoryId}");
                    if (!string.IsNullOrWhiteSpace(repo.CredentialRef))
                    {
                        kitReferencedKeys.Add(repo.CredentialRef);
                    }
                    var kitCredRef = ExtractBackendCredentialsRef(repo.CapabilitiesJson);
                    if (!string.IsNullOrWhiteSpace(kitCredRef))
                    {
                        kitReferencedKeys.Add(kitCredRef);
                    }
                }

                // Preflight 3: Validate write eligibility, collision absence, and format for EVERY credential before writing any secret.
                var plannedSecrets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var rawPassEntries = restored.RepositoriesAndPassphrases ?? new Dictionary<string, string>();
                var rawProvEntries = restored.ProviderSecrets ?? new Dictionary<string, string>();
                foreach (var kv in rawPassEntries.Concat(rawProvEntries))
                {
                    if (string.IsNullOrWhiteSpace(kv.Key) || string.IsNullOrEmpty(kv.Value))
                    {
                        return new IpcResponseEnvelope(request.RequestId, false, null, "INVALID_RECOVERY_KIT",
                            "Recovery Kit contains an invalid empty credential key or secret value.", null);
                    }

                    if (plannedSecrets.TryGetValue(kv.Key, out var priorVal) && !string.Equals(priorVal, kv.Value, StringComparison.Ordinal))
                    {
                        return new IpcResponseEnvelope(request.RequestId, false, null, "INVALID_RECOVERY_KIT",
                            $"Recovery Kit contains conflicting values for credential '{kv.Key}'.", null);
                    }

                    bool hasPrefix = kv.Key.StartsWith("pass_", StringComparison.OrdinalIgnoreCase) ||
                                     kv.Key.StartsWith("cred_", StringComparison.OrdinalIgnoreCase);
                    var keyRepoSuffix = hasPrefix && kv.Key.Length > 5 ? kv.Key[5..] : null;

                    if (activeProtectedKeys.Contains(kv.Key) ||
                        (!string.IsNullOrWhiteSpace(keyRepoSuffix) && existingRepoById.ContainsKey(keyRepoSuffix)))
                    {
                        return new IpcResponseEnvelope(request.RequestId, false, null, "RECOVERY_KIT_CONFLICT",
                            $"Import blocked: credential key '{kv.Key}' belongs to an existing active repository. Vault keys were not modified.", null);
                    }

                    if (_vault.RetrieveSecret(kv.Key) != null)
                    {
                        return new IpcResponseEnvelope(request.RequestId, false, null, "RECOVERY_KIT_CONFLICT",
                            $"Import blocked: credential '{kv.Key}' already exists in Windows Vault. Remove the conflicting storage location first.", null);
                    }

                    bool isAuthorizedKey = kitReferencedKeys.Contains(kv.Key) ||
                                           (reposToImport.Count == 0 && !string.IsNullOrWhiteSpace(keyRepoSuffix));
                    if (!isAuthorizedKey)
                    {
                        return new IpcResponseEnvelope(request.RequestId, false, null, "INVALID_RECOVERY_KEY",
                            $"Import blocked: credential key '{kv.Key}' is not authorized by any repository entry in this Recovery Kit.", null);
                    }

                    plannedSecrets[kv.Key] = kv.Value;
                }

                // Preflight 4: Verify vault strict ACL & read/write readiness before mutating any secrets.
                if (_vault is DpapiCredentialVault dpapiVault)
                {
                    dpapiVault.VerifyWritable();
                }

                var writtenKeys = new List<string>();
                var savedRepoIds = new List<string>();
                var restoredJobCount = 0;
                try
                {
                    foreach (var kv in plannedSecrets)
                    {
                        _vault.StoreSecret(kv.Value, kv.Key);
                        writtenKeys.Add(kv.Key);
                    }

                    foreach (var repo in reposToImport)
                    {
                        await _store.SaveRepositoryAsync(repo);
                        savedRepoIds.Add(repo.RepositoryId);
                    }

                    // Restore tasks safely paused (Enabled = false) and non-colliding NAS source credentials
                    var existingJobIds = (await _store.ListJobsAsync())
                        .Select(j => j.JobId)
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var revByJobId = (restored.JobRevisions ?? new List<JobRevision>())
                        .GroupBy(r => r.JobId, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.OrderByDescending(r => r.EffectiveFromUtc).First(), StringComparer.OrdinalIgnoreCase);

                    foreach (var kitJob in restored.Jobs ?? new List<JobConfig>())
                    {
                        if (string.IsNullOrWhiteSpace(kitJob.JobId) || existingJobIds.Contains(kitJob.JobId)) continue;
                        if (!revByJobId.TryGetValue(kitJob.JobId, out var kitRev)) continue;

                        var pausedJob = kitJob with { Enabled = false };
                        var pausedRev = kitRev with { Schedule = kitRev.Schedule with { Kind = "paused" } };
                        await _store.SaveJobAsync(pausedJob, pausedRev);
                        restoredJobCount++;

                        var srcKey = $"src_{kitJob.JobId}";
                        if (restored.SourceSecrets != null &&
                            restored.SourceSecrets.TryGetValue(srcKey, out var srcSecret) &&
                            !string.IsNullOrWhiteSpace(srcSecret) &&
                            _vault.RetrieveSecret(srcKey) == null)
                        {
                            _vault.StoreSecret(srcSecret, srcKey);
                            writtenKeys.Add(srcKey);
                        }
                    }
                }
                catch
                {
                    foreach (var rid in savedRepoIds)
                    {
                        try { await _store.DeleteRepositoryAsync(rid); } catch { }
                    }
                    foreach (var key in writtenKeys)
                    {
                        try { _vault.DeleteSecret(key); } catch { }
                    }
                    throw;
                }

                _logger.LogInformation("Imported Recovery Kit: {Secrets} vault secret(s), {Repos} storage location(s), {Jobs} paused task(s) restored.", writtenKeys.Count, savedRepoIds.Count, restoredJobCount);
                return new IpcResponseEnvelope(
                    RequestId: request.RequestId,
                    Accepted: true,
                    OperationId: null,
                    ErrorCode: null,
                    Message: restoredJobCount > 0
                        ? $"Restored {savedRepoIds.Count} storage and {restoredJobCount} paused tasks."
                        : $"Recovery Kit restored {writtenKeys.Count} vault secret(s) and {savedRepoIds.Count} storage location(s).",
                    DetailsJson: JsonSerializer.Serialize(new { RestoredSecrets = writtenKeys.Count, RestoredRepositories = savedRepoIds.Count, RestoredJobs = restoredJobCount })
                );
            }

            case IpcCommands.GetTaskBoard:
            {
                var board = await BuildTaskBoardAsync();
                return new IpcResponseEnvelope(
                    RequestId: request.RequestId,
                    Accepted: true,
                    OperationId: null,
                    ErrorCode: null,
                    Message: $"Loaded {board.Tasks.Count} backup task(s).",
                    DetailsJson: JsonSerializer.Serialize(board)
                );
            }

            case IpcCommands.ListTaskHistory:
            {
                string? jobIdFilter = null;
                int rangeDays = 30;
                string resultFilter = "All";
                int page = 1;
                int pageSize = 50;

                if (!string.IsNullOrWhiteSpace(request.PayloadJson) && request.PayloadJson.TrimStart().StartsWith("{"))
                {
                    using var doc = JsonDocument.Parse(request.PayloadJson);
                    var r = doc.RootElement;
                    if (r.TryGetProperty("job_id", out var jEl) && jEl.ValueKind == JsonValueKind.String)
                        jobIdFilter = jEl.GetString();
                    if (r.TryGetProperty("range_days", out var rdEl) && rdEl.ValueKind == JsonValueKind.Number)
                        rangeDays = Math.Clamp(rdEl.GetInt32(), 1, 365);
                    if (r.TryGetProperty("result_filter", out var rfEl) && rfEl.ValueKind == JsonValueKind.String)
                        resultFilter = rfEl.GetString() ?? "All";
                    if (r.TryGetProperty("page", out var pEl) && pEl.ValueKind == JsonValueKind.Number)
                        page = Math.Max(1, pEl.GetInt32());
                    if (r.TryGetProperty("page_size", out var psEl) && psEl.ValueKind == JsonValueKind.Number)
                        pageSize = Math.Clamp(psEl.GetInt32(), 1, 200);
                }

                var historyPage = await BuildTaskHistoryPageAsync(jobIdFilter, rangeDays, resultFilter, page, pageSize);
                return new IpcResponseEnvelope(
                    RequestId: request.RequestId,
                    Accepted: true,
                    OperationId: null,
                    ErrorCode: null,
                    Message: $"Loaded {historyPage.Items.Count} of {historyPage.TotalCount} history entries.",
                    DetailsJson: JsonSerializer.Serialize(historyPage)
                );
            }

            case IpcCommands.Ping:
            {
                return new IpcResponseEnvelope(
                    RequestId: request.RequestId,
                    Accepted: true,
                    OperationId: null,
                    ErrorCode: null,
                    Message: "Worker service is responsive.",
                    DetailsJson: JsonSerializer.Serialize(new { Status = "ONLINE", Version = "1.0.0" })
                );
            }

            default:
            {
                _logger.LogWarning("Rejected unrecognized IPC command: '{Command}'", request.Command);
                return new IpcResponseEnvelope(
                    RequestId: request.RequestId,
                    Accepted: false,
                    OperationId: null,
                    ErrorCode: "UNSUPPORTED_COMMAND",
                    Message: $"Command '{request.Command}' is not supported by the worker service.",
                    DetailsJson: null
                );
            }
        }
    }

    private static string? ExtractBackendCredentialsRef(string? capabilitiesJson)
    {
        if (string.IsNullOrWhiteSpace(capabilitiesJson)) return null;
        try
        {
            using var capDoc = JsonDocument.Parse(capabilitiesJson);
            if (capDoc.RootElement.TryGetProperty("backend_credentials_ref", out var refEl) &&
                refEl.ValueKind == JsonValueKind.String)
            {
                return refEl.GetString();
            }
        }
        catch { }
        return null;
    }

    // Enrich the three read models only. Neither SQLite nor the original audit trail is modified.
    private readonly SemaphoreSlim _legacyGate = new(1, 1);
    private Dictionary<(string Job, string Snapshot), (string Op, string Status)>? _legacyEvidence;

    private async Task<List<SnapshotRecord>> ReadSnapshotViewAsync(string? repo, string? job, CancellationToken ct = default)
    {
        var rows = await _store.ListSnapshotsAsync(repo, job, ct);
        static bool NeedsEvidence(SnapshotRecord s) => s.IsManaged && !s.IsRemoved &&
            string.IsNullOrEmpty(s.OperationId) && string.IsNullOrEmpty(s.CompletenessStatus);
        if (!rows.Any(NeedsEvidence)) return rows;

        await _legacyGate.WaitAsync(ct);
        try
        {
            if (_legacyEvidence == null)
            {
                var links = new Dictionary<(string, string), (string, string)>();
                var ambiguous = new HashSet<(string, string)>();
                var ops = await _store.ListOperationsAsync(2000, ct);
                foreach (var op in ops.Where(o => o.OperationType == OperationType.Backup && o.EndedAtUtc != null))
                {
                    var phases = (await _store.ListOperationPhasesAsync(op.OperationId, ct))
                        .Where(p => p.PhaseName == PhaseName.Backup).ToList();
                    if (phases.Count != 1 || phases[0].EndedAtUtc == null) continue;
                    var status = phases[0].Result switch
                    {
                        PhaseResult.Success => "complete",
                        PhaseResult.Partial => "partial",
                        PhaseResult.Failed => "failed",
                        _ => null
                    };
                    if (status == null) continue;
                    var id = _auditWriter.ReadLegacySnapshotId(op, phases[0]);
                    if (id == null) continue;
                    var key = (op.JobId, id);
                    if (!links.TryAdd(key, (op.OperationId, status))) ambiguous.Add(key);
                }
                foreach (var key in ambiguous) links.Remove(key);
                _legacyEvidence = links;
            }
            return rows.Select(s => NeedsEvidence(s) && _legacyEvidence.TryGetValue((s.JobId, s.SnapshotId), out var link)
                ? s with { OperationId = link.Op, CompletenessStatus = link.Status } : s).ToList();
        }
        finally { _legacyGate.Release(); }
    }

    private async Task<TaskBoardResponseDto> BuildTaskBoardAsync(CancellationToken ct = default)
    {
        var nowUtc = DateTime.SpecifyKind(UtcNowProvider(), DateTimeKind.Utc);
        var jobs = await _store.ListJobsAsync(ct);
        var repos = await _store.ListRepositoriesAsync(ct);
        var repoById = repos.ToDictionary(r => r.RepositoryId, StringComparer.OrdinalIgnoreCase);

        var allSnaps = await ReadSnapshotViewAsync(null, null, ct);
        var opsWindowStart = nowUtc.AddDays(-35);
        var recentOps = await _store.ListOperationsRangeAsync(opsWindowStart, nowUtc.AddDays(1), null, limit: 2000, offset: 0, ct: ct);
        var recentPhases = await _store.ListRecentOperationPhasesAsync(opsWindowStart, ct);
        var recentOccs = await _store.ListOccurrencesAsync(nowUtc.AddDays(-30), nowUtc.AddDays(1), null, ct);
        var allCleanupPlans = await _store.ListCleanupPlansAsync(null, ct);

        var opsById = recentOps.ToDictionary(o => o.OperationId, StringComparer.OrdinalIgnoreCase);
        var phasesByOp = recentPhases
            .GroupBy(p => p.OperationId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderBy(p => p.StartedAtUtc).ToList(), StringComparer.OrdinalIgnoreCase);

        bool ownerEnrolled = !string.IsNullOrWhiteSpace(_ownerSid) && !_ownerSid.Equals("S-1-5-18", StringComparison.OrdinalIgnoreCase);
        var taskItems = new List<TaskBoardItemDto>(jobs.Count);

        foreach (var job in jobs)
        {
            var rev = await _store.GetLatestJobRevisionAsync(job.JobId, ct);
            repoById.TryGetValue(job.RepositoryId, out var repo);
            var sanitizedRepo = repo != null
                ? repo with { EndpointSecureUri = _redactor.RedactUri(repo.EndpointSecureUri) }
                : null;

            var nextRunUtc = AnalyticsAggregator.ComputeNextScheduledRunUtc(job, rev, nowUtc);

            // Backup operations only when deriving backup run status (ignore Check / Restore!)
            var jobBackupOps = recentOps
                .Where(o => string.Equals(o.JobId, job.JobId, StringComparison.OrdinalIgnoreCase) &&
                            o.OperationType == OperationType.Backup)
                .OrderByDescending(o => o.StartedAtUtc)
                .ToList();

            var activeOp = jobBackupOps.FirstOrDefault(o =>
                o.State == OperationState.Queued ||
                o.State == OperationState.Preflight ||
                o.State == OperationState.Running ||
                o.State == OperationState.Finalizing);

            TaskBoardActiveRunInfo? activeRunInfo = null;
            if (activeOp != null)
            {
                phasesByOp.TryGetValue(activeOp.OperationId, out var activePhases);
                var runningPhase = activePhases?.LastOrDefault(p => p.Result == PhaseResult.Running)
                                   ?? activePhases?.LastOrDefault();
                var completedBackupPhase = activePhases?.FirstOrDefault(p => p.PhaseName == PhaseName.Backup && p.Result == PhaseResult.Success);
                var activeSnap = allSnaps.FirstOrDefault(s =>
                    string.Equals(s.OperationId, activeOp.OperationId, StringComparison.OrdinalIgnoreCase));
                _liveProgress.TryGetValue(activeOp.OperationId, out var liveProg);
                activeRunInfo = new TaskBoardActiveRunInfo(
                    OperationId: activeOp.OperationId,
                    OperationType: activeOp.OperationType,
                    State: activeOp.State,
                    CurrentPhase: runningPhase?.PhaseName,
                    StartedAtUtc: activeOp.StartedAtUtc,
                    BackupCompletedAtUtc: completedBackupPhase?.EndedAtUtc,
                    SavedSnapshotId: activeSnap?.SnapshotId,
                    PercentDone: liveProg?.PercentDone,
                    BytesDone: liveProg?.BytesDone,
                    TotalBytes: liveProg?.TotalBytes,
                    FilesDone: liveProg?.FilesDone,
                    TotalFiles: liveProg?.TotalFiles,
                    SecondsRemaining: liveProg?.SecondsRemaining
                );
            }

            var jobSnaps = allSnaps
                .Where(s => string.Equals(s.JobId, job.JobId, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(s.RepositoryId, job.RepositoryId, StringComparison.OrdinalIgnoreCase) &&
                            s.IsManaged &&
                            !s.IsRemoved)
                .OrderByDescending(s => s.SnapshotTimeUtc)
                .ToList();

            SnapshotRecord? lastCompleteRec = null;
            SnapshotRecord? latestPartialRec = null;
            foreach (var s in jobSnaps)
            {
                var resolvedComp = ResolveSnapshotCompleteness(s, opsById, phasesByOp);
                if (lastCompleteRec == null && resolvedComp == "complete")
                {
                    lastCompleteRec = s;
                }
                if (latestPartialRec == null && resolvedComp == "partial")
                {
                    latestPartialRec = s;
                }
            }

            var lastCompleteDto = lastCompleteRec != null ? ToSnapshotSummary(lastCompleteRec, "complete") : null;
            var latestPartialDto = latestPartialRec != null &&
                                   (lastCompleteRec == null || latestPartialRec.SnapshotTimeUtc > lastCompleteRec.SnapshotTimeUtc)
                ? ToSnapshotSummary(latestPartialRec, "partial")
                : null;

            bool scopeChanged = false;
            if (rev != null && lastCompleteRec != null)
            {
                if (!string.IsNullOrWhiteSpace(lastCompleteRec.ScopeRevisionId))
                {
                    scopeChanged = !string.Equals(lastCompleteRec.ScopeRevisionId, rev.ScopeRevisionId, StringComparison.OrdinalIgnoreCase);
                }
                else
                {
                    scopeChanged = rev.EffectiveFromUtc > lastCompleteRec.SnapshotTimeUtc;
                }
            }

            var latestAttempt = jobBackupOps.FirstOrDefault();
            var sanitizedAttempt = latestAttempt != null
                ? latestAttempt with { ErrorSummary = latestAttempt.ErrorSummary != null ? _redactor.Redact(latestAttempt.ErrorSummary) : null }
                : null;
            var latestAttemptPhases = latestAttempt != null && phasesByOp.TryGetValue(latestAttempt.OperationId, out var lp)
                ? lp.Select(p => p with { ErrorDetails = p.ErrorDetails != null ? _redactor.Redact(p.ErrorDetails) : null }).ToList()
                : new List<OperationPhaseRecord>();

            // Committed mirror state (lightweight metadata check only; zero file enumeration)
            TaskBoardMirrorInfo mirrorInfo;
            if (rev != null && rev.Mirror.Enabled && !string.IsNullOrWhiteSpace(rev.Mirror.RootPath))
            {
                bool validLatest = MirrorManager.ValidatePublishedLatestPath(
                    rev.Mirror.RootPath,
                    job.JobId,
                    out var validatedLatestPath,
                    out var committedState,
                    out var isUnsafeLink,
                    out var valReason);

                committedState ??= MirrorManager.TryReadCommittedState(rev.Mirror.RootPath, job.JobId);
                DateTime? committedSnapTime = null;
                if (committedState != null && !string.IsNullOrWhiteSpace(committedState.SnapshotId))
                {
                    var matchedMirrorSnap = allSnaps.FirstOrDefault(s =>
                        string.Equals(s.RepositoryId, job.RepositoryId, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(s.SnapshotId, committedState.SnapshotId, StringComparison.OrdinalIgnoreCase));
                    committedSnapTime = matchedMirrorSnap?.CapturedAtUtc ?? matchedMirrorSnap?.SnapshotTimeUtc;
                }

                mirrorInfo = new TaskBoardMirrorInfo(
                    Enabled: true,
                    Required: rev.Mirror.Required,
                    ConfiguredRootPath: rev.Mirror.RootPath,
                    PublishedLatestPath: validLatest ? validatedLatestPath : null,
                    CommittedGenerationId: committedState?.GenerationId,
                    CommittedSnapshotId: committedState?.SnapshotId,
                    CommittedSnapshotTimeUtc: committedSnapTime,
                    PromotedAtUtc: committedState?.PromotedAtUtc,
                    PathExists: validLatest,
                    IsUnsafeLink: isUnsafeLink,
                    ValidationMessage: validLatest ? null : _redactor.Redact(valReason)
                );
            }
            else
            {
                mirrorInfo = new TaskBoardMirrorInfo(false, false, null, null, null, null, null, null, false, false, null);
            }

            // Only the latest plan describes the current decision. An empty or
            // completed plan must not revive a superseded deletion proposal.
            var latestCleanup = allCleanupPlans
                .Where(p => string.Equals(p.JobId, job.JobId, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(p.RepositoryId, job.RepositoryId, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(p => p.CreatedAtUtc).FirstOrDefault();
            var pendingCleanup = latestCleanup is { TargetSnapshotIds.Count: > 0 } &&
                (string.Equals(latestCleanup.Status, "HELD_FOR_REVIEW", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(latestCleanup.Status, "PROPOSED", StringComparison.OrdinalIgnoreCase))
                ? latestCleanup : null;

            var missedOccs = recentOccs
                .Where(o => string.Equals(o.JobId, job.JobId, StringComparison.OrdinalIgnoreCase) &&
                            o.Status == OccurrenceStatus.Missed)
                .OrderByDescending(o => o.ScheduledTimeUtc)
                .ToList();

            taskItems.Add(new TaskBoardItemDto(
                Job: job,
                Revision: rev,
                Repository: sanitizedRepo,
                NextScheduledRunUtc: nextRunUtc,
                ActiveRun: activeRunInfo,
                LastCompleteSnapshot: lastCompleteDto,
                LatestPartialSnapshot: latestPartialDto,
                LatestBackupAttempt: sanitizedAttempt,
                LatestBackupAttemptPhases: latestAttemptPhases,
                ScopeChangedSinceLastComplete: scopeChanged,
                Mirror: mirrorInfo,
                PendingOrHeldCleanupPlan: pendingCleanup,
                MissedCountLast30Days: missedOccs.Count,
                LatestMissedScheduledUtc: missedOccs.FirstOrDefault()?.ScheduledTimeUtc
            ));
        }

        return new TaskBoardResponseDto(nowUtc, taskItems, ownerEnrolled, repos.Count);
    }

    private async Task<TaskHistoryPageDto> BuildTaskHistoryPageAsync(
        string? jobIdFilter,
        int rangeDays,
        string resultFilter,
        int page,
        int pageSize,
        CancellationToken ct = default)
    {
        var nowUtc = DateTime.SpecifyKind(UtcNowProvider(), DateTimeKind.Utc);
        var fromUtc = nowUtc.AddDays(-rangeDays);

        var jobs = await _store.ListJobsAsync(ct);
        var repos = await _store.ListRepositoriesAsync(ct);
        var jobById = jobs.ToDictionary(j => j.JobId, StringComparer.OrdinalIgnoreCase);
        var repoById = repos.ToDictionary(r => r.RepositoryId, StringComparer.OrdinalIgnoreCase);
        var revByJob = new Dictionary<string, JobRevision?>(StringComparer.OrdinalIgnoreCase);
        foreach (var j in jobs)
        {
            revByJob[j.JobId] = await _store.GetLatestJobRevisionAsync(j.JobId, ct);
        }

        var occurrences = await _store.ListOccurrencesAsync(fromUtc, nowUtc.AddDays(1), string.IsNullOrWhiteSpace(jobIdFilter) ? null : jobIdFilter, ct);
        var operations = await _store.ListOperationsRangeAsync(fromUtc, nowUtc.AddDays(1), string.IsNullOrWhiteSpace(jobIdFilter) ? null : jobIdFilter, limit: 2000, offset: 0, ct: ct);
        var recentPhases = await _store.ListRecentOperationPhasesAsync(fromUtc.AddDays(-1), ct);
        var snapshots = await ReadSnapshotViewAsync(null, string.IsNullOrWhiteSpace(jobIdFilter) ? null : jobIdFilter, ct);
        var cleanupPlans = await _store.ListCleanupPlansAsync(string.IsNullOrWhiteSpace(jobIdFilter) ? null : jobIdFilter, ct);

        var opsById = operations.ToDictionary(o => o.OperationId, StringComparer.OrdinalIgnoreCase);
        var phasesByOp = recentPhases
            .GroupBy(p => p.OperationId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderBy(p => p.StartedAtUtc).ToList(), StringComparer.OrdinalIgnoreCase);
        var snapByOpId = snapshots
            .Where(s => !string.IsNullOrWhiteSpace(s.OperationId))
            .GroupBy(s => s.OperationId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(s => s.SnapshotTimeUtc).First(), StringComparer.OrdinalIgnoreCase);
        var opsByOcc = operations
            .Where(o => !string.IsNullOrWhiteSpace(o.OccurrenceId))
            .GroupBy(o => o.OccurrenceId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderBy(o => o.AttemptNumber).ThenBy(o => o.StartedAtUtc).ToList(), StringComparer.OrdinalIgnoreCase);
        var heldCleanupJobs = cleanupPlans
            .Where(p => string.Equals(p.Status, "HELD_FOR_REVIEW", StringComparison.OrdinalIgnoreCase))
            .Select(p => p.JobId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var entries = new List<TaskHistoryEntryDto>();
        var consumedOpIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Scheduled / Catch-up Occurrences (including Missed without operations!)
        foreach (var occ in occurrences)
        {
            jobById.TryGetValue(occ.JobId, out var job);
            revByJob.TryGetValue(occ.JobId, out var rev);
            var repo = job != null && repoById.TryGetValue(job.RepositoryId, out var r) ? r : null;
            var tzId = rev?.Schedule.TimezoneId ?? TimeZoneInfo.Local.Id;

            opsByOcc.TryGetValue(occ.OccurrenceId, out var occOps);
            occOps ??= new List<OperationRecord>();
            foreach (var op in occOps) consumedOpIds.Add(op.OperationId);

            var attemptDtos = occOps.Select(op => BuildAttemptDto(op, opsById, phasesByOp, snapByOpId)).ToList();
            var primaryAttempt = attemptDtos.LastOrDefault();

            var (resKind, resLabel, explanation) = ClassifyOccurrenceHistory(occ, primaryAttempt, heldCleanupJobs.Contains(occ.JobId));
            double? durationSec = primaryAttempt != null && primaryAttempt.EndedAtUtc.HasValue
                ? Math.Max(0, (primaryAttempt.EndedAtUtc.Value - primaryAttempt.StartedAtUtc).TotalSeconds)
                : null;

            entries.Add(new TaskHistoryEntryDto(
                EntryId: $"occ:{occ.OccurrenceId}",
                OccurrenceId: occ.OccurrenceId,
                JobId: occ.JobId,
                JobName: job?.DisplayName ?? occ.JobId,
                RepositoryId: job?.RepositoryId ?? string.Empty,
                RepositoryName: repo?.Name ?? job?.RepositoryId ?? string.Empty,
                TimezoneId: tzId,
                ScheduledTimeUtc: occ.ScheduledTimeUtc,
                StartedTimeUtc: primaryAttempt?.StartedAtUtc,
                EndedTimeUtc: primaryAttempt?.EndedAtUtc,
                TriggerKind: occ.OccurrenceType == OccurrenceType.Catchup ? "Catch-up" : "Scheduled",
                ResultKind: resKind,
                ResultLabel: resLabel,
                Explanation: _redactor.Redact(explanation),
                DurationSeconds: durationSec,
                ExitCode: primaryAttempt?.ExitCode,
                SnapshotId: primaryAttempt?.SnapshotId,
                SnapshotCompleteness: primaryAttempt?.SnapshotCompleteness,
                HasPendingCleanup: heldCleanupJobs.Contains(occ.JobId),
                Attempts: attemptDtos
            ));
        }

        // 2. Standalone Operations (Manual backups, Restores, Repository Checks, Maintenance)
        foreach (var op in operations)
        {
            if (consumedOpIds.Contains(op.OperationId)) continue;

            jobById.TryGetValue(op.JobId, out var job);
            revByJob.TryGetValue(op.JobId, out var rev);
            var repo = job != null && repoById.TryGetValue(job.RepositoryId, out var r) ? r : null;
            var tzId = rev?.Schedule.TimezoneId ?? TimeZoneInfo.Local.Id;

            var attemptDto = BuildAttemptDto(op, opsById, phasesByOp, snapByOpId);
            var trigger = op.OperationType switch
            {
                OperationType.Backup => "Manual",
                OperationType.Restore => "Restore",
                OperationType.Check => "Verification",
                _ => "Maintenance"
            };
            var (resKind, resLabel, explanation) = ClassifyStandaloneOperationHistory(op, attemptDto, heldCleanupJobs.Contains(op.JobId));
            double? durationSec = op.EndedAtUtc.HasValue
                ? Math.Max(0, (op.EndedAtUtc.Value - op.StartedAtUtc).TotalSeconds)
                : null;

            entries.Add(new TaskHistoryEntryDto(
                EntryId: $"op:{op.OperationId}",
                OccurrenceId: null,
                JobId: op.JobId,
                JobName: job?.DisplayName ?? op.JobId,
                RepositoryId: job?.RepositoryId ?? string.Empty,
                RepositoryName: repo?.Name ?? job?.RepositoryId ?? string.Empty,
                TimezoneId: tzId,
                ScheduledTimeUtc: null,
                StartedTimeUtc: op.StartedAtUtc,
                EndedTimeUtc: op.EndedAtUtc,
                TriggerKind: trigger,
                ResultKind: resKind,
                ResultLabel: resLabel,
                Explanation: _redactor.Redact(explanation),
                DurationSeconds: durationSec,
                ExitCode: op.ExitCode,
                SnapshotId: attemptDto.SnapshotId,
                SnapshotCompleteness: attemptDto.SnapshotCompleteness,
                HasPendingCleanup: heldCleanupJobs.Contains(op.JobId),
                Attempts: new List<TaskHistoryAttemptDto> { attemptDto }
            ));
        }

        // Filter & sort newest first
        var filtered = entries.Where(e => MatchesHistoryResultFilter(e, resultFilter))
            .OrderByDescending(e => e.StartedTimeUtc ?? e.ScheduledTimeUtc ?? DateTime.MinValue)
            .ThenByDescending(e => e.ScheduledTimeUtc ?? DateTime.MinValue)
            .ToList();

        int totalCount = filtered.Count;
        int skip = (page - 1) * pageSize;
        var pageItems = filtered.Skip(skip).Take(pageSize).ToList();
        bool hasMore = skip + pageItems.Count < totalCount;

        return new TaskHistoryPageDto(nowUtc, page, pageSize, totalCount, hasMore, pageItems);
    }

    private TaskHistoryAttemptDto BuildAttemptDto(
        OperationRecord op,
        Dictionary<string, OperationRecord> opsById,
        Dictionary<string, List<OperationPhaseRecord>> phasesByOp,
        Dictionary<string, SnapshotRecord> snapByOpId)
    {
        phasesByOp.TryGetValue(op.OperationId, out var rawPhases);
        var sanitizedPhases = (rawPhases ?? new List<OperationPhaseRecord>())
            .Select(p => p with { ErrorDetails = p.ErrorDetails != null ? _redactor.Redact(p.ErrorDetails) : null })
            .ToList();
        snapByOpId.TryGetValue(op.OperationId, out var snap);
        var snapComp = snap != null ? ResolveSnapshotCompleteness(snap, opsById, phasesByOp) : null;

        return new TaskHistoryAttemptDto(
            OperationId: op.OperationId,
            AttemptNumber: op.AttemptNumber,
            OperationType: op.OperationType,
            State: op.State,
            StartedAtUtc: op.StartedAtUtc,
            EndedAtUtc: op.EndedAtUtc,
            ExitCode: op.ExitCode,
            ErrorSummary: op.ErrorSummary != null ? _redactor.Redact(op.ErrorSummary) : null,
            SnapshotId: snap?.SnapshotId,
            SnapshotCompleteness: snapComp,
            Phases: sanitizedPhases
        );
    }

    private static (string Kind, string Label, string Explanation) ClassifyOccurrenceHistory(
        ScheduleOccurrence occ,
        TaskHistoryAttemptDto? attempt,
        bool hasHeldCleanup)
    {
        if (occ.Status == OccurrenceStatus.Missed)
        {
            return ("Missed", "Missed", "No backup started for this scheduled time.");
        }
        if (occ.Status == OccurrenceStatus.Deferred)
        {
            return ("Deferred", "Deferred", "Scheduled backup was deferred by policy or preconditions.");
        }
        if (occ.Status == OccurrenceStatus.Pending && attempt == null)
        {
            return ("Pending", "Pending", "Scheduled backup is queued and waiting to run.");
        }
        if (attempt == null)
        {
            return (occ.Status.ToString(), occ.Status.ToString(), $"Occurrence status recorded as {occ.Status}.");
        }

        return ClassifyAttemptOutcome(attempt, hasHeldCleanup);
    }

    private static (string Kind, string Label, string Explanation) ClassifyStandaloneOperationHistory(
        OperationRecord op,
        TaskHistoryAttemptDto attempt,
        bool hasHeldCleanup)
    {
        if (op.OperationType == OperationType.Restore)
        {
            return op.State switch
            {
                OperationState.Success => ("Success", "Restored", "Files were restored to the chosen empty folder."),
                OperationState.Cancelled => ("Cancelled", "Cancelled", "Restore was cancelled before completion."),
                OperationState.Running or OperationState.Queued or OperationState.Preflight or OperationState.Finalizing =>
                    ("Running", "Restoring", "Restore is currently running."),
                _ => ("Failed", "Restore failed", op.ErrorSummary ?? "Restore did not finish successfully.")
            };
        }
        if (op.OperationType == OperationType.Check)
        {
            return op.State switch
            {
                OperationState.Success => ("Success", "Verified", "Storage integrity check completed cleanly."),
                OperationState.Cancelled => ("Cancelled", "Cancelled", "Integrity check was cancelled."),
                _ => ("Failed", "Check failed", op.ErrorSummary ?? "Storage integrity check reported an error.")
            };
        }

        return ClassifyAttemptOutcome(attempt, hasHeldCleanup);
    }

    private static (string Kind, string Label, string Explanation) ClassifyAttemptOutcome(
        TaskHistoryAttemptDto attempt,
        bool hasHeldCleanup)
    {
        var backupPhase = attempt.Phases.FirstOrDefault(p => p.PhaseName == PhaseName.Backup);
        var mirrorPhase = attempt.Phases.FirstOrDefault(p => p.PhaseName == PhaseName.Mirror);
        var retPhase = attempt.Phases.FirstOrDefault(p => p.PhaseName == PhaseName.Retention);

        if (attempt.State is OperationState.Queued or OperationState.Preflight or OperationState.Running or OperationState.Finalizing)
        {
            if (backupPhase?.Result == PhaseResult.Success && mirrorPhase?.Result == PhaseResult.Running)
                return ("Running", "Updating folder copy", "Backup saved. The folder copy is being updated.");
            return ("Running", "Running", "Backup is currently running.");
        }

        if (attempt.State == OperationState.Cancelled)
            return ("Cancelled", "Cancelled", "Run was cancelled before finishing.");
        if (attempt.State == OperationState.Interrupted)
            return ("Interrupted", "Interrupted", attempt.ErrorSummary ?? "Run was interrupted before finishing.");

        if (backupPhase?.Result == PhaseResult.Partial || attempt.State == OperationState.Partial)
        {
            if (backupPhase?.Result == PhaseResult.Success && mirrorPhase?.Result == PhaseResult.Failed)
                return ("MirrorFailed", "Folder copy failed", "Backup saved. The folder copy could not be updated.");
            if (backupPhase?.Result == PhaseResult.Success && (retPhase?.Result == PhaseResult.Blocked || hasHeldCleanup))
                return ("RetentionBlocked", "Cleanup needs approval", "Backup saved. Cleanup needs approval.");
            return ("Partial", "Partial backup", "Some files were skipped. The last complete backup is still shown.");
        }

        if (attempt.State == OperationState.Failed)
        {
            var err = attempt.ErrorSummary ?? string.Empty;
            if (err.Contains("does not exist", StringComparison.OrdinalIgnoreCase) ||
                err.Contains("cannot be reached", StringComparison.OrdinalIgnoreCase) ||
                err.Contains("Source", StringComparison.OrdinalIgnoreCase))
            {
                return ("Failed", "Failed", "The source folder could not be reached.");
            }
            return ("Failed", "Failed", string.IsNullOrWhiteSpace(err) ? "Backup run failed." : err);
        }

        if (attempt.State == OperationState.Success)
        {
            if (mirrorPhase?.Result == PhaseResult.Failed)
                return ("MirrorFailed", "Folder copy failed", "Backup saved. The folder copy could not be updated.");
            if (retPhase?.Result == PhaseResult.Blocked)
                return ("RetentionBlocked", "Cleanup needs approval", "Backup saved. Cleanup needs approval.");
            return ("Success", "Completed", "Backup finished cleanly.");
        }

        return ("Unknown", "Unknown", "Run outcome could not be confirmed.");
    }

    private static bool MatchesHistoryResultFilter(TaskHistoryEntryDto entry, string filter)
    {
        if (string.IsNullOrWhiteSpace(filter) || filter.Equals("All", StringComparison.OrdinalIgnoreCase))
            return true;
        if (filter.Equals("Manual", StringComparison.OrdinalIgnoreCase))
            return entry.TriggerKind.Equals("Manual", StringComparison.OrdinalIgnoreCase);
        if (filter.Equals("Maintenance", StringComparison.OrdinalIgnoreCase))
            return entry.TriggerKind is "Restore" or "Verification" or "Maintenance";
        if (filter.Equals("Attention", StringComparison.OrdinalIgnoreCase))
            return entry.ResultKind is "Failed" or "Missed" or "Partial" or "Interrupted" or "MirrorFailed" or "RetentionBlocked";
        return entry.ResultKind.Equals(filter, StringComparison.OrdinalIgnoreCase);
    }

    private static string ResolveSnapshotCompleteness(
        SnapshotRecord snap,
        Dictionary<string, OperationRecord> opsById,
        Dictionary<string, List<OperationPhaseRecord>> phasesByOp)
    {
        if (!string.IsNullOrWhiteSpace(snap.CompletenessStatus))
        {
            return snap.CompletenessStatus.ToLowerInvariant();
        }

        // Legacy row without completeness_status: require durable OperationId association with Backup phase Success
        if (!string.IsNullOrWhiteSpace(snap.OperationId) && opsById.TryGetValue(snap.OperationId, out var op))
        {
            if (phasesByOp.TryGetValue(op.OperationId, out var phases))
            {
                var bp = phases.FirstOrDefault(p => p.PhaseName == PhaseName.Backup);
                if (bp != null)
                {
                    return bp.Result switch
                    {
                        PhaseResult.Success => "complete",
                        PhaseResult.Partial => "partial",
                        PhaseResult.Failed => "failed",
                        _ => "unknown"
                    };
                }
            }

            return op.State switch
            {
                OperationState.Success => "complete",
                OperationState.Partial => "partial",
                OperationState.Failed => "failed",
                _ => "unknown"
            };
        }

        return "unknown";
    }

    private static TaskBoardSnapshotSummary ToSnapshotSummary(SnapshotRecord snap, string resolvedCompleteness)
    {
        return new TaskBoardSnapshotSummary(
            SnapshotId: snap.SnapshotId,
            RepositoryId: snap.RepositoryId,
            JobId: snap.JobId,
            RecordedAtUtc: snap.SnapshotTimeUtc,
            CapturedAtUtc: snap.CapturedAtUtc,
            TimeProvenance: snap.CapturedAtUtc.HasValue ? "engine_capture" : "worker_recorded",
            CompletenessStatus: resolvedCompleteness,
            OperationId: snap.OperationId,
            ScopeRevisionId: snap.ScopeRevisionId,
            IsManaged: snap.IsManaged,
            IsRemoved: snap.IsRemoved,
            LogicalBytes: snap.LogicalBytes,
            PackedAddedBytes: snap.PackedAddedBytes,
            Paths: snap.Paths
        );
    }
}
