using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ResticDesktop.Core.Backends;
using ResticDesktop.Core.Enums;
using ResticDesktop.Core.Ipc;
using ResticDesktop.Core.Models;
using ResticDesktop.Core.Security;

namespace ResticDesktop.UI.ViewModels;

public partial class QuickSetupViewModel : ObservableObject
{
    private readonly IIpcClient _ipcClient;

    [ObservableProperty] private string _planName = "My Important Files";
    [ObservableProperty] private string _sourceFolderPath = string.Empty;
    [ObservableProperty] private bool _isNetworkSource = false;
    [ObservableProperty] private string _sourceConvertedNotice = string.Empty;
    [ObservableProperty] private string _networkUsername = string.Empty;
    [ObservableProperty] private string _networkPassword = string.Empty;
    [ObservableProperty] private string _networkDomain = string.Empty;
    [ObservableProperty] private bool _isTestingSourceAccess = false;
    [ObservableProperty] private string _sourceTestMessage = string.Empty;
    [ObservableProperty] private bool _sourceTestSucceeded = false;

    partial void OnSourceFolderPathChanged(string value)
    {
        IsNetworkSource = SmbNetworkHelper.IsUncPath(value);
        SourceTestMessage = string.Empty;
    }

    [ObservableProperty] private bool _useNewLocalStorage = true;
    [ObservableProperty] private string _newStorageName = "My Backup Drive";
    [ObservableProperty] private string _newStorageFolderPath = string.Empty;
    [ObservableProperty] private string _backupPassword = string.Empty;
    [ObservableProperty] private string _passwordCopiedNotice = string.Empty;

    [ObservableProperty] private ScheduleFrequencyOption _selectedFrequency;
    [ObservableProperty] private WeekDayOption _selectedWeekDay = UiFriendlyHelpers.WeekDays[4];
    [ObservableProperty] private string _selectedHour = "20";
    [ObservableProperty] private string _selectedMinute = "30";
    [ObservableProperty] private RetentionChoiceOption _selectedRetention;
    [ObservableProperty] private bool _runFirstBackupNow = true;
    public bool IsScheduleActive => !string.Equals(SelectedFrequency?.Kind, "paused", StringComparison.OrdinalIgnoreCase);
    public bool IsWeeklySchedule => string.Equals(SelectedFrequency?.Kind, "weekly", StringComparison.OrdinalIgnoreCase);

    partial void OnSelectedFrequencyChanged(ScheduleFrequencyOption value)
    {
        OnPropertyChanged(nameof(IsScheduleActive));
        OnPropertyChanged(nameof(IsWeeklySchedule));
    }

    [ObservableProperty] private bool _hasExistingStorage = false;
    [ObservableProperty] private RepositoryChoiceItem? _selectedExistingStorage;
    [ObservableProperty] private bool _isSaving = false;
    [ObservableProperty] private string _statusMessage = "";
    [ObservableProperty] private string _statusColor = "#51697E";

    public bool UseExistingStorage
    {
        get => !UseNewLocalStorage;
        set
        {
            if (UseExistingStorage != value)
            {
                UseNewLocalStorage = !value;
                OnPropertyChanged(nameof(UseExistingStorage));
            }
        }
    }

    partial void OnUseNewLocalStorageChanged(bool value) => OnPropertyChanged(nameof(UseExistingStorage));

    public ObservableCollection<RepositoryChoiceItem> ExistingStorageLocations { get; } = new();
    public IReadOnlyList<ScheduleFrequencyOption> FrequencyOptions => UiFriendlyHelpers.ScheduleFrequencies;
    public IReadOnlyList<WeekDayOption> WeekDayOptions => UiFriendlyHelpers.WeekDays;
    public IReadOnlyList<string> HourOptions => UiFriendlyHelpers.ScheduleHours;
    public IReadOnlyList<string> MinuteOptions => UiFriendlyHelpers.ScheduleMinutes;
    public IReadOnlyList<RetentionChoiceOption> RetentionOptions => UiFriendlyHelpers.RetentionChoices;

    public string? CreatedJobId { get; private set; }
    public string? CreatedRepositoryId { get; private set; }

    public event Action? RequestClose;

    public QuickSetupViewModel() : this(null) { }

    public QuickSetupViewModel(IIpcClient? ipcClient)
    {
        _ipcClient = ipcClient ?? new NamedPipeIpcClient("local-installation-01");
        _selectedFrequency = FrequencyOptions[0];
        _selectedRetention = RetentionOptions[1]; // 30d Recommended

        // Friendly non-empty defaults
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (!string.IsNullOrWhiteSpace(docs))
        {
            _sourceFolderPath = docs;
        }
        _backupPassword = UiFriendlyHelpers.GenerateReadablePassphrase();

        _ = LoadExistingStorageAsync();
    }

    public async Task LoadExistingStorageAsync()
    {
        try
        {
            var resp = await _ipcClient.SendCommandAsync(IpcCommands.ListRepositories);
            if (resp.Accepted && !string.IsNullOrWhiteSpace(resp.DetailsJson))
            {
                var repos = JsonSerializer.Deserialize<List<RepositoryConfig>>(resp.DetailsJson);
                if (repos != null && repos.Count > 0)
                {
                    ExistingStorageLocations.Clear();
                    foreach (var r in repos)
                    {
                        ExistingStorageLocations.Add(new RepositoryChoiceItem(r.RepositoryId, r.Name, r.BackendKind.ToString(), r.EndpointSecureUri));
                    }
                    HasExistingStorage = true;
                    SelectedExistingStorage = ExistingStorageLocations[0];
                }
            }
        }
        catch { }
    }

    [RelayCommand]
    public void BrowseSourceFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Select source folder",
            Multiselect = false
        };
        if (dialog.ShowDialog() == true)
        {
            var resolved = UiFriendlyHelpers.NormalizeSelectedFolderPath(dialog.FolderName, out var converted);
            SourceFolderPath = resolved;
            SourceConvertedNotice = converted ? "Mapped drive converted to network path." : string.Empty;
            var folderLabel = Path.GetFileName(SourceFolderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (!string.IsNullOrWhiteSpace(folderLabel))
            {
                PlanName = $"Protect {folderLabel}";
            }
        }
    }

    [RelayCommand]
    public void BrowseDestinationFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Select destination",
            Multiselect = false
        };
        if (dialog.ShowDialog() == true)
        {
            NewStorageFolderPath = Path.Combine(dialog.FolderName, "ResticBackups");
            var driveLabel = Path.GetFileName(dialog.FolderName.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            NewStorageName = string.IsNullOrWhiteSpace(driveLabel) ? "Local Backup Drive" : $"Backup — {driveLabel}";
        }
    }

    [RelayCommand]
    public void GeneratePassword()
    {
        BackupPassword = UiFriendlyHelpers.GenerateReadablePassphrase();
        PasswordCopiedNotice = "Password generated. Store it securely.";
    }

    [RelayCommand]
    public void CopyPassword()
    {
        if (string.IsNullOrWhiteSpace(BackupPassword))
        {
            PasswordCopiedNotice = "Enter or generate a password first.";
            return;
        }
        PasswordCopiedNotice = UiFriendlyHelpers.CopyToClipboardSafely(BackupPassword)
            ? "Password copied. Store it securely."
            : "Copy and save the password.";
    }

    [RelayCommand]
    public async Task TestSourceAccessAsync()
    {
        var targetPath = SourceFolderPath?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(targetPath))
        {
            SourceTestSucceeded = false;
            SourceTestMessage = "Enter a folder path first.";
            return;
        }

        IsTestingSourceAccess = true;
        SourceTestMessage = "Testing access...";
        SourceTestSucceeded = false;
        try
        {
            var resp = await _ipcClient.SendCommandAsync(IpcCommands.TestSourceAccess, new
            {
                path = targetPath,
                username = string.IsNullOrWhiteSpace(NetworkUsername) ? null : NetworkUsername.Trim(),
                password = string.IsNullOrEmpty(NetworkPassword) ? null : NetworkPassword,
                domain = string.IsNullOrWhiteSpace(NetworkDomain) ? null : NetworkDomain.Trim()
            });
            SourceTestSucceeded = resp.Accepted;
            SourceTestMessage = resp.Message;
        }
        catch (Exception ex)
        {
            SourceTestSucceeded = false;
            SourceTestMessage = $"Service unavailable: {ex.Message}";
        }
        finally
        {
            IsTestingSourceAccess = false;
        }
    }

    [RelayCommand]
    public async Task FinishQuickSetupAsync()
    {
        if (string.IsNullOrWhiteSpace(PlanName))
        {
            SetError("Enter a task name.");
            return;
        }

        if (string.IsNullOrWhiteSpace(SourceFolderPath))
        {
            SetError("Select a source folder.");
            return;
        }

        if (UseNewLocalStorage)
        {
            if (string.IsNullOrWhiteSpace(NewStorageFolderPath))
            {
                SetError("Select a destination.");
                return;
            }
            if (IsPathInsideOrSame(NewStorageFolderPath.Trim(), SourceFolderPath.Trim()))
            {
                SetError("Destination cannot be the same as or inside the source folder.");
                return;
            }
            if (string.IsNullOrWhiteSpace(BackupPassword))
            {
                SetError("Enter or generate a password.");
                return;
            }
        }
        else if (SelectedExistingStorage == null)
        {
            SetError("Select storage or create one.");
            return;
        }

        IsSaving = true;
        try
        {
            string repoId;
            if (UseNewLocalStorage)
            {
                StatusMessage = "Preparing storage...";
                StatusColor = "#0B5FA5";

                var repoName = string.IsNullOrWhiteSpace(NewStorageName) ? "My Backup Storage" : NewStorageName.Trim();
                repoId = $"repo_{Guid.NewGuid().ToString("N")[..8]}";
                var config = new LocalBackendConfig(NewStorageFolderPath.Trim());
                var capJson = JsonSerializer.Serialize(new Dictionary<string, object>
                {
                    ["backend_config_json"] = BackendConfigJsonHelper.SerializeConfig(config)
                });

                var repoResp = await _ipcClient.SendCommandAsync(IpcCommands.SaveRepository, new
                {
                    repository = new
                    {
                        RepositoryId = repoId,
                        Name = repoName,
                        BackendKind = (int)BackendKind.Local,
                        EndpointSecureUri = NewStorageFolderPath.Trim(),
                        CapabilitiesJson = capJson
                    },
                    password = BackupPassword,
                    credentials = new Dictionary<string, string>(),
                    init_repository = true
                });

                if (!repoResp.Accepted)
                {
                    SetError($"Could not prepare storage folder: {repoResp.Message}");
                    return;
                }
            }
            else
            {
                repoId = SelectedExistingStorage!.RepositoryId;
            }

            CreatedRepositoryId = repoId;
            StatusMessage = "Saving schedule...";
            StatusColor = "#0B5FA5";

            var jobId = $"job-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..4]}";
            var schedTime = $"{SelectedHour}:{SelectedMinute}:00";
            SmbSourceCredentials? smbCreds = null;
            if (IsNetworkSource && !string.IsNullOrWhiteSpace(NetworkUsername) && !string.IsNullOrEmpty(NetworkPassword))
            {
                smbCreds = new SmbSourceCredentials(
                    NetworkUsername.Trim(),
                    NetworkPassword,
                    string.IsNullOrWhiteSpace(NetworkDomain) ? null : NetworkDomain.Trim());
            }

            var jobPayload = UiFriendlyHelpers.CreateBackupJobPayload(
                jobId: jobId,
                displayName: PlanName.Trim(),
                repositoryId: repoId,
                sourcePath: SourceFolderPath.Trim(),
                scheduleKind: SelectedFrequency.Kind,
                scheduleTime: schedTime,
                timezoneId: TimeZoneInfo.Local.Id,
                retentionDuration: SelectedRetention.Duration,
                enableMirror: false,
                mirrorPath: null,
                jobEnabled: true,
                sourceCredentials: smbCreds,
                dayOfWeek: IsWeeklySchedule ? SelectedWeekDay?.DayOfWeek : null);

            var jobResp = await _ipcClient.SendCommandAsync(IpcCommands.SaveJob, jobPayload);
            if (!jobResp.Accepted)
            {
                SetError($"Could not save task: {jobResp.Message}");
                return;
            }

            CreatedJobId = jobId;
            if (RunFirstBackupNow)
            {
                StatusMessage = "Starting backup...";
                var bkResp = await _ipcClient.SendCommandAsync(IpcCommands.QueueBackup, new { job_id = jobId });
                if (!bkResp.Accepted)
                {
                    SetError($"Task saved. Backup failed to start: {bkResp.Message}");
                    return;
                }
            }

            StatusMessage = RunFirstBackupNow
                ? $"Task saved · {PlanName}. Check History for the backup result."
                : $"Task scheduled · {PlanName}";
            StatusColor = "#146C3E";
            await Task.Delay(350);
            RequestClose?.Invoke();
        }
        catch (Exception ex)
        {
            SetError($"Background backup service is unavailable: {ex.Message}. Make sure the service is running.");
        }
        finally
        {
            IsSaving = false;
        }
    }

    private void SetError(string msg)
    {
        StatusMessage = msg;
        StatusColor = "#AE3439";
    }

    public static bool IsPathInsideOrSame(string candidatePath, string rootPath)
    {
        try
        {
            var fullCandidate = Path.GetFullPath(candidatePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var fullRoot = Path.GetFullPath(rootPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(fullCandidate, fullRoot, StringComparison.OrdinalIgnoreCase)) return true;
            return fullCandidate.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}
