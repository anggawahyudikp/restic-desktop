using System.Data;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using ResticDesktop.Core.Enums;
using ResticDesktop.Core.Models;

namespace ResticDesktop.Storage;

public enum IdempotencyClaimStatus
{
    Acquired,
    InProgress,
    Completed,
    PayloadMismatch
}

public record IdempotencyClaimResult(
    IdempotencyClaimStatus Status,
    string? AssignedOperationId,
    string? CachedResponseJson
);

public interface IMetadataStore : IDisposable
{
    Task InitializeAsync(CancellationToken ct = default);
    Task EnsureOpenAsync(CancellationToken ct = default);
    Task SetInstallationInfoAsync(InstallationInfo info, CancellationToken ct = default);
    Task<InstallationInfo?> GetInstallationInfoAsync(CancellationToken ct = default);
    Task SaveRepositoryAsync(RepositoryConfig repo, CancellationToken ct = default);
    Task<RepositoryConfig?> GetRepositoryAsync(string repositoryId, CancellationToken ct = default);
    Task<List<RepositoryConfig>> ListRepositoriesAsync(CancellationToken ct = default);
    Task SaveJobAsync(JobConfig job, JobRevision revision, CancellationToken ct = default);
    Task<JobConfig?> GetJobAsync(string jobId, CancellationToken ct = default);
    Task<JobRevision?> GetLatestJobRevisionAsync(string jobId, CancellationToken ct = default);
    Task<List<JobRevision>> ListJobRevisionsAsync(string jobId, CancellationToken ct = default);
    Task<List<JobConfig>> ListJobsAsync(CancellationToken ct = default);
    Task<ScheduleOccurrence> GetOrCreateOccurrenceAsync(string jobId, DateTime scheduledUtc, OccurrenceType type, CancellationToken ct = default);
    Task UpdateOccurrenceStatusAsync(string occurrenceId, OccurrenceStatus status, string? terminalAttemptId, CancellationToken ct = default);
    Task<List<ScheduleOccurrence>> ListOccurrencesAsync(DateTime fromUtc, DateTime toUtc, string? jobId = null, CancellationToken ct = default);
    Task SaveOperationAsync(OperationRecord op, CancellationToken ct = default);
    Task<OperationRecord?> GetOperationAsync(string operationId, CancellationToken ct = default);
    Task SaveOperationPhaseAsync(OperationPhaseRecord phase, CancellationToken ct = default);
    Task<List<OperationPhaseRecord>> ListOperationPhasesAsync(string operationId, CancellationToken ct = default);
    Task<List<OperationPhaseRecord>> ListRecentOperationPhasesAsync(DateTime fromUtc, CancellationToken ct = default);
    Task<List<OperationRecord>> ListOperationsAsync(int limit = 100, CancellationToken ct = default);
    Task<List<OperationRecord>> ListOperationsRangeAsync(DateTime? fromUtc, DateTime? toUtc, string? jobId = null, int limit = 500, int offset = 0, CancellationToken ct = default);
    Task SaveSnapshotAsync(SnapshotRecord snapshot, CancellationToken ct = default);
    Task MarkSnapshotRemovedAsync(string snapshotId, CancellationToken ct = default);
    Task DeleteSnapshotAsync(string snapshotId, CancellationToken ct = default);
    Task<bool> DeleteJobAsync(string jobId, CancellationToken ct = default);
    Task<bool> DeleteRepositoryAsync(string repositoryId, CancellationToken ct = default);
    Task<List<SnapshotRecord>> ListSnapshotsAsync(string? repositoryId = null, string? jobId = null, CancellationToken ct = default);
    Task SaveAnalyticsObservationAsync(AnalyticsObservation obs, CancellationToken ct = default);
    Task<List<AnalyticsObservation>> ListAnalyticsObservationsAsync(string repositoryId, DateTime fromUtc, DateTime toUtc, CancellationToken ct = default);
    Task<string?> GetIdempotencyResponseAsync(string idempotencyKey, string command, CancellationToken ct = default);
    Task SaveIdempotencyResponseAsync(string idempotencyKey, string command, string responseJson, CancellationToken ct = default);
    Task<IdempotencyClaimResult> TryClaimIdempotencyKeyAsync(string idempotencyKey, string command, string payloadFingerprint, string proposedOperationId, CancellationToken ct = default);
    Task CompleteIdempotencyKeyAsync(string idempotencyKey, string command, string? operationId, string responseJson, CancellationToken ct = default);
    Task ReleaseOrFailIdempotencyKeyAsync(string idempotencyKey, string command, CancellationToken ct = default);
    Task<List<(string IdempotencyKey, string Command, string? OperationId, string PayloadHash)>> ListInProgressIdempotencyKeysAsync(CancellationToken ct = default);
    Task SaveCleanupPlanAsync(CleanupPlan plan, CancellationToken ct = default);
    Task<CleanupPlan?> GetCleanupPlanAsync(string planId, CancellationToken ct = default);
    Task<List<CleanupPlan>> ListCleanupPlansAsync(string? jobId = null, CancellationToken ct = default);
}

public class SqliteMetadataStore : IMetadataStore
{
    private readonly string _connectionString;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private volatile bool _initialized;

    private static DateTime ParseUtc(string value)
    {
        var dt = DateTime.Parse(value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind);
        if (dt.Kind == DateTimeKind.Utc) return dt;
        if (dt.Kind == DateTimeKind.Local) return dt.ToUniversalTime();
        return DateTime.SpecifyKind(dt, DateTimeKind.Utc);
    }

    public SqliteMetadataStore(string databasePath)
    {
        var dir = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true
        };
        _connectionString = csb.ConnectionString;
    }

    public Task InitializeAsync(CancellationToken ct = default) => EnsureOpenAsync(ct);

    public async Task EnsureOpenAsync(CancellationToken ct = default)
    {
        if (_initialized) return;

        await _initLock.WaitAsync(ct);
        try
        {
            if (_initialized) return;

            await using var connection = await OpenConnectionAsync(ct);
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = "PRAGMA journal_mode = WAL;";
                await cmd.ExecuteNonQueryAsync(ct);
            }

            await ApplyMigrationsAsync(connection, ct);
            _initialized = true;
        }
        finally
        {
            _initLock.Release();
        }
    }

    private async Task<SqliteConnection> GetConnectionAsync(CancellationToken ct)
    {
        await EnsureOpenAsync(ct);
        return await OpenConnectionAsync(ct);
    }

    private async Task<SqliteConnection> OpenConnectionAsync(CancellationToken ct)
    {
        // Each caller owns its pooled connection. The scheduler and IPC can run in parallel.
        var connection = new SqliteConnection(_connectionString);
        try
        {
            await connection.OpenAsync(ct);
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "PRAGMA synchronous = NORMAL; PRAGMA busy_timeout = 5000;";
            await cmd.ExecuteNonQueryAsync(ct);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private async Task ApplyMigrationsAsync(SqliteConnection connection, CancellationToken ct)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            long currentVersion = 0;
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = "PRAGMA user_version;";
                var result = await cmd.ExecuteScalarAsync(ct);
                if (result != null && result != DBNull.Value)
                    currentVersion = Convert.ToInt64(result);
            }

            if (currentVersion < 1)
            {
                using var tx = connection.BeginTransaction();
                using var cmd = connection.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = @"
                    CREATE TABLE IF NOT EXISTS installations (
                        installation_id TEXT PRIMARY KEY,
                        owner_sid TEXT NOT NULL,
                        environment TEXT NOT NULL,
                        protocol_version INTEGER NOT NULL,
                        created_at_utc TEXT NOT NULL
                    );

                    CREATE TABLE IF NOT EXISTS repositories (
                        repository_id TEXT PRIMARY KEY,
                        name TEXT NOT NULL,
                        backend_kind INTEGER NOT NULL,
                        endpoint_secure_uri TEXT NOT NULL,
                        credential_ref TEXT,
                        capabilities_json TEXT NOT NULL,
                        observed_size_bytes INTEGER,
                        observed_at_utc TEXT
                    );

                    CREATE TABLE IF NOT EXISTS jobs (
                        job_id TEXT PRIMARY KEY,
                        display_name TEXT NOT NULL,
                        repository_id TEXT NOT NULL,
                        enabled INTEGER NOT NULL,
                        timeout_seconds INTEGER NOT NULL,
                        current_scope_revision_id TEXT NOT NULL,
                        FOREIGN KEY (repository_id) REFERENCES repositories(repository_id)
                    );

                    CREATE TABLE IF NOT EXISTS job_revisions (
                        scope_revision_id TEXT PRIMARY KEY,
                        job_id TEXT NOT NULL,
                        source_roots_json TEXT NOT NULL,
                        excludes_json TEXT NOT NULL,
                        schedule_json TEXT NOT NULL,
                        retention_json TEXT NOT NULL,
                        mirror_json TEXT NOT NULL,
                        allow_empty INTEGER NOT NULL,
                        effective_from_utc TEXT NOT NULL,
                        FOREIGN KEY (job_id) REFERENCES jobs(job_id)
                    );

                    CREATE TABLE IF NOT EXISTS schedule_occurrences (
                        occurrence_id TEXT PRIMARY KEY,
                        job_id TEXT NOT NULL,
                        scheduled_time_utc TEXT NOT NULL,
                        occurrence_type INTEGER NOT NULL,
                        status INTEGER NOT NULL,
                        terminal_attempt_id TEXT,
                        resolved_at_utc TEXT,
                        FOREIGN KEY (job_id) REFERENCES jobs(job_id)
                    );
                    CREATE UNIQUE INDEX IF NOT EXISTS idx_occurrences_unique ON schedule_occurrences(job_id, scheduled_time_utc);

                    CREATE TABLE IF NOT EXISTS operations (
                        operation_id TEXT PRIMARY KEY,
                        batch_id TEXT,
                        job_id TEXT NOT NULL,
                        occurrence_id TEXT,
                        attempt_number INTEGER NOT NULL,
                        operation_type INTEGER NOT NULL,
                        state INTEGER NOT NULL,
                        started_at_utc TEXT NOT NULL,
                        ended_at_utc TEXT,
                        exit_code INTEGER,
                        error_summary TEXT
                    );

                    CREATE TABLE IF NOT EXISTS operation_phases (
                        phase_id TEXT PRIMARY KEY,
                        operation_id TEXT NOT NULL,
                        phase_name INTEGER NOT NULL,
                        result INTEGER NOT NULL,
                        started_at_utc TEXT NOT NULL,
                        ended_at_utc TEXT,
                        error_details TEXT,
                        FOREIGN KEY (operation_id) REFERENCES operations(operation_id)
                    );

                    CREATE TABLE IF NOT EXISTS snapshots (
                        snapshot_id TEXT PRIMARY KEY,
                        repository_id TEXT NOT NULL,
                        job_id TEXT NOT NULL,
                        snapshot_time_utc TEXT NOT NULL,
                        paths_json TEXT NOT NULL,
                        tags_json TEXT NOT NULL,
                        summary_json TEXT NOT NULL,
                        is_managed INTEGER NOT NULL,
                        logical_bytes INTEGER NOT NULL,
                        packed_added_bytes INTEGER NOT NULL
                    );

                    CREATE TABLE IF NOT EXISTS analytics_observations (
                        observation_id TEXT PRIMARY KEY,
                        repository_id TEXT NOT NULL,
                        quantity_type TEXT NOT NULL,
                        value_bytes INTEGER NOT NULL,
                        method TEXT NOT NULL,
                        observed_at_utc TEXT NOT NULL
                    );

                    PRAGMA user_version = 1;
                ";
                await cmd.ExecuteNonQueryAsync(ct);
                tx.Commit();
            }

            if (currentVersion < 2)
            {
                using var tx = connection.BeginTransaction();
                using var cmd = connection.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = @"
                    CREATE TABLE IF NOT EXISTS ipc_idempotency (
                        idempotency_key TEXT NOT NULL,
                        command TEXT NOT NULL,
                        response_json TEXT NOT NULL,
                        created_at_utc TEXT NOT NULL,
                        PRIMARY KEY (idempotency_key, command)
                    );

                    CREATE TABLE IF NOT EXISTS cleanup_plans (
                        plan_id TEXT PRIMARY KEY,
                        repository_id TEXT NOT NULL,
                        job_id TEXT NOT NULL,
                        target_snapshot_ids_json TEXT NOT NULL,
                        status TEXT NOT NULL,
                        reason TEXT NOT NULL,
                        created_at_utc TEXT NOT NULL,
                        approved_at_utc TEXT
                    );

                    CREATE INDEX IF NOT EXISTS idx_operations_started ON operations(started_at_utc);
                    CREATE INDEX IF NOT EXISTS idx_phases_opid ON operation_phases(operation_id);

                    PRAGMA user_version = 2;
                ";
                await cmd.ExecuteNonQueryAsync(ct);
                tx.Commit();
            }

            if (currentVersion < 3)
            {
                var existingCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var infoCmd = connection.CreateCommand())
                {
                    infoCmd.CommandText = "PRAGMA table_info(ipc_idempotency);";
                    using var r = await infoCmd.ExecuteReaderAsync(ct);
                    while (await r.ReadAsync(ct))
                    {
                        existingCols.Add(r.GetString(1));
                    }
                }

                using var tx = connection.BeginTransaction();
                using var cmd = connection.CreateCommand();
                cmd.Transaction = tx;
                var alterSb = new System.Text.StringBuilder();
                if (!existingCols.Contains("payload_hash"))
                    alterSb.AppendLine("ALTER TABLE ipc_idempotency ADD COLUMN payload_hash TEXT NOT NULL DEFAULT '';");
                if (!existingCols.Contains("status"))
                    alterSb.AppendLine("ALTER TABLE ipc_idempotency ADD COLUMN status TEXT NOT NULL DEFAULT 'COMPLETED';");
                if (!existingCols.Contains("operation_id"))
                    alterSb.AppendLine("ALTER TABLE ipc_idempotency ADD COLUMN operation_id TEXT;");
                alterSb.AppendLine("PRAGMA user_version = 3;");
                cmd.CommandText = alterSb.ToString();
                await cmd.ExecuteNonQueryAsync(ct);
                tx.Commit();
            }

            if (currentVersion < 4)
            {
                var snapCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var infoCmd = connection.CreateCommand())
                {
                    infoCmd.CommandText = "PRAGMA table_info(snapshots);";
                    using var r = await infoCmd.ExecuteReaderAsync(ct);
                    while (await r.ReadAsync(ct))
                    {
                        snapCols.Add(r.GetString(1));
                    }
                }

                using var tx = connection.BeginTransaction();
                using var cmd = connection.CreateCommand();
                cmd.Transaction = tx;
                var alterSb = new System.Text.StringBuilder();
                if (!snapCols.Contains("operation_id"))
                    alterSb.AppendLine("ALTER TABLE snapshots ADD COLUMN operation_id TEXT;");
                if (!snapCols.Contains("scope_revision_id"))
                    alterSb.AppendLine("ALTER TABLE snapshots ADD COLUMN scope_revision_id TEXT;");
                if (!snapCols.Contains("completeness_status"))
                    alterSb.AppendLine("ALTER TABLE snapshots ADD COLUMN completeness_status TEXT;");
                if (!snapCols.Contains("captured_at_utc"))
                    alterSb.AppendLine("ALTER TABLE snapshots ADD COLUMN captured_at_utc TEXT;");
                if (!snapCols.Contains("is_removed"))
                    alterSb.AppendLine("ALTER TABLE snapshots ADD COLUMN is_removed INTEGER NOT NULL DEFAULT 0;");
                alterSb.AppendLine("CREATE INDEX IF NOT EXISTS idx_snapshots_job_time ON snapshots(job_id, snapshot_time_utc);");
                alterSb.AppendLine("CREATE INDEX IF NOT EXISTS idx_snapshots_op ON snapshots(operation_id);");
                alterSb.AppendLine("PRAGMA user_version = 4;");
                cmd.CommandText = alterSb.ToString();
                await cmd.ExecuteNonQueryAsync(ct);
                tx.Commit();
            }
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task SetInstallationInfoAsync(InstallationInfo info, CancellationToken ct = default)
    {
        await using var connection = await GetConnectionAsync(ct);
        await _writeLock.WaitAsync(ct);
        try
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = @"
                INSERT OR REPLACE INTO installations (installation_id, owner_sid, environment, protocol_version, created_at_utc)
                VALUES (@id, @sid, @env, @ver, @created);
            ";
            cmd.Parameters.AddWithValue("@id", info.InstallationId);
            cmd.Parameters.AddWithValue("@sid", info.OwnerSid);
            cmd.Parameters.AddWithValue("@env", info.Environment);
            cmd.Parameters.AddWithValue("@ver", info.ProtocolVersion);
            cmd.Parameters.AddWithValue("@created", info.CreatedAtUtc.ToString("o"));
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<InstallationInfo?> GetInstallationInfoAsync(CancellationToken ct = default)
    {
        await using var connection = await GetConnectionAsync(ct);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT installation_id, owner_sid, environment, protocol_version, created_at_utc FROM installations LIMIT 1;";
        using var reader = await cmd.ExecuteReaderAsync(ct);
        if (await reader.ReadAsync(ct))
        {
            return new InstallationInfo(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetInt32(3),
                ParseUtc(reader.GetString(4))
            );
        }
        return null;
    }

    public async Task SaveRepositoryAsync(RepositoryConfig repo, CancellationToken ct = default)
    {
        await using var connection = await GetConnectionAsync(ct);
        await _writeLock.WaitAsync(ct);
        try
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = @"
                INSERT OR REPLACE INTO repositories 
                (repository_id, name, backend_kind, endpoint_secure_uri, credential_ref, capabilities_json, observed_size_bytes, observed_at_utc)
                VALUES (@id, @name, @kind, @uri, @cred, @cap, @size, @time);
            ";
            cmd.Parameters.AddWithValue("@id", repo.RepositoryId);
            cmd.Parameters.AddWithValue("@name", repo.Name);
            cmd.Parameters.AddWithValue("@kind", (int)repo.BackendKind);
            cmd.Parameters.AddWithValue("@uri", repo.EndpointSecureUri);
            cmd.Parameters.AddWithValue("@cred", (object?)repo.CredentialRef ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@cap", repo.CapabilitiesJson);
            cmd.Parameters.AddWithValue("@size", (object?)repo.ObservedSizeBytes ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@time", repo.ObservedAtUtc.HasValue ? repo.ObservedAtUtc.Value.ToString("o") : DBNull.Value);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<RepositoryConfig?> GetRepositoryAsync(string repositoryId, CancellationToken ct = default)
    {
        await using var connection = await GetConnectionAsync(ct);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
            SELECT repository_id, name, backend_kind, endpoint_secure_uri, credential_ref, capabilities_json, observed_size_bytes, observed_at_utc
            FROM repositories WHERE repository_id = @id;
        ";
        cmd.Parameters.AddWithValue("@id", repositoryId);
        using var reader = await cmd.ExecuteReaderAsync(ct);
        if (await reader.ReadAsync(ct))
        {
            return new RepositoryConfig(
                reader.GetString(0),
                reader.GetString(1),
                (BackendKind)reader.GetInt32(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetInt64(6),
                reader.IsDBNull(7) ? null : ParseUtc(reader.GetString(7))
            );
        }
        return null;
    }

    public async Task<List<RepositoryConfig>> ListRepositoriesAsync(CancellationToken ct = default)
    {
        await using var connection = await GetConnectionAsync(ct);
        var list = new List<RepositoryConfig>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
            SELECT repository_id, name, backend_kind, endpoint_secure_uri, credential_ref, capabilities_json, observed_size_bytes, observed_at_utc
            FROM repositories ORDER BY name ASC;
        ";
        using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(new RepositoryConfig(
                reader.GetString(0),
                reader.GetString(1),
                (BackendKind)reader.GetInt32(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetInt64(6),
                reader.IsDBNull(7) ? null : ParseUtc(reader.GetString(7))
            ));
        }
        return list;
    }

    public async Task SaveJobAsync(JobConfig job, JobRevision revision, CancellationToken ct = default)
    {
        await using var connection = await GetConnectionAsync(ct);
        await _writeLock.WaitAsync(ct);
        try
        {
            using var tx = connection.BeginTransaction();

            using (var cmdJob = connection.CreateCommand())
            {
                cmdJob.Transaction = tx;
                cmdJob.CommandText = @"
                    INSERT OR REPLACE INTO jobs (job_id, display_name, repository_id, enabled, timeout_seconds, current_scope_revision_id)
                    VALUES (@jid, @name, @rid, @enabled, @timeout, @revId);
                ";
                cmdJob.Parameters.AddWithValue("@jid", job.JobId);
                cmdJob.Parameters.AddWithValue("@name", job.DisplayName);
                cmdJob.Parameters.AddWithValue("@rid", job.RepositoryId);
                cmdJob.Parameters.AddWithValue("@enabled", job.Enabled ? 1 : 0);
                cmdJob.Parameters.AddWithValue("@timeout", job.TimeoutSeconds);
                cmdJob.Parameters.AddWithValue("@revId", revision.ScopeRevisionId);
                await cmdJob.ExecuteNonQueryAsync(ct);
            }

            using (var cmdRev = connection.CreateCommand())
            {
                cmdRev.Transaction = tx;
                cmdRev.CommandText = @"
                    INSERT OR REPLACE INTO job_revisions 
                    (scope_revision_id, job_id, source_roots_json, excludes_json, schedule_json, retention_json, mirror_json, allow_empty, effective_from_utc)
                    VALUES (@revId, @jid, @roots, @exc, @sch, @ret, @mir, @empty, @eff);
                ";
                cmdRev.Parameters.AddWithValue("@revId", revision.ScopeRevisionId);
                cmdRev.Parameters.AddWithValue("@jid", job.JobId);
                cmdRev.Parameters.AddWithValue("@roots", JsonSerializer.Serialize(revision.SourceRoots));
                cmdRev.Parameters.AddWithValue("@exc", JsonSerializer.Serialize(revision.Excludes));
                cmdRev.Parameters.AddWithValue("@sch", JsonSerializer.Serialize(revision.Schedule));
                cmdRev.Parameters.AddWithValue("@ret", JsonSerializer.Serialize(revision.Retention));
                cmdRev.Parameters.AddWithValue("@mir", JsonSerializer.Serialize(revision.Mirror));
                cmdRev.Parameters.AddWithValue("@empty", revision.AllowEmpty ? 1 : 0);
                cmdRev.Parameters.AddWithValue("@eff", revision.EffectiveFromUtc.ToString("o"));
                await cmdRev.ExecuteNonQueryAsync(ct);
            }

            tx.Commit();
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<JobConfig?> GetJobAsync(string jobId, CancellationToken ct = default)
    {
        await using var connection = await GetConnectionAsync(ct);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT job_id, display_name, repository_id, enabled, timeout_seconds, current_scope_revision_id FROM jobs WHERE job_id = @id;";
        cmd.Parameters.AddWithValue("@id", jobId);
        using var reader = await cmd.ExecuteReaderAsync(ct);
        if (await reader.ReadAsync(ct))
        {
            return new JobConfig(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetInt32(3) == 1,
                reader.GetInt32(4),
                reader.GetString(5)
            );
        }
        return null;
    }

    public async Task<JobRevision?> GetLatestJobRevisionAsync(string jobId, CancellationToken ct = default)
    {
        await using var connection = await GetConnectionAsync(ct);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
            SELECT scope_revision_id, job_id, source_roots_json, excludes_json, schedule_json, retention_json, mirror_json, allow_empty, effective_from_utc
            FROM job_revisions WHERE job_id = @id ORDER BY effective_from_utc DESC LIMIT 1;
        ";
        cmd.Parameters.AddWithValue("@id", jobId);
        using var reader = await cmd.ExecuteReaderAsync(ct);
        if (await reader.ReadAsync(ct))
        {
            return new JobRevision(
                reader.GetString(0),
                reader.GetString(1),
                JsonSerializer.Deserialize<List<SourceRoot>>(reader.GetString(2)) ?? new(),
                JsonSerializer.Deserialize<List<string>>(reader.GetString(3)) ?? new(),
                JsonSerializer.Deserialize<ScheduleConfig>(reader.GetString(4))!,
                JsonSerializer.Deserialize<RetentionPolicy>(reader.GetString(5))!,
                JsonSerializer.Deserialize<MirrorConfig>(reader.GetString(6))!,
                reader.GetInt32(7) == 1,
                ParseUtc(reader.GetString(8))
            );
        }
        return null;
    }

    public async Task<List<JobRevision>> ListJobRevisionsAsync(string jobId, CancellationToken ct = default)
    {
        await using var connection = await GetConnectionAsync(ct);
        var list = new List<JobRevision>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
            SELECT scope_revision_id, job_id, source_roots_json, excludes_json, schedule_json, retention_json, mirror_json, allow_empty, effective_from_utc
            FROM job_revisions WHERE job_id = @id ORDER BY effective_from_utc ASC;
        ";
        cmd.Parameters.AddWithValue("@id", jobId);
        using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(new JobRevision(
                reader.GetString(0),
                reader.GetString(1),
                JsonSerializer.Deserialize<List<SourceRoot>>(reader.GetString(2)) ?? new(),
                JsonSerializer.Deserialize<List<string>>(reader.GetString(3)) ?? new(),
                JsonSerializer.Deserialize<ScheduleConfig>(reader.GetString(4))!,
                JsonSerializer.Deserialize<RetentionPolicy>(reader.GetString(5))!,
                JsonSerializer.Deserialize<MirrorConfig>(reader.GetString(6))!,
                reader.GetInt32(7) == 1,
                ParseUtc(reader.GetString(8))
            ));
        }
        return list;
    }

    public async Task<List<JobConfig>> ListJobsAsync(CancellationToken ct = default)
    {
        await using var connection = await GetConnectionAsync(ct);
        var list = new List<JobConfig>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT job_id, display_name, repository_id, enabled, timeout_seconds, current_scope_revision_id FROM jobs ORDER BY display_name ASC;";
        using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(new JobConfig(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetInt32(3) == 1,
                reader.GetInt32(4),
                reader.GetString(5)
            ));
        }
        return list;
    }

    public async Task<ScheduleOccurrence> GetOrCreateOccurrenceAsync(string jobId, DateTime scheduledUtc, OccurrenceType type, CancellationToken ct = default)
    {
        await using var connection = await GetConnectionAsync(ct);
        await _writeLock.WaitAsync(ct);
        try
        {
            // Deterministic Occurrence ID per ADR-007
            var occurrenceId = $"occ_{jobId}_{scheduledUtc:yyyyMMddHHmmss}";

            using var cmdCheck = connection.CreateCommand();
            cmdCheck.CommandText = "SELECT occurrence_id, job_id, scheduled_time_utc, occurrence_type, status, terminal_attempt_id, resolved_at_utc FROM schedule_occurrences WHERE occurrence_id = @id;";
            cmdCheck.Parameters.AddWithValue("@id", occurrenceId);
            using (var reader = await cmdCheck.ExecuteReaderAsync(ct))
            {
                if (await reader.ReadAsync(ct))
                {
                    return new ScheduleOccurrence(
                        reader.GetString(0),
                        reader.GetString(1),
                        ParseUtc(reader.GetString(2)),
                        (OccurrenceType)reader.GetInt32(3),
                        (OccurrenceStatus)reader.GetInt32(4),
                        reader.IsDBNull(5) ? null : reader.GetString(5),
                        reader.IsDBNull(6) ? null : ParseUtc(reader.GetString(6))
                    );
                }
            }

            using var cmdInsert = connection.CreateCommand();
            cmdInsert.CommandText = @"
                INSERT INTO schedule_occurrences (occurrence_id, job_id, scheduled_time_utc, occurrence_type, status)
                VALUES (@id, @jid, @time, @type, @status);
            ";
            cmdInsert.Parameters.AddWithValue("@id", occurrenceId);
            cmdInsert.Parameters.AddWithValue("@jid", jobId);
            cmdInsert.Parameters.AddWithValue("@time", scheduledUtc.ToString("o"));
            cmdInsert.Parameters.AddWithValue("@type", (int)type);
            cmdInsert.Parameters.AddWithValue("@status", (int)OccurrenceStatus.Pending);
            await cmdInsert.ExecuteNonQueryAsync(ct);

            return new ScheduleOccurrence(occurrenceId, jobId, scheduledUtc, type, OccurrenceStatus.Pending, null, null);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task UpdateOccurrenceStatusAsync(string occurrenceId, OccurrenceStatus status, string? terminalAttemptId, CancellationToken ct = default)
    {
        await using var connection = await GetConnectionAsync(ct);
        await _writeLock.WaitAsync(ct);
        try
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = @"
                UPDATE schedule_occurrences 
                SET status = @st, terminal_attempt_id = @att, resolved_at_utc = @res
                WHERE occurrence_id = @id;
            ";
            cmd.Parameters.AddWithValue("@st", (int)status);
            cmd.Parameters.AddWithValue("@att", (object?)terminalAttemptId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@res", DateTime.UtcNow.ToString("o"));
            cmd.Parameters.AddWithValue("@id", occurrenceId);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<List<ScheduleOccurrence>> ListOccurrencesAsync(DateTime fromUtc, DateTime toUtc, string? jobId = null, CancellationToken ct = default)
    {
        await using var connection = await GetConnectionAsync(ct);
        var list = new List<ScheduleOccurrence>();
        using var cmd = connection.CreateCommand();
        var sql = "SELECT occurrence_id, job_id, scheduled_time_utc, occurrence_type, status, terminal_attempt_id, resolved_at_utc FROM schedule_occurrences WHERE scheduled_time_utc >= @from AND scheduled_time_utc <= @to";
        if (!string.IsNullOrEmpty(jobId))
        {
            sql += " AND job_id = @jid";
            cmd.Parameters.AddWithValue("@jid", jobId);
        }
        sql += " ORDER BY scheduled_time_utc ASC;";
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@from", fromUtc.ToString("o"));
        cmd.Parameters.AddWithValue("@to", toUtc.ToString("o"));

        using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(new ScheduleOccurrence(
                reader.GetString(0),
                reader.GetString(1),
                ParseUtc(reader.GetString(2)),
                (OccurrenceType)reader.GetInt32(3),
                (OccurrenceStatus)reader.GetInt32(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : ParseUtc(reader.GetString(6))
            ));
        }
        return list;
    }

    public async Task SaveOperationAsync(OperationRecord op, CancellationToken ct = default)
    {
        await using var connection = await GetConnectionAsync(ct);
        await _writeLock.WaitAsync(ct);
        try
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = @"
                INSERT OR REPLACE INTO operations 
                (operation_id, batch_id, job_id, occurrence_id, attempt_number, operation_type, state, started_at_utc, ended_at_utc, exit_code, error_summary)
                VALUES (@oid, @bid, @jid, @occId, @att, @type, @state, @start, @end, @exit, @err);
            ";
            cmd.Parameters.AddWithValue("@oid", op.OperationId);
            cmd.Parameters.AddWithValue("@bid", (object?)op.BatchId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@jid", op.JobId);
            cmd.Parameters.AddWithValue("@occId", (object?)op.OccurrenceId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@att", op.AttemptNumber);
            cmd.Parameters.AddWithValue("@type", (int)op.OperationType);
            cmd.Parameters.AddWithValue("@state", (int)op.State);
            cmd.Parameters.AddWithValue("@start", op.StartedAtUtc.ToString("o"));
            cmd.Parameters.AddWithValue("@end", op.EndedAtUtc.HasValue ? op.EndedAtUtc.Value.ToString("o") : DBNull.Value);
            cmd.Parameters.AddWithValue("@exit", (object?)op.ExitCode ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@err", (object?)op.ErrorSummary ?? DBNull.Value);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<OperationRecord?> GetOperationAsync(string operationId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(operationId)) return null;
        await using var connection = await GetConnectionAsync(ct);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
            SELECT operation_id, batch_id, job_id, occurrence_id, attempt_number, operation_type, state, started_at_utc, ended_at_utc, exit_code, error_summary
            FROM operations WHERE operation_id = @oid LIMIT 1;
        ";
        cmd.Parameters.AddWithValue("@oid", operationId);
        using var reader = await cmd.ExecuteReaderAsync(ct);
        if (await reader.ReadAsync(ct))
        {
            return new OperationRecord(
                reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.GetInt32(4),
                (OperationType)reader.GetInt32(5),
                (OperationState)reader.GetInt32(6),
                ParseUtc(reader.GetString(7)),
                reader.IsDBNull(8) ? null : ParseUtc(reader.GetString(8)),
                reader.IsDBNull(9) ? null : reader.GetInt32(9),
                reader.IsDBNull(10) ? null : reader.GetString(10)
            );
        }
        return null;
    }

    public async Task SaveOperationPhaseAsync(OperationPhaseRecord phase, CancellationToken ct = default)
    {
        await using var connection = await GetConnectionAsync(ct);
        await _writeLock.WaitAsync(ct);
        try
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = @"
                INSERT OR REPLACE INTO operation_phases (phase_id, operation_id, phase_name, result, started_at_utc, ended_at_utc, error_details)
                VALUES (@pid, @oid, @name, @res, @start, @end, @err);
            ";
            cmd.Parameters.AddWithValue("@pid", phase.PhaseId);
            cmd.Parameters.AddWithValue("@oid", phase.OperationId);
            cmd.Parameters.AddWithValue("@name", (int)phase.PhaseName);
            cmd.Parameters.AddWithValue("@res", (int)phase.Result);
            cmd.Parameters.AddWithValue("@start", phase.StartedAtUtc.ToString("o"));
            cmd.Parameters.AddWithValue("@end", phase.EndedAtUtc.HasValue ? phase.EndedAtUtc.Value.ToString("o") : DBNull.Value);
            cmd.Parameters.AddWithValue("@err", (object?)phase.ErrorDetails ?? DBNull.Value);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<List<OperationRecord>> ListOperationsAsync(int limit = 100, CancellationToken ct = default)
    {
        await using var connection = await GetConnectionAsync(ct);
        var list = new List<OperationRecord>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
            SELECT operation_id, batch_id, job_id, occurrence_id, attempt_number, operation_type, state, started_at_utc, ended_at_utc, exit_code, error_summary
            FROM operations ORDER BY started_at_utc DESC LIMIT @lim;
        ";
        cmd.Parameters.AddWithValue("@lim", limit);
        using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(new OperationRecord(
                reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.GetInt32(4),
                (OperationType)reader.GetInt32(5),
                (OperationState)reader.GetInt32(6),
                ParseUtc(reader.GetString(7)),
                reader.IsDBNull(8) ? null : ParseUtc(reader.GetString(8)),
                reader.IsDBNull(9) ? null : reader.GetInt32(9),
                reader.IsDBNull(10) ? null : reader.GetString(10)
            ));
        }
        return list;
    }

    public async Task<List<OperationRecord>> ListOperationsRangeAsync(
        DateTime? fromUtc,
        DateTime? toUtc,
        string? jobId = null,
        int limit = 500,
        int offset = 0,
        CancellationToken ct = default)
    {
        await using var connection = await GetConnectionAsync(ct);
        var list = new List<OperationRecord>();
        using var cmd = connection.CreateCommand();
        var sql = @"
            SELECT operation_id, batch_id, job_id, occurrence_id, attempt_number, operation_type, state, started_at_utc, ended_at_utc, exit_code, error_summary
            FROM operations WHERE 1=1";
        if (fromUtc.HasValue)
        {
            sql += " AND started_at_utc >= @from";
            cmd.Parameters.AddWithValue("@from", DateTime.SpecifyKind(fromUtc.Value, DateTimeKind.Utc).ToString("o"));
        }
        if (toUtc.HasValue)
        {
            sql += " AND started_at_utc <= @to";
            cmd.Parameters.AddWithValue("@to", DateTime.SpecifyKind(toUtc.Value, DateTimeKind.Utc).ToString("o"));
        }
        if (!string.IsNullOrWhiteSpace(jobId))
        {
            sql += " AND job_id = @jid";
            cmd.Parameters.AddWithValue("@jid", jobId);
        }
        sql += " ORDER BY started_at_utc DESC LIMIT @lim OFFSET @off;";
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@lim", Math.Clamp(limit, 1, 2000));
        cmd.Parameters.AddWithValue("@off", Math.Max(0, offset));

        using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(new OperationRecord(
                reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.GetInt32(4),
                (OperationType)reader.GetInt32(5),
                (OperationState)reader.GetInt32(6),
                ParseUtc(reader.GetString(7)),
                reader.IsDBNull(8) ? null : ParseUtc(reader.GetString(8)),
                reader.IsDBNull(9) ? null : reader.GetInt32(9),
                reader.IsDBNull(10) ? null : reader.GetString(10)
            ));
        }
        return list;
    }

    public async Task SaveSnapshotAsync(SnapshotRecord snapshot, CancellationToken ct = default)
    {
        await using var connection = await GetConnectionAsync(ct);
        await _writeLock.WaitAsync(ct);
        try
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = @"
                INSERT OR REPLACE INTO snapshots 
                (snapshot_id, repository_id, job_id, snapshot_time_utc, paths_json, tags_json, summary_json, is_managed, logical_bytes, packed_added_bytes, operation_id, scope_revision_id, completeness_status, captured_at_utc, is_removed)
                VALUES (@sid, @rid, @jid, @time, @paths, @tags, @sum, @managed, @logical, @packed, @opid, @revid, @comp, @cap, @rem);
            ";
            cmd.Parameters.AddWithValue("@sid", snapshot.SnapshotId);
            cmd.Parameters.AddWithValue("@rid", snapshot.RepositoryId);
            cmd.Parameters.AddWithValue("@jid", snapshot.JobId);
            cmd.Parameters.AddWithValue("@time", DateTime.SpecifyKind(snapshot.SnapshotTimeUtc, DateTimeKind.Utc).ToString("o"));
            cmd.Parameters.AddWithValue("@paths", JsonSerializer.Serialize(snapshot.Paths));
            cmd.Parameters.AddWithValue("@tags", JsonSerializer.Serialize(snapshot.Tags));
            cmd.Parameters.AddWithValue("@sum", snapshot.SummaryJson);
            cmd.Parameters.AddWithValue("@managed", snapshot.IsManaged ? 1 : 0);
            cmd.Parameters.AddWithValue("@logical", snapshot.LogicalBytes);
            cmd.Parameters.AddWithValue("@packed", snapshot.PackedAddedBytes);
            cmd.Parameters.AddWithValue("@opid", (object?)snapshot.OperationId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@revid", (object?)snapshot.ScopeRevisionId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@comp", (object?)snapshot.CompletenessStatus ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@cap", snapshot.CapturedAtUtc.HasValue ? DateTime.SpecifyKind(snapshot.CapturedAtUtc.Value, DateTimeKind.Utc).ToString("o") : DBNull.Value);
            cmd.Parameters.AddWithValue("@rem", snapshot.IsRemoved ? 1 : 0);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task MarkSnapshotRemovedAsync(string snapshotId, CancellationToken ct = default)
    {
        await using var connection = await GetConnectionAsync(ct);
        await _writeLock.WaitAsync(ct);
        try
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "UPDATE snapshots SET is_removed = 1 WHERE snapshot_id = @sid;";
            cmd.Parameters.AddWithValue("@sid", snapshotId);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<List<SnapshotRecord>> ListSnapshotsAsync(string? repositoryId = null, string? jobId = null, CancellationToken ct = default)
    {
        await using var connection = await GetConnectionAsync(ct);
        var list = new List<SnapshotRecord>();
        using var cmd = connection.CreateCommand();
        var sql = "SELECT snapshot_id, repository_id, job_id, snapshot_time_utc, paths_json, tags_json, summary_json, is_managed, logical_bytes, packed_added_bytes, operation_id, scope_revision_id, completeness_status, captured_at_utc, is_removed FROM snapshots WHERE 1=1";
        if (!string.IsNullOrEmpty(repositoryId))
        {
            sql += " AND repository_id = @rid";
            cmd.Parameters.AddWithValue("@rid", repositoryId);
        }
        if (!string.IsNullOrEmpty(jobId))
        {
            sql += " AND job_id = @jid";
            cmd.Parameters.AddWithValue("@jid", jobId);
        }
        sql += " ORDER BY snapshot_time_utc DESC;";
        cmd.CommandText = sql;

        using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(new SnapshotRecord(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                ParseUtc(reader.GetString(3)),
                JsonSerializer.Deserialize<List<string>>(reader.GetString(4)) ?? new(),
                JsonSerializer.Deserialize<List<string>>(reader.GetString(5)) ?? new(),
                reader.GetString(6),
                reader.GetInt32(7) == 1,
                reader.GetInt64(8),
                reader.GetInt64(9),
                reader.IsDBNull(10) ? null : reader.GetString(10),
                reader.IsDBNull(11) ? null : reader.GetString(11),
                reader.IsDBNull(12) ? null : reader.GetString(12),
                reader.IsDBNull(13) ? null : ParseUtc(reader.GetString(13)),
                !reader.IsDBNull(14) && reader.GetInt32(14) == 1
            ));
        }
        return list;
    }

    public async Task DeleteSnapshotAsync(string snapshotId, CancellationToken ct = default)
    {
        await using var connection = await GetConnectionAsync(ct);
        await _writeLock.WaitAsync(ct);
        try
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "DELETE FROM snapshots WHERE snapshot_id = @sid;";
            cmd.Parameters.AddWithValue("@sid", snapshotId);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<bool> DeleteJobAsync(string jobId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(jobId)) return false;

        await using var connection = await GetConnectionAsync(ct);
        await _writeLock.WaitAsync(ct);
        try
        {
            using var tx = connection.BeginTransaction();

            using (var delOcc = connection.CreateCommand())
            {
                delOcc.Transaction = tx;
                delOcc.CommandText = "DELETE FROM schedule_occurrences WHERE job_id = @jid;";
                delOcc.Parameters.AddWithValue("@jid", jobId);
                await delOcc.ExecuteNonQueryAsync(ct);
            }

            using (var delRev = connection.CreateCommand())
            {
                delRev.Transaction = tx;
                delRev.CommandText = "DELETE FROM job_revisions WHERE job_id = @jid;";
                delRev.Parameters.AddWithValue("@jid", jobId);
                await delRev.ExecuteNonQueryAsync(ct);
            }

            int deletedRows;
            using (var delJob = connection.CreateCommand())
            {
                delJob.Transaction = tx;
                delJob.CommandText = "DELETE FROM jobs WHERE job_id = @jid;";
                delJob.Parameters.AddWithValue("@jid", jobId);
                deletedRows = await delJob.ExecuteNonQueryAsync(ct);
            }

            tx.Commit();
            return deletedRows > 0;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<bool> DeleteRepositoryAsync(string repositoryId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(repositoryId)) return false;

        await using var connection = await GetConnectionAsync(ct);
        await _writeLock.WaitAsync(ct);
        try
        {
            using var tx = connection.BeginTransaction();

            using (var checkJobs = connection.CreateCommand())
            {
                checkJobs.Transaction = tx;
                checkJobs.CommandText = "SELECT COUNT(1) FROM jobs WHERE repository_id = @rid;";
                checkJobs.Parameters.AddWithValue("@rid", repositoryId);
                var count = Convert.ToInt64(await checkJobs.ExecuteScalarAsync(ct));
                if (count > 0)
                {
                    throw new InvalidOperationException($"Cannot delete repository '{repositoryId}' because {count} backup plan(s) still reference it.");
                }
            }

            using (var delObs = connection.CreateCommand())
            {
                delObs.Transaction = tx;
                delObs.CommandText = "DELETE FROM analytics_observations WHERE repository_id = @rid;";
                delObs.Parameters.AddWithValue("@rid", repositoryId);
                await delObs.ExecuteNonQueryAsync(ct);
            }

            int deletedRows;
            using (var delRepo = connection.CreateCommand())
            {
                delRepo.Transaction = tx;
                delRepo.CommandText = "DELETE FROM repositories WHERE repository_id = @rid;";
                delRepo.Parameters.AddWithValue("@rid", repositoryId);
                deletedRows = await delRepo.ExecuteNonQueryAsync(ct);
            }

            tx.Commit();
            return deletedRows > 0;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task SaveAnalyticsObservationAsync(AnalyticsObservation obs, CancellationToken ct = default)
    {
        await using var connection = await GetConnectionAsync(ct);
        await _writeLock.WaitAsync(ct);
        try
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = @"
                INSERT OR REPLACE INTO analytics_observations 
                (observation_id, repository_id, quantity_type, value_bytes, method, observed_at_utc)
                VALUES (@oid, @rid, @type, @val, @meth, @time);
            ";
            cmd.Parameters.AddWithValue("@oid", obs.ObservationId);
            cmd.Parameters.AddWithValue("@rid", obs.RepositoryId);
            cmd.Parameters.AddWithValue("@type", obs.QuantityType);
            cmd.Parameters.AddWithValue("@val", obs.ValueBytes);
            cmd.Parameters.AddWithValue("@meth", obs.Method);
            cmd.Parameters.AddWithValue("@time", obs.ObservedAtUtc.ToString("o"));
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<List<AnalyticsObservation>> ListAnalyticsObservationsAsync(string repositoryId, DateTime fromUtc, DateTime toUtc, CancellationToken ct = default)
    {
        await using var connection = await GetConnectionAsync(ct);
        var list = new List<AnalyticsObservation>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
            SELECT observation_id, repository_id, quantity_type, value_bytes, method, observed_at_utc
            FROM analytics_observations 
            WHERE repository_id = @rid AND observed_at_utc >= @from AND observed_at_utc <= @to
            ORDER BY observed_at_utc ASC;
        ";
        cmd.Parameters.AddWithValue("@rid", repositoryId);
        cmd.Parameters.AddWithValue("@from", fromUtc.ToString("o"));
        cmd.Parameters.AddWithValue("@to", toUtc.ToString("o"));

        using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(new AnalyticsObservation(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetInt64(3),
                reader.GetString(4),
                ParseUtc(reader.GetString(5))
            ));
        }
        return list;
    }

    public async Task<List<OperationPhaseRecord>> ListOperationPhasesAsync(string operationId, CancellationToken ct = default)
    {
        await using var connection = await GetConnectionAsync(ct);
        var list = new List<OperationPhaseRecord>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
            SELECT phase_id, operation_id, phase_name, result, started_at_utc, ended_at_utc, error_details
            FROM operation_phases WHERE operation_id = @oid ORDER BY started_at_utc ASC;
        ";
        cmd.Parameters.AddWithValue("@oid", operationId);

        using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(new OperationPhaseRecord(
                reader.GetString(0),
                reader.GetString(1),
                (PhaseName)reader.GetInt32(2),
                (PhaseResult)reader.GetInt32(3),
                ParseUtc(reader.GetString(4)),
                reader.IsDBNull(5) ? null : ParseUtc(reader.GetString(5)),
                reader.IsDBNull(6) ? null : reader.GetString(6)
            ));
        }
        return list;
    }

    public async Task<List<OperationPhaseRecord>> ListRecentOperationPhasesAsync(DateTime fromUtc, CancellationToken ct = default)
    {
        await using var connection = await GetConnectionAsync(ct);
        var list = new List<OperationPhaseRecord>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
            SELECT phase_id, operation_id, phase_name, result, started_at_utc, ended_at_utc, error_details
            FROM operation_phases WHERE started_at_utc >= @from ORDER BY started_at_utc ASC;
        ";
        cmd.Parameters.AddWithValue("@from", fromUtc.ToString("o"));

        using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(new OperationPhaseRecord(
                reader.GetString(0),
                reader.GetString(1),
                (PhaseName)reader.GetInt32(2),
                (PhaseResult)reader.GetInt32(3),
                ParseUtc(reader.GetString(4)),
                reader.IsDBNull(5) ? null : ParseUtc(reader.GetString(5)),
                reader.IsDBNull(6) ? null : reader.GetString(6)
            ));
        }
        return list;
    }

    public async Task<string?> GetIdempotencyResponseAsync(string idempotencyKey, string command, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey)) return null;
        await using var connection = await GetConnectionAsync(ct);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
            SELECT response_json FROM ipc_idempotency
            WHERE idempotency_key = @key AND command = @cmd AND status = 'COMPLETED' LIMIT 1;
        ";
        cmd.Parameters.AddWithValue("@key", idempotencyKey);
        cmd.Parameters.AddWithValue("@cmd", command);
        var res = await cmd.ExecuteScalarAsync(ct);
        return res == null || res == DBNull.Value ? null : Convert.ToString(res);
    }

    public async Task SaveIdempotencyResponseAsync(string idempotencyKey, string command, string responseJson, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey)) return;
        await using var connection = await GetConnectionAsync(ct);
        await _writeLock.WaitAsync(ct);
        try
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO ipc_idempotency (idempotency_key, command, response_json, created_at_utc, payload_hash, status, operation_id)
                VALUES (@key, @cmd, @json, @created, '', 'COMPLETED', NULL)
                ON CONFLICT(idempotency_key, command) DO UPDATE SET
                    response_json = excluded.response_json,
                    status = 'COMPLETED';
            ";
            cmd.Parameters.AddWithValue("@key", idempotencyKey);
            cmd.Parameters.AddWithValue("@cmd", command);
            cmd.Parameters.AddWithValue("@json", responseJson);
            cmd.Parameters.AddWithValue("@created", DateTime.UtcNow.ToString("o"));
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<IdempotencyClaimResult> TryClaimIdempotencyKeyAsync(
        string idempotencyKey,
        string command,
        string payloadFingerprint,
        string proposedOperationId,
        CancellationToken ct = default)
    {
        await using var connection = await GetConnectionAsync(ct);
        await _writeLock.WaitAsync(ct);
        try
        {
            using var tx = connection.BeginTransaction();
            using (var checkCmd = connection.CreateCommand())
            {
                checkCmd.Transaction = tx;
                checkCmd.CommandText = @"
                    SELECT status, payload_hash, operation_id, response_json
                    FROM ipc_idempotency
                    WHERE idempotency_key = @key AND command = @cmd
                    LIMIT 1;
                ";
                checkCmd.Parameters.AddWithValue("@key", idempotencyKey);
                checkCmd.Parameters.AddWithValue("@cmd", command);

                using var reader = await checkCmd.ExecuteReaderAsync(ct);
                if (await reader.ReadAsync(ct))
                {
                    var status = reader.IsDBNull(0) ? "COMPLETED" : reader.GetString(0);
                    var existingHash = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                    var existingOpId = reader.IsDBNull(2) ? null : reader.GetString(2);
                    var existingResp = reader.IsDBNull(3) ? null : reader.GetString(3);

                    if (!string.IsNullOrEmpty(existingHash) &&
                        !string.Equals(existingHash, payloadFingerprint, StringComparison.OrdinalIgnoreCase))
                    {
                        tx.Commit();
                        return new IdempotencyClaimResult(IdempotencyClaimStatus.PayloadMismatch, existingOpId, null);
                    }

                    if (string.Equals(status, "COMPLETED", StringComparison.OrdinalIgnoreCase))
                    {
                        tx.Commit();
                        return new IdempotencyClaimResult(IdempotencyClaimStatus.Completed, existingOpId, existingResp);
                    }

                    tx.Commit();
                    return new IdempotencyClaimResult(IdempotencyClaimStatus.InProgress, existingOpId, null);
                }
            }

            using (var insertCmd = connection.CreateCommand())
            {
                insertCmd.Transaction = tx;
                insertCmd.CommandText = @"
                    INSERT INTO ipc_idempotency (idempotency_key, command, response_json, created_at_utc, payload_hash, status, operation_id)
                    VALUES (@key, @cmd, '', @created, @hash, 'IN_PROGRESS', @opId);
                ";
                insertCmd.Parameters.AddWithValue("@key", idempotencyKey);
                insertCmd.Parameters.AddWithValue("@cmd", command);
                insertCmd.Parameters.AddWithValue("@created", DateTime.UtcNow.ToString("o"));
                insertCmd.Parameters.AddWithValue("@hash", payloadFingerprint);
                insertCmd.Parameters.AddWithValue("@opId", string.IsNullOrWhiteSpace(proposedOperationId) ? DBNull.Value : proposedOperationId);
                await insertCmd.ExecuteNonQueryAsync(ct);
            }

            tx.Commit();
            return new IdempotencyClaimResult(IdempotencyClaimStatus.Acquired, proposedOperationId, null);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task CompleteIdempotencyKeyAsync(
        string idempotencyKey,
        string command,
        string? operationId,
        string responseJson,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey)) return;
        await using var connection = await GetConnectionAsync(ct);
        await _writeLock.WaitAsync(ct);
        try
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO ipc_idempotency (idempotency_key, command, response_json, created_at_utc, payload_hash, status, operation_id)
                VALUES (@key, @cmd, @json, @created, '', 'COMPLETED', @opId)
                ON CONFLICT(idempotency_key, command) DO UPDATE SET
                    status = 'COMPLETED',
                    response_json = excluded.response_json,
                    operation_id = COALESCE(excluded.operation_id, ipc_idempotency.operation_id);
            ";
            cmd.Parameters.AddWithValue("@key", idempotencyKey);
            cmd.Parameters.AddWithValue("@cmd", command);
            cmd.Parameters.AddWithValue("@json", responseJson);
            cmd.Parameters.AddWithValue("@created", DateTime.UtcNow.ToString("o"));
            cmd.Parameters.AddWithValue("@opId", string.IsNullOrWhiteSpace(operationId) ? DBNull.Value : operationId);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task ReleaseOrFailIdempotencyKeyAsync(string idempotencyKey, string command, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey)) return;
        await using var connection = await GetConnectionAsync(ct);
        await _writeLock.WaitAsync(ct);
        try
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = @"
                DELETE FROM ipc_idempotency
                WHERE idempotency_key = @key AND command = @cmd AND status = 'IN_PROGRESS';
            ";
            cmd.Parameters.AddWithValue("@key", idempotencyKey);
            cmd.Parameters.AddWithValue("@cmd", command);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<List<(string IdempotencyKey, string Command, string? OperationId, string PayloadHash)>> ListInProgressIdempotencyKeysAsync(CancellationToken ct = default)
    {
        await using var connection = await GetConnectionAsync(ct);
        var list = new List<(string, string, string?, string)>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
            SELECT idempotency_key, command, operation_id, payload_hash
            FROM ipc_idempotency
            WHERE status = 'IN_PROGRESS'
            ORDER BY created_at_utc ASC;
        ";
        using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add((
                reader.GetString(0),
                reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? string.Empty : reader.GetString(3)
            ));
        }
        return list;
    }

    public async Task SaveCleanupPlanAsync(CleanupPlan plan, CancellationToken ct = default)
    {
        await using var connection = await GetConnectionAsync(ct);
        await _writeLock.WaitAsync(ct);
        try
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = @"
                INSERT OR REPLACE INTO cleanup_plans
                (plan_id, repository_id, job_id, target_snapshot_ids_json, status, reason, created_at_utc, approved_at_utc)
                VALUES (@pid, @rid, @jid, @targets, @status, @reason, @created, @approved);
            ";
            cmd.Parameters.AddWithValue("@pid", plan.PlanId);
            cmd.Parameters.AddWithValue("@rid", plan.RepositoryId);
            cmd.Parameters.AddWithValue("@jid", plan.JobId);
            cmd.Parameters.AddWithValue("@targets", JsonSerializer.Serialize(plan.TargetSnapshotIds));
            cmd.Parameters.AddWithValue("@status", plan.Status);
            cmd.Parameters.AddWithValue("@reason", plan.Reason);
            cmd.Parameters.AddWithValue("@created", plan.CreatedAtUtc.ToString("o"));
            cmd.Parameters.AddWithValue("@approved", plan.ApprovedAtUtc.HasValue ? plan.ApprovedAtUtc.Value.ToString("o") : DBNull.Value);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<CleanupPlan?> GetCleanupPlanAsync(string planId, CancellationToken ct = default)
    {
        await using var connection = await GetConnectionAsync(ct);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
            SELECT plan_id, repository_id, job_id, target_snapshot_ids_json, status, reason, created_at_utc, approved_at_utc
            FROM cleanup_plans WHERE plan_id = @pid LIMIT 1;
        ";
        cmd.Parameters.AddWithValue("@pid", planId);
        using var reader = await cmd.ExecuteReaderAsync(ct);
        if (await reader.ReadAsync(ct))
        {
            return new CleanupPlan(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                JsonSerializer.Deserialize<List<string>>(reader.GetString(3)) ?? new(),
                reader.GetString(4),
                reader.GetString(5),
                ParseUtc(reader.GetString(6)),
                reader.IsDBNull(7) ? null : ParseUtc(reader.GetString(7))
            );
        }
        return null;
    }

    public async Task<List<CleanupPlan>> ListCleanupPlansAsync(string? jobId = null, CancellationToken ct = default)
    {
        await using var connection = await GetConnectionAsync(ct);
        var list = new List<CleanupPlan>();
        using var cmd = connection.CreateCommand();
        var sql = "SELECT plan_id, repository_id, job_id, target_snapshot_ids_json, status, reason, created_at_utc, approved_at_utc FROM cleanup_plans WHERE 1=1";
        if (!string.IsNullOrWhiteSpace(jobId))
        {
            sql += " AND job_id = @jid";
            cmd.Parameters.AddWithValue("@jid", jobId);
        }
        sql += " ORDER BY created_at_utc DESC;";
        cmd.CommandText = sql;

        using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(new CleanupPlan(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                JsonSerializer.Deserialize<List<string>>(reader.GetString(3)) ?? new(),
                reader.GetString(4),
                reader.GetString(5),
                ParseUtc(reader.GetString(6)),
                reader.IsDBNull(7) ? null : ParseUtc(reader.GetString(7))
            ));
        }
        return list;
    }

    public void Dispose()
    {
        _writeLock.Dispose();
        _initLock.Dispose();
    }
}
