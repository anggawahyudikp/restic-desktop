using ResticDesktop.Core.Enums;

namespace ResticDesktop.Core.Backends;

public record BackendCapabilities(
    bool CanRead,
    bool CanWrite,
    bool CanPrune,
    bool IsAppendOnly,
    bool RequiresHelperBinary,
    string? HelperBinaryName,
    long? QuotaBytes
);

public abstract record BackendConfigBase(BackendKind Kind, string DisplayName);

public record LocalBackendConfig(string DirectoryPath) : BackendConfigBase(BackendKind.Local, "Local Folder / USB");

public record SmbBackendConfig(string UncPath, string? Domain, string? Username) : BackendConfigBase(BackendKind.Smb, "SMB / UNC Share");

public record SftpBackendConfig(string Host, int Port, string Username, string RemotePath, string? KnownHostsPath) : BackendConfigBase(BackendKind.Sftp, "SFTP (SSH)");

public record RestBackendConfig(string ServerUrl, bool IsAppendOnly) : BackendConfigBase(BackendKind.Rest, "Restic REST Server");

public record S3BackendConfig(string Endpoint, string Region, string BucketName, string? Prefix) : BackendConfigBase(BackendKind.S3, "Amazon S3 / S3-Compatible");

public record B2BackendConfig(string BucketName, string? Prefix) : BackendConfigBase(BackendKind.B2, "Backblaze B2 Native");

public record AzureBackendConfig(string AccountName, string ContainerName, string? Prefix) : BackendConfigBase(BackendKind.Azure, "Azure Blob Storage Native");

public record GcsBackendConfig(string BucketName, string? Prefix) : BackendConfigBase(BackendKind.Gcs, "Google Cloud Storage Native");

public record SwiftBackendConfig(string AuthUrl, string ContainerName, string? Prefix, string? TenantName) : BackendConfigBase(BackendKind.Swift, "OpenStack Swift Native");

public record RcloneBackendConfig(string RemoteName, string RemotePath) : BackendConfigBase(BackendKind.Rclone, "rclone Transport");

public static class BackendConfigJsonHelper
{
    public static string SerializeConfig(BackendConfigBase config)
    {
        return System.Text.Json.JsonSerializer.Serialize(config, config.GetType());
    }

    public static BackendConfigBase? DeserializeConfig(BackendKind kind, string json)
    {
        return kind switch
        {
            BackendKind.Local => System.Text.Json.JsonSerializer.Deserialize<LocalBackendConfig>(json),
            BackendKind.Smb => System.Text.Json.JsonSerializer.Deserialize<SmbBackendConfig>(json),
            BackendKind.Sftp => System.Text.Json.JsonSerializer.Deserialize<SftpBackendConfig>(json),
            BackendKind.Rest => System.Text.Json.JsonSerializer.Deserialize<RestBackendConfig>(json),
            BackendKind.S3 => System.Text.Json.JsonSerializer.Deserialize<S3BackendConfig>(json),
            BackendKind.B2 => System.Text.Json.JsonSerializer.Deserialize<B2BackendConfig>(json),
            BackendKind.Azure => System.Text.Json.JsonSerializer.Deserialize<AzureBackendConfig>(json),
            BackendKind.Gcs => System.Text.Json.JsonSerializer.Deserialize<GcsBackendConfig>(json),
            BackendKind.Swift => System.Text.Json.JsonSerializer.Deserialize<SwiftBackendConfig>(json),
            BackendKind.Rclone => System.Text.Json.JsonSerializer.Deserialize<RcloneBackendConfig>(json),
            _ => null
        };
    }
}
