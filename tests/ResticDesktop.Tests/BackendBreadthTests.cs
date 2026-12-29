using ResticDesktop.Core.Backends;
using ResticDesktop.Core.Enums;
using ResticDesktop.Engine.Backends;

namespace ResticDesktop.Tests;

public class BackendBreadthTests
{
    private readonly BackendUriBuilder _builder = new();
    private readonly BackendWizardService _service = new();

    #region BE-01 s/d BE-10: URI Building Tests

    [Fact]
    public void BE01_Local_BuildsCorrectUri()
    {
        var config = new LocalBackendConfig(@"D:\Backups\ResticRepo");
        var uri = _builder.BuildRepositoryUri(config);
        Assert.Equal(@"D:\Backups\ResticRepo", uri);
    }

    [Fact]
    public void BE02_Smb_BuildsCorrectUri()
    {
        var config = new SmbBackendConfig(@"\\nas01\share\backup", "CORP", "restic-svc");
        var uri = _builder.BuildRepositoryUri(config);
        Assert.Equal(@"\\nas01\share\backup", uri);
    }

    [Fact]
    public void BE03_Sftp_BuildsCorrectUri()
    {
        var config = new SftpBackendConfig("backup.lan", 2222, "restic", "srv/repo", null);
        var uri = _builder.BuildRepositoryUri(config);
        Assert.Equal("sftp:restic@backup.lan:2222/srv/repo", uri);
    }

    [Fact]
    public void BE04_Rest_BuildsCorrectUri()
    {
        var config = new RestBackendConfig("https://rest.lan:8000/", IsAppendOnly: true);
        var uri = _builder.BuildRepositoryUri(config);
        Assert.Equal("rest:https://rest.lan:8000/", uri);
    }

    [Fact]
    public void BE05_S3_BuildsCorrectUri()
    {
        var configWithPrefix = new S3BackendConfig("https://s3.ap-southeast-1.amazonaws.com", "ap-southeast-1", "my-bucket", "sub/folder");
        var uriWithPrefix = _builder.BuildRepositoryUri(configWithPrefix);
        Assert.Equal("s3:https://s3.ap-southeast-1.amazonaws.com/my-bucket/sub/folder", uriWithPrefix);

        var configDefaultEndpoint = new S3BackendConfig("", "us-east-1", "plain-bucket", null);
        var uriDefault = _builder.BuildRepositoryUri(configDefaultEndpoint);
        Assert.Equal("s3:https://s3.amazonaws.com/plain-bucket", uriDefault);
    }

    [Fact]
    public void BE06_B2_BuildsCorrectUri()
    {
        var config = new B2BackendConfig("b2-backup-bucket", "laptop-alpha");
        var uri = _builder.BuildRepositoryUri(config);
        Assert.Equal("b2:b2-backup-bucket:laptop-alpha", uri);

        var configNoPrefix = new B2BackendConfig("b2-root-bucket", null);
        Assert.Equal("b2:b2-root-bucket", _builder.BuildRepositoryUri(configNoPrefix));
    }

    [Fact]
    public void BE07_Azure_BuildsCorrectUri()
    {
        var config = new AzureBackendConfig("mystorageaccount", "restic-backups", "pc01");
        var uri = _builder.BuildRepositoryUri(config);
        Assert.Equal("azure:restic-backups:/pc01", uri);

        var configNoPrefix = new AzureBackendConfig("mystorageaccount", "restic-backups", null);
        Assert.Equal("azure:restic-backups:/", _builder.BuildRepositoryUri(configNoPrefix));
    }

    [Fact]
    public void BE08_Gcs_BuildsCorrectUri()
    {
        var config = new GcsBackendConfig("gcs-restic-vault", "dept/finance");
        var uri = _builder.BuildRepositoryUri(config);
        Assert.Equal("gs:gcs-restic-vault:/dept/finance", uri);
    }

    [Fact]
    public void BE09_Swift_BuildsCorrectUri()
    {
        var config = new SwiftBackendConfig("https://auth.cloud.lan/v3", "swift-container", "daily", "DefaultTenant");
        var uri = _builder.BuildRepositoryUri(config);
        Assert.Equal("swift:swift-container:/daily", uri);
    }

    [Fact]
    public void BE10_Rclone_BuildsCorrectUri()
    {
        var config = new RcloneBackendConfig("onedrive-remote", "Backups/Restic");
        var uri = _builder.BuildRepositoryUri(config);
        Assert.Equal("rclone:onedrive-remote:Backups/Restic", uri);
    }

    #endregion

    #region Environment Variables & Credential Redaction Tests (AC-040)

    [Fact]
    public void AC040_SanitizedPreview_NeverLeaksSecrets()
    {
        var s3 = new S3BackendConfig("https://s3.amazonaws.com", "us-east-1", "secure-bucket", "lab");
        var s3Creds = new Dictionary<string, string>
        {
            ["AccessKeyId"] = "AKIAIOSFODNN7EXAMPLE",
            ["SecretAccessKey"] = "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY"
        };
        var env = _builder.BuildEnvironmentVariables(s3, s3Creds);
        var preview = _builder.BuildSanitizedPreview(s3);

        Assert.Equal("AKIAIOSFODNN7EXAMPLE", env["AWS_ACCESS_KEY_ID"]);
        Assert.Equal("wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY", env["AWS_SECRET_ACCESS_KEY"]);
        Assert.DoesNotContain("wJalrXUtnFEMI/K7MDENG", preview);
    }

    [Fact]
    public void B2_And_Azure_EnvironmentVariables_MappedCorrectly()
    {
        var b2 = new B2BackendConfig("b2-bucket", null);
        var b2Creds = new Dictionary<string, string>
        {
            ["AccountId"] = "b2-acc-12345",
            ["ApplicationKey"] = "b2-app-key-secret"
        };
        var b2Env = _builder.BuildEnvironmentVariables(b2, b2Creds);
        Assert.Equal("b2-acc-12345", b2Env["B2_ACCOUNT_ID"]);
        Assert.Equal("b2-app-key-secret", b2Env["B2_ACCOUNT_KEY"]);

        var az = new AzureBackendConfig("azaccount", "azcontainer", null);
        var azCreds = new Dictionary<string, string>
        {
            ["AccountKey"] = "azure-super-secret-key=="
        };
        var azEnv = _builder.BuildEnvironmentVariables(az, azCreds);
        Assert.Equal("azaccount", azEnv["AZURE_ACCOUNT_NAME"]);
        Assert.Equal("azure-super-secret-key==", azEnv["AZURE_ACCOUNT_KEY"]);
    }

    [Fact]
    public void Gcs_And_Swift_EnvironmentVariables_MappedCorrectly()
    {
        var gcs = new GcsBackendConfig("gcs-bucket", null);
        var gcsCreds = new Dictionary<string, string>
        {
            ["ServiceAccountKeyPath"] = @"C:\Keys\gcs-sa.json"
        };
        var gcsEnv = _builder.BuildEnvironmentVariables(gcs, gcsCreds);
        Assert.Equal(@"C:\Keys\gcs-sa.json", gcsEnv["GOOGLE_APPLICATION_CREDENTIALS"]);

        var swift = new SwiftBackendConfig("https://swift.auth/v3", "swift-box", null, "FinanceTenant");
        var swCreds = new Dictionary<string, string>
        {
            ["Username"] = "swiftuser",
            ["Password"] = "swiftpass"
        };
        var swEnv = _builder.BuildEnvironmentVariables(swift, swCreds);
        Assert.Equal("https://swift.auth/v3", swEnv["OS_AUTH_URL"]);
        Assert.Equal("FinanceTenant", swEnv["OS_TENANT_NAME"]);
        Assert.Equal("swiftuser", swEnv["OS_USERNAME"]);
        Assert.Equal("swiftpass", swEnv["OS_PASSWORD"]);
    }

    #endregion

    #region Syntax Validation Tests

    [Theory]
    [InlineData("", false)]
    [InlineData(@"C:\Local\Backup", true)]
    public void Local_Validation_EnforcesNonEmptyPath(string path, bool expectedValid)
    {
        var config = new LocalBackendConfig(path);
        var valid = _builder.ValidateConfig(config, out var error);
        Assert.Equal(expectedValid, valid);
        if (!expectedValid) Assert.NotEmpty(error);
    }

    [Theory]
    [InlineData(@"D:\NotUnc", false)]
    [InlineData(@"\\server\share", true)]
    public void Smb_Validation_EnforcesUncFormat(string path, bool expectedValid)
    {
        var config = new SmbBackendConfig(path, null, null);
        var valid = _builder.ValidateConfig(config, out var error);
        Assert.Equal(expectedValid, valid);
    }

    [Theory]
    [InlineData("ftp://rest.lan:8000/", false)]
    [InlineData("not-a-url", false)]
    [InlineData("https://rest.lan:8000/", true)]
    [InlineData("http://127.0.0.1:8000/", true)]
    public void Rest_Validation_EnforcesHttpOrHttps(string url, bool expectedValid)
    {
        var config = new RestBackendConfig(url, false);
        var valid = _builder.ValidateConfig(config, out var error);
        Assert.Equal(expectedValid, valid);
    }

    [Fact]
    public void CloudBackends_Validation_EnforcesBucketAndContainerNames()
    {
        var emptyS3 = new S3BackendConfig("https://s3.amazonaws.com", "us-east-1", "", null);
        Assert.False(_builder.ValidateConfig(emptyS3, out _));

        var emptyB2 = new B2BackendConfig("", null);
        Assert.False(_builder.ValidateConfig(emptyB2, out _));

        var emptyAz = new AzureBackendConfig("acc", "", null);
        Assert.False(_builder.ValidateConfig(emptyAz, out _));

        var emptyGcs = new GcsBackendConfig("", null);
        Assert.False(_builder.ValidateConfig(emptyGcs, out _));

        var emptyRclone = new RcloneBackendConfig("", "path");
        Assert.False(_builder.ValidateConfig(emptyRclone, out _));
    }

    #endregion

    #region Connection Probe & Capability Tests (ADR-008)

    [Fact]
    public async Task TestConnection_LocalExistingFolder_ReturnsSuccessAndFullCapabilities()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"restic_test_local_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var config = new LocalBackendConfig(tempDir);
            var result = await _service.TestConnectionAsync(config, new Dictionary<string, string>());

            Assert.Equal(BackendTestStatus.Success, result.Status);
            Assert.True(result.Capabilities.CanRead);
            Assert.True(result.Capabilities.CanWrite);
            Assert.True(result.Capabilities.CanPrune);
            Assert.False(result.Capabilities.IsAppendOnly);
            Assert.False(result.Capabilities.RequiresHelperBinary);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task TestConnection_LocalInvalidRoot_ReturnsFailed()
    {
        var config = new LocalBackendConfig(@"Z:\NonExistentDriveLetterXYZ\Subfolder");
        var result = await _service.TestConnectionAsync(config, new Dictionary<string, string>());

        Assert.Equal(BackendTestStatus.Failed, result.Status);
        Assert.False(result.Capabilities.CanWrite);
    }

    [Fact]
    public async Task TestConnection_RestAppendOnly_ReflectsCapabilities()
    {
        var config = new RestBackendConfig("http://127.0.0.1:54321/", IsAppendOnly: true);
        var result = await _service.TestConnectionAsync(config, new Dictionary<string, string>());

        // Server offline locally -> PendingExternalValidation per ADR-008
        Assert.Equal(BackendTestStatus.PendingExternalValidation, result.Status);
        Assert.True(result.Capabilities.IsAppendOnly);
        Assert.False(result.Capabilities.CanPrune); // Append-only disables prune
        Assert.False(result.Capabilities.RequiresHelperBinary);
    }

    [Fact]
    public async Task TestConnection_Sftp_DetectsHelperRequirement()
    {
        var config = new SftpBackendConfig("backup.lan", 22, "restic", "repo", null);
        var result = await _service.TestConnectionAsync(config, new Dictionary<string, string>());

        Assert.Equal(BackendTestStatus.PendingExternalValidation, result.Status);
        Assert.True(result.Capabilities.RequiresHelperBinary);
        Assert.Equal("ssh/sftp", result.Capabilities.HelperBinaryName);
    }

    [Fact]
    public async Task TestConnection_CloudMissingCredentials_ReturnsFailed()
    {
        var s3 = new S3BackendConfig("https://s3.amazonaws.com", "us-east-1", "my-bucket", null);
        var result = await _service.TestConnectionAsync(s3, new Dictionary<string, string>());

        Assert.Equal(BackendTestStatus.Failed, result.Status);
        Assert.Contains("Required credentials for S3", result.Message);
    }

    [Fact]
    public async Task TestConnection_CloudWithCredentials_ReturnsPendingExternalValidation_PerADR008()
    {
        var s3 = new S3BackendConfig("https://s3.amazonaws.com", "us-east-1", "my-bucket", null);
        var creds = new Dictionary<string, string>
        {
            ["AccessKeyId"] = "test-key-id",
            ["SecretAccessKey"] = "test-secret"
        };

        var result = await _service.TestConnectionAsync(s3, creds);

        // Per ADR-008 & RD-006: Status PENDING tidak boleh mengklaim izin terverifikasi true
        Assert.Equal(BackendTestStatus.PendingExternalValidation, result.Status);
        Assert.False(result.Capabilities.CanRead);
        Assert.False(result.Capabilities.CanWrite);
        Assert.False(result.Capabilities.CanPrune);
        Assert.False(result.Capabilities.RequiresHelperBinary);
    }

    [Fact]
    public async Task TestConnection_Rclone_DetectsHelperRequirement()
    {
        var rc = new RcloneBackendConfig("drive", "backup");
        var result = await _service.TestConnectionAsync(rc, new Dictionary<string, string>());

        Assert.Equal(BackendTestStatus.PendingExternalValidation, result.Status);
        Assert.True(result.Capabilities.RequiresHelperBinary);
        Assert.Equal("rclone", result.Capabilities.HelperBinaryName);
    }

    #endregion
}
