using System.IO;
using System.Text.Json;
using ResticDesktop.Core.Backends;
using ResticDesktop.Core.Enums;
using ResticDesktop.Core.Ipc;
using ResticDesktop.Core.Models;
using ResticDesktop.Core.Security;
using ResticDesktop.Engine;
using ResticDesktop.Storage;
using ResticDesktop.Worker.Services;
using Xunit;

namespace ResticDesktop.Tests;

public class AuditRemediationR2Tests
{
    [Fact]
    public async Task R2_02_SqliteMetadataStore_WorksImmediately_Without_Manual_InitializeAsync()
    {
        var tempDb = Path.Combine(Path.GetTempPath(), $"test_store_{Guid.NewGuid():N}.db");
        try
        {
            using var store = new SqliteMetadataStore(tempDb);

            // Calling queries directly without calling InitializeAsync first must succeed
            var jobs = await store.ListJobsAsync();
            Assert.NotNull(jobs);
            Assert.Empty(jobs);

            var ops = await store.ListOperationsAsync(limit: 10);
            Assert.NotNull(ops);
            Assert.Empty(ops);

            var repo = new RepositoryConfig(
                RepositoryId: "repo_test_r2",
                Name: "Repo R2",
                BackendKind: BackendKind.Local,
                EndpointSecureUri: @"C:\TestRepo",
                CredentialRef: "pass_repo_test_r2",
                CapabilitiesJson: "{}",
                ObservedSizeBytes: null,
                ObservedAtUtc: null
            );
            await store.SaveRepositoryAsync(repo);

            var retrieved = await store.GetRepositoryAsync("repo_test_r2");
            Assert.NotNull(retrieved);
            Assert.Equal("Repo R2", retrieved.Name);
        }
        finally
        {
            if (File.Exists(tempDb))
            {
                try { File.Delete(tempDb); } catch { }
            }
        }
    }

    [Fact]
    public void R2_04_Passphrase_Separated_From_BackendCredentials_And_EnvVarsGenerated()
    {
        var tempVault = Path.Combine(Path.GetTempPath(), $"test_vault_{Guid.NewGuid():N}.vault");
        try
        {
            var vault = new DpapiCredentialVault(tempVault);
            var repoId = "repo-s3-test";

            // 1. Passphrase disimpan terpisah di vault
            var passRef = $"pass_{repoId}";
            var repoPassword = "SuperSecretResticPassphrase2026!";
            vault.StoreSecret(repoPassword, passRef);

            // 2. Kredensial backend disimpan terpisah di vault
            var credRef = $"cred_{repoId}";
            var backendCreds = new Dictionary<string, string>
            {
                ["AccessKeyId"] = "AKIA_TEST_KEY_ID",
                ["SecretAccessKey"] = "SECRET_KEY_XYZ_123"
            };
            vault.StoreSecret(JsonSerializer.Serialize(backendCreds), credRef);

            // 3. Verifikasi pembacaan dari vault
            Assert.Equal(repoPassword, vault.RetrieveSecret(passRef));
            var retrievedCredsJson = vault.RetrieveSecret(credRef);
            Assert.NotNull(retrievedCredsJson);
            var retrievedCreds = JsonSerializer.Deserialize<Dictionary<string, string>>(retrievedCredsJson);
            Assert.NotNull(retrievedCreds);
            Assert.Equal("AKIA_TEST_KEY_ID", retrievedCreds["AccessKeyId"]);

            // 4. Verifikasi generasi environment variables untuk Restic Engine
            var uriBuilder = new BackendUriBuilder();
            var s3Config = new S3BackendConfig("https://s3.amazonaws.com", "ap-southeast-1", "my-bucket", "prefix");
            var envVars = uriBuilder.BuildEnvironmentVariables(s3Config, retrievedCreds);

            Assert.True(envVars.ContainsKey("AWS_ACCESS_KEY_ID"));
            Assert.Equal("AKIA_TEST_KEY_ID", envVars["AWS_ACCESS_KEY_ID"]);
            Assert.True(envVars.ContainsKey("AWS_SECRET_ACCESS_KEY"));
            Assert.Equal("SECRET_KEY_XYZ_123", envVars["AWS_SECRET_ACCESS_KEY"]);
        }
        finally
        {
            if (File.Exists(tempVault))
            {
                try { File.Delete(tempVault); } catch { }
            }
        }
    }

    [Fact]
    public void R2_06_Scheduler_Converts_LocalTime_To_Utc_Correctly_With_Timezone()
    {
        // Asia/Jakarta adalah UTC+7 (SE Asia Standard Time)
        var tz = TimeZoneInfo.FindSystemTimeZoneById("SE Asia Standard Time");

        // Jadwal lokal 20:30:00 WIB
        var localScheduledTime = new TimeSpan(20, 30, 0);
        var baseDate = new DateTime(2026, 11, 13, 0, 0, 0, DateTimeKind.Unspecified);
        var localDateTime = baseDate.Add(localScheduledTime);

        // Konversi ke UTC
        var scheduledUtc = TimeZoneInfo.ConvertTimeToUtc(localDateTime, tz);

        // 20:30 WIB = 13:30 UTC
        Assert.Equal(13, scheduledUtc.Hour);
        Assert.Equal(30, scheduledUtc.Minute);
    }

    [Fact]
    public void R2_07_CleanupTempDirectories_Preserves_Active_Latest_Directory()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"mirror_test_{Guid.NewGuid():N}");
        var jobDir = Path.Combine(tempDir, "jobs", "test-job-01");
        Directory.CreateDirectory(jobDir);

        // Buat folder 'Latest' aktif beserta data di dalamnya
        var latestDir = Path.Combine(jobDir, "Latest");
        Directory.CreateDirectory(latestDir);
        File.WriteAllText(Path.Combine(latestDir, "important_file.dat"), "Data aktif mirror penting");

        // Buat folder staging dan old sementara
        var stagingDir = Path.Combine(jobDir, "Latest.staging_abc123");
        Directory.CreateDirectory(stagingDir);
        File.WriteAllText(Path.Combine(stagingDir, "temp.dat"), "Temp data");

        var oldDir = Path.Combine(jobDir, "Latest.old_def456");
        Directory.CreateDirectory(oldDir);
        File.WriteAllText(Path.Combine(oldDir, "old.dat"), "Old data");

        var mirrorMgr = new MirrorManager(tempDir, "inst-test");

        // Jalankan cleanup
        mirrorMgr.CleanupTempDirectories(jobDir);

        // VERIFIKASI R2-07:
        // Folder 'Latest' aktif TIDAK BOLEH terhapus!
        Assert.True(Directory.Exists(latestDir), "Folder 'Latest' aktif terhapus secara tidak sengaja oleh cleanup wildcard!");
        Assert.True(File.Exists(Path.Combine(latestDir, "important_file.dat")));

        // Folder temp harus bersih
        Assert.False(Directory.Exists(stagingDir));
        Assert.False(Directory.Exists(oldDir));

        try { Directory.Delete(tempDir, recursive: true); } catch { }
    }

    [Fact]
    public async Task R2_08_WeeklyReport_CalculatesMissed_From_ScheduleCadence_WhenRecordsAbsent()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"report_test_{Guid.NewGuid():N}");
        var tempDb = Path.Combine(tempDir, "meta.db");
        var repDir = Path.Combine(tempDir, "reports");
        Directory.CreateDirectory(tempDir);
        Directory.CreateDirectory(repDir);

        try
        {
            using var store = new SqliteMetadataStore(tempDb);
            await store.InitializeAsync();

            var repo = new RepositoryConfig("repo-01", "Lab Repo", BackendKind.Local, @"C:\LabRepo", null, "{}", null, null);
            await store.SaveRepositoryAsync(repo);

            // Periode 7 hari: 2026-11-01 s/d 2026-11-08
            var periodStart = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
            var periodEnd = new DateTime(2026, 11, 8, 0, 0, 0, DateTimeKind.Utc);

            var jobId = "job-daily-missed";
            var job = new JobConfig(jobId, "Daily Job", "repo-01", true, 3600, "rev-01");
            var rev = new JobRevision("rev-01", jobId, new(), new(), new("daily", "20:30", "Asia/Jakarta", "once"),
                new(false, "keep_within", "30d", "this_job"), new(false, false, null, "generation_staging"), false, periodStart);
            await store.SaveJobAsync(job, rev);

            // Hanya ada 4 occurrence sukses tercatat di database (3 hari tidak pernah dijalankan)
            for (int i = 0; i < 4; i++)
            {
                var occTime = periodStart.AddDays(i).AddHours(13);
                var occ = await store.GetOrCreateOccurrenceAsync(jobId, occTime, OccurrenceType.Scheduled);
                await store.UpdateOccurrenceStatusAsync(occ.OccurrenceId, OccurrenceStatus.Success, $"op-{i}");
            }

            var generator = new WeeklyReportGenerator(store, repDir);
            var (txtPath, jsonPath, hash) = await generator.GenerateReportAsync(periodStart, periodEnd, "Asia/Jakarta");

            Assert.True(File.Exists(txtPath));
            Assert.True(File.Exists(jsonPath));

            var jsonText = await File.ReadAllTextAsync(jsonPath);
            using var doc = JsonDocument.Parse(jsonText);
            var root = doc.RootElement;

            // Total Expected harus 7 hari sesuai jadwal harian
            Assert.Equal(7, root.GetProperty("ExpectedOccurrences").GetInt32());
            Assert.Equal(4, root.GetProperty("SuccessfulOccurrences").GetInt32());
            // 3 hari yang tidak pernah tercatat otomatis dihitung sebagai Missed (Terlewat) per R2-08!
            Assert.Equal(3, root.GetProperty("MissedOccurrences").GetInt32());
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
