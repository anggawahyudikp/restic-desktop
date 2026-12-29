using System.Security.Cryptography;
using System.Text;
using ResticDesktop.Core.Enums;
using ResticDesktop.Core.Ipc;
using ResticDesktop.Core.Models;
using ResticDesktop.Core.Security;
using ResticDesktop.Engine;
using ResticDesktop.Storage;
using Xunit;

namespace ResticDesktop.Tests;

public class CoreAcceptanceTests : IDisposable
{
    [Fact]
    public void NamedUncShareRootIsAValidSource()
    {
        var validator = new PathValidator();
        const string share = @"\\nas-test\Project files";
        Assert.True(validator.IsPathSafeForSource(share, [], out var reason), reason);
        Assert.False(validator.IsPathSafeForSource(share, [share + @"\repository"], out _));
        Assert.False(validator.IsPathSafeForSource(@"C:\", [], out _));
        Assert.False(validator.IsPathSafeForSource(@"\\nas-test\C$\Windows", [], out _));
        Assert.False(validator.IsPathSafeForSource(@"\\nas-test\ADMIN$", [], out _));
    }

    private readonly string _testRoot;
    private readonly string _labRepoPath;
    private readonly string _labSourcePath;
    private readonly string _pinnedResticExe;
    private readonly string _pinnedSha256 = "B0DD1FD21EEA5D8FE1325F55F7118213C21F36DE8A261E04C0624A5AB9FD7830";

    public CoreAcceptanceTests()
    {
        _testRoot = Path.Combine(Path.GetTempPath(), "ResticDesktop_Test_" + Guid.NewGuid().ToString("N"));
        _labRepoPath = Path.Combine(_testRoot, "repo");
        _labSourcePath = Path.Combine(_testRoot, "source");
        _pinnedResticExe = ResticEngineAdapter.ResolveBundledEnginePath() ?? throw new FileNotFoundException("Bundled restic.exe not found.");

        Directory.CreateDirectory(_testRoot);
        Directory.CreateDirectory(_labSourcePath);

        // Populate synthetic LAB fixture files (Unicode, large file, empty file)
        File.WriteAllText(Path.Combine(_labSourcePath, "laporan_keuangan.txt"), "Laporan Keuangan Q3 2026 PT ABC");
        File.WriteAllText(Path.Combine(_labSourcePath, "catatan_unicode_日本語_äöü.txt"), "Dokumen uji coba Unicode");
        File.WriteAllBytes(Path.Combine(_labSourcePath, "empty_file.bin"), Array.Empty<byte>());

        // 1 MB dummy file
        var dummyBytes = new byte[1024 * 1024];
        Random.Shared.NextBytes(dummyBytes);
        File.WriteAllBytes(Path.Combine(_labSourcePath, "data_besar.bin"), dummyBytes);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_testRoot))
            {
                Directory.Delete(_testRoot, recursive: true);
            }
        }
        catch
        {
            // Ignore test cleanup errors
        }
    }

    [Fact]
    public void AC001_Verify_Pinned_Restic_Engine_Binary()
    {
        var adapter = new ResticEngineAdapter(_pinnedResticExe, _pinnedSha256);
        var isValid = adapter.VerifyEngineBinary(out var versionString, out var error);

        Assert.True(isValid, $"Engine verification failed: {error}");
        Assert.Contains("restic", versionString, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(error);
    }

    [Fact]
    public void AC007_Reject_Dangerous_Source_And_Restore_Path_Overlaps()
    {
        var validator = new PathValidator();
        var restrictedRoots = new List<string> { _labRepoPath, @"C:\BackupLab\Mirrors" };

        // Test 1: System directory blocked
        var safe = validator.IsPathSafeForSource(@"C:\Windows\System32", restrictedRoots, out var reason);
        Assert.False(safe);
        Assert.Contains("operating system", reason, StringComparison.OrdinalIgnoreCase);

        // Test 2: Overlap with repository root blocked
        safe = validator.IsPathSafeForSource(_labRepoPath, restrictedRoots, out reason);
        Assert.False(safe);
        Assert.Contains("conflicts directly", reason, StringComparison.OrdinalIgnoreCase);

        // Test 3: Subdirectory inside repository blocked
        safe = validator.IsPathSafeForSource(Path.Combine(_labRepoPath, "data"), restrictedRoots, out reason);
        Assert.False(safe);

        // Test 4: Root partition drive (C:\) directly blocked
        safe = validator.IsPathSafeForSource(@"C:\", restrictedRoots, out reason);
        Assert.False(safe);

        // Test 5: Valid lab source path allowed
        safe = validator.IsPathSafeForSource(_labSourcePath, restrictedRoots, out reason);
        Assert.True(safe, reason);
    }

    [Fact]
    public void AC032_Secret_Redactor_Masks_Credentials_In_Uris_And_Text()
    {
        var redactor = new SecretRedactor();

        var input1 = "restic backup --password super_secret_pass123 C:\\Source";
        var redacted1 = redactor.Redact(input1);
        Assert.DoesNotContain("super_secret_pass123", redacted1);
        Assert.Contains("***REDACTED***", redacted1);

        var input2 = "s3:https://access_key:secret_key_999@s3.ap-southeast-1.amazonaws.com/my-bucket";
        var redacted2 = redactor.RedactUri(input2);
        Assert.DoesNotContain("secret_key_999", redacted2);
        Assert.Contains("***REDACTED***", redacted2);
    }

    [Fact]
    public async Task AC003_Schedule_Occurrence_Uniqueness_And_Idempotency()
    {
        var dbPath = Path.Combine(_testRoot, "metadata.db");
        using var store = new SqliteMetadataStore(dbPath);
        await store.InitializeAsync();

        // Seed parent repo and job to satisfy SQLite Foreign Key (ADR-009)
        var repo = new RepositoryConfig("repo-01", "Test Repo", BackendKind.Local, "C:\\repo", null, "{}", null, null);
        await store.SaveRepositoryAsync(repo);
        var job = new JobConfig("job-test-01", "Test Job", "repo-01", true, 3600, "rev-01");
        var rev = new JobRevision("rev-01", "job-test-01", new(), new(), new("daily", "20:30", "Asia/Jakarta", "once"), new(true, "keep_within", "30d", "this_job"), new(false, false, null, "generation_staging"), false, DateTime.UtcNow);
        await store.SaveJobAsync(job, rev);

        var scheduledTime = new DateTime(2026, 11, 13, 20, 30, 0, DateTimeKind.Utc);
        var occ1 = await store.GetOrCreateOccurrenceAsync("job-test-01", scheduledTime, OccurrenceType.Scheduled);
        var occ2 = await store.GetOrCreateOccurrenceAsync("job-test-01", scheduledTime, OccurrenceType.Scheduled);

        // Idempotency: both must return the EXACT same Occurrence ID!
        Assert.Equal(occ1.OccurrenceId, occ2.OccurrenceId);
        Assert.Equal(OccurrenceStatus.Pending, occ1.Status);
    }

    [Fact]
    public void AC035_Recovery_Kit_Encrypted_Export_And_Import_Drill()
    {
        var originalData = new RecoveryKitData
        {
            InstallationId = "inst_lab_test_2026",
            ExportedAtUtc = DateTime.UtcNow,
            RepositoriesAndPassphrases = new Dictionary<string, string>
            {
                { "repo-lab-01", "P@ssw0rdResticLab2026!" }
            },
            ProviderSecrets = new Dictionary<string, string>
            {
                { "aws_secret", "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY" }
            }
        };

        var correctPassword = "StrongUserPassword123#";
        var wrongPassword = "WrongPassword!";

        // Export
        var recoveryPackageJson = RecoveryKitManager.ExportRecoveryKitJson(originalData, correctPassword);
        Assert.NotNull(recoveryPackageJson);

        // Import with wrong password MUST throw CryptographicException or AuthenticationTagMismatchException!
        Assert.ThrowsAny<CryptographicException>(() =>
        {
            RecoveryKitManager.ImportRecoveryKitJson(recoveryPackageJson, wrongPassword);
        });

        // Import with correct password MUST succeed and restore exact data
        var importedData = RecoveryKitManager.ImportRecoveryKitJson(recoveryPackageJson, correctPassword);
        Assert.Equal(originalData.InstallationId, importedData.InstallationId);
        Assert.Equal("P@ssw0rdResticLab2026!", importedData.RepositoriesAndPassphrases["repo-lab-01"]);
    }

    [Fact]
    public void AC028_Audit_Log_Writer_Generates_Summary_And_Manifest_Sha256()
    {
        var logsRoot = Path.Combine(_testRoot, "logs");
        var writer = new AuditLogWriter(logsRoot);
        var opDir = writer.GetOperationLogDirectory(DateTime.UtcNow, "op_test_001");

        var op = new OperationRecord(
            OperationId: "op_test_001",
            BatchId: null,
            JobId: "job_test",
            OccurrenceId: "occ_001",
            AttemptNumber: 1,
            OperationType: OperationType.Backup,
            State: OperationState.Success,
            StartedAtUtc: DateTime.UtcNow.AddMinutes(-2),
            EndedAtUtc: DateTime.UtcNow,
            ExitCode: 0,
            ErrorSummary: null
        );

        var phases = new List<OperationPhaseRecord>
        {
            new("ph_1", op.OperationId, PhaseName.Preflight, PhaseResult.Success, DateTime.UtcNow.AddMinutes(-2), DateTime.UtcNow.AddMinutes(-1), null),
            new("ph_2", op.OperationId, PhaseName.Backup, PhaseResult.Success, DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow, null)
        };

        writer.WriteSummaryFiles(opDir, op, phases, "Sample Restic Raw Log Output", "snap_abc123");

        Assert.True(File.Exists(Path.Combine(opDir, "summary.txt")));
        Assert.True(File.Exists(Path.Combine(opDir, "summary.json")));
        Assert.True(File.Exists(Path.Combine(opDir, "engine_raw.log")));
        Assert.True(File.Exists(Path.Combine(opDir, "manifest.sha256")));

        var manifestContent = File.ReadAllText(Path.Combine(opDir, "manifest.sha256"));
        Assert.Contains("summary.txt", manifestContent);
        Assert.Contains("summary.json", manifestContent);
        Assert.Contains("engine_raw.log", manifestContent);
    }

    [Fact]
    public async Task AC004_AC005_Real_Restic_Init_Backup_And_Version_Drill()
    {
        var repoPassword = "TestLabPassword2026!";
        var adapter = new ResticEngineAdapter(_pinnedResticExe, _pinnedSha256);

        // 1. Init Repository
        var initRes = await adapter.InitRepositoryAsync(_labRepoPath, repoPassword);
        Assert.Equal(OperationState.Success, initRes.TerminalState);

        // 2. AC-004: First Backup of synthetic LAB fixture
        var backup1Res = await adapter.BackupAsync(
            _labRepoPath,
            repoPassword,
            new[] { _labSourcePath },
            new[] { "job:test-job", "app:restic-desktop" }
        );

        Assert.Equal(0, backup1Res.ExitCode);
        Assert.Equal(OperationState.Success, backup1Res.TerminalState);
        Assert.False(string.IsNullOrEmpty(backup1Res.SnapshotId));
        Assert.True(backup1Res.TotalFilesProcessed >= 4);

        // 3. AC-005: Second backup after modifying and adding files
        var newFile = Path.Combine(_labSourcePath, "dokumen_tambahan.txt");
        File.WriteAllText(newFile, "Konten dokumen revisi baru");

        var backup2Res = await adapter.BackupAsync(
            _labRepoPath,
            repoPassword,
            new[] { _labSourcePath },
            new[] { "job:test-job", "app:restic-desktop" }
        );

        Assert.True(backup2Res.TerminalState == OperationState.Success, $"Backup 2 failed with error: {backup2Res.ErrorMessage}, Output: {backup2Res.RawOutput}");
        Assert.NotEqual(backup1Res.SnapshotId, backup2Res.SnapshotId);
        Assert.True(backup2Res.FilesNew >= 1);

        // 4. List Snapshots: Must have 2 snapshots
        var snapshots = await adapter.ListSnapshotsAsync(_labRepoPath, repoPassword);
        Assert.Equal(2, snapshots.Count);

        // 5. Restore subset to new folder using subfolder tree syntax (DEC-08)
        var restoreTargetDir = Path.Combine(_testRoot, "restored_folder");
        var treePath = "/" + _labSourcePath.Replace("\\", "/").Replace(":", "");
        var restoreRes = await adapter.RestoreSnapshotAsync(_labRepoPath, repoPassword, $"{backup2Res.SnapshotId}:{treePath}", restoreTargetDir);
        Assert.True(restoreRes.TerminalState == OperationState.Success, $"Restore failed: {restoreRes.ErrorMessage}, Output: {restoreRes.RawOutput}");

        // Verify restored file contents match source exactly
        var restoredFile = Directory.GetFiles(restoreTargetDir, "dokumen_tambahan.txt", SearchOption.AllDirectories).FirstOrDefault();
        Assert.NotNull(restoredFile);
        Assert.Equal("Konten dokumen revisi baru", File.ReadAllText(restoredFile));
    }

    [Fact]
    public void AC010_Exit0_Without_Summary_Must_Be_Classified_As_Failed()
    {
        // AC-010: Exit 0 without summary JSON or snapshot ID must not be reported as SUCCESS
        // Directly invoke production engine classifier:
        var (state, error) = ResticEngineAdapter.ClassifyExecutionResult(
            exitCode: 0,
            isBackupCmd: true,
            snapshotId: null,
            summaryRaw: null,
            stderr: string.Empty
        );

        Assert.Equal(OperationState.Failed, state);
        Assert.NotNull(error);
        Assert.Contains("summary", error, StringComparison.OrdinalIgnoreCase);

        // Also verify valid exit 0 with summary and snapshot produces Success
        var (successState, successError) = ResticEngineAdapter.ClassifyExecutionResult(
            exitCode: 0,
            isBackupCmd: true,
            snapshotId: "snap-abc12345",
            summaryRaw: "{\"message_type\":\"summary\",\"snapshot_id\":\"snap-abc12345\"}",
            stderr: string.Empty
        );
        Assert.Equal(OperationState.Success, successState);
        Assert.Null(successError);
    }

    [Fact]
    public async Task AC015_Graceful_Cancellation_With_Token()
    {
        var repoPassword = "TestCancelPassword2026!";
        var adapter = new ResticEngineAdapter(_pinnedResticExe, _pinnedSha256);

        using var cts = new CancellationTokenSource();
        cts.Cancel(); // Cancel immediately

        var result = await adapter.BackupAsync(
            _labRepoPath,
            repoPassword,
            new[] { _labSourcePath },
            new[] { "job:cancel-test" },
            ct: cts.Token
        );

        Assert.Equal(OperationState.Cancelled, result.TerminalState);
        Assert.Contains("cancelled", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }
}
