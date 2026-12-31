using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ResticDesktop.Core.Ipc;
using ResticDesktop.Core.Models;
using ResticDesktop.Core.Security;
using ResticDesktop.Storage;

namespace ResticDesktop.UI.ViewModels;

public record RepositoryChoiceItem(string RepositoryId, string Name, string BackendKind, string EndpointSecureUri)
{
    public string DisplayText => $"{Name} · {BackendKind} — {EndpointSecureUri}";
}

public partial class JobWizardViewModel : ObservableObject
{
    private readonly IIpcClient _ipcClient;
    private readonly SecretRedactor _redactor = new();
    private bool _syncingScheduleFields;

    public Func<DateTime> UtcNowProvider { get; set; } = () => DateTime.UtcNow;

    [ObservableProperty] private string _jobId = $"job-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..4]}";
    [ObservableProperty] private string _displayName = string.Empty;
    [ObservableProperty] private string _repositoryId = string.Empty;
    [ObservableProperty] private string _sourcePath = string.Empty;
    [ObservableProperty] private string _scheduleKind = "daily";
    [ObservableProperty] private string _scheduleTime = "20:30:00";
    [ObservableProperty] private string _timezoneId = TimeZoneInfo.Local.Id;
    [ObservableProperty] private string _retentionDuration = "30d";
    [ObservableProperty] private bool _enableMirror = false;
    [ObservableProperty] private string _mirrorPath = string.Empty;
    [ObservableProperty] private bool _jobEnabled = true;

    [ObservableProperty] private ScheduleFrequencyOption _selectedFrequencyOption = UiFriendlyHelpers.ScheduleFrequencies[0];
    [ObservableProperty] private RetentionChoiceOption _selectedRetentionOption = UiFriendlyHelpers.RetentionChoices[1];
    [ObservableProperty] private WeekDayOption _selectedWeekDay = UiFriendlyHelpers.WeekDays[4]; // Friday default for weekly
    [ObservableProperty] private CompressionOption _selectedCompressionOption = UiFriendlyHelpers.CompressionModes[0];
    [ObservableProperty] private bool _useVss = false;
    [ObservableProperty] private string _limitUploadKbpsText = string.Empty;
    [ObservableProperty] private string _selectedHour = "20";
    [ObservableProperty] private string _selectedMinute = "30";
    public bool IsScheduleActive => !string.Equals(ScheduleKind, "paused", StringComparison.OrdinalIgnoreCase);
    public bool IsWeeklySchedule => string.Equals(ScheduleKind, "weekly", StringComparison.OrdinalIgnoreCase);

    [ObservableProperty] private bool _isEditMode = false;
    [ObservableProperty] private string _wizardHeaderTitle = "New task";
    [ObservableProperty] private string _excludePatternsText = string.Empty;
    [ObservableProperty] private bool _hasExtraFolders = false;
    [ObservableProperty] private bool _hasNetworkSource = false;
    [ObservableProperty] private string _sourceConvertedNotice = string.Empty;
    [ObservableProperty] private string _networkUsername = string.Empty;
    [ObservableProperty] private string _networkPassword = string.Empty;
    [ObservableProperty] private string _networkDomain = string.Empty;
    [ObservableProperty] private bool _hasSavedNetworkCredentials = false;
    [ObservableProperty] private bool _clearSavedNetworkCredentials = false;
    [ObservableProperty] private bool _isTestingSourceAccess = false;
    [ObservableProperty] private string _sourceTestMessage = string.Empty;
    [ObservableProperty] private bool _sourceTestSucceeded = false;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private string _statusColor = "#146C3E";
    [ObservableProperty] private bool _isSaving = false;
    [ObservableProperty] private bool _isReviewStep = false;
    [ObservableProperty] private string _reviewSourceCountSummary = string.Empty;
    [ObservableProperty] private string _reviewExcludesSummary = "None";
    [ObservableProperty] private string _reviewStorageSummary = string.Empty;
    [ObservableProperty] private string _reviewScheduleSummary = string.Empty;
    [ObservableProperty] private string _reviewNextRunPreview = string.Empty;
    [ObservableProperty] private string _reviewRetentionSummary = string.Empty;
    [ObservableProperty] private string _reviewMirrorSummary = "Mirror disabled";
    [ObservableProperty] private bool _hasReviewWarnings = false;

    public ObservableCollection<string> ExtraSourceFolders { get; } = new();
    public ObservableCollection<string> ReviewSourcePaths { get; } = new();
    public ObservableCollection<string> ReviewValidationWarnings { get; } = new();

    public ObservableCollection<string> ScheduleKindOptions { get; } = new() { "daily", "weekly", "paused" };
    public IReadOnlyList<ScheduleFrequencyOption> FrequencyOptions => UiFriendlyHelpers.ScheduleFrequencies;
    public IReadOnlyList<RetentionChoiceOption> RetentionOptions => UiFriendlyHelpers.RetentionChoices;
    public IReadOnlyList<WeekDayOption> WeekDayOptions => UiFriendlyHelpers.WeekDays;
    public IReadOnlyList<CompressionOption> CompressionOptions => UiFriendlyHelpers.CompressionModes;
    public IReadOnlyList<string> HourOptions => UiFriendlyHelpers.ScheduleHours;
    public IReadOnlyList<string> MinuteOptions => UiFriendlyHelpers.ScheduleMinutes;
    public ObservableCollection<RepositoryChoiceItem> AvailableRepositories { get; } = new();
    [ObservableProperty] private RepositoryChoiceItem? _selectedRepositoryChoice;

    partial void OnSelectedFrequencyOptionChanged(ScheduleFrequencyOption value)
    {
        if (_syncingScheduleFields || value == null) return;
        _syncingScheduleFields = true;
        ScheduleKind = value.Kind;
        _syncingScheduleFields = false;
    }

    partial void OnScheduleKindChanged(string value)
    {
        OnPropertyChanged(nameof(IsScheduleActive));
        OnPropertyChanged(nameof(IsWeeklySchedule));
        if (_syncingScheduleFields) return;
        _syncingScheduleFields = true;
        SelectedFrequencyOption = FrequencyOptions.FirstOrDefault(f => string.Equals(f.Kind, value, StringComparison.OrdinalIgnoreCase))
                                  ?? FrequencyOptions[0];
        _syncingScheduleFields = false;
    }

    partial void OnSelectedRetentionOptionChanged(RetentionChoiceOption value)
    {
        if (_syncingScheduleFields || value == null) return;
        _syncingScheduleFields = true;
        RetentionDuration = value.Duration;
        _syncingScheduleFields = false;
    }

    partial void OnRetentionDurationChanged(string value)
    {
        if (_syncingScheduleFields) return;
        _syncingScheduleFields = true;
        var match = RetentionOptions.FirstOrDefault(r => string.Equals(r.Duration, value, StringComparison.OrdinalIgnoreCase));
        if (match != null) SelectedRetentionOption = match;
        _syncingScheduleFields = false;
    }

    partial void OnSelectedHourChanged(string value) => SyncTimeFromPickers();
    partial void OnSelectedMinuteChanged(string value) => SyncTimeFromPickers();

    partial void OnScheduleTimeChanged(string value)
    {
        if (_syncingScheduleFields) return;
        if (TimeSpan.TryParse(value, out var ts))
        {
            _syncingScheduleFields = true;
            var hh = ts.Hours.ToString("00");
            if (HourOptions.Contains(hh)) SelectedHour = hh;
            var mm = MinuteOptions.OrderBy(m => Math.Abs(int.Parse(m) - ts.Minutes)).First();
            SelectedMinute = mm;
            _syncingScheduleFields = false;
        }
    }

    private void SyncTimeFromPickers()
    {
        if (_syncingScheduleFields) return;
        _syncingScheduleFields = true;
        ScheduleTime = $"{SelectedHour}:{SelectedMinute}:00";
        _syncingScheduleFields = false;
    }

    partial void OnSourcePathChanged(string value)
    {
        UpdateHasNetworkSource();
        SourceTestMessage = string.Empty;
    }

    private void UpdateHasNetworkSource()
    {
        HasNetworkSource = SmbNetworkHelper.IsUncPath(SourcePath) ||
                           ExtraSourceFolders.Any(SmbNetworkHelper.IsUncPath);
    }

    partial void OnSelectedRepositoryChoiceChanged(RepositoryChoiceItem? value)
    {
        if (value != null)
        {
            RepositoryId = value.RepositoryId;
        }
    }

    public event Action? RequestClose;

    public JobWizardViewModel() : this(null, null, null) { }

    public JobWizardViewModel(IIpcClient? ipcClient) : this(ipcClient, null, null) { }

    public JobWizardViewModel(IIpcClient? ipcClient, JobConfig? existingJob, JobRevision? existingRevision)
    {
        _ipcClient = ipcClient ?? new NamedPipeIpcClient("local-installation-01");
        ExtraSourceFolders.CollectionChanged += (_, _) =>
        {
            HasExtraFolders = ExtraSourceFolders.Count > 0;
            UpdateHasNetworkSource();
        };

        if (existingJob != null)
        {
            IsEditMode = true;
            WizardHeaderTitle = $"Edit task — {existingJob.DisplayName}";
            JobId = existingJob.JobId;
            DisplayName = existingJob.DisplayName;
            RepositoryId = existingJob.RepositoryId;
            JobEnabled = existingJob.Enabled;

            if (existingRevision != null)
            {
                SourcePath = existingRevision.SourceRoots.FirstOrDefault()?.Path ?? string.Empty;
                foreach (var extra in existingRevision.SourceRoots.Skip(1))
                {
                    if (!string.IsNullOrWhiteSpace(extra.Path))
                    {
                        ExtraSourceFolders.Add(extra.Path);
                    }
                }
                HasSavedNetworkCredentials = existingRevision.SourceRoots.Any(r => !string.IsNullOrWhiteSpace(r.CredentialRef));
                UpdateHasNetworkSource();
                ExcludePatternsText = existingRevision.Excludes != null && existingRevision.Excludes.Count > 0
                    ? string.Join(", ", existingRevision.Excludes)
                    : string.Empty;
                ScheduleKind = string.IsNullOrWhiteSpace(existingRevision.Schedule.Kind) ? "daily" : existingRevision.Schedule.Kind;
                ScheduleTime = existingRevision.Schedule.LocalTime;
                TimezoneId = existingRevision.Schedule.TimezoneId;
                if (existingRevision.Schedule.DayOfWeek.HasValue)
                {
                    var matchDay = WeekDayOptions.FirstOrDefault(d => d.DayOfWeek == existingRevision.Schedule.DayOfWeek.Value);
                    if (matchDay != null) SelectedWeekDay = matchDay;
                }
                UseVss = existingRevision.Schedule.UseVss;
                LimitUploadKbpsText = existingRevision.Schedule.LimitUploadKbps is > 0
                    ? existingRevision.Schedule.LimitUploadKbps.Value.ToString(CultureInfo.InvariantCulture)
                    : string.Empty;
                if (!string.IsNullOrWhiteSpace(existingRevision.Schedule.CompressionMode))
                {
                    var matchComp = CompressionOptions.FirstOrDefault(c => string.Equals(c.Mode, existingRevision.Schedule.CompressionMode, StringComparison.OrdinalIgnoreCase));
                    if (matchComp != null) SelectedCompressionOption = matchComp;
                }
                RetentionDuration = existingRevision.Retention.Duration;
                EnableMirror = existingRevision.Mirror.Enabled;
                MirrorPath = existingRevision.Mirror.RootPath ?? string.Empty;
            }
        }

        _ = LoadRepositoriesAsync();
    }

    public async Task LoadRepositoriesAsync()
    {
        try
        {
            var response = await _ipcClient.SendCommandAsync(IpcCommands.ListRepositories);
            if (response != null && response.Accepted && !string.IsNullOrWhiteSpace(response.DetailsJson))
            {
                var repos = JsonSerializer.Deserialize<List<RepositoryConfig>>(response.DetailsJson);
                if (repos != null && repos.Count > 0)
                {
                    AvailableRepositories.Clear();
                    foreach (var r in repos)
                    {
                        AvailableRepositories.Add(new RepositoryChoiceItem(r.RepositoryId, r.Name, r.BackendKind.ToString(), r.EndpointSecureUri));
                    }
                    var match = AvailableRepositories.FirstOrDefault(r => r.RepositoryId == RepositoryId) ?? AvailableRepositories.First();
                    SelectedRepositoryChoice = match;
                    RepositoryId = match.RepositoryId;
                }
            }
        }
        catch { }
    }

    [RelayCommand]
    public void BrowseSourcePath()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Select source folder",
            Multiselect = false
        };
        if (dialog.ShowDialog() == true)
        {
            var resolved = UiFriendlyHelpers.NormalizeSelectedFolderPath(dialog.FolderName, out var converted);
            SourcePath = resolved;
            SourceConvertedNotice = converted ? "Mapped drive converted to network path." : string.Empty;
            if (string.IsNullOrWhiteSpace(DisplayName))
            {
                var leaf = System.IO.Path.GetFileName(SourcePath.TrimEnd('\\', '/'));
                DisplayName = string.IsNullOrWhiteSpace(leaf) ? "Backup Task" : $"Backup {leaf}";
            }
        }
    }

    [RelayCommand]
    public void AddExtraSourceFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Add folder",
            Multiselect = false
        };
        if (dialog.ShowDialog() == true)
        {
            var resolved = UiFriendlyHelpers.NormalizeSelectedFolderPath(dialog.FolderName, out var converted).Trim();
            if (converted) SourceConvertedNotice = "Mapped drive converted to network path.";
            if (!string.IsNullOrWhiteSpace(resolved) &&
                !string.Equals(resolved, SourcePath.Trim(), StringComparison.OrdinalIgnoreCase) &&
                !ExtraSourceFolders.Contains(resolved, StringComparer.OrdinalIgnoreCase))
            {
                ExtraSourceFolders.Add(resolved);
            }
        }
    }

    [RelayCommand]
    public void ClearSavedCredentials()
    {
        HasSavedNetworkCredentials = false;
        ClearSavedNetworkCredentials = true;
        NetworkUsername = string.Empty;
        NetworkPassword = string.Empty;
        NetworkDomain = string.Empty;
        SourceTestMessage = "Saved credentials will be removed on save.";
        SourceTestSucceeded = false;
    }

    [RelayCommand]
    public async Task TestSourceAccessAsync()
    {
        var targetPath = SmbNetworkHelper.IsUncPath(SourcePath)
            ? SourcePath.Trim()
            : ExtraSourceFolders.FirstOrDefault(SmbNetworkHelper.IsUncPath)?.Trim() ?? SourcePath.Trim();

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
                job_id = IsEditMode && HasSavedNetworkCredentials && !ClearSavedNetworkCredentials ? JobId : null,
                username = string.IsNullOrWhiteSpace(NetworkUsername) ? null : NetworkUsername.Trim(),
                password = string.IsNullOrEmpty(NetworkPassword) ? null : NetworkPassword,
                domain = string.IsNullOrWhiteSpace(NetworkDomain) ? null : NetworkDomain.Trim()
            });
            SourceTestSucceeded = resp.Accepted;
            SourceTestMessage = _redactor.Redact(resp.Message);
        }
        catch (Exception ex)
        {
            SourceTestSucceeded = false;
            SourceTestMessage = $"Service unavailable: {_redactor.Redact(ex.Message)}";
        }
        finally
        {
            IsTestingSourceAccess = false;
        }
    }

    [RelayCommand]
    public void RemoveExtraSourceFolder(string? folderPath)
    {
        if (!string.IsNullOrWhiteSpace(folderPath))
        {
            ExtraSourceFolders.Remove(folderPath);
        }
    }

    [RelayCommand]
    public void ApplyCommonExcludes()
    {
        var existing = UiFriendlyHelpers.ParseLinesOrCommaList(ExcludePatternsText);
        var presets = UiFriendlyHelpers.ParseLinesOrCommaList(UiFriendlyHelpers.CommonJunkExcludePresets);
        foreach (var p in presets)
        {
            if (!existing.Contains(p, StringComparer.OrdinalIgnoreCase))
            {
                existing.Add(p);
            }
        }
        ExcludePatternsText = string.Join(", ", existing);
    }

    [RelayCommand]
    public void BrowseMirrorPath()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Select mirror folder",
            Multiselect = false
        };
        if (dialog.ShowDialog() == true)
        {
            MirrorPath = dialog.FolderName;
        }
    }

    private bool ValidateInputs()
    {
        StatusMessage = string.Empty;

        if (string.IsNullOrWhiteSpace(DisplayName))
        {
            StatusMessage = "Enter a task name.";
            StatusColor = "#B4342F";
            return false;
        }

        if (string.IsNullOrWhiteSpace(RepositoryId))
        {
            StatusMessage = "Select storage.";
            StatusColor = "#B4342F";
            return false;
        }

        if (string.IsNullOrWhiteSpace(SourcePath))
        {
            StatusMessage = "Select a source folder.";
            StatusColor = "#B4342F";
            return false;
        }

        if (!TimeSpan.TryParse(ScheduleTime, out _))
        {
            StatusMessage = "Use HH:mm:ss, e.g. 20:30:00.";
            StatusColor = "#B4342F";
            return false;
        }

        if (EnableMirror && string.IsNullOrWhiteSpace(MirrorPath))
        {
            StatusMessage = "Select a mirror folder.";
            StatusColor = "#B4342F";
            return false;
        }

        if (!string.IsNullOrWhiteSpace(LimitUploadKbpsText))
        {
            if (!int.TryParse(LimitUploadKbpsText.Trim(), out var kbps) || kbps <= 0)
            {
                StatusMessage = "Upload limit must be a positive number in KB/s.";
                StatusColor = "#B4342F";
                return false;
            }
        }

        return true;
    }

    [RelayCommand]
    public void EnterReviewStep()
    {
        if (!ValidateInputs()) return;

        ReviewSourcePaths.Clear();
        ReviewSourcePaths.Add(SourcePath.Trim());
        foreach (var extra in ExtraSourceFolders)
        {
            if (!string.IsNullOrWhiteSpace(extra) &&
                !ReviewSourcePaths.Contains(extra.Trim(), StringComparer.OrdinalIgnoreCase))
            {
                ReviewSourcePaths.Add(extra.Trim());
            }
        }

        ReviewSourceCountSummary = ReviewSourcePaths.Count == 1
            ? "1 folder"
            : $"{ReviewSourcePaths.Count} folders";

        var excludes = UiFriendlyHelpers.ParseLinesOrCommaList(ExcludePatternsText);
        ReviewExcludesSummary = excludes.Count > 0 ? string.Join(", ", excludes) : "None";

        ReviewStorageSummary = SelectedRepositoryChoice != null
            ? $"{SelectedRepositoryChoice.Name} ({SelectedRepositoryChoice.BackendKind}) · {_redactor.RedactUri(SelectedRepositoryChoice.EndpointSecureUri)}"
            : RepositoryId;

        var nowUtc = UtcNowProvider();
        var tz = AnalyticsAggregator.ResolveTimeZone(TimezoneId);
        var offsetLabel = AnalyticsAggregator.FormatUtcOffsetLabel(tz, nowUtc);
        var isPaused = !JobEnabled || string.Equals(ScheduleKind, "paused", StringComparison.OrdinalIgnoreCase);

        if (isPaused)
        {
            ReviewScheduleSummary = $"Manual only / Paused · {TimezoneId} ({offsetLabel})";
            ReviewNextRunPreview = "Paused";
        }
        else
        {
            var hhmm = ScheduleTime.Length >= 5 ? ScheduleTime[..5] : ScheduleTime;
            ReviewScheduleSummary = $"{ScheduleKind} at {hhmm} · {TimezoneId} ({offsetLabel})";

            var tempJob = new JobConfig(JobId, DisplayName, RepositoryId, true, 3600, "preview");
            var tempRev = new JobRevision(
                "preview",
                JobId,
                new List<SourceRoot>(),
                excludes,
                new ScheduleConfig(ScheduleKind, ScheduleTime, TimezoneId, "once",
                    DayOfWeek: IsWeeklySchedule ? SelectedWeekDay?.DayOfWeek : null,
                    UseVss: UseVss,
                    LimitUploadKbps: int.TryParse(LimitUploadKbpsText?.Trim(), out var prevKbps) && prevKbps > 0 ? prevKbps : null,
                    CompressionMode: SelectedCompressionOption?.Mode),
                new RetentionPolicy(true, "keep_within", RetentionDuration, "this_job"),
                new MirrorConfig(EnableMirror, false, EnableMirror ? MirrorPath : null, "generation_staging"),
                false,
                nowUtc);

            var nextUtc = AnalyticsAggregator.ComputeNextScheduledRunUtc(tempJob, tempRev, nowUtc);
            ReviewNextRunPreview = nextUtc.HasValue
                ? $"{TimeZoneInfo.ConvertTimeFromUtc(nextUtc.Value, tz).ToString("dd MMM yyyy, HH:mm", CultureInfo.InvariantCulture)} ({offsetLabel})"
                : "Unavailable";
        }

        ReviewRetentionSummary = $"Keep backups for {RetentionDuration}";
        ReviewMirrorSummary = EnableMirror
            ? $"Enabled (optional) · {MirrorPath.Trim()}"
            : "Mirror disabled";

        ReviewValidationWarnings.Clear();
        if (isPaused)
        {
            ReviewValidationWarnings.Add("Paused. Manual backups only.");
        }
        foreach (var path in ReviewSourcePaths)
        {
            if (!path.StartsWith(@"\\", StringComparison.Ordinal) && !Directory.Exists(path))
            {
                ReviewValidationWarnings.Add($"Source unavailable: {path}");
            }
        }
        if (EnableMirror && !string.IsNullOrWhiteSpace(MirrorPath))
        {
            var mirrorFull = MirrorPath.Trim().TrimEnd('\\', '/');
            if (ReviewSourcePaths.Any(s => s.Trim().TrimEnd('\\', '/').Equals(mirrorFull, StringComparison.OrdinalIgnoreCase)))
            {
                ReviewValidationWarnings.Add("Choose a mirror folder outside the source.");
            }
        }
        HasReviewWarnings = ReviewValidationWarnings.Count > 0;
        IsReviewStep = true;
    }

    [RelayCommand]
    public void BackToEdit()
    {
        StatusMessage = string.Empty;
        IsReviewStep = false;
    }

    [RelayCommand]
    public async Task SaveJobAsync()
    {
        if (IsSaving) return;
        if (!ValidateInputs()) return;

        IsSaving = true;
        StatusMessage = "Saving task...";
        StatusColor = "#0B5FA5";

        try
        {
            SmbSourceCredentials? smbCreds = null;
            if (HasNetworkSource && !string.IsNullOrWhiteSpace(NetworkUsername) && !string.IsNullOrEmpty(NetworkPassword))
            {
                smbCreds = new SmbSourceCredentials(
                    NetworkUsername.Trim(),
                    NetworkPassword,
                    string.IsNullOrWhiteSpace(NetworkDomain) ? null : NetworkDomain.Trim());
            }

            int? parsedLimit = int.TryParse(LimitUploadKbpsText?.Trim(), out var kbpsVal) && kbpsVal > 0 ? kbpsVal : null;
            var payload = UiFriendlyHelpers.CreateBackupJobPayload(
                jobId: JobId,
                displayName: DisplayName,
                repositoryId: RepositoryId,
                sourcePath: SourcePath,
                scheduleKind: ScheduleKind,
                scheduleTime: ScheduleTime,
                timezoneId: TimezoneId,
                retentionDuration: RetentionDuration,
                enableMirror: EnableMirror,
                mirrorPath: MirrorPath,
                jobEnabled: JobEnabled,
                extraSourcePaths: ExtraSourceFolders,
                excludePatterns: UiFriendlyHelpers.ParseLinesOrCommaList(ExcludePatternsText),
                sourceCredentials: smbCreds,
                clearSourceCredentials: ClearSavedNetworkCredentials && smbCreds == null,
                dayOfWeek: IsWeeklySchedule ? SelectedWeekDay?.DayOfWeek : null,
                useVss: UseVss,
                limitUploadKbps: parsedLimit,
                compressionMode: SelectedCompressionOption?.Mode);
            var response = await _ipcClient.SendCommandAsync(IpcCommands.SaveJob, payload);

            if (response.Accepted)
            {
                StatusMessage = $"Task saved · {DisplayName}";
                StatusColor = "#146C3E";
                await Task.Delay(150);
                RequestClose?.Invoke();
            }
            else
            {
                StatusMessage = $"Worker rejected save — {response.ErrorCode}: {_redactor.Redact(response.Message)}";
                StatusColor = "#B4342F";
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not reach Worker Service — fail-closed: {_redactor.Redact(ex.Message)}";
            StatusColor = "#B4342F";
        }
        finally
        {
            IsSaving = false;
        }
    }
}
