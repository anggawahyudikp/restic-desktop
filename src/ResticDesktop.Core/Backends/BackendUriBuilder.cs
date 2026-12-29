using ResticDesktop.Core.Enums;
using ResticDesktop.Core.Security;

namespace ResticDesktop.Core.Backends;

public interface IBackendUriBuilder
{
    string BuildRepositoryUri(BackendConfigBase config);
    string BuildSanitizedPreview(BackendConfigBase config);
    Dictionary<string, string> BuildEnvironmentVariables(BackendConfigBase config, Dictionary<string, string> credentials);
    bool ValidateConfig(BackendConfigBase config, out string validationError);
}

public class BackendUriBuilder : IBackendUriBuilder
{
    private readonly ISecretRedactor _redactor;

    public BackendUriBuilder(ISecretRedactor? redactor = null)
    {
        _redactor = redactor ?? new SecretRedactor();
    }

    public string BuildRepositoryUri(BackendConfigBase config)
    {
        return config switch
        {
            LocalBackendConfig c => c.DirectoryPath,
            SmbBackendConfig c => c.UncPath,
            SftpBackendConfig c => $"sftp:{c.Username}@{c.Host}:{c.Port}/{c.RemotePath.TrimStart('/')}",
            RestBackendConfig c => $"rest:{c.ServerUrl.TrimEnd('/')}/",
            S3BackendConfig c => FormatS3Uri(c),
            B2BackendConfig c => string.IsNullOrEmpty(c.Prefix) ? $"b2:{c.BucketName}" : $"b2:{c.BucketName}:{c.Prefix.Trim('/')}",
            AzureBackendConfig c => string.IsNullOrEmpty(c.Prefix) ? $"azure:{c.ContainerName}:/" : $"azure:{c.ContainerName}:/{c.Prefix.Trim('/')}",
            GcsBackendConfig c => string.IsNullOrEmpty(c.Prefix) ? $"gs:{c.BucketName}:/" : $"gs:{c.BucketName}:/{c.Prefix.Trim('/')}",
            SwiftBackendConfig c => string.IsNullOrEmpty(c.Prefix) ? $"swift:{c.ContainerName}:/" : $"swift:{c.ContainerName}:/{c.Prefix.Trim('/')}",
            RcloneBackendConfig c => $"rclone:{c.RemoteName}:{c.RemotePath.TrimStart('/')}",
            _ => throw new NotSupportedException($"Unrecognized backend kind: {config.Kind}.")
        };
    }

    public string BuildSanitizedPreview(BackendConfigBase config)
    {
        var rawUri = BuildRepositoryUri(config);
        return _redactor.Redact(rawUri);
    }

    public Dictionary<string, string> BuildEnvironmentVariables(BackendConfigBase config, Dictionary<string, string> credentials)
    {
        var env = new Dictionary<string, string>();

        switch (config)
        {
            case S3BackendConfig:
                if (credentials.TryGetValue("AccessKeyId", out var keyId)) env["AWS_ACCESS_KEY_ID"] = keyId;
                if (credentials.TryGetValue("SecretAccessKey", out var secKey)) env["AWS_SECRET_ACCESS_KEY"] = secKey;
                break;

            case B2BackendConfig:
                if (credentials.TryGetValue("AccountId", out var accId)) env["B2_ACCOUNT_ID"] = accId;
                if (credentials.TryGetValue("ApplicationKey", out var appKey)) env["B2_ACCOUNT_KEY"] = appKey;
                break;

            case AzureBackendConfig c:
                env["AZURE_ACCOUNT_NAME"] = c.AccountName;
                if (credentials.TryGetValue("AccountKey", out var azKey)) env["AZURE_ACCOUNT_KEY"] = azKey;
                if (credentials.TryGetValue("SasToken", out var sasToken)) env["AZURE_SAS_TOKEN"] = sasToken;
                break;

            case GcsBackendConfig:
                if (credentials.TryGetValue("ServiceAccountKeyPath", out var saPath)) env["GOOGLE_APPLICATION_CREDENTIALS"] = saPath;
                break;

            case SwiftBackendConfig c:
                env["OS_AUTH_URL"] = c.AuthUrl;
                if (!string.IsNullOrEmpty(c.TenantName)) env["OS_TENANT_NAME"] = c.TenantName;
                if (credentials.TryGetValue("Username", out var swUser)) env["OS_USERNAME"] = swUser;
                if (credentials.TryGetValue("Password", out var swPass)) env["OS_PASSWORD"] = swPass;
                break;

            case RestBackendConfig:
                if (credentials.TryGetValue("Username", out var restUser)) env["RESTIC_REST_USERNAME"] = restUser;
                if (credentials.TryGetValue("Password", out var restPass)) env["RESTIC_REST_PASSWORD"] = restPass;
                break;

            case SftpBackendConfig c:
                if (!string.IsNullOrEmpty(c.KnownHostsPath))
                {
                    env["RESTIC_SFTP_COMMAND"] = $"ssh -p {c.Port} -o UserKnownHostsFile=\"{c.KnownHostsPath}\" -s {c.Host} sftp";
                }
                break;

            case RcloneBackendConfig:
                if (credentials.TryGetValue("RcloneConfigPath", out var rcloneCfg)) env["RCLONE_CONFIG"] = rcloneCfg;
                break;
        }

        return env;
    }

    public bool ValidateConfig(BackendConfigBase config, out string validationError)
    {
        validationError = string.Empty;

        switch (config)
        {
            case LocalBackendConfig c:
                if (string.IsNullOrWhiteSpace(c.DirectoryPath))
                {
                    validationError = "Local directory path cannot be empty.";
                    return false;
                }
                break;

            case SmbBackendConfig c:
                if (string.IsNullOrWhiteSpace(c.UncPath) || !c.UncPath.StartsWith(@"\\"))
                {
                    validationError = "SMB path must use UNC format (e.g., \\\\server\\share).";
                    return false;
                }
                break;

            case SftpBackendConfig c:
                if (string.IsNullOrWhiteSpace(c.Host) || string.IsNullOrWhiteSpace(c.Username) || c.Port <= 0)
                {
                    validationError = "SFTP host, username, and a valid port (1-65535) are required.";
                    return false;
                }
                break;

            case RestBackendConfig c:
                if (string.IsNullOrWhiteSpace(c.ServerUrl) || !Uri.TryCreate(c.ServerUrl, UriKind.Absolute, out var restUri) ||
                    (restUri.Scheme != "http" && restUri.Scheme != "https"))
                {
                    validationError = "REST Server URL must be a valid HTTP/HTTPS URL.";
                    return false;
                }
                break;

            case S3BackendConfig c:
                if (string.IsNullOrWhiteSpace(c.BucketName))
                {
                    validationError = "S3 bucket name cannot be empty.";
                    return false;
                }
                break;

            case B2BackendConfig c:
                if (string.IsNullOrWhiteSpace(c.BucketName))
                {
                    validationError = "B2 bucket name cannot be empty.";
                    return false;
                }
                break;

            case AzureBackendConfig c:
                if (string.IsNullOrWhiteSpace(c.AccountName) || string.IsNullOrWhiteSpace(c.ContainerName))
                {
                    validationError = "Azure Blob Account Name and Container Name are required.";
                    return false;
                }
                break;

            case GcsBackendConfig c:
                if (string.IsNullOrWhiteSpace(c.BucketName))
                {
                    validationError = "Google Cloud Storage bucket name cannot be empty.";
                    return false;
                }
                break;

            case SwiftBackendConfig c:
                if (string.IsNullOrWhiteSpace(c.AuthUrl) || string.IsNullOrWhiteSpace(c.ContainerName))
                {
                    validationError = "OpenStack Swift Auth URL and Container Name are required.";
                    return false;
                }
                break;

            case RcloneBackendConfig c:
                if (string.IsNullOrWhiteSpace(c.RemoteName) || string.IsNullOrWhiteSpace(c.RemotePath))
                {
                    validationError = "rclone remote name and target remote path are required.";
                    return false;
                }
                break;
        }

        return true;
    }

    private static string FormatS3Uri(S3BackendConfig c)
    {
        var endpoint = string.IsNullOrWhiteSpace(c.Endpoint) ? "https://s3.amazonaws.com" : c.Endpoint.TrimEnd('/');
        var prefix = string.IsNullOrWhiteSpace(c.Prefix) ? string.Empty : "/" + c.Prefix.Trim('/');
        return $"s3:{endpoint}/{c.BucketName}{prefix}";
    }
}
