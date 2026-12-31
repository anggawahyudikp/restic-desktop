using System.Text.Json;
using ResticDesktop.Core.Backends;
using ResticDesktop.Core.Enums;
using ResticDesktop.Core.Models;
using ResticDesktop.Core.Security;
using ResticDesktop.Engine;
using ResticDesktop.Storage;

namespace ResticDesktop.Worker.Services;

public class BackupOrchestrator
{
    private readonly IMetadataStore _store;
    private readonly ICredentialVault _vault;
    private readonly IResticEngineAdapter _engine;
    private readonly IPathValidator _pathValidator;
    private readonly AuditLogWriter _auditWriter;
    private readonly IBackendUriBuilder _uriBuilder;
    private readonly MirrorManager? _mirrorManager;
    private readonly ISmbSessionConnector _smbConnector;

    public BackupOrchestrator(
        IMetadataStore store,
        ICredentialVault vault,
        IResticEngineAdapter engine,
        IPathValidator pathValidator,
        AuditLogWriter auditWriter,
        MirrorManager? mirrorManager = null,
        IBackendUriBuilder? uriBuilder = null,
        ISmbSessionConnector? smbConnector = null)
    {
        _store = store;
        _vault = vault;
        _engine = engine;
        _pathValidator = pathValidator;
        _auditWriter = auditWriter;
        _mirrorManager = mirrorManager;
        _uriBuilder = uriBuilder ?? new BackendUriBuilder();
        _smbConnector = smbConnector ?? new WindowsSmbSessionConnector();
    }

    public (bool Success, string Message) TestSourceAccess(string path, SmbSourceCredentials? credentials)
    {
        if (!_pathValidator.IsPathSafeForSource(path, Array.Empty<string>(), out var reason))
        {
            return (false, reason);
        }
        return _smbConnector.TestDirectoryAccess(path, credentials);
    }

    private List<IDisposable> OpenSourceSmbSessions(IEnumerable<SourceRoot> sourceRoots, out string? error)
    {
        error = null;
        var sessions = new List<IDisposable>();
        var connectedShares = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in sourceRoots)
        {
            if (string.IsNullOrWhiteSpace(root.CredentialRef)) continue;
            var shareRoot = SmbNetworkHelper.ExtractUncShareRoot(root.Path);
            if (string.IsNullOrWhiteSpace(shareRoot) || !connectedShares.Add(shareRoot)) continue;

            var rawCredJson = _vault.RetrieveSecret(root.CredentialRef);
            if (string.IsNullOrWhiteSpace(rawCredJson))
            {
                error = $"Saved network credentials for '{shareRoot}' are missing. Edit the task to re-enter them.";
                break;
            }

            SmbSourceCredentials? creds;
            try
            {
                creds = JsonSerializer.Deserialize<SmbSourceCredentials>(rawCredJson);
            }
            catch
            {
                creds = null;
            }

            if (creds == null || string.IsNullOrWhiteSpace(creds.Username))
            {
                error = $"Saved network credentials for '{shareRoot}' are invalid. Edit the task to re-enter them.";
                break;
            }

            try
            {
                sessions.Add(_smbConnector.Connect(shareRoot, creds));
            }
            catch (Exception ex)
            {
                error = ex.Message;
                break;
            }
        }

        if (!string.IsNullOrEmpty(error))
        {
            foreach (var s in sessions)
            {
                try { s.Dispose(); } catch { }
            }
            sessions.Clear();
        }

        return sessions;
    }

    public (string password, Dictionary<string, string>? envVars) ResolveRepositorySecrets(RepositoryConfig repo)
    {
        var password = !string.IsNullOrEmpty(repo.CredentialRef) 
            ? (_vault.RetrieveSecret(repo.CredentialRef) ?? string.Empty) 
            : string.Empty;

        Dictionary<string, string>? envVars = null;
        if (!string.IsNullOrEmpty(repo.CapabilitiesJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(repo.CapabilitiesJson);
                if (doc.RootElement.TryGetProperty("backend_credentials_ref", out var credRefProp))
                {
                    var credRef = credRefProp.GetString();
                    if (!string.IsNullOrEmpty(credRef))
                    {
                        var credJson = _vault.RetrieveSecret(credRef);
                        if (!string.IsNullOrEmpty(credJson))
                        {
                            var credDict = JsonSerializer.Deserialize<Dictionary<string, string>>(credJson);
                            if (credDict != null)
                            {
                                BackendConfigBase? backendCfg = null;
                                if (doc.RootElement.TryGetProperty("backend_config_json", out var cfgProp))
                                {
                                    var cfgJson = cfgProp.GetString();
                                    if (!string.IsNullOrEmpty(cfgJson))
                                    {
                                        backendCfg = BackendConfigJsonHelper.DeserializeConfig(repo.BackendKind, cfgJson);
                                    }
                                }

                                if (backendCfg != null)
                                {
                                    envVars = _uriBuilder.BuildEnvironmentVariables(backendCfg, credDict);
                                }
                            }
                        }
                    }
                }
            }
            catch { }
        }

        return (password, envVars);
    }

    public async Task<OperationRecord> ExecuteBackupJobAsync(
        string jobId,
        string? occurrenceId,
        int attemptNumber,
        Action<string>? onProgress = null,
        CancellationToken ct = default,
        Action<string>? onOperationStarted = null,
        string? overrideOperationId = null)
    {
        var job = await _store.GetJobAsync(jobId, ct)
                  ?? throw new ArgumentException($"Job not found: {jobId}");

        var rev = await _store.GetLatestJobRevisionAsync(jobId, ct)
                  ?? throw new InvalidOperationException($"Job configuration revision not found: {jobId}");

        var repo = await _store.GetRepositoryAsync(job.RepositoryId, ct)
                   ?? throw new InvalidOperationException($"Repository not found: {job.RepositoryId}");

        var (password, envVars) = ResolveRepositorySecrets(repo);

        var opId = !string.IsNullOrWhiteSpace(overrideOperationId)
            ? overrideOperationId
            : $"op_{DateTime.UtcNow:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}";
        var startedAt = DateTime.UtcNow;
        var phases = new List<OperationPhaseRecord>();

        var opRecord = new OperationRecord(
            OperationId: opId,
            BatchId: null,
            JobId: jobId,
            OccurrenceId: occurrenceId,
            AttemptNumber: attemptNumber,
            OperationType: OperationType.Backup,
            State: OperationState.Running,
            StartedAtUtc: startedAt,
            EndedAtUtc: null,
            ExitCode: null,
            ErrorSummary: null
        );
        await _store.SaveOperationAsync(opRecord, CancellationToken.None);
        onOperationStarted?.Invoke(opId);

        // =========================================================================
        // 1. FASE PREFLIGHT (ADR-001, ADR-008) + SMB SOURCE SESSIONS
        // =========================================================================
        var preflightStart = DateTime.UtcNow;
        string? preflightError = null;

        var restrictedRoots = new List<string> { repo.EndpointSecureUri };
        if (rev.Mirror.Enabled && !string.IsNullOrEmpty(rev.Mirror.RootPath))
        {
            restrictedRoots.Add(rev.Mirror.RootPath);
        }

        var activeSmbSessions = OpenSourceSmbSessions(rev.SourceRoots, out preflightError);
        var opDir = _auditWriter.GetOperationLogDirectory(startedAt, opId);
        var validSourcePaths = new List<string>();
        ResticExecutionResult backupResult;
        DateTime backupStart;

        try
        {
            if (string.IsNullOrEmpty(preflightError))
            {
                foreach (var root in rev.SourceRoots)
                {
                    if (!_pathValidator.IsPathSafeForSource(root.Path, restrictedRoots, out var reason))
                    {
                        preflightError = reason;
                        break;
                    }

                    if (!Directory.Exists(root.Path))
                    {
                        preflightError = $"Source directory not found: {root.Path}";
                        break;
                    }

                    // Check if empty
                    if (Directory.Exists(root.Path))
                    {
                        var hasFiles = Directory.EnumerateFileSystemEntries(root.Path).Any();
                        if (!hasFiles && !rev.AllowEmpty)
                        {
                            preflightError = $"Source '{root.Path}' is empty while 'allow_empty' is disabled.";
                            break;
                        }
                    }

                    validSourcePaths.Add(root.Path);
                }
            }

            if (!string.IsNullOrEmpty(preflightError))
            {
                var preflightPhaseFail = new OperationPhaseRecord(
                    PhaseId: $"ph_{opId}_preflight",
                    OperationId: opId,
                    PhaseName: PhaseName.Preflight,
                    Result: PhaseResult.Failed,
                    StartedAtUtc: preflightStart,
                    EndedAtUtc: DateTime.UtcNow,
                    ErrorDetails: preflightError
                );
                phases.Add(preflightPhaseFail);
                await _store.SaveOperationPhaseAsync(preflightPhaseFail, ct);

                opRecord = opRecord with
                {
                    State = OperationState.Failed,
                    EndedAtUtc = DateTime.UtcNow,
                    ExitCode = -1,
                    ErrorSummary = preflightError
                };
                await _store.SaveOperationAsync(opRecord, ct);

                // Per RD-009: Tulis preflight failure log ke disk secara persisten
                _auditWriter.WritePreflightFailureLog(opDir, opRecord, preflightError);

                return opRecord;
            }

            var preflightPhaseSuccess = new OperationPhaseRecord(
                PhaseId: $"ph_{opId}_preflight",
                OperationId: opId,
                PhaseName: PhaseName.Preflight,
                Result: PhaseResult.Success,
                StartedAtUtc: preflightStart,
                EndedAtUtc: DateTime.UtcNow,
                ErrorDetails: null
            );
            phases.Add(preflightPhaseSuccess);
            await _store.SaveOperationPhaseAsync(preflightPhaseSuccess, ct);

            // =========================================================================
            // 2. FASE BACKUP RESTIC (ADR-001, F-BKP-01 s/d F-BKP-05)
            // =========================================================================
            var diskLogPath = Path.Combine(opDir, "engine_raw.log");
            var diskStderrPath = Path.Combine(opDir, "engine_stderr.log");

            backupStart = DateTime.UtcNow;
            backupResult = await _engine.BackupWithOptionsAsync(
                repositoryUri: repo.EndpointSecureUri,
                password: password,
                sourcePaths: validSourcePaths,
                tags: new List<string> { $"job:{jobId}", "env:lab" },
                excludes: rev.Excludes,
                envVars: envVars,
                onProgressJson: onProgress,
                diskLogPath: diskLogPath,
                diskStderrPath: diskStderrPath,
                useVss: rev.Schedule.UseVss,
                limitUploadKbps: rev.Schedule.LimitUploadKbps,
                compressionMode: rev.Schedule.CompressionMode,
                ct: ct
            );
        }
        finally
        {
            foreach (var session in activeSmbSessions)
            {
                try { session.Dispose(); } catch { }
            }
        }

        var backupPhase = new OperationPhaseRecord(
            PhaseId: $"ph_{opId}_backup",
            OperationId: opId,
            PhaseName: PhaseName.Backup,
            Result: backupResult.TerminalState == OperationState.Success ? PhaseResult.Success :
                    backupResult.TerminalState == OperationState.Partial ? PhaseResult.Partial :
                    backupResult.TerminalState == OperationState.Cancelled ? PhaseResult.Cancelled : PhaseResult.Failed,
            StartedAtUtc: backupStart,
            EndedAtUtc: DateTime.UtcNow,
            ErrorDetails: backupResult.ErrorMessage
        );
        phases.Add(backupPhase);
        await _store.SaveOperationPhaseAsync(backupPhase, CancellationToken.None);

        // Catat Snapshot jika ada snapshotId beserta provenance & completeness yang eksplisit
        if (!string.IsNullOrEmpty(backupResult.SnapshotId))
        {
            var completenessStatus = backupResult.TerminalState switch
            {
                OperationState.Success => "complete",
                OperationState.Partial => "partial",
                _ => "failed"
            };
            var capturedAtUtc = TryExtractEngineCaptureTimeUtc(backupResult.SummaryRaw);
            var snapRecord = new SnapshotRecord(
                SnapshotId: backupResult.SnapshotId,
                RepositoryId: repo.RepositoryId,
                JobId: jobId,
                SnapshotTimeUtc: DateTime.UtcNow,
                Paths: validSourcePaths,
                Tags: new List<string> { $"job:{jobId}" },
                SummaryJson: backupResult.SummaryRaw,
                IsManaged: true,
                LogicalBytes: backupResult.TotalBytesProcessed,
                PackedAddedBytes: backupResult.DataAddedPacked,
                OperationId: opId,
                ScopeRevisionId: rev.ScopeRevisionId,
                CompletenessStatus: completenessStatus,
                CapturedAtUtc: capturedAtUtc,
                IsRemoved: false
            );
            await _store.SaveSnapshotAsync(snapRecord, ct);
        }

        // =========================================================================
        // 3. FASE MIRRORING (ADR-005, RD-004, RD-005)
        // =========================================================================
        var mirrorStart = DateTime.UtcNow;
        PhaseResult mirrorPhaseResult = PhaseResult.NotRequired;
        string? mirrorError = null;

        if (rev.Mirror.Enabled && !string.IsNullOrEmpty(rev.Mirror.RootPath))
        {
            if (backupResult.TerminalState == OperationState.Success && !string.IsNullOrEmpty(backupResult.SnapshotId))
            {
                opRecord = opRecord with { State = OperationState.Finalizing };
                await _store.SaveOperationAsync(opRecord, CancellationToken.None);
                await _store.SaveOperationPhaseAsync(new OperationPhaseRecord(
                    PhaseId: $"ph_{opId}_mirror",
                    OperationId: opId,
                    PhaseName: PhaseName.Mirror,
                    Result: PhaseResult.Running,
                    StartedAtUtc: mirrorStart,
                    EndedAtUtc: null,
                    ErrorDetails: null
                ), CancellationToken.None);

                try
                {
                    var mirrorMgr = _mirrorManager ?? new MirrorManager(rev.Mirror.RootPath, "ResticDesktop-LocalInst");
                    mirrorMgr.EnsureOwnershipMarker(jobId, repo.RepositoryId);

                    var genId = $"gen_{DateTime.UtcNow:yyyyMMdd_HHmmss}";
                    var stagingDir = mirrorMgr.CreateStagingDirectory(jobId, genId);

                    // Per RD-005: Pulihkan SELURUH source roots ke direktori staging mirror
                    bool allSourcesOk = true;
                    string? firstSourceErr = null;

                    for (int i = 0; i < validSourcePaths.Count; i++)
                    {
                        var src = validSourcePaths[i];
                        var rawAlias = (i < rev.SourceRoots.Count && !string.IsNullOrWhiteSpace(rev.SourceRoots[i].Alias))
                            ? rev.SourceRoots[i].Alias
                            : null;
                        var alias = SanitizeSubfolderAlias(rawAlias, src, i);

                        var subStaging = Path.Combine(stagingDir, alias);
                        Directory.CreateDirectory(subStaging);

                        var treeSubfolder = MapHostPathToResticTreePath(src);
                        var restoreRes = await _engine.RestoreSnapshotAsync(
                            repositoryUri: repo.EndpointSecureUri,
                            password: password,
                            snapshotId: $"{backupResult.SnapshotId}:{treeSubfolder}",
                            targetDir: subStaging,
                            envVars: envVars,
                            ct: ct
                        );

                        if (restoreRes.TerminalState != OperationState.Success)
                        {
                            allSourcesOk = false;
                            firstSourceErr = $"Mirror extraction for source '{src}' failed: {restoreRes.ErrorMessage}";
                            break;
                        }
                    }

                    if (allSourcesOk)
                    {
                        // Commit atomic publication via MirrorManager (RD-004)
                        mirrorMgr.CommitPublication(jobId, genId, backupResult.SnapshotId);
                        mirrorPhaseResult = PhaseResult.Success;
                    }
                    else
                    {
                        mirrorPhaseResult = PhaseResult.Failed;
                        mirrorError = firstSourceErr;
                    }
                }
                catch (Exception ex)
                {
                    mirrorPhaseResult = PhaseResult.Failed;
                    mirrorError = $"Mirror system error: {ex.Message}";
                }
            }
            else
            {
                mirrorPhaseResult = PhaseResult.Blocked;
                mirrorError = "Mirror withheld because backup phase did not finish with full Success status.";
            }
        }

        var mirrorPhase = new OperationPhaseRecord(
            PhaseId: $"ph_{opId}_mirror",
            OperationId: opId,
            PhaseName: PhaseName.Mirror,
            Result: mirrorPhaseResult,
            StartedAtUtc: mirrorStart,
            EndedAtUtc: DateTime.UtcNow,
            ErrorDetails: mirrorError
        );
        phases.Add(mirrorPhase);
        await _store.SaveOperationPhaseAsync(mirrorPhase, CancellationToken.None);

        // =========================================================================
        // 4. FASE RETENSI / CLEANUP (ADR-006, RD-003)
        // =========================================================================
        var retStart = DateTime.UtcNow;
        PhaseResult retPhaseResult = PhaseResult.NotRequired;
        string? retError = null;

        if (rev.Retention.Enabled && backupResult.TerminalState == OperationState.Success)
        {
            var (retRes, retErr, _) = await ApplyRetentionPolicyAsync(repo, jobId, rev.Retention, password, envVars, ct);
            retPhaseResult = retRes;
            retError = retErr;
        }

        var retentionPhase = new OperationPhaseRecord(
            PhaseId: $"ph_{opId}_retention",
            OperationId: opId,
            PhaseName: PhaseName.Retention,
            Result: retPhaseResult,
            StartedAtUtc: retStart,
            EndedAtUtc: DateTime.UtcNow,
            ErrorDetails: retError
        );
        phases.Add(retentionPhase);
        await _store.SaveOperationPhaseAsync(retentionPhase, CancellationToken.None);

        // =========================================================================
        // 5. EVALUASI STATUS AGREGAT OPERASI
        // =========================================================================
        OperationState aggregateState;
        if (backupResult.TerminalState == OperationState.Cancelled)
        {
            aggregateState = OperationState.Cancelled;
        }
        else if (backupResult.TerminalState == OperationState.Failed)
        {
            aggregateState = OperationState.Failed;
        }
        else if (backupResult.TerminalState == OperationState.Partial)
        {
            aggregateState = OperationState.Partial;
        }
        else
        {
            if (rev.Mirror.Enabled && rev.Mirror.Required && mirrorPhaseResult != PhaseResult.Success)
            {
                // Per PRD F-MIR-08: Required mirror failure makes aggregate PARTIAL even though backup succeeded!
                aggregateState = OperationState.Partial;
            }
            else
            {
                aggregateState = OperationState.Success;
            }
        }

        var endedAt = DateTime.UtcNow;
        opRecord = opRecord with
        {
            State = aggregateState,
            EndedAtUtc = endedAt,
            ExitCode = backupResult.ExitCode,
            ErrorSummary = backupResult.ErrorMessage ?? mirrorError ?? retError
        };

        await _store.SaveOperationAsync(opRecord, CancellationToken.None);

        // Update occurrence status if linked
        if (!string.IsNullOrEmpty(occurrenceId))
        {
            var occStatus = aggregateState == OperationState.Success ? OccurrenceStatus.Success :
                            aggregateState == OperationState.Partial ? OccurrenceStatus.Partial :
                            aggregateState == OperationState.Cancelled ? OccurrenceStatus.Cancelled : OccurrenceStatus.Failed;
            await _store.UpdateOccurrenceStatusAsync(occurrenceId, occStatus, opId, CancellationToken.None);
        }

        // =========================================================================
        // 6. PENULISAN AUDIT LOG & MANIFEST
        // =========================================================================
        _auditWriter.WriteSummaryFiles(opDir, opRecord, phases, backupResult.RawOutput, backupResult.SnapshotId, backupResult.RawStderr);

        return opRecord;
    }

    internal static string MapHostPathToResticTreePath(string hostPath)
    {
        if (string.IsNullOrWhiteSpace(hostPath)) return "/";
        var raw = hostPath.Trim();
        if (raw.StartsWith(@"\\", StringComparison.Ordinal) || raw.StartsWith("//", StringComparison.Ordinal))
        {
            // Restic on Windows stores the entire UNC volume as a single tree node.
            var uncPath = Path.GetFullPath(raw).TrimEnd('\\', '/');
            var volume = Path.GetPathRoot(uncPath)!.TrimEnd('\\', '/');
            return "/" + volume + uncPath[volume.Length..].Replace('\\', '/');
        }
        if (raw.StartsWith("/", StringComparison.Ordinal))
        {
            return "/" + raw.Trim('/');
        }
        var full = Path.GetFullPath(raw).TrimEnd('\\', '/');
        if (full.Length >= 2 && char.IsLetter(full[0]) && full[1] == ':')
        {
            full = char.ToUpperInvariant(full[0]) + full[1..];
        }
        return "/" + full.Replace("\\", "/").Replace(":", "");
    }

    private static string SanitizeSubfolderAlias(string? rawAlias, string sourcePath, int index)
    {
        var candidate = !string.IsNullOrWhiteSpace(rawAlias)
            ? rawAlias.Trim()
            : Path.GetFileName(sourcePath.TrimEnd('\\', '/'));

        if (string.IsNullOrWhiteSpace(candidate))
        {
            candidate = $"source_{index + 1}";
        }

        foreach (var ch in Path.GetInvalidFileNameChars())
        {
            candidate = candidate.Replace(ch, '_');
        }
        candidate = candidate.Replace("..", "_").Trim('.', ' ');
        return string.IsNullOrWhiteSpace(candidate) ? $"source_{index + 1}" : candidate;
    }

    private static bool LooksLikeAbsoluteSnapshotPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (Path.IsPathRooted(path) && !path.StartsWith("/", StringComparison.Ordinal) && !path.StartsWith(@"\", StringComparison.Ordinal))
        {
            return true;
        }
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith(@"/\\", StringComparison.Ordinal) ||
            path.StartsWith("//", StringComparison.Ordinal)) return true;
        if (path.Length >= 3 && path[0] == '/' && char.IsLetter(path[1]) && path[2] == '/') return true;
        return false;
    }

    private static (bool MatchesRoot, List<string>? RelativeIncludes) ResolveIncludesForRoot(
        List<string> rawIncludes,
        string rootPath)
    {
        if (rawIncludes.Count == 0)
        {
            return (true, null);
        }

        var rootTree = MapHostPathToResticTreePath(rootPath);
        var includesForRoot = new List<string>();
        bool wholeSubtreeRequested = false;

        foreach (var rawInc in rawIncludes)
        {
            var trimmed = rawInc.Trim();
            if (string.IsNullOrEmpty(trimmed)) continue;

            if (LooksLikeAbsoluteSnapshotPath(trimmed))
            {
                var incTree = MapHostPathToResticTreePath(trimmed);
                if (incTree.Equals(rootTree, StringComparison.OrdinalIgnoreCase))
                {
                    wholeSubtreeRequested = true;
                }
                else if (rootTree == "/")
                {
                    includesForRoot.Add(incTree);
                }
                else if (incTree.StartsWith(rootTree + "/", StringComparison.OrdinalIgnoreCase))
                {
                    var rel = incTree[rootTree.Length..];
                    includesForRoot.Add(rel);
                }
            }
            else
            {
                var norm = trimmed.Replace("\\", "/");
                if (!norm.Contains('/') && norm.Contains('*'))
                {
                    includesForRoot.Add(norm);
                }
                else
                {
                    includesForRoot.Add("/" + norm.TrimStart('/'));
                }
            }
        }

        if (wholeSubtreeRequested)
        {
            return (true, null);
        }

        return includesForRoot.Count > 0 ? (true, includesForRoot) : (false, null);
    }

    public async Task<OperationRecord> ExecuteRestoreJobAsync(
        string jobId,
        string snapshotId,
        string targetDirectory,
        Action<string>? onProgress = null,
        CancellationToken ct = default,
        Action<string>? onOperationStarted = null,
        IEnumerable<string>? includePaths = null,
        string? overrideOperationId = null,
        string? repositoryId = null)
    {
        var job = !string.IsNullOrWhiteSpace(jobId) ? await _store.GetJobAsync(jobId, ct) : null;
        var rev = job != null ? await _store.GetLatestJobRevisionAsync(jobId, ct) : null;

        var candidateRepoId = !string.IsNullOrWhiteSpace(repositoryId) ? repositoryId : job?.RepositoryId;
        var snapSearchList = await _store.ListSnapshotsAsync(candidateRepoId, string.IsNullOrWhiteSpace(jobId) ? null : jobId, ct);
        var recordedSnap = snapSearchList.FirstOrDefault(s =>
            string.Equals(s.SnapshotId, snapshotId, StringComparison.OrdinalIgnoreCase) ||
            s.SnapshotId.StartsWith(snapshotId, StringComparison.OrdinalIgnoreCase));

        if (recordedSnap == null && !string.IsNullOrWhiteSpace(jobId))
        {
            var repoWideSnaps = await _store.ListSnapshotsAsync(candidateRepoId, null, ct);
            recordedSnap = repoWideSnaps.FirstOrDefault(s =>
                string.Equals(s.SnapshotId, snapshotId, StringComparison.OrdinalIgnoreCase) ||
                s.SnapshotId.StartsWith(snapshotId, StringComparison.OrdinalIgnoreCase));
        }

        if (job == null && recordedSnap == null)
        {
            throw new ArgumentException($"Backup plan or snapshot record not found: {jobId}");
        }

        var effectiveRepoId = !string.IsNullOrWhiteSpace(candidateRepoId)
            ? candidateRepoId
            : recordedSnap?.RepositoryId;
        var repo = !string.IsNullOrWhiteSpace(effectiveRepoId)
            ? await _store.GetRepositoryAsync(effectiveRepoId, ct)
            : null;
        if (repo == null)
        {
            throw new InvalidOperationException($"Repository not found: {effectiveRepoId ?? "(unknown)"}");
        }

        var (password, envVars) = ResolveRepositorySecrets(repo);

        var opId = !string.IsNullOrWhiteSpace(overrideOperationId)
            ? overrideOperationId
            : $"op_restore_{DateTime.UtcNow:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}";
        var startedAt = DateTime.UtcNow;
        var opJobId = !string.IsNullOrWhiteSpace(jobId)
            ? jobId
            : (recordedSnap?.JobId ?? $"repo_{repo.RepositoryId}");

        var opRecord = new OperationRecord(
            OperationId: opId,
            BatchId: null,
            JobId: opJobId,
            OccurrenceId: null,
            AttemptNumber: 1,
            OperationType: OperationType.Restore,
            State: OperationState.Running,
            StartedAtUtc: startedAt,
            EndedAtUtc: null,
            ExitCode: null,
            ErrorSummary: null
        );
        await _store.SaveOperationAsync(opRecord, CancellationToken.None);
        onOperationStarted?.Invoke(opId);

        // Validasi Pembatasan Path Restore (RD-008, DEC-08 Out-of-Place)
        var restrictedRoots = new List<string> { repo.EndpointSecureUri };
        if (rev != null)
        {
            if (rev.Mirror.Enabled && !string.IsNullOrEmpty(rev.Mirror.RootPath))
            {
                restrictedRoots.Add(rev.Mirror.RootPath);
            }
            foreach (var src in rev.SourceRoots)
            {
                restrictedRoots.Add(src.Path);
            }
        }
        if (recordedSnap != null)
        {
            foreach (var snapPath in recordedSnap.Paths.Where(p => !string.IsNullOrWhiteSpace(p)))
            {
                if (!restrictedRoots.Contains(snapPath, StringComparer.OrdinalIgnoreCase))
                {
                    restrictedRoots.Add(snapPath);
                }
            }
        }

        if (!_pathValidator.IsPathSafeForRestoreTarget(targetDirectory, restrictedRoots, out var rejectionReason))
        {
            opRecord = opRecord with
            {
                State = OperationState.Failed,
                EndedAtUtc = DateTime.UtcNow,
                ExitCode = -1,
                ErrorSummary = $"Restore target security validation rejected: {rejectionReason}"
            };
            await _store.SaveOperationAsync(opRecord, ct);

            var opDir = _auditWriter.GetOperationLogDirectory(startedAt, opId);
            _auditWriter.WritePreflightFailureLog(opDir, opRecord, rejectionReason);
            return opRecord;
        }

        // Kebijakan eksplisit R6-01:
        // Pemulihan memetakan subtree source root snapshot (<snapshotId>:<treeSubpath>) langsung ke target out-of-place
        // sehingga tidak gagal pada set-timestamp direktori ancestor sistem OS (seperti C\Users).
        // Exit code non-zero dari engine selalu dipertahankan jujur sebagai Failed/Cancelled.
        var sourcePaths = recordedSnap?.Paths.Where(p => !string.IsNullOrWhiteSpace(p)).ToList() ?? new List<string>();
        if (sourcePaths.Count == 0 && rev?.SourceRoots.Count > 0)
        {
            sourcePaths = rev.SourceRoots.Select(s => s.Path).Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        }
        if (sourcePaths.Count == 0)
        {
            try
            {
                var remoteSnaps = await _engine.ListSnapshotsAsync(repo.EndpointSecureUri, password, envVars: envVars, ct: ct);
                var matched = remoteSnaps.FirstOrDefault(s =>
                    string.Equals(s.Id, snapshotId, StringComparison.OrdinalIgnoreCase) ||
                    s.Id.StartsWith(snapshotId, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(s.ShortId, snapshotId, StringComparison.OrdinalIgnoreCase));
                if (matched != null && matched.Paths.Count > 0)
                {
                    sourcePaths = matched.Paths.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
                }
            }
            catch
            {
                // Kegagalan akses repo tetap akan terdeteksi jujur oleh RestoreSnapshotAsync di bawah
            }
        }

        var rawIncludes = includePaths?
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p.Trim())
            .ToList() ?? new List<string>();

        Directory.CreateDirectory(targetDirectory);

        OperationState finalState = OperationState.Failed;
        int? finalExitCode = null;
        string? finalError = null;
        var rawOutSb = new System.Text.StringBuilder();
        var rawErrSb = new System.Text.StringBuilder();

        try
        {
            if (sourcePaths.Count == 0)
            {
                var directIncludes = rawIncludes.Count > 0
                    ? ResolveIncludesForRoot(rawIncludes, "/", out _).ToList()
                    : null;
                var restoreResult = await _engine.RestoreSnapshotAsync(
                    repositoryUri: repo.EndpointSecureUri,
                    password: password,
                    snapshotId: snapshotId,
                    targetDir: targetDirectory,
                    includePaths: directIncludes,
                    envVars: envVars,
                    ct: ct);
                finalState = restoreResult.TerminalState;
                finalExitCode = restoreResult.ExitCode;
                finalError = restoreResult.ErrorMessage;
                rawOutSb.AppendLine(restoreResult.RawOutput);
                rawErrSb.AppendLine(restoreResult.RawStderr);
            }
            else if (sourcePaths.Count == 1)
            {
                var rootPath = sourcePaths[0];
                var (matchedRoot, rootIncludes) = ResolveIncludesForRoot(rawIncludes, rootPath);
                if (!matchedRoot)
                {
                    finalState = OperationState.Failed;
                    finalExitCode = -1;
                    finalError = "Selected restore path does not belong to this snapshot's source root.";
                }
                else
                {
                    var treeSubfolder = MapHostPathToResticTreePath(rootPath);
                    var restoreResult = await _engine.RestoreSnapshotAsync(
                        repositoryUri: repo.EndpointSecureUri,
                        password: password,
                        snapshotId: $"{snapshotId}:{treeSubfolder}",
                        targetDir: targetDirectory,
                        includePaths: rootIncludes,
                        envVars: envVars,
                        ct: ct);
                    finalState = restoreResult.TerminalState;
                    finalExitCode = restoreResult.ExitCode;
                    finalError = restoreResult.ErrorMessage;
                    rawOutSb.AppendLine(restoreResult.RawOutput);
                    rawErrSb.AppendLine(restoreResult.RawStderr);
                }
            }
            else
            {
                int matchedCount = 0;
                var usedAliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                bool anyFailure = false;

                for (int i = 0; i < sourcePaths.Count; i++)
                {
                    var src = sourcePaths[i];
                    var (matchedRoot, rootIncludes) = ResolveIncludesForRoot(rawIncludes, src);
                    if (!matchedRoot) continue;

                    matchedCount++;
                    var configuredAlias = rev?.SourceRoots
                        .FirstOrDefault(r => string.Equals(MapHostPathToResticTreePath(r.Path), MapHostPathToResticTreePath(src), StringComparison.OrdinalIgnoreCase))
                        ?.Alias;
                    var alias = SanitizeSubfolderAlias(configuredAlias, src, i);
                    while (!usedAliases.Add(alias))
                    {
                        alias = $"{alias}_{i + 1}";
                    }

                    var subTarget = Path.Combine(targetDirectory, alias);
                    Directory.CreateDirectory(subTarget);

                    var treeSubfolder = MapHostPathToResticTreePath(src);
                    var restoreResult = await _engine.RestoreSnapshotAsync(
                        repositoryUri: repo.EndpointSecureUri,
                        password: password,
                        snapshotId: $"{snapshotId}:{treeSubfolder}",
                        targetDir: subTarget,
                        includePaths: rootIncludes,
                        envVars: envVars,
                        ct: ct);

                    rawOutSb.AppendLine(restoreResult.RawOutput);
                    rawErrSb.AppendLine(restoreResult.RawStderr);
                    finalExitCode = restoreResult.ExitCode;

                    if (restoreResult.TerminalState != OperationState.Success)
                    {
                        anyFailure = true;
                        finalState = restoreResult.TerminalState;
                        finalError = $"Restore for source '{src}' failed: {restoreResult.ErrorMessage}";
                        break;
                    }
                }

                if (!anyFailure)
                {
                    if (matchedCount == 0)
                    {
                        finalState = OperationState.Failed;
                        finalExitCode = -1;
                        finalError = "None of the selected restore paths match this snapshot's source roots.";
                    }
                    else
                    {
                        finalState = OperationState.Success;
                        finalExitCode = 0;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            finalState = OperationState.Cancelled;
            finalExitCode = -1;
            finalError = "Restore operation was cancelled before completion.";
        }

        var endedAt = DateTime.UtcNow;
        opRecord = opRecord with
        {
            State = finalState,
            EndedAtUtc = endedAt,
            ExitCode = finalExitCode,
            ErrorSummary = finalError
        };
        await _store.SaveOperationAsync(opRecord, CancellationToken.None);

        var phases = new List<OperationPhaseRecord>
        {
            new(
                PhaseId: $"ph_{opId}_restore",
                OperationId: opId,
                PhaseName: PhaseName.Backup, // Standard phase representation
                Result: finalState == OperationState.Success ? PhaseResult.Success : PhaseResult.Failed,
                StartedAtUtc: startedAt,
                EndedAtUtc: endedAt,
                ErrorDetails: finalError
            )
        };

        var opLogDir = _auditWriter.GetOperationLogDirectory(startedAt, opId);
        _auditWriter.WriteSummaryFiles(opLogDir, opRecord, phases, rawOutSb.ToString(), snapshotId, rawErrSb.ToString());

        return opRecord;
    }

    private static List<string> ResolveIncludesForRoot(List<string> rawIncludes, string rootPath, out bool _)
    {
        var (matched, relIncludes) = ResolveIncludesForRoot(rawIncludes, rootPath);
        _ = matched;
        return relIncludes ?? new List<string>();
    }

    public async Task<CleanupPlan> PreviewRetentionPolicyAsync(
        RepositoryConfig repo,
        string jobId,
        RetentionPolicy policy,
        CancellationToken ct = default)
    {
        var allSnaps = await _store.ListSnapshotsAsync(repo.RepositoryId, jobId, ct);
        var managedSnaps = allSnaps.Where(s => s.IsManaged).OrderByDescending(s => s.SnapshotTimeUtc).ToList();

        int retentionDays = 30;
        if (!string.IsNullOrWhiteSpace(policy.Duration) && policy.Duration.EndsWith("d", StringComparison.OrdinalIgnoreCase))
        {
            if (int.TryParse(policy.Duration[..^1], out var parsedDays))
            {
                retentionDays = parsedDays;
            }
        }

        if (!policy.Enabled || managedSnaps.Count <= 1)
        {
            var emptyPlan = new CleanupPlan(
                PlanId: $"plan_{Guid.NewGuid().ToString("N")[..10]}",
                RepositoryId: repo.RepositoryId,
                JobId: jobId,
                TargetSnapshotIds: new List<string>(),
                Status: "PROPOSED",
                Reason: !policy.Enabled ? "Retention policy is disabled." : "Only 1 managed snapshot exists; fully protected.",
                CreatedAtUtc: DateTime.UtcNow,
                ApprovedAtUtc: null
            );
            await _store.SaveCleanupPlanAsync(emptyPlan, ct);
            return emptyPlan;
        }

        var cutoffUtc = DateTime.UtcNow.AddDays(-retentionDays);
        var latestSnapId = managedSnaps.First().SnapshotId;

        var toDelete = managedSnaps
            .Where(s => s.SnapshotId != latestSnapId && s.SnapshotTimeUtc < cutoffUtc)
            .Select(s => s.SnapshotId)
            .ToList();

        bool exceedsSafetyThreshold = toDelete.Count > managedSnaps.Count * 0.5 && managedSnaps.Count > 4;
        var status = exceedsSafetyThreshold ? "HELD_FOR_REVIEW" : "PROPOSED";
        var reason = exceedsSafetyThreshold
            ? "Cleanup held for explicit user confirmation: planned deletion exceeds the 50% snapshot safety threshold."
            : (toDelete.Count == 0
                ? $"No snapshots exceed the {retentionDays}-day retention window."
                : $"Proposed removal of {toDelete.Count} managed snapshots older than {retentionDays} days.");

        var plan = new CleanupPlan(
            PlanId: $"plan_{Guid.NewGuid().ToString("N")[..10]}",
            RepositoryId: repo.RepositoryId,
            JobId: jobId,
            TargetSnapshotIds: toDelete,
            Status: status,
            Reason: reason,
            CreatedAtUtc: DateTime.UtcNow,
            ApprovedAtUtc: null
        );
        await _store.SaveCleanupPlanAsync(plan, ct);
        return plan;
    }

    public async Task<(PhaseResult Result, string? Error, List<string> DeletedSnapshotIds)> ApplyRetentionPolicyAsync(
        RepositoryConfig repo,
        string jobId,
        RetentionPolicy policy,
        string? password,
        Dictionary<string, string>? envVars = null,
        CancellationToken ct = default)
    {
        var deletedSnapshotIds = new List<string>();
        if (!policy.Enabled)
        {
            return (PhaseResult.NotRequired, null, deletedSnapshotIds);
        }

        var plan = await PreviewRetentionPolicyAsync(repo, jobId, policy, ct);
        if (plan.Status == "HELD_FOR_REVIEW")
        {
            return (PhaseResult.Blocked, plan.Reason, deletedSnapshotIds);
        }

        if (plan.TargetSnapshotIds.Count > 0)
        {
            var forgetRes = await _engine.ForgetAndPruneAsync(repo.EndpointSecureUri, password ?? string.Empty, plan.TargetSnapshotIds, executePrune: false, envVars: envVars, ct: ct);
            if (forgetRes.TerminalState == OperationState.Success)
            {
                foreach (var sid in plan.TargetSnapshotIds)
                {
                    await _store.DeleteSnapshotAsync(sid, ct);
                    deletedSnapshotIds.Add(sid);
                }
                await _store.SaveCleanupPlanAsync(plan with { Status = "COMMITTED", ApprovedAtUtc = DateTime.UtcNow }, ct);
                return (PhaseResult.Success, null, deletedSnapshotIds);
            }
            else
            {
                return (PhaseResult.Failed, forgetRes.ErrorMessage, deletedSnapshotIds);
            }
        }

        return (PhaseResult.Success, null, deletedSnapshotIds);
    }

    public async Task<OperationRecord> ExecuteCheckRepositoryAsync(
        RepositoryConfig repo,
        bool readDataSubset = false,
        CancellationToken ct = default)
    {
        var (password, envVars) = ResolveRepositorySecrets(repo);
        var opId = $"op_check_{DateTime.UtcNow:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}";
        var startedAt = DateTime.UtcNow;

        var opRecord = new OperationRecord(
            OperationId: opId,
            BatchId: null,
            JobId: repo.RepositoryId,
            OccurrenceId: null,
            AttemptNumber: 1,
            OperationType: OperationType.Check,
            State: OperationState.Running,
            StartedAtUtc: startedAt,
            EndedAtUtc: null,
            ExitCode: null,
            ErrorSummary: null
        );
        await _store.SaveOperationAsync(opRecord, CancellationToken.None);

        var checkRes = await _engine.CheckRepositoryAsync(repo.EndpointSecureUri, password, readDataSubset, envVars, ct);
        var endedAt = DateTime.UtcNow;

        opRecord = opRecord with
        {
            State = checkRes.TerminalState,
            EndedAtUtc = endedAt,
            ExitCode = checkRes.ExitCode,
            ErrorSummary = checkRes.ErrorMessage
        };
        await _store.SaveOperationAsync(opRecord, CancellationToken.None);

        var phases = new List<OperationPhaseRecord>
        {
            new(
                PhaseId: $"ph_{opId}_check",
                OperationId: opId,
                PhaseName: PhaseName.Check,
                Result: checkRes.TerminalState == OperationState.Success ? PhaseResult.Success :
                        checkRes.TerminalState == OperationState.Cancelled ? PhaseResult.Cancelled : PhaseResult.Failed,
                StartedAtUtc: startedAt,
                EndedAtUtc: endedAt,
                ErrorDetails: checkRes.ErrorMessage
            )
        };
        await _store.SaveOperationPhaseAsync(phases[0], CancellationToken.None);

        var opDir = _auditWriter.GetOperationLogDirectory(startedAt, opId);
        _auditWriter.WriteSummaryFiles(opDir, opRecord, phases, checkRes.RawOutput, null, checkRes.RawStderr);
        return opRecord;
    }

    private static DateTime? TryExtractEngineCaptureTimeUtc(string? summaryRaw)
    {
        if (string.IsNullOrWhiteSpace(summaryRaw)) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(summaryRaw);
            var root = doc.RootElement;
            foreach (var propName in new[] { "snapshot_end", "time", "backup_end" })
            {
                if (root.TryGetProperty(propName, out var prop) && prop.ValueKind == System.Text.Json.JsonValueKind.String)
                {
                    var raw = prop.GetString();
                    if (!string.IsNullOrWhiteSpace(raw) &&
                        DateTimeOffset.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.RoundtripKind, out var dto))
                    {
                        return dto.UtcDateTime;
                    }
                }
            }
        }
        catch { }
        return null;
    }
}
