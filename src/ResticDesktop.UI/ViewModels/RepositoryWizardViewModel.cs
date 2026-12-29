using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ResticDesktop.Core.Backends;
using ResticDesktop.Core.Enums;
using ResticDesktop.Core.Ipc;
using ResticDesktop.Engine.Backends;

namespace ResticDesktop.UI.ViewModels;

public record BackendOption(BackendKind Kind, string DisplayName, string Description);

public partial class RepositoryWizardViewModel : ObservableObject
{
    private readonly IBackendUriBuilder _uriBuilder;
    private readonly IBackendWizardService _wizardService;
    private readonly IIpcClient _ipcClient;

    public ObservableCollection<BackendOption> AvailableBackends { get; } = new()
    {
        new(BackendKind.Local, "Local or USB drive", "Save encrypted backups to a local drive, external HDD, or USB disk."),
        new(BackendKind.Smb, "Network share or NAS", "Save to a Windows network share using login credentials."),
        new(BackendKind.Sftp, "SFTP", "Remote SSH/SFTP server with known-host key verification."),
        new(BackendKind.Rest, "REST server", "Dedicated Restic REST server with optional Append-Only protection."),
        new(BackendKind.S3, "S3 or compatible", "AWS S3, local MinIO, Wasabi, or Cloudflare R2 object storage."),
        new(BackendKind.B2, "Backblaze B2", "Native Backblaze B2 cloud storage bucket."),
        new(BackendKind.Azure, "Microsoft Azure Blob", "Azure Blob Storage container via Account Key or SAS token."),
        new(BackendKind.Gcs, "Google Cloud Storage", "Google Cloud Storage bucket via Service Account JSON key."),
        new(BackendKind.Swift, "OpenStack Swift", "OpenStack Swift object storage container."),
        new(BackendKind.Rclone, "rclone", "Connect 40+ cloud drives via rclone remote transport.")
    };

    [ObservableProperty] private BackendOption _selectedBackend;

    // General Repo Meta
    [ObservableProperty] private string _repositoryName = "Primary-Repository";
    [ObservableProperty] private string _repositoryPassword = string.Empty;
    [ObservableProperty] private string _repositoryPasswordConfirm = string.Empty;
    [ObservableProperty] private bool _initializeNewRepository = true;
    public bool AttachExistingRepository
    {
        get => !InitializeNewRepository;
        set
        {
            InitializeNewRepository = !value;
            OnPropertyChanged(nameof(AttachExistingRepository));
        }
    }

    // BE-01: Local
    [ObservableProperty] private string _localDirectoryPath = @"C:\Backups\ResticRepo";

    // BE-02: SMB
    [ObservableProperty] private string _smbUncPath = @"\\nas01\backups\restic";
    [ObservableProperty] private string _smbDomain = string.Empty;
    [ObservableProperty] private string _smbUsername = string.Empty;
    [ObservableProperty] private string _smbPassword = string.Empty;

    // BE-03: SFTP
    [ObservableProperty] private string _sftpHost = "backup.server.lan";
    [ObservableProperty] private int _sftpPort = 22;
    [ObservableProperty] private string _sftpUsername = "restic";
    [ObservableProperty] private string _sftpRemotePath = "backups/repo";
    [ObservableProperty] private string _sftpKnownHostsPath = string.Empty;
    [ObservableProperty] private string _sftpPasswordOrKey = string.Empty;

    // BE-04: REST
    [ObservableProperty] private string _restServerUrl = "https://rest.backup.lan:8000/";
    [ObservableProperty] private string _restUsername = string.Empty;
    [ObservableProperty] private string _restPassword = string.Empty;
    [ObservableProperty] private bool _restIsAppendOnly = false;

    // BE-05: S3
    [ObservableProperty] private string _s3Endpoint = "https://s3.amazonaws.com";
    [ObservableProperty] private string _s3Region = "ap-southeast-1";
    [ObservableProperty] private string _s3BucketName = "my-backup-bucket";
    [ObservableProperty] private string _s3Prefix = "restic-lab";
    [ObservableProperty] private string _s3AccessKeyId = string.Empty;
    [ObservableProperty] private string _s3SecretAccessKey = string.Empty;

    // BE-06: B2
    [ObservableProperty] private string _b2BucketName = "my-b2-bucket";
    [ObservableProperty] private string _b2Prefix = string.Empty;
    [ObservableProperty] private string _b2AccountId = string.Empty;
    [ObservableProperty] private string _b2ApplicationKey = string.Empty;

    // BE-07: Azure
    [ObservableProperty] private string _azureAccountName = "mystorageaccount";
    [ObservableProperty] private string _azureContainerName = "restic-backups";
    [ObservableProperty] private string _azurePrefix = string.Empty;
    [ObservableProperty] private string _azureAccountKey = string.Empty;
    [ObservableProperty] private string _azureSasToken = string.Empty;

    // BE-08: GCS
    [ObservableProperty] private string _gcsBucketName = "my-gcs-bucket";
    [ObservableProperty] private string _gcsPrefix = string.Empty;
    [ObservableProperty] private string _gcsServiceAccountKeyPath = string.Empty;

    // BE-09: Swift
    [ObservableProperty] private string _swiftAuthUrl = "https://identity.openstack.lan/v3";
    [ObservableProperty] private string _swiftContainerName = "restic-container";
    [ObservableProperty] private string _swiftPrefix = string.Empty;
    [ObservableProperty] private string _swiftTenantName = string.Empty;
    [ObservableProperty] private string _swiftUsername = string.Empty;
    [ObservableProperty] private string _swiftPassword = string.Empty;

    // BE-10: Rclone
    [ObservableProperty] private string _rcloneRemoteName = "onedrive";
    [ObservableProperty] private string _rcloneRemotePath = "backups/restic";
    [ObservableProperty] private string _rcloneConfigPath = string.Empty;

    // Output & Diagnostic State
    [ObservableProperty] private string _sanitizedPreview = string.Empty;
    [ObservableProperty] private string _validationError = string.Empty;
    [ObservableProperty] private bool _isValid = true;
    [ObservableProperty] private bool _isTesting = false;
    [ObservableProperty] private string _generatedPasswordNotice = string.Empty;
    [ObservableProperty] private string _testResultStatus = string.Empty;

    public event Action<string>? PasswordGenerated;
    [ObservableProperty] private string _testResultMessage = string.Empty;
    [ObservableProperty] private string _testResultBadgeBg = "#F4F8FB";
    [ObservableProperty] private string _testResultBadgeFg = "#18384F";

    // Capabilities Display
    [ObservableProperty] private string _capabilityReadSummary = "-";
    [ObservableProperty] private string _capabilityWriteSummary = "-";
    [ObservableProperty] private string _capabilityPruneSummary = "-";
    [ObservableProperty] private string _capabilityHelperSummary = "No external helper needed";

    public RepositoryWizardViewModel() : this(null, null, null)
    {
    }

    public RepositoryWizardViewModel(
        IBackendUriBuilder? uriBuilder,
        IBackendWizardService? wizardService,
        IIpcClient? ipcClient = null)
    {
        _uriBuilder = uriBuilder ?? new BackendUriBuilder();
        _wizardService = wizardService ?? new BackendWizardService(_uriBuilder);
        _ipcClient = ipcClient ?? new NamedPipeIpcClient();
        _selectedBackend = AvailableBackends[0];

        RefreshPreview();
    }

    partial void OnSelectedBackendChanged(BackendOption value)
    {
        RefreshPreview();
    }

    public BackendConfigBase GetCurrentConfig()
    {
        return SelectedBackend.Kind switch
        {
            BackendKind.Local => new LocalBackendConfig(LocalDirectoryPath),
            BackendKind.Smb => new SmbBackendConfig(SmbUncPath, SmbDomain, SmbUsername),
            BackendKind.Sftp => new SftpBackendConfig(SftpHost, SftpPort, SftpUsername, SftpRemotePath, SftpKnownHostsPath),
            BackendKind.Rest => new RestBackendConfig(RestServerUrl, RestIsAppendOnly),
            BackendKind.S3 => new S3BackendConfig(S3Endpoint, S3Region, S3BucketName, S3Prefix),
            BackendKind.B2 => new B2BackendConfig(B2BucketName, B2Prefix),
            BackendKind.Azure => new AzureBackendConfig(AzureAccountName, AzureContainerName, AzurePrefix),
            BackendKind.Gcs => new GcsBackendConfig(GcsBucketName, GcsPrefix),
            BackendKind.Swift => new SwiftBackendConfig(SwiftAuthUrl, SwiftContainerName, SwiftPrefix, SwiftTenantName),
            BackendKind.Rclone => new RcloneBackendConfig(RcloneRemoteName, RcloneRemotePath),
            _ => throw new NotSupportedException($"Backend {SelectedBackend.Kind} is not supported.")
        };
    }

    public Dictionary<string, string> GetCurrentCredentials()
    {
        var creds = new Dictionary<string, string>();
        switch (SelectedBackend.Kind)
        {
            case BackendKind.Smb:
                if (!string.IsNullOrEmpty(SmbPassword)) creds["Password"] = SmbPassword;
                break;
            case BackendKind.Sftp:
                if (!string.IsNullOrEmpty(SftpPasswordOrKey)) creds["PasswordOrKey"] = SftpPasswordOrKey;
                break;
            case BackendKind.Rest:
                if (!string.IsNullOrEmpty(RestUsername)) creds["Username"] = RestUsername;
                if (!string.IsNullOrEmpty(RestPassword)) creds["Password"] = RestPassword;
                break;
            case BackendKind.S3:
                if (!string.IsNullOrEmpty(S3AccessKeyId)) creds["AccessKeyId"] = S3AccessKeyId;
                if (!string.IsNullOrEmpty(S3SecretAccessKey)) creds["SecretAccessKey"] = S3SecretAccessKey;
                break;
            case BackendKind.B2:
                if (!string.IsNullOrEmpty(B2AccountId)) creds["AccountId"] = B2AccountId;
                if (!string.IsNullOrEmpty(B2ApplicationKey)) creds["ApplicationKey"] = B2ApplicationKey;
                break;
            case BackendKind.Azure:
                if (!string.IsNullOrEmpty(AzureAccountKey)) creds["AccountKey"] = AzureAccountKey;
                if (!string.IsNullOrEmpty(AzureSasToken)) creds["SasToken"] = AzureSasToken;
                break;
            case BackendKind.Gcs:
                if (!string.IsNullOrEmpty(GcsServiceAccountKeyPath)) creds["ServiceAccountKeyPath"] = GcsServiceAccountKeyPath;
                break;
            case BackendKind.Swift:
                if (!string.IsNullOrEmpty(SwiftUsername)) creds["Username"] = SwiftUsername;
                if (!string.IsNullOrEmpty(SwiftPassword)) creds["Password"] = SwiftPassword;
                break;
            case BackendKind.Rclone:
                if (!string.IsNullOrEmpty(RcloneConfigPath)) creds["RcloneConfigPath"] = RcloneConfigPath;
                break;
        }
        return creds;
    }

    [RelayCommand]
    public void GeneratePassword()
    {
        var pwd = UiFriendlyHelpers.GenerateReadablePassphrase();
        RepositoryPassword = pwd;
        RepositoryPasswordConfirm = pwd;
        GeneratedPasswordNotice = $"Password generated. Copy and store it securely.";
        PasswordGenerated?.Invoke(pwd);
    }

    [RelayCommand]
    public void CopyPassword()
    {
        if (string.IsNullOrWhiteSpace(RepositoryPassword))
        {
            GeneratedPasswordNotice = "Enter or generate a password first.";
            return;
        }
        GeneratedPasswordNotice = UiFriendlyHelpers.CopyToClipboardSafely(RepositoryPassword)
            ? "Password copied. Save it securely."
            : "Copy failed — please select or write down the password above.";
    }

    [RelayCommand]
    public void BrowseLocalDirectory()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Select Local or External Backup Repository Directory",
            Multiselect = false
        };
        if (dialog.ShowDialog() == true)
        {
            LocalDirectoryPath = dialog.FolderName;
            RefreshPreview();
        }
    }

    [RelayCommand]
    public void RefreshPreview()
    {
        try
        {
            var config = GetCurrentConfig();
            SanitizedPreview = _uriBuilder.BuildSanitizedPreview(config);
            IsValid = _uriBuilder.ValidateConfig(config, out var err);
            ValidationError = err;
        }
        catch (Exception ex)
        {
            SanitizedPreview = "-";
            IsValid = false;
            ValidationError = ex.Message;
        }
    }

    [RelayCommand]
    public async Task TestConnectionAsync()
    {
        RefreshPreview();
        if (!IsValid) return;

        IsTesting = true;
        TestResultStatus = "TESTING...";
        TestResultMessage = "Testing connection...";
        TestResultBadgeBg = "#FFF5DA";
        TestResultBadgeFg = "#8A5B00";

        try
        {
            var config = GetCurrentConfig();
            var creds = GetCurrentCredentials();
            var result = await _wizardService.TestConnectionAsync(config, creds);

            TestResultMessage = result.Message;
            switch (result.Status)
            {
                case BackendTestStatus.Success:
                    TestResultStatus = "SUCCESS";
                    TestResultBadgeBg = "#E7F6ED";
                    TestResultBadgeFg = "#146C3E";
                    break;
                case BackendTestStatus.PendingExternalValidation:
                    TestResultStatus = "PENDING LIVE VALIDATION";
                    TestResultBadgeBg = "#FFF5DA";
                    TestResultBadgeFg = "#8A5B00";
                    break;
                case BackendTestStatus.Failed:
                default:
                    TestResultStatus = "FAILED";
                    TestResultBadgeBg = "#FDECEC";
                    TestResultBadgeFg = "#B4342F";
                    break;
            }

            // Update capability badges
            CapabilityReadSummary = result.Capabilities.CanRead ? "Read Allowed" : "Unverified or Denied";
            CapabilityWriteSummary = result.Capabilities.CanWrite ? "Write Allowed" : "Unverified or Denied";
            CapabilityPruneSummary = result.Capabilities.IsAppendOnly
                ? "Append-Only Blocked"
                : (result.Capabilities.CanPrune ? "Prune Allowed" : "Unverified or Denied");
            CapabilityHelperSummary = result.Capabilities.RequiresHelperBinary
                ? $"Requires helper '{result.Capabilities.HelperBinaryName}'"
                : "No external helper needed";
        }
        catch (Exception ex)
        {
            TestResultStatus = "ERROR";
            TestResultMessage = $"System error: {ex.Message}";
            TestResultBadgeBg = "#FDECEC";
            TestResultBadgeFg = "#B4342F";
        }
        finally
        {
            IsTesting = false;
        }
    }

    public async Task<bool> SaveRepositoryToStorageAsync()
    {
        RefreshPreview();
        if (string.IsNullOrWhiteSpace(RepositoryPassword))
        {
            ValidationError = "Enter the encryption password.";
            IsValid = false;
            return false;
        }

        if (RepositoryPassword != RepositoryPasswordConfirm)
        {
            ValidationError = "Passwords do not match.";
            IsValid = false;
            return false;
        }

        if (!IsValid) return false;

        var config = GetCurrentConfig();
        var creds = GetCurrentCredentials();
        var repoUri = _uriBuilder.BuildRepositoryUri(config);
        var repoId = $"repo_{Guid.NewGuid().ToString("N")[..8]}";

        var capDict = new Dictionary<string, object>
        {
            ["backend_config_json"] = BackendConfigJsonHelper.SerializeConfig(config)
        };
        var initialCapabilities = JsonSerializer.Serialize(capDict);

        // Dispatch via IPC to Worker (fail-closed single writer)
        try
        {
            var ipcPayload = new
            {
                repository = new
                {
                    RepositoryId = repoId,
                    Name = RepositoryName,
                    BackendKind = (int)SelectedBackend.Kind,
                    EndpointSecureUri = repoUri,
                    CapabilitiesJson = initialCapabilities
                },
                password = RepositoryPassword,
                credentials = creds,
                init_repository = InitializeNewRepository
            };

            var resp = await _ipcClient.SendCommandAsync(IpcCommands.SaveRepository, ipcPayload);
            if (resp != null && resp.Accepted)
            {
                return true;
            }
            else
            {
                ValidationError = $"Save rejected by Worker: {resp?.Message ?? "Failed saving configuration"} ({resp?.ErrorCode ?? "REJECTED"}).";
                return false;
            }
        }
        catch (Exception ex)
        {
            ValidationError = $"Restic Desktop Worker did not respond: {ex.Message}. Ensure service is active.";
            return false;
        }
    }
}
