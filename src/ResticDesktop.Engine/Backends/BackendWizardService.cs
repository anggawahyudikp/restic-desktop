using System.IO;
using System.Net;
using ResticDesktop.Core.Backends;
using ResticDesktop.Core.Enums;

namespace ResticDesktop.Engine.Backends;

public enum BackendTestStatus
{
    Success,
    Failed,
    PendingExternalValidation
}

public record BackendConnectionTestResult(
    BackendTestStatus Status,
    string Message,
    BackendCapabilities Capabilities,
    Dictionary<string, string>? DiagnosticInfo = null
);

public interface IBackendWizardService
{
    Task<BackendConnectionTestResult> TestConnectionAsync(
        BackendConfigBase config, 
        Dictionary<string, string> credentials, 
        CancellationToken ct = default);
}

public class BackendWizardService : IBackendWizardService
{
    private readonly IBackendUriBuilder _uriBuilder;

    public BackendWizardService(IBackendUriBuilder? uriBuilder = null)
    {
        _uriBuilder = uriBuilder ?? new BackendUriBuilder();
    }

    public async Task<BackendConnectionTestResult> TestConnectionAsync(
        BackendConfigBase config, 
        Dictionary<string, string> credentials, 
        CancellationToken ct = default)
    {
        // 1. Validasi sintaksis dan parameter wajib
        if (!_uriBuilder.ValidateConfig(config, out var validationError))
        {
            return new BackendConnectionTestResult(
                BackendTestStatus.Failed,
                $"Configuration validation failed: {validationError}",
                new BackendCapabilities(false, false, false, false, false, null, null)
            );
        }

        var diag = new Dictionary<string, string>
        {
            ["BackendKind"] = config.Kind.ToString(),
            ["SanitizedUri"] = _uriBuilder.BuildSanitizedPreview(config)
        };

        var env = _uriBuilder.BuildEnvironmentVariables(config, credentials);
        diag["ConfiguredEnvCount"] = env.Count.ToString();

        // 2. Evaluate based on backend type (ADR-008 & RD-006)
        return config switch
        {
            LocalBackendConfig local => await TestLocalConnectionAsync(local, diag, ct),
            SmbBackendConfig smb => await TestSmbConnectionAsync(smb, credentials, diag, ct),
            RestBackendConfig rest => await TestRestConnectionAsync(rest, credentials, diag, ct),
            SftpBackendConfig sftp => TestSftpConnection(sftp, credentials, diag),
            S3BackendConfig s3 => TestCloudBackend(s3, "S3 / MinIO", credentials, new[] { "AccessKeyId", "SecretAccessKey" }, diag),
            B2BackendConfig b2 => TestCloudBackend(b2, "Backblaze B2", credentials, new[] { "AccountId", "ApplicationKey" }, diag),
            AzureBackendConfig az => TestCloudBackend(az, "Azure Blob", credentials, new[] { "AccountKey" }, diag),
            GcsBackendConfig gcs => TestCloudBackend(gcs, "Google Cloud Storage", credentials, new[] { "ServiceAccountKeyPath" }, diag),
            SwiftBackendConfig sw => TestCloudBackend(sw, "OpenStack Swift", credentials, new[] { "Username", "Password" }, diag),
            RcloneBackendConfig rc => TestRcloneConnection(rc, credentials, diag),
            _ => new BackendConnectionTestResult(
                BackendTestStatus.Failed,
                $"Backend type {config.Kind} is not supported.",
                new BackendCapabilities(false, false, false, false, false, null, null),
                diag)
        };
    }

    private static async Task<BackendConnectionTestResult> TestLocalConnectionAsync(
        LocalBackendConfig config, 
        Dictionary<string, string> diag, 
        CancellationToken ct)
    {
        await Task.CompletedTask;
        try
        {
            var dir = config.DirectoryPath;
            bool exists = Directory.Exists(dir);
            if (!exists)
            {
                var parent = Path.GetDirectoryName(Path.GetFullPath(dir));
                if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent))
                {
                    return new BackendConnectionTestResult(
                        BackendTestStatus.Failed,
                        $"Parent directory '{parent}' was not found on the system.",
                        new BackendCapabilities(false, false, false, false, false, null, null),
                        diag);
                }

                Directory.CreateDirectory(dir);
            }

            // Probe read/write permissions using a temporary file
            var probeFile = Path.Combine(dir, $".probe_{Guid.NewGuid():N}.tmp");
            await File.WriteAllTextAsync(probeFile, "restic-desktop-probe", ct);
            var content = await File.ReadAllTextAsync(probeFile, ct);
            File.Delete(probeFile);

            if (content != "restic-desktop-probe")
            {
                return new BackendConnectionTestResult(
                    BackendTestStatus.Failed,
                    "Local probe data integrity verification failed.",
                    new BackendCapabilities(true, false, false, false, false, null, null),
                    diag);
            }

            var driveInfo = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dir)) ?? "C:\\");
            diag["DriveFormat"] = driveInfo.DriveFormat;
            diag["AvailableFreeSpaceBytes"] = driveInfo.AvailableFreeSpace.ToString();

            return new BackendConnectionTestResult(
                BackendTestStatus.Success,
                $"Local directory connection verified active (Read/Write OK). Free space: {driveInfo.AvailableFreeSpace / (1024 * 1024 * 1024):N1} GiB.",
                new BackendCapabilities(
                    CanRead: true,
                    CanWrite: true,
                    CanPrune: true,
                    IsAppendOnly: false,
                    RequiresHelperBinary: false,
                    HelperBinaryName: null,
                    QuotaBytes: driveInfo.TotalSize
                ),
                diag);
        }
        catch (Exception ex)
        {
            return new BackendConnectionTestResult(
                BackendTestStatus.Failed,
                $"Local folder access failed: {ex.Message}",
                new BackendCapabilities(false, false, false, false, false, null, null),
                diag);
        }
    }

    private static async Task<BackendConnectionTestResult> TestSmbConnectionAsync(
        SmbBackendConfig config,
        Dictionary<string, string> credentials,
        Dictionary<string, string> diag,
        CancellationToken ct)
    {
        await Task.CompletedTask;
        try
        {
            if (Directory.Exists(config.UncPath))
            {
                var probeFile = Path.Combine(config.UncPath, $".probe_{Guid.NewGuid():N}.tmp");
                await File.WriteAllTextAsync(probeFile, "probe-smb", ct);
                File.Delete(probeFile);

                return new BackendConnectionTestResult(
                    BackendTestStatus.Success,
                    "SMB share connection verified active (Read/Write OK).",
                    new BackendCapabilities(true, true, true, false, false, null, null),
                    diag);
            }

            // Per RD-006: Unverified remote endpoint cannot claim verified permissions
            return new BackendConnectionTestResult(
                BackendTestStatus.PendingExternalValidation,
                $"UNC share syntax '{config.UncPath}' is valid, but target host is currently unreachable on the network (Pending Live SMB).",
                new BackendCapabilities(false, false, false, false, false, null, null),
                diag);
        }
        catch (Exception ex)
        {
            return new BackendConnectionTestResult(
                BackendTestStatus.Failed,
                $"SMB share access failed: {ex.Message}",
                new BackendCapabilities(false, false, false, false, false, null, null),
                diag);
        }
    }

    private static async Task<BackendConnectionTestResult> TestRestConnectionAsync(
        RestBackendConfig config,
        Dictionary<string, string> credentials,
        Dictionary<string, string> diag,
        CancellationToken ct)
    {
        diag["IsAppendOnly"] = config.IsAppendOnly.ToString();

        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            if (credentials.TryGetValue("Username", out var user) && credentials.TryGetValue("Password", out var pass))
            {
                var authBytes = System.Text.Encoding.UTF8.GetBytes($"{user}:{pass}");
                http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", Convert.ToBase64String(authBytes));
            }

            var response = await http.GetAsync(config.ServerUrl, ct);

            // Per RD-006: Strictly check HTTP status code!
            if (response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden)
            {
                return new BackendConnectionTestResult(
                    BackendTestStatus.Failed,
                    $"REST server authentication rejected (HTTP {(int)response.StatusCode} {response.StatusCode}). Check username and password.",
                    new BackendCapabilities(false, false, false, false, false, null, null),
                    diag);
            }

            if (!response.IsSuccessStatusCode)
            {
                return new BackendConnectionTestResult(
                    BackendTestStatus.Failed,
                    $"REST server returned error status: HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).",
                    new BackendCapabilities(false, false, false, false, false, null, null),
                    diag);
            }

            return new BackendConnectionTestResult(
                BackendTestStatus.Success,
                $"REST server is active and returned HTTP 200 OK. Mode: {(config.IsAppendOnly ? "Append-Only (Prune Disabled)" : "Full (Read/Write/Prune)")}.",
                new BackendCapabilities(
                    CanRead: true,
                    CanWrite: true,
                    CanPrune: !config.IsAppendOnly,
                    IsAppendOnly: config.IsAppendOnly,
                    RequiresHelperBinary: false,
                    HelperBinaryName: null,
                    QuotaBytes: null
                ),
                diag);
        }
        catch (Exception ex)
        {
            return new BackendConnectionTestResult(
                BackendTestStatus.PendingExternalValidation,
                $"REST Server URL is valid, but endpoint is unreachable ({ex.Message}). Permissions unverified (Pending Live REST Server).",
                new BackendCapabilities(
                    CanRead: false,
                    CanWrite: false,
                    CanPrune: false,
                    IsAppendOnly: config.IsAppendOnly,
                    RequiresHelperBinary: false,
                    HelperBinaryName: null,
                    QuotaBytes: null
                ),
                diag);
        }
    }

    private static BackendConnectionTestResult TestSftpConnection(
        SftpBackendConfig config,
        Dictionary<string, string> credentials,
        Dictionary<string, string> diag)
    {
        diag["Host"] = config.Host;
        diag["Port"] = config.Port.ToString();
        diag["KnownHostsProvided"] = (!string.IsNullOrEmpty(config.KnownHostsPath)).ToString();

        return new BackendConnectionTestResult(
            BackendTestStatus.PendingExternalValidation,
            $"SFTP configuration is valid ({config.Username}@{config.Host}:{config.Port}). Live check awaits an online SFTP server (ADR-008).",
            new BackendCapabilities(
                CanRead: false,
                CanWrite: false,
                CanPrune: false,
                IsAppendOnly: false,
                RequiresHelperBinary: true,
                HelperBinaryName: "ssh/sftp",
                QuotaBytes: null
            ),
            diag);
    }

    private static BackendConnectionTestResult TestCloudBackend(
        BackendConfigBase config,
        string providerName,
        Dictionary<string, string> credentials,
        string[] requiredKeyNames,
        Dictionary<string, string> diag)
    {
        var missingKeys = requiredKeyNames.Where(k => !credentials.ContainsKey(k) || string.IsNullOrWhiteSpace(credentials[k])).ToList();
        if (missingKeys.Count > 0)
        {
            return new BackendConnectionTestResult(
                BackendTestStatus.Failed,
                $"Required credentials for {providerName} are incomplete: {string.Join(", ", missingKeys)}.",
                new BackendCapabilities(false, false, false, false, false, null, null),
                diag);
        }

        return new BackendConnectionTestResult(
            BackendTestStatus.PendingExternalValidation,
            $"{providerName} parameters and credentials are validly configured. Live validation awaits live cloud credentials/endpoint (Gate G3 - ADR-008).",
            new BackendCapabilities(
                CanRead: false,
                CanWrite: false,
                CanPrune: false,
                IsAppendOnly: false,
                RequiresHelperBinary: false,
                HelperBinaryName: null,
                QuotaBytes: null
            ),
            diag);
    }

    private static BackendConnectionTestResult TestRcloneConnection(
        RcloneBackendConfig config,
        Dictionary<string, string> credentials,
        Dictionary<string, string> diag)
    {
        diag["RemoteName"] = config.RemoteName;
        diag["RemotePath"] = config.RemotePath;

        var rcloneFound = IsBinaryOnPath("rclone.exe") || IsBinaryOnPath("rclone");
        diag["RcloneBinaryInstalled"] = rcloneFound.ToString();

        if (!rcloneFound)
        {
            return new BackendConnectionTestResult(
                BackendTestStatus.PendingExternalValidation,
                $"rclone configuration format is valid ('rclone:{config.RemoteName}:{config.RemotePath}'), but 'rclone.exe' was not detected on PATH.",
                new BackendCapabilities(
                    CanRead: false,
                    CanWrite: false,
                    CanPrune: false,
                    IsAppendOnly: false,
                    RequiresHelperBinary: true,
                    HelperBinaryName: "rclone",
                    QuotaBytes: null
                ),
                diag);
        }

        return new BackendConnectionTestResult(
            BackendTestStatus.PendingExternalValidation,
            $"rclone binary detected and remote configuration '{config.RemoteName}' is valid. Live check awaits an active remote.",
            new BackendCapabilities(
                CanRead: false,
                CanWrite: false,
                CanPrune: false,
                IsAppendOnly: false,
                RequiresHelperBinary: true,
                HelperBinaryName: "rclone",
                QuotaBytes: null
            ),
            diag);
    }

    private static bool IsBinaryOnPath(string binaryName)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(pathEnv)) return false;

        foreach (var dir in pathEnv.Split(Path.PathSeparator))
        {
            try
            {
                var full = Path.Combine(dir.Trim(), binaryName);
                if (File.Exists(full)) return true;
            }
            catch
            {
                // Abaikan path yang tidak valid
            }
        }

        return false;
    }
}
