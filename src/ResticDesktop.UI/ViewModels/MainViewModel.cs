using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ResticDesktop.Core.Enums;
using ResticDesktop.Core.Ipc;
using ResticDesktop.Core.Models;
using ResticDesktop.Core.Security;
using ResticDesktop.Engine;
using ResticDesktop.Storage;

namespace ResticDesktop.UI.ViewModels;

public partial class JobRowViewModel : ObservableObject
{
    [ObservableProperty] private string _jobId = string.Empty;
    [ObservableProperty] private string _jobName = string.Empty;
    [ObservableProperty] private string _lastBackupStatus = string.Empty;
    [ObservableProperty] private string _snapshotAge = string.Empty;
    [ObservableProperty] private string _mirrorStatus = string.Empty;
    [ObservableProperty] private string _retentionStatus = string.Empty;
    [ObservableProperty] private string _health = string.Empty;
    [ObservableProperty] private string _healthBadgeColor = "#15803D";
    [ObservableProperty] private bool _isRunning = false;
}

public partial class JobDetailRowViewModel : ObservableObject
{
    public JobConfig? RawJob { get; init; }
    public JobRevision? RawRevision { get; init; }

    [ObservableProperty] private string _jobId = string.Empty;
    [ObservableProperty] private string _displayName = string.Empty;
    [ObservableProperty] private string _repositoryId = string.Empty;
    [ObservableProperty] private string _repositoryName = string.Empty;
    [ObservableProperty] private bool _enabled = true;
    [ObservableProperty] private string _stateLabel = "Active";
    [ObservableProperty] private string _pauseButtonLabel = "Pause";
    [ObservableProperty] private string _sourcePathsSummary = string.Empty;
    [ObservableProperty] private string _scheduleSummary = string.Empty;
    [ObservableProperty] private string _retentionSummary = string.Empty;
    [ObservableProperty] private string _mirrorSummary = string.Empty;
    [ObservableProperty] private string _healthLabel = "Unknown";
}

public partial class RepositoryRowViewModel : ObservableObject
{
    public RepositoryConfig? RawRepo { get; init; }

    [ObservableProperty] private string _repositoryId = string.Empty;
    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _backendKind = string.Empty;
    [ObservableProperty] private string _endpointUri = string.Empty;
    [ObservableProperty] private string _formattedSize = "Not observed yet";
    [ObservableProperty] private string _lastObservedText = "Never";
    [ObservableProperty] private string _capabilitiesSummary = "Standard Read/Write";
    [ObservableProperty] private string _statusLabel = "Active";
}

public partial class OperationActivityRowViewModel : ObservableObject
{
    [ObservableProperty] private string _operationId = string.Empty;
    [ObservableProperty] private string _jobId = string.Empty;
    [ObservableProperty] private string _jobName = string.Empty;
    [ObservableProperty] private string _operationType = string.Empty;
    [ObservableProperty] private string _state = string.Empty;
    [ObservableProperty] private string _startedLocal = string.Empty;
    [ObservableProperty] private string _durationText = "—";
    [ObservableProperty] private string _exitCodeText = "—";
    [ObservableProperty] private string _phasesSummary = "—";
    [ObservableProperty] private string _errorSummary = string.Empty;
}

public record RangeFilterOption(string Label, int Days);

public record RepositoryFilterOption(string Label, string RepositoryId);

public record HistoryResultFilterOption(string Label, string FilterKey);

public class DailyBarItem
{
    public string DateLabel { get; init; } = string.Empty;
    public string AxisLabel { get; init; } = string.Empty;
    public double SuccessHeight { get; init; }
    public double PartialHeight { get; init; }
    public double FailedHeight { get; init; }
    public double MissedHeight { get; init; }
    public double PlaceholderHeight { get; init; }
    public string ToolTipText { get; init; } = string.Empty;
}

public class SizeBarItem
{
    public string DateLabel { get; init; } = string.Empty;
    public string AxisLabel { get; init; } = string.Empty;
    public double BarHeight { get; init; }
    public string BarColor { get; init; } = "#2563EB";
    public bool HasObservation { get; init; }
    public string ToolTipText { get; init; } = string.Empty;
}

public class JobDurationBarItem
{
    public string JobName { get; init; } = string.Empty;
    public double BarWidth { get; init; }
    public string BarColor { get; init; } = "#1D4ED8";
    public string FormattedDuration { get; init; } = string.Empty;
    public string SamplesSubtitle { get; init; } = string.Empty;
    public string ToolTipText { get; init; } = string.Empty;
}

public partial class MainViewModel : ObservableObject
{
    private readonly IIpcClient _ipcClient;
    private readonly SecretRedactor _redactor = new();
    private readonly SemaphoreSlim _analyticsLock = new(1, 1);
    private readonly List<SnapshotItemViewModel> _allWorkspaceSnapshots = new();
    private readonly HashSet<string> _expandedJobIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _startingJobIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _notifiedIssueKeys = new(StringComparer.OrdinalIgnoreCase);
    private bool _hasSeededNotificationBaseline;
    private readonly System.Windows.Threading.DispatcherTimer? _autoRefreshTimer;
    private readonly System.Windows.Threading.DispatcherTimer? _clockTickTimer;
    private CancellationTokenSource? _refreshCts;
    private long _refreshSequence;
    private bool _suppressFilterReload;
    private bool _hasEverLoadedLiveData;
    private int _historyReturnTabIndex = 1;
    private int _restoreReturnTabIndex = 1;
    private string _restoreTargetRepositoryId = string.Empty;

    public Func<DateTime> UtcNowProvider { get; set; } = () => DateTime.UtcNow;

    public Func<string, bool> OpenDirectoryInExplorer { get; set; } = UiFriendlyHelpers.OpenFolderInExplorer;

    public Func<string, bool> OpenExternalUrl { get; set; } = GitHubUpdateCheckerService.OpenTrustedUrl;

    public IUpdateCheckerService UpdateChecker { get; set; } = new GitHubUpdateCheckerService();

    public event Action<string, string, bool>? DesktopNotificationRequested;

    public bool HasShownTrayHideHint { get; set; }

    public Action<string> CopyTextToClipboard { get; set; } = text => UiFriendlyHelpers.CopyToClipboardSafely(text);

    public Func<string, string, bool> ConfirmPrompt { get; set; } = (title, message) =>
        System.Windows.MessageBox.Show(
            message,
            title,
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Warning) == System.Windows.MessageBoxResult.Yes;

    public Func<string, string, OlderMirrorActionChoice> OlderMirrorPrompt { get; set; } = DefaultOlderMirrorPrompt;

    private static OlderMirrorActionChoice DefaultOlderMirrorPrompt(string title, string message)
    {
        var result = System.Windows.MessageBox.Show(
            message + "\n\nClick Yes to open the older mirror, No to open Restore for the latest version, or Cancel to stay here.",
            title,
            System.Windows.MessageBoxButton.YesNoCancel,
            System.Windows.MessageBoxImage.Warning);

        return result switch
        {
            System.Windows.MessageBoxResult.Yes => OlderMirrorActionChoice.OpenOlderCopy,
            System.Windows.MessageBoxResult.No => OlderMirrorActionChoice.RestoreVersion,
            _ => OlderMirrorActionChoice.Cancel
        };
    }

    // Navigation & Page Context (0: Home, 1: Tasks, 2: Storage Locations, 3: Restore, 4: Reports & Trends, 5: History)
    [ObservableProperty] private int _selectedTabIndex = 0;
    [ObservableProperty] private string _activePageTitle = "Home";
    [ObservableProperty] private string _activePageSubtitle = "Backup status overview, tasks needing attention, and quick actions";

    // Theme & Global Busy Progress
    [ObservableProperty] private bool _isDarkTheme = ThemeManager.IsDarkMode;
    public bool IsLightTheme => !IsDarkTheme;
    [ObservableProperty] private string _themeButtonLabel = ThemeManager.IsDarkMode ? "Light Mode" : "Dark Mode";
    [ObservableProperty] private bool _isBusyOperation = false;
    [ObservableProperty] private string _busyOperationText = string.Empty;

    // Tray, Desktop Alerts & Webhook Notification Settings
    [ObservableProperty] private bool _closeToTrayEnabled = UiFriendlyHelpers.LoadBoolUiSetting("close_to_tray", true);
    [ObservableProperty] private bool _desktopNotificationsEnabled = UiFriendlyHelpers.LoadBoolUiSetting("desktop_notifications", true);
    [ObservableProperty] private bool _isWebhookEditorOpen = false;
    [ObservableProperty] private bool _webhookEnabled = false;
    [ObservableProperty] private string _webhookUrl = string.Empty;
    [ObservableProperty] private bool _webhookNotifyOnFailure = true;
    [ObservableProperty] private bool _webhookNotifyOnSuccess = false;
    [ObservableProperty] private string _webhookStatusMessage = string.Empty;
    [ObservableProperty] private bool _isTestingWebhook = false;

    partial void OnCloseToTrayEnabledChanged(bool value) => UiFriendlyHelpers.SaveBoolUiSetting("close_to_tray", value);
    partial void OnDesktopNotificationsEnabledChanged(bool value) => UiFriendlyHelpers.SaveBoolUiSetting("desktop_notifications", value);

    // App Version & GitHub Releases Update State
    [ObservableProperty] private string _appVersionDisplay = $"v{GitHubUpdateCheckerService.ResolveAppVersion()}";
    [ObservableProperty] private string _updateRepositorySlug = GitHubUpdateCheckerService.DefaultRepositorySlug;
    [ObservableProperty] private bool _isUpdateRepoEditorOpen = false;
    [ObservableProperty] private bool _isCheckingForUpdates = false;
    [ObservableProperty] private bool _hasUpdateAvailable = false;
    [ObservableProperty] private string _updateStatusText = "Check for new versions.";
    [ObservableProperty] private string _updateReleaseNotes = string.Empty;
    [ObservableProperty] private string _updateAvailableVersionLabel = string.Empty;
    private string? _updateDownloadUrl;
    private string? _updateReleasePageUrl;

    // Worker Status & Refresh Lifecycle
    [ObservableProperty] private string _environmentLabel = "Connecting";
    [ObservableProperty] private string _workerStatus = "Connecting...";
    [ObservableProperty] private string _workerStatusBg = "#F1F5F9";
    [ObservableProperty] private string _workerStatusFg = "#475569";
    [ObservableProperty] private bool _isDemoMode = false;
    [ObservableProperty] private string _demoBannerMessage = string.Empty;
    [ObservableProperty] private bool _isInitialLoading = true;
    [ObservableProperty] private bool _hasRefreshError = false;
    [ObservableProperty] private string _refreshErrorMessage = string.Empty;
    [ObservableProperty] private DateTime? _lastRefreshedAtUtc;
    [ObservableProperty] private string _lastRefreshedText = "Not updated yet";
    [ObservableProperty] private string _serviceConnectionFooterLabel = "Connecting...";
    [ObservableProperty] private bool _isServiceConnected = false;
    [ObservableProperty] private string _footerTimeZoneLabel = AnalyticsAggregator.FormatUtcOffsetLabel(TimeZoneInfo.Local, DateTime.UtcNow);
    [ObservableProperty] private string _footerUpdatedLabel = "Not updated";

    // Shared Home & Task Board State
    [ObservableProperty] private string _taskListStateKind = "Loading"; // Loading, EmptyAccount, EmptySearch, Unavailable, Populated
    [ObservableProperty] private bool _filterNeedsAttentionOnly = false;
    [ObservableProperty] private bool _isFilterBarPinned = false;
    [ObservableProperty] private bool _hasMultipleTasks = false;
    [ObservableProperty] private bool _showTaskToolbar = false;
    [ObservableProperty] private int _attentionTaskCount = 0;
    [ObservableProperty] private string _needsAttentionToggleLabel = "Issues";
    [ObservableProperty] private string _homeExceptionHeadline = "Connecting...";
    [ObservableProperty] private string _homeExceptionDetail = "";
    [ObservableProperty] private string _homeExceptionActionLabel = "Refresh";
    [ObservableProperty] private string _homeExceptionTone = "Neutral"; // Good, Warning, Bad, Neutral
    [ObservableProperty] private string _homeSingleAffectedJobId = string.Empty;

    // First-Run Onboarding Checklist
    [ObservableProperty] private bool _showOnboardingChecklist = false;
    [ObservableProperty] private bool _onboardingDismissed = false;
    [ObservableProperty] private bool _stepStorageDone = false;
    [ObservableProperty] private bool _stepPlanDone = false;
    [ObservableProperty] private bool _stepFirstBackupDone = false;
    [ObservableProperty] private string _onboardingSummaryText = "0 of 3 complete";

    // Overview Summary Metrics
    [ObservableProperty] private int _totalJobs = 0;
    [ObservableProperty] private string _totalJobsDisplay = "0 tasks";
    [ObservableProperty] private string _totalJobsSubtitle = "No backup tasks";
    [ObservableProperty] private string _lastStatusSummary = "Not updated yet";
    [ObservableProperty] private string _lastStatusSubtitle = string.Empty;
    [ObservableProperty] private string _rpoStatus = "Checking backup status...";
    [ObservableProperty] private string _rpoStatusColor = "#475569";
    [ObservableProperty] private string _localCapacity = "Unavailable";
    public string HomeLocalCapacityDisplay
    {
        get
        {
            if (string.IsNullOrWhiteSpace(LocalCapacity) || string.Equals(LocalCapacity, "Unavailable", StringComparison.OrdinalIgnoreCase))
                return "Storage unavailable";
            var clean = LocalCapacity.Replace(" Available", string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
            return $"{clean} free";
        }
    }
    partial void OnLocalCapacityChanged(string value) => OnPropertyChanged(nameof(HomeLocalCapacityDisplay));
    [ObservableProperty] private string _exportNotification = string.Empty;
    [ObservableProperty] private string _workspaceNotice = string.Empty;

    // Analytics Properties
    [ObservableProperty] private string _repositoryAnalyticsHeader = "No size data yet";
    [ObservableProperty] private string _repositorySizeMethodNote = "Based on local cache";
    [ObservableProperty] private string _dailySuccessSummary = "0 completed";
    [ObservableProperty] private string _dailyPartialSummary = "0 partial";
    [ObservableProperty] private string _dailyFailedSummary = "0 failed";
    [ObservableProperty] private string _dailyMissedSummary = "0 missed";
    [ObservableProperty] private string _dailyOtherSummary = "0 active, 0 cancelled";
    [ObservableProperty] private string _analyticsCoverageSummary = "0 scheduled, 0 completed, 0 manual";
    [ObservableProperty] private string _analyticsDurationSubtitle = "Backup step only, excluding queue wait.";
    [ObservableProperty] private bool _hasAnyDailyData = false;
    [ObservableProperty] private bool _hasAnySizeData = false;
    [ObservableProperty] private bool _hasAnyDurationSamples = false;
    [ObservableProperty] private string _dailyChartMaxLabel = "1";
    [ObservableProperty] private string _dailyChartMidLabel = "";
    [ObservableProperty] private string _sizeChartMaxLabel = "0 B";
    [ObservableProperty] private string _sizeChartMidLabel = "";

    public ObservableCollection<RangeFilterOption> RangeOptions { get; } = new()
    {
        new("Last 30 days", 30),
        new("Last 7 days", 7)
    };
    public ObservableCollection<RepositoryFilterOption> RepositoryFilterOptions { get; } = new()
    {
        new("All storage", string.Empty)
    };
    public ObservableCollection<RepositoryFilterOption> RestoreJobFilterOptions { get; } = new()
    {
        new("All tasks", string.Empty)
    };
    public ObservableCollection<RepositoryFilterOption> HistoryJobFilterOptions { get; } = new()
    {
        new("All tasks", string.Empty)
    };
    public ObservableCollection<RangeFilterOption> HistoryRangeOptions { get; } = new()
    {
        new("Last 30 days", 30),
        new("Last 7 days", 7),
        new("Last 90 days", 90)
    };
    public ObservableCollection<HistoryResultFilterOption> HistoryResultFilterOptions { get; } = new()
    {
        new("All results", "All"),
        new("Issues", "Attention"),
        new("Success", "Success"),
        new("Partial", "Partial"),
        new("Failed", "Failed"),
        new("Missed", "Missed"),
        new("Cancelled", "Cancelled"),
        new("Manual runs", "Manual"),
        new("Maintenance & restore", "Maintenance")
    };
    public ObservableCollection<string> TimezoneOptions { get; } = new()
    {
        "Asia/Jakarta",
        "UTC",
        TimeZoneInfo.Local.Id
    };

    [ObservableProperty] private RangeFilterOption _selectedRangeOption;
    [ObservableProperty] private RepositoryFilterOption _selectedRepositoryFilter;
    [ObservableProperty] private RepositoryFilterOption _selectedRestoreJobFilter;
    [ObservableProperty] private RepositoryFilterOption _selectedHistoryJobFilter;
    [ObservableProperty] private RangeFilterOption _selectedHistoryRangeOption;
    [ObservableProperty] private HistoryResultFilterOption _selectedHistoryResultFilter;
    [ObservableProperty] private string _selectedTimezone;
    [ObservableProperty] private bool _measureWholePipeline = false;

    // Collections
    public ObservableCollection<TaskCardViewModel> TaskCards { get; } = new();
    public ObservableCollection<TaskCardViewModel> FilteredTaskCards { get; } = new();
    [ObservableProperty] private TaskCardViewModel? _selectedTask;
    public ObservableCollection<JobRowViewModel> Jobs { get; } = new();
    public ObservableCollection<JobDetailRowViewModel> JobDetails { get; } = new();
    public ObservableCollection<JobDetailRowViewModel> FilteredJobDetails { get; } = new();
    public ObservableCollection<RepositoryRowViewModel> Repositories { get; } = new();
    public ObservableCollection<SnapshotItemViewModel> WorkspaceSnapshots { get; } = new();
    public ObservableCollection<SnapshotTreeNodeViewModel> SnapshotTreeRoots { get; } = new();
    public ObservableCollection<OperationActivityRowViewModel> ActivityOperations { get; } = new();
    public ObservableCollection<TaskHistoryRowViewModel> HistoryRows { get; } = new();
    public ObservableCollection<TaskHistoryRowViewModel> RecentActivityItems { get; } = new();
    public ObservableCollection<DailyBarItem> DailyOutcomeBars { get; } = new();
    public ObservableCollection<SizeBarItem> SizeObservationBars { get; } = new();
    public ObservableCollection<JobDurationBarItem> JobDurationBars { get; } = new();
    public ObservableCollection<AnalyticsEvidenceRow> AnalyticsEvidenceRows { get; } = new();

    // History Workspace State
    [ObservableProperty] private TaskHistoryRowViewModel? _selectedHistoryRow;
    [ObservableProperty] private int _historyTotalCount = 0;
    [ObservableProperty] private int _historyOffset = 0;
    [ObservableProperty] private bool _historyHasMore = false;
    [ObservableProperty] private string _historyPaginationSummary = "No history entries";
    [ObservableProperty] private bool _hasAnyHistoryRows = false;
    [ObservableProperty] private bool _hasRecentActivity = false;
    [ObservableProperty] private bool _hasActiveHistoryFilter = false;
    [ObservableProperty] private bool _hasHistoryReturnContext = false;
    [ObservableProperty] private string _historyReturnLabel = "Back to tasks";
    public int HistoryPageSize { get; set; } = 50;

    // Workspace Filters & Restore State
    [ObservableProperty] private string _jobSearchQuery = string.Empty;
    [ObservableProperty] private string _snapshotSearchQuery = string.Empty;
    [ObservableProperty] private string _snapshotTreeSearchQuery = string.Empty;
    [ObservableProperty] private bool _hasRestoreReturnContext = false;
    [ObservableProperty] private string _restoreReturnLabel = "Back to tasks";
    [ObservableProperty] private SnapshotItemViewModel? _selectedWorkspaceSnapshot;
    [ObservableProperty] private string _snapshotFilterJobId = string.Empty;
    [ObservableProperty] private string _quickRestoreTargetDir = UiFriendlyHelpers.BuildSafeTimestampRestorePath();
    [ObservableProperty] private string _lastQuickRestoreDir = string.Empty;
    [ObservableProperty] private bool _hasSucceededQuickRestore = false;
    [ObservableProperty] private string _snapshotBrowserStatus = "Select a version, then Browse files.";
    [ObservableProperty] private string _snapshotSelectionSummary = "0 items checked — restore all files";
    public string SnapshotSelectionDisplay
    {
        get
        {
            if (string.IsNullOrWhiteSpace(SnapshotSelectionSummary) || SnapshotSelectionSummary.StartsWith("0 ", StringComparison.Ordinal))
                return "All files will be restored";
            return SnapshotSelectionSummary.Replace("checked", "selected", StringComparison.OrdinalIgnoreCase);
        }
    }
    partial void OnSnapshotSelectionSummaryChanged(string value) => OnPropertyChanged(nameof(SnapshotSelectionDisplay));
    [ObservableProperty] private string _selectedRestoreReviewSummary = "Select a version.";
    [ObservableProperty] private string _selectedRestorePartialWarning = string.Empty;
    [ObservableProperty] private bool _hasSelectedRestorePartialWarning = false;
    [ObservableProperty] private bool _hasAnySnapshotTreeEntries = false;
    [ObservableProperty] private bool _isBrowsingSnapshot = false;
    [ObservableProperty] private bool _hasPendingCleanupPlan = false;
    [ObservableProperty] private string _cleanupPlanId = string.Empty;
    [ObservableProperty] private string _cleanupPlanStatus = string.Empty;
    [ObservableProperty] private string _cleanupPlanReason = string.Empty;
    [ObservableProperty] private int _cleanupTargetCount = 0;
    [ObservableProperty] private bool _cleanupRequiresForceConfirm = false;
    [ObservableProperty] private bool _hasAnyJobs = false;
    [ObservableProperty] private bool _hasAnyRepositories = false;
    [ObservableProperty] private bool _hasAnyOperations = false;
    [ObservableProperty] private bool _hasAnySnapshots = false;

    public MainViewModel() : this(null, startAutoRefresh: true)
    {
    }

    public MainViewModel(IIpcClient? ipcClient) : this(ipcClient, startAutoRefresh: false)
    {
    }

    public MainViewModel(IIpcClient? ipcClient, bool startAutoRefresh)
    {
        _ipcClient = ipcClient ?? new NamedPipeIpcClient("local-installation-01");
        _selectedRangeOption = RangeOptions[0];
        _selectedRepositoryFilter = RepositoryFilterOptions[0];
        _selectedRestoreJobFilter = RestoreJobFilterOptions[0];
        _selectedHistoryJobFilter = HistoryJobFilterOptions[0];
        _selectedHistoryRangeOption = HistoryRangeOptions[0];
        _selectedHistoryResultFilter = HistoryResultFilterOptions[0];
        _selectedTimezone = TimezoneOptions[0];

        Jobs.CollectionChanged += (_, _) => HasAnyJobs = Jobs.Count > 0 || TaskCards.Count > 0;
        TaskCards.CollectionChanged += (_, _) => HasAnyJobs = Jobs.Count > 0 || TaskCards.Count > 0;
        HistoryRows.CollectionChanged += (_, _) => HasAnyHistoryRows = HistoryRows.Count > 0;

        _updateRepositorySlug = UpdateChecker.LoadSavedRepository();
        if (string.IsNullOrWhiteSpace(_updateRepositorySlug))
        {
            _updateRepositorySlug = GitHubUpdateCheckerService.DefaultRepositorySlug;
        }
        _appVersionDisplay = $"v{UpdateChecker.CurrentVersion}";
        _updateStatusText = "Check for new versions.";

        if (startAutoRefresh)
        {
            _ = CheckWorkerConnectionAsync();
            if (!AppDomain.CurrentDomain.FriendlyName.Contains("testhost", StringComparison.OrdinalIgnoreCase) &&
                GitHubUpdateCheckerService.IsValidRepositorySlug(_updateRepositorySlug))
            {
                _ = CheckForUpdatesAsync();
            }

            _autoRefreshTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(15)
            };
            _autoRefreshTimer.Tick += async (_, _) =>
            {
                if (!IsBusyOperation)
                {
                    await CheckWorkerConnectionAsync();
                }
            };
            _autoRefreshTimer.Start();

            _clockTickTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(30)
            };
            _clockTickTimer.Tick += (_, _) => EvaluateClockNow();
            _clockTickTimer.Start();
        }
    }

    public void StopAutoRefresh()
    {
        _autoRefreshTimer?.Stop();
        _clockTickTimer?.Stop();
        try
        {
            _refreshCts?.Cancel();
            _refreshCts?.Dispose();
            _refreshCts = null;
        }
        catch { }
    }

    public void EvaluateClockNow()
    {
        var nowUtc = UtcNowProvider();
        foreach (var card in TaskCards)
        {
            card.RefreshClock(nowUtc);
        }
        ApplyJobFilter();
        UpdateHomeAndTaskSummary();
    }

    partial void OnSelectedTabIndexChanged(int value)
    {
        (ActivePageTitle, ActivePageSubtitle) = value switch
        {
            0 => ("Home", "Backup status overview and next steps"),
            1 => ("Tasks", "Protect folders on a schedule and manage copies"),
            2 => ("Storage", "Manage backup destinations, verify files, and reclaim space"),
            3 => ("Restore", "Browse saved versions and recover files into a new folder"),
            4 => ("Reports", "Track backup consistency, storage growth, and durations"),
            5 => ("History", "Inspect scheduled runs, missed occurrences, attempts, and support details"),
            6 => ("Settings", "Appearance, Quick Setup, Recovery Kit, diagnostics, and service controls"),
            _ => ("Home", "Restic Desktop")
        };

        if (value != 5 && HasHistoryReturnContext)
        {
            HasHistoryReturnContext = false;
        }
        if (value != 3 && HasRestoreReturnContext)
        {
            HasRestoreReturnContext = false;
        }
    }

    partial void OnIsDarkThemeChanged(bool value) => OnPropertyChanged(nameof(IsLightTheme));
    partial void OnSnapshotTreeSearchQueryChanged(string value) => SnapshotTreeBuilder.ApplyFilter(SnapshotTreeRoots, value);

    partial void OnJobSearchQueryChanged(string value) => ApplyJobFilter();
    partial void OnFilterNeedsAttentionOnlyChanged(bool value) => ApplyJobFilter();
    partial void OnIsFilterBarPinnedChanged(bool value) => UpdateToolbarVisibility();

    [RelayCommand]
    public void ToggleFilterBar() => IsFilterBarPinned = !IsFilterBarPinned;

    [RelayCommand]
    public void OpenSearchFilterBar()
    {
        if (SelectedTabIndex == 1)
        {
            IsFilterBarPinned = true;
        }
    }

    private void UpdateToolbarVisibility()
    {
        HasMultipleTasks = TaskCards.Count > 1;
        ShowTaskToolbar = HasMultipleTasks ||
                          IsFilterBarPinned ||
                          !string.IsNullOrWhiteSpace(JobSearchQuery) ||
                          FilterNeedsAttentionOnly;
    }
    partial void OnSnapshotSearchQueryChanged(string value) => ApplySnapshotFilter();

    partial void OnSelectedRestoreJobFilterChanged(RepositoryFilterOption value)
    {
        if (_suppressFilterReload) return;
        _restoreTargetRepositoryId = string.Empty;
        ApplySnapshotFilter();
    }

    partial void OnSelectedWorkspaceSnapshotChanged(SnapshotItemViewModel? value)
    {
        HasSucceededQuickRestore = false;
        UpdateRestoreReviewSummary();
    }

    partial void OnQuickRestoreTargetDirChanged(string value)
    {
        if (!string.Equals(value, LastQuickRestoreDir, StringComparison.OrdinalIgnoreCase))
        {
            HasSucceededQuickRestore = false;
        }
        UpdateRestoreReviewSummary();
    }

    partial void OnSelectedHistoryJobFilterChanged(RepositoryFilterOption value)
    {
        if (_suppressFilterReload) return;
        UpdateHistoryFilterFlags();
        if (!IsDemoMode && _hasEverLoadedLiveData) _ = LoadTaskHistoryAsync(append: false);
    }

    partial void OnSelectedHistoryRangeOptionChanged(RangeFilterOption value)
    {
        if (_suppressFilterReload) return;
        if (!IsDemoMode && _hasEverLoadedLiveData) _ = LoadTaskHistoryAsync(append: false);
    }

    partial void OnSelectedHistoryResultFilterChanged(HistoryResultFilterOption value)
    {
        if (_suppressFilterReload) return;
        UpdateHistoryFilterFlags();
        if (!IsDemoMode && _hasEverLoadedLiveData) _ = LoadTaskHistoryAsync(append: false);
    }

    private void UpdateHistoryFilterFlags()
    {
        HasActiveHistoryFilter =
            !string.IsNullOrEmpty(SelectedHistoryJobFilter?.RepositoryId) ||
            !string.Equals(SelectedHistoryResultFilter?.FilterKey, "All", StringComparison.OrdinalIgnoreCase);
    }

    [RelayCommand]
    public void ToggleTheme()
    {
        ThemeManager.ToggleTheme();
        IsDarkTheme = ThemeManager.IsDarkMode;
        ThemeButtonLabel = IsDarkTheme ? "Light Mode" : "Dark Mode";
    }

    [RelayCommand]
    public void SetLightTheme()
    {
        if (IsDarkTheme) ToggleTheme();
    }

    [RelayCommand]
    public void SetDarkTheme()
    {
        if (!IsDarkTheme) ToggleTheme();
    }

    [RelayCommand]
    public void OpenRestoreWorkspace() => SelectedTabIndex = 3;

    [RelayCommand]
    public async Task OpenStatusBarActionAsync()
    {
        if (!IsServiceConnected)
        {
            await CheckWorkerConnectionAsync();
        }
        else
        {
            SelectedTabIndex = 6;
        }
    }

    [RelayCommand]
    public void ToggleUpdateRepoEditor() => IsUpdateRepoEditorOpen = !IsUpdateRepoEditorOpen;

    [RelayCommand]
    public async Task SaveUpdateRepositoryAndCheckAsync()
    {
        var trimmed = UpdateRepositorySlug?.Trim() ?? string.Empty;
        UpdateRepositorySlug = trimmed;
        if (!string.IsNullOrEmpty(trimmed) && !GitHubUpdateCheckerService.IsValidRepositorySlug(trimmed))
        {
            UpdateStatusText = "Use format owner/repo, for example username/restic-desktop.";
            return;
        }

        UpdateChecker.SaveRepository(trimmed);
        if (string.IsNullOrEmpty(trimmed))
        {
            HasUpdateAvailable = false;
            UpdateReleaseNotes = string.Empty;
            UpdateAvailableVersionLabel = string.Empty;
            _updateDownloadUrl = null;
            _updateReleasePageUrl = null;
            UpdateStatusText = "Set GitHub repository to check for updates.";
            IsUpdateRepoEditorOpen = false;
            return;
        }

        IsUpdateRepoEditorOpen = false;
        await CheckForUpdatesAsync();
    }

    [RelayCommand]
    public async Task CheckForUpdatesAsync()
    {
        if (IsCheckingForUpdates) return;

        var slug = string.IsNullOrWhiteSpace(UpdateRepositorySlug)
            ? GitHubUpdateCheckerService.DefaultRepositorySlug
            : UpdateRepositorySlug.Trim();

        IsCheckingForUpdates = true;
        UpdateStatusText = "Checking for updates...";
        try
        {
            var result = await UpdateChecker.CheckForUpdatesAsync(slug);
            HasUpdateAvailable = result.IsUpdateAvailable;
            UpdateStatusText = result.StatusMessage;
            UpdateAvailableVersionLabel = result.IsUpdateAvailable && result.Release != null
                ? $"v{result.Release.NormalizedVersion}"
                : string.Empty;
            UpdateReleaseNotes = result.IsUpdateAvailable && result.Release != null
                ? result.Release.SummaryNotes
                : string.Empty;
            _updateDownloadUrl = result.Release?.InstallerDownloadUrl ?? result.Release?.ReleasePageUrl;
            _updateReleasePageUrl = result.Release?.ReleasePageUrl;
            if (result.IsUpdateAvailable && result.Release != null && DesktopNotificationsEnabled)
            {
                DesktopNotificationRequested?.Invoke(
                    "Update available",
                    $"Restic Desktop v{result.Release.NormalizedVersion} is ready to download in Settings.",
                    false);
            }
        }
        finally
        {
            IsCheckingForUpdates = false;
        }
    }

    [RelayCommand]
    public async Task ToggleWebhookEditorAsync()
    {
        IsWebhookEditorOpen = !IsWebhookEditorOpen;
        if (IsWebhookEditorOpen && !IsDemoMode)
        {
            await LoadWebhookSettingsAsync();
        }
    }

    public async Task LoadWebhookSettingsAsync()
    {
        try
        {
            var resp = await _ipcClient.SendCommandAsync(IpcCommands.GetWebhookSettings);
            if (resp.Accepted && !string.IsNullOrWhiteSpace(resp.DetailsJson))
            {
                var cfg = JsonSerializer.Deserialize<WebhookNotificationConfig>(resp.DetailsJson);
                if (cfg != null)
                {
                    WebhookEnabled = cfg.Enabled;
                    WebhookUrl = cfg.Url;
                    WebhookNotifyOnFailure = cfg.NotifyOnFailure;
                    WebhookNotifyOnSuccess = cfg.NotifyOnSuccess;
                }
            }
        }
        catch { }
    }

    [RelayCommand]
    public async Task SaveWebhookSettingsAsync()
    {
        try
        {
            var resp = await _ipcClient.SendCommandAsync(IpcCommands.SaveWebhookSettings, new
            {
                enabled = WebhookEnabled,
                url = WebhookUrl?.Trim() ?? string.Empty,
                notify_on_failure = WebhookNotifyOnFailure,
                notify_on_success = WebhookNotifyOnSuccess
            });
            WebhookStatusMessage = _redactor.Redact(resp.Message);
            if (resp.Accepted)
            {
                WorkspaceNotice = WebhookStatusMessage;
            }
        }
        catch (Exception ex)
        {
            WebhookStatusMessage = $"Could not save webhook: {_redactor.Redact(ex.Message)}";
        }
    }

    [RelayCommand]
    public async Task TestWebhookAsync()
    {
        if (IsTestingWebhook) return;
        IsTestingWebhook = true;
        WebhookStatusMessage = "Sending test...";
        try
        {
            var resp = await _ipcClient.SendCommandAsync(IpcCommands.TestWebhook, new
            {
                url = WebhookUrl?.Trim() ?? string.Empty
            });
            WebhookStatusMessage = _redactor.Redact(resp.Message);
        }
        catch (Exception ex)
        {
            WebhookStatusMessage = $"Webhook test failed: {_redactor.Redact(ex.Message)}";
        }
        finally
        {
            IsTestingWebhook = false;
        }
    }

    [RelayCommand]
    public void OpenUpdateDownload()
    {
        var url = _updateDownloadUrl ?? _updateReleasePageUrl;
        if (!string.IsNullOrWhiteSpace(url))
        {
            OpenExternalUrl(url);
        }
    }

    [RelayCommand]
    public void OpenUpdateReleasePage()
    {
        if (!string.IsNullOrWhiteSpace(_updateReleasePageUrl))
        {
            OpenExternalUrl(_updateReleasePageUrl);
        }
    }

    [RelayCommand]
    public void OpenWindowsServices()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("services.msc")
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            WorkspaceNotice = $"Could not open Windows Services: {ex.Message}. Press Win+R and run 'services.msc' to check 'Restic Desktop Worker Service'.";
        }
    }

    [RelayCommand]
    public async Task OpenRecoveryKitDialogAsync()
    {
        var dialog = new Views.RecoveryKitDialog();
        if (System.Windows.Application.Current?.MainWindow != null)
        {
            dialog.Owner = System.Windows.Application.Current.MainWindow;
        }
        if (dialog.ShowDialog() == true)
        {
            await CheckWorkerConnectionAsync();
        }
    }

    partial void OnTotalJobsChanged(int value) => TotalJobsDisplay = value == 1 ? "1 task" : $"{value} tasks";
    partial void OnSelectedRangeOptionChanged(RangeFilterOption value) { if (!_suppressFilterReload && !IsDemoMode) _ = LoadAnalyticsAsync(); }
    partial void OnSelectedRepositoryFilterChanged(RepositoryFilterOption value) { if (!_suppressFilterReload && !IsDemoMode) _ = LoadAnalyticsAsync(); }
    partial void OnSelectedTimezoneChanged(string value) { if (!_suppressFilterReload && !IsDemoMode) _ = LoadAnalyticsAsync(); }
    partial void OnMeasureWholePipelineChanged(bool value) { if (!_suppressFilterReload && !IsDemoMode) _ = LoadAnalyticsAsync(); }

    [RelayCommand]
    public Task CheckWorkerConnectionAsync() => CheckWorkerConnectionCoreAsync(CancellationToken.None);

    public async Task CheckWorkerConnectionCoreAsync(CancellationToken externalCt)
    {
        var seq = Interlocked.Increment(ref _refreshSequence);
        var prevCts = _refreshCts;
        var nextCts = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
        _refreshCts = nextCts;
        try
        {
            prevCts?.Cancel();
            prevCts?.Dispose();
        }
        catch { }

        var ct = nextCts.Token;

        try
        {
            var overviewResp = await _ipcClient.SendCommandAsync(IpcCommands.GetOverview, ct: ct);
            if (ct.IsCancellationRequested || seq != Volatile.Read(ref _refreshSequence)) return;

            if (!overviewResp.Accepted)
            {
                HandleWorkerOfflineOrError(overviewResp.Message);
                return;
            }

            if (!string.IsNullOrEmpty(overviewResp.DetailsJson))
            {
                using var preDoc = JsonDocument.Parse(overviewResp.DetailsJson);
                if (preDoc.RootElement.TryGetProperty("OwnerEnrolled", out var enrolledProp) &&
                    enrolledProp.ValueKind == JsonValueKind.False)
                {
                    var enrollResp = await _ipcClient.SendCommandAsync(IpcCommands.EnrollOwner, ct: ct);
                    if (ct.IsCancellationRequested || seq != Volatile.Read(ref _refreshSequence)) return;
                    if (enrollResp.Accepted)
                    {
                        overviewResp = await _ipcClient.SendCommandAsync(IpcCommands.GetOverview, ct: ct);
                        if (ct.IsCancellationRequested || seq != Volatile.Read(ref _refreshSequence)) return;
                    }
                }
            }

            // Fetch workspace collections before committing so stale responses cannot half-mutate state
            var taskBoardResp = await _ipcClient.SendCommandAsync(IpcCommands.GetTaskBoard, ct: ct);
            if (ct.IsCancellationRequested || seq != Volatile.Read(ref _refreshSequence)) return;

            var reposResp = await _ipcClient.SendCommandAsync(IpcCommands.ListRepositories, ct: ct);
            if (ct.IsCancellationRequested || seq != Volatile.Read(ref _refreshSequence)) return;

            var revisionsResp = await _ipcClient.SendCommandAsync(IpcCommands.ListJobRevisions, ct: ct);
            if (ct.IsCancellationRequested || seq != Volatile.Read(ref _refreshSequence)) return;

            var snapsResp = await _ipcClient.SendCommandAsync(
                IpcCommands.ListSnapshots,
                string.IsNullOrWhiteSpace(SnapshotFilterJobId) ? null : new { job_id = SnapshotFilterJobId },
                ct: ct);
            if (ct.IsCancellationRequested || seq != Volatile.Read(ref _refreshSequence)) return;

            var opsResp = await _ipcClient.SendCommandAsync(IpcCommands.ListOperations, new { limit = 100 }, ct: ct);
            if (ct.IsCancellationRequested || seq != Volatile.Read(ref _refreshSequence)) return;

            // Commit live worker state atomically for this sequence
            IsInitialLoading = false;
            HasRefreshError = false;
            RefreshErrorMessage = string.Empty;
            _hasEverLoadedLiveData = true;
            var refreshedNow = UtcNowProvider();
            LastRefreshedAtUtc = refreshedNow;
            var refreshedLocal = refreshedNow.ToLocalTime();
            LastRefreshedText = $"Updated {refreshedLocal:HH:mm}";
            FooterUpdatedLabel = $"Updated {refreshedLocal:HH:mm}";
            FooterTimeZoneLabel = AnalyticsAggregator.FormatUtcOffsetLabel(TimeZoneInfo.Local, refreshedNow);
            ServiceConnectionFooterLabel = "Connected";
            IsServiceConnected = true;

            WorkerStatus = "Connected";
            WorkerStatusBg = "#E7F6ED";
            WorkerStatusFg = "#116F58";
            IsDemoMode = false;
            EnvironmentLabel = "Live Worker Mode";
            DemoBannerMessage = string.Empty;

            bool populatedJobsFromOverview = ApplyOverviewResponse(overviewResp);
            ApplyRepositoriesResponse(reposResp);
            ApplyJobRevisionsResponse(revisionsResp);
            ApplySnapshotsResponse(snapsResp);
            ApplyOperationsResponse(opsResp);

            if (!populatedJobsFromOverview && JobDetails.Count > 0)
            {
                PopulateBasicJobsFromDetails();
            }
            else if (!populatedJobsFromOverview)
            {
                await FallbackPopulateBasicJobsAsync(ct);
                if (ct.IsCancellationRequested || seq != Volatile.Read(ref _refreshSequence)) return;
            }

            ApplyTaskBoardProjection(taskBoardResp);
            SyncHistoryJobFilterOptions();
            await LoadTaskHistoryAsync(append: false, ct);
            if (ct.IsCancellationRequested || seq != Volatile.Read(ref _refreshSequence)) return;

            await LoadAnalyticsAsync(ct);
            if (ct.IsCancellationRequested || seq != Volatile.Read(ref _refreshSequence)) return;

            UpdateOnboardingState();
            UpdateHomeAndTaskSummary();
            NotifyNewBackupIssuesIfNeeded();
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer refresh or window close
        }
        catch (Exception ex)
        {
            if (seq == Volatile.Read(ref _refreshSequence))
            {
                HandleWorkerOfflineOrError(ex.Message);
            }
        }
    }

    private bool ApplyOverviewResponse(IpcResponseEnvelope response)
    {
        Jobs.Clear();
        bool populatedJobsFromOverview = false;
        if (string.IsNullOrEmpty(response.DetailsJson)) return false;

        using var doc = JsonDocument.Parse(response.DetailsJson);
        var root = doc.RootElement;
        if (root.TryGetProperty("TotalJobs", out var tj))
        {
            TotalJobs = tj.GetInt32();
            TotalJobsSubtitle = TotalJobs == 0
                ? "No backup tasks"
                : (TotalJobs == 1 ? "1 backup task" : $"{TotalJobs} backup tasks");
        }
        if (root.TryGetProperty("LastStatusSummary", out var lss))
            LastStatusSummary = lss.GetString() ?? LastStatusSummary;
        if (root.TryGetProperty("ActiveJobs", out var aj))
        {
            var activeCount = aj.GetInt32();
            LastStatusSubtitle = activeCount == 1 ? "1 active scheduled task" : $"{activeCount} active scheduled tasks";
        }
        if (root.TryGetProperty("LongestRpoSummary", out var rpo))
            RpoStatus = rpo.GetString() ?? RpoStatus;
        if (root.TryGetProperty("StaleJobsCount", out var sc))
            RpoStatusColor = sc.GetInt32() > 0 ? "#B91C1C" : "#15803D";
        if (root.TryGetProperty("FormattedLocalCapacity", out var flc))
            LocalCapacity = flc.GetString() ?? LocalCapacity;

        if (root.TryGetProperty("JobHealthItems", out var jhi) && jhi.ValueKind == JsonValueKind.Array)
        {
            var healthItems = JsonSerializer.Deserialize<List<JobOverviewHealthItem>>(jhi.GetRawText());
            if (healthItems != null)
            {
                foreach (var item in healthItems)
                {
                    Jobs.Add(new JobRowViewModel
                    {
                        JobId = item.JobId,
                        JobName = item.DisplayName,
                        LastBackupStatus = item.LastBackupStatus,
                        SnapshotAge = item.SnapshotAge,
                        MirrorStatus = item.MirrorStatus,
                        RetentionStatus = item.RetentionStatus,
                        Health = item.Health,
                        HealthBadgeColor = item.HealthBadgeColor
                    });
                }
                populatedJobsFromOverview = true;
            }
        }
        return populatedJobsFromOverview;
    }

    private void PopulateBasicJobsFromDetails()
    {
        Jobs.Clear();
        foreach (var jd in JobDetails)
        {
            Jobs.Add(new JobRowViewModel
            {
                JobId = jd.JobId,
                JobName = jd.DisplayName,
                LastBackupStatus = "Unknown",
                SnapshotAge = "—",
                MirrorStatus = jd.MirrorSummary,
                RetentionStatus = jd.RetentionSummary,
                Health = jd.Enabled ? "Unknown" : "Paused",
                HealthBadgeColor = "#475569"
            });
        }
    }

    private async Task FallbackPopulateBasicJobsAsync(CancellationToken ct = default)
    {
        try
        {
            var listResponse = await _ipcClient.SendCommandAsync(IpcCommands.ListJobs, ct: ct);
            if (listResponse.Accepted && !string.IsNullOrEmpty(listResponse.DetailsJson) && listResponse.DetailsJson.TrimStart().StartsWith("["))
            {
                var liveJobs = JsonSerializer.Deserialize<List<JobConfig>>(listResponse.DetailsJson);
                Jobs.Clear();
                if (liveJobs != null)
                {
                    foreach (var j in liveJobs)
                    {
                        Jobs.Add(new JobRowViewModel
                        {
                            JobId = j.JobId,
                            JobName = j.DisplayName,
                            LastBackupStatus = "Unknown",
                            SnapshotAge = "—",
                            MirrorStatus = "Off",
                            RetentionStatus = "Unknown",
                            Health = j.Enabled ? "Unknown" : "Paused",
                            HealthBadgeColor = "#475569"
                        });
                    }
                }
            }
        }
        catch { }
    }

    private void ApplyRepositoriesResponse(IpcResponseEnvelope resp)
    {
        if (!resp.Accepted || string.IsNullOrEmpty(resp.DetailsJson) || !resp.DetailsJson.TrimStart().StartsWith("[")) return;
        var repos = JsonSerializer.Deserialize<List<RepositoryConfig>>(resp.DetailsJson);
        if (repos == null) return;

        Repositories.Clear();
        foreach (var r in repos)
        {
            bool appendOnly = r.CapabilitiesJson.Contains("\"IsAppendOnly\":true", StringComparison.OrdinalIgnoreCase);
            Repositories.Add(new RepositoryRowViewModel
            {
                RawRepo = r,
                RepositoryId = r.RepositoryId,
                Name = r.Name,
                BackendKind = r.BackendKind.ToString(),
                EndpointUri = _redactor.RedactUri(r.EndpointSecureUri),
                FormattedSize = r.ObservedSizeBytes.HasValue ? AnalyticsAggregator.FormatBytes(r.ObservedSizeBytes.Value) : "Not observed",
                LastObservedText = r.ObservedAtUtc.HasValue ? r.ObservedAtUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "Never",
                CapabilitiesSummary = appendOnly ? "Append-Only Protected" : "Read / Write / Prune",
                StatusLabel = "Active"
            });
        }
        HasAnyRepositories = Repositories.Count > 0;

        _suppressFilterReload = true;
        try
        {
            var currentId = SelectedRepositoryFilter?.RepositoryId ?? string.Empty;
            RepositoryFilterOptions.Clear();
            RepositoryFilterOptions.Add(new("All storage", string.Empty));
            foreach (var r in repos)
            {
                RepositoryFilterOptions.Add(new(r.Name, r.RepositoryId));
            }
            SelectedRepositoryFilter = RepositoryFilterOptions.FirstOrDefault(x => x.RepositoryId == currentId)
                                       ?? RepositoryFilterOptions[0];
        }
        finally
        {
            _suppressFilterReload = false;
        }
    }

    private void ApplyJobRevisionsResponse(IpcResponseEnvelope resp)
    {
        if (!resp.Accepted || string.IsNullOrEmpty(resp.DetailsJson)) return;
        using var doc = JsonDocument.Parse(resp.DetailsJson);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return;

        JobDetails.Clear();
        var repoNames = Repositories.ToDictionary(r => r.RepositoryId, r => r.Name);
        var healthLookup = Jobs.ToDictionary(j => j.JobId, j => j.Health);

        foreach (var item in doc.RootElement.EnumerateArray())
        {
            var job = JsonSerializer.Deserialize<JobConfig>(item.GetProperty("Job").GetRawText());
            if (job == null) continue;
            JobRevision? rev = null;
            if (item.TryGetProperty("Revision", out var revEl) && revEl.ValueKind != JsonValueKind.Null)
            {
                rev = JsonSerializer.Deserialize<JobRevision>(revEl.GetRawText());
            }

            var srcSummary = rev?.SourceRoots.Count > 0
                ? string.Join(", ", rev.SourceRoots.Select(s => s.Path))
                : "—";
            var schedSummary = rev != null
                ? $"{rev.Schedule.Kind} at {rev.Schedule.LocalTime}, {rev.Schedule.TimezoneId}"
                : "Unscheduled";
            var retSummary = rev?.Retention.Enabled == true
                ? $"{rev.Retention.Kind}, {rev.Retention.Duration}"
                : "Disabled";
            var mirSummary = rev?.Mirror.Enabled == true
                ? rev.Mirror.RootPath ?? "Enabled"
                : "Disabled";

            JobDetails.Add(new JobDetailRowViewModel
            {
                RawJob = job,
                RawRevision = rev,
                JobId = job.JobId,
                DisplayName = job.DisplayName,
                RepositoryId = job.RepositoryId,
                RepositoryName = repoNames.TryGetValue(job.RepositoryId, out var rn) ? rn : job.RepositoryId,
                Enabled = job.Enabled,
                StateLabel = job.Enabled ? "Active" : "Paused",
                PauseButtonLabel = job.Enabled ? "Pause" : "Resume",
                SourcePathsSummary = srcSummary,
                ScheduleSummary = schedSummary,
                RetentionSummary = retSummary,
                MirrorSummary = mirSummary,
                HealthLabel = healthLookup.TryGetValue(job.JobId, out var h) ? h : (job.Enabled ? "Unknown" : "Paused")
            });
        }

        _suppressFilterReload = true;
        try
        {
            var currentJobId = SelectedRestoreJobFilter?.RepositoryId ?? string.Empty;
            var nameCounts = JobDetails
                .GroupBy(j => j.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

            RestoreJobFilterOptions.Clear();
            RestoreJobFilterOptions.Add(new("All tasks", string.Empty));
            foreach (var jd in JobDetails)
            {
                var label = nameCounts.TryGetValue(jd.DisplayName, out var cnt) && cnt > 1
                    ? $"{jd.DisplayName} — {jd.RepositoryName}"
                    : jd.DisplayName;
                RestoreJobFilterOptions.Add(new(label, jd.JobId));
            }
            SelectedRestoreJobFilter = RestoreJobFilterOptions.FirstOrDefault(x => x.RepositoryId == currentJobId)
                                       ?? RestoreJobFilterOptions[0];
        }
        finally
        {
            _suppressFilterReload = false;
        }
    }

    private void ApplyTaskBoardProjection(IpcResponseEnvelope taskBoardResp)
    {
        // Remember user-expanded rows across refreshes
        foreach (var existing in TaskCards)
        {
            if (existing.IsExpanded) _expandedJobIds.Add(existing.JobId);
            else _expandedJobIds.Remove(existing.JobId);
        }

        var nowUtc = UtcNowProvider();
        var newCards = new List<TaskCardViewModel>();

        if (taskBoardResp.Accepted && !string.IsNullOrEmpty(taskBoardResp.DetailsJson))
        {
            var dto = JsonSerializer.Deserialize<TaskBoardResponseDto>(taskBoardResp.DetailsJson);
            if (dto != null)
            {
                if (dto.GeneratedAtUtc != default && LastRefreshedAtUtc == null)
                {
                    LastRefreshedAtUtc = dto.GeneratedAtUtc;
                }
                foreach (var item in dto.Tasks)
                {
                    var card = TaskBoardProjectionBuilder.BuildCard(
                        item,
                        nowUtc,
                        _redactor,
                        preserveExpanded: _expandedJobIds.Contains(item.Job.JobId));
                    if (_startingJobIds.Contains(card.JobId) && !card.IsRunning)
                    {
                        card.IsStarting = true;
                        card.RecomputeHeadlineState();
                    }
                    newCards.Add(card);
                }
            }
        }
        else
        {
            // Fallback for older workers that do not support GetTaskBoard (T19):
            // Reconstruct strictly from JobDetails + Repositories + Snapshots without inventing Healthy!
            var repoLookup = Repositories.ToDictionary(r => r.RepositoryId, r => r.RawRepo);
            foreach (var jd in JobDetails)
            {
                if (jd.RawJob == null) continue;
                repoLookup.TryGetValue(jd.RepositoryId, out var rawRepo);

                var jobSnaps = _allWorkspaceSnapshots
                    .Where(s => string.Equals(s.JobId, jd.JobId, StringComparison.OrdinalIgnoreCase) &&
                                string.Equals(s.RepositoryId, jd.RepositoryId, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                TaskBoardSnapshotSummary? completeSummary = null;
                var completeSnap = jobSnaps.FirstOrDefault(s =>
                    string.Equals(s.CompletenessStatus, "complete", StringComparison.OrdinalIgnoreCase));
                if (completeSnap != null && DateTime.TryParse(completeSnap.FormattedTime, out var localDt))
                {
                    completeSummary = new TaskBoardSnapshotSummary(
                        SnapshotId: completeSnap.SnapshotId,
                        RepositoryId: completeSnap.RepositoryId,
                        JobId: completeSnap.JobId,
                        RecordedAtUtc: localDt.ToUniversalTime(),
                        CapturedAtUtc: localDt.ToUniversalTime(),
                        TimeProvenance: "worker_recorded",
                        CompletenessStatus: "complete",
                        OperationId: null,
                        ScopeRevisionId: null,
                        IsManaged: true,
                        IsRemoved: false,
                        LogicalBytes: 0,
                        PackedAddedBytes: 0,
                        Paths: new List<string>());
                }

                var mirrorInfo = BuildFallbackMirrorInfo(jd.RawJob.JobId, jd.RawRevision);
                var synthDto = new TaskBoardItemDto(
                    Job: jd.RawJob,
                    Revision: jd.RawRevision,
                    Repository: rawRepo,
                    NextScheduledRunUtc: AnalyticsAggregator.ComputeNextScheduledRunUtc(jd.RawJob, jd.RawRevision, nowUtc),
                    ActiveRun: null,
                    LastCompleteSnapshot: completeSummary,
                    LatestPartialSnapshot: null,
                    LatestBackupAttempt: null,
                    LatestBackupAttemptPhases: new List<OperationPhaseRecord>(),
                    ScopeChangedSinceLastComplete: false,
                    Mirror: mirrorInfo,
                    PendingOrHeldCleanupPlan: null,
                    MissedCountLast30Days: 0,
                    LatestMissedScheduledUtc: null);

                var card = TaskBoardProjectionBuilder.BuildCard(
                    synthDto,
                    nowUtc,
                    _redactor,
                    preserveExpanded: _expandedJobIds.Contains(jd.JobId));

                // Older worker compatibility: if no complete snapshot could be proved, show Unknown rather than Healthy
                if (!card.LastCompleteTimeUtc.HasValue && !card.IsPaused)
                {
                    card.StateLabel = "Unknown";
                    card.StateTone = "Neutral";
                    card.StateColor = "#475569";
                    card.HasAttentionBanner = true;
                    card.AttentionBannerText = "Update the service to see task status.";
                    card.AttentionBannerColor = "#475569";
                    card.NeedsAttention = true;
                }

                newCards.Add(card);
            }
        }

        TaskCards.Clear();
        foreach (var c in newCards)
        {
            c.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(TaskCardViewModel.IsExpanded))
                {
                    if (c.IsExpanded) _expandedJobIds.Add(c.JobId);
                    else _expandedJobIds.Remove(c.JobId);
                }
            };
            TaskCards.Add(c);
        }

        TotalJobs = Math.Max(TotalJobs, TaskCards.Count);
        ApplyJobFilter();
    }

    private static TaskBoardMirrorInfo BuildFallbackMirrorInfo(string jobId, JobRevision? rev)
    {
        if (rev?.Mirror.Enabled != true)
        {
            return new TaskBoardMirrorInfo(false, false, null, null, null, null, null, null, false, false, "Mirror disabled.");
        }

        var valid = MirrorManager.ValidatePublishedLatestPath(
            rev.Mirror.RootPath, jobId,
            out var latestPath, out var committed, out var isUnsafe, out var reason);

        return new TaskBoardMirrorInfo(
            Enabled: true,
            Required: rev.Mirror.Required,
            ConfiguredRootPath: rev.Mirror.RootPath,
            PublishedLatestPath: latestPath,
            CommittedGenerationId: committed?.GenerationId,
            CommittedSnapshotId: committed?.SnapshotId,
            CommittedSnapshotTimeUtc: committed?.PromotedAtUtc,
            PromotedAtUtc: committed?.PromotedAtUtc,
            PathExists: valid,
            IsUnsafeLink: isUnsafe,
            ValidationMessage: valid ? null : reason);
    }

    [RelayCommand]
    public async Task RefreshJobsWorkspaceAsync()
    {
        await CheckWorkerConnectionAsync();
    }

    private void ApplyJobFilter()
    {
        FilteredJobDetails.Clear();
        var previous = SelectedTask;
        var visible = new List<TaskCardViewModel>();
        var q = JobSearchQuery?.Trim() ?? string.Empty;

        foreach (var item in JobDetails)
        {
            if (string.IsNullOrEmpty(q) ||
                item.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                item.SourcePathsSummary.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                item.RepositoryName.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                FilteredJobDetails.Add(item);
            }
        }

        int attentionCount = 0;
        foreach (var card in TaskCards)
        {
            if (card.NeedsAttention) attentionCount++;
            if (FilterNeedsAttentionOnly && !card.NeedsAttention) continue;
            if (!card.MatchesSearch(q)) continue;
            visible.Add(card);
        }

        // Preserve selection by identity across refreshes, even with duplicate names.
        // Do not reset focus or scroll position on a clock tick.
        if (!FilteredTaskCards.SequenceEqual(visible))
        {
            FilteredTaskCards.Clear();
            foreach (var row in visible) FilteredTaskCards.Add(row);
        }
        SelectedTask = visible.FirstOrDefault(row => previous != null && row.JobId == previous.JobId
            && row.RepositoryId == previous.RepositoryId) ?? visible.FirstOrDefault();

        AttentionTaskCount = attentionCount;
        NeedsAttentionToggleLabel = attentionCount > 0
            ? $"Issues ({attentionCount})"
            : "Issues";

        UpdateToolbarVisibility();
        UpdateTaskListStateKind();
    }

    private void UpdateTaskListStateKind()
    {
        if (IsInitialLoading)
        {
            TaskListStateKind = "Loading";
        }
        else if (IsDemoMode && TaskCards.Count == 0)
        {
            TaskListStateKind = "Unavailable";
        }
        else if (TaskCards.Count == 0)
        {
            TaskListStateKind = "EmptyAccount";
        }
        else if (FilteredTaskCards.Count == 0)
        {
            TaskListStateKind = "EmptySearch";
        }
        else
        {
            TaskListStateKind = "Populated";
        }
    }

    private void NotifyNewBackupIssuesIfNeeded()
    {
        var currentIssueKeys = new List<(string Key, TaskCardViewModel Card)>();
        foreach (var card in TaskCards)
        {
            var op = card.RawDto?.LatestBackupAttempt;
            if (op == null) continue;
            if (op.State is OperationState.Failed or OperationState.Partial or OperationState.Interrupted)
            {
                currentIssueKeys.Add(($"{card.JobId}:{op.OperationId}:{op.State}", card));
            }
        }

        if (!_hasSeededNotificationBaseline)
        {
            foreach (var (k, _) in currentIssueKeys) _notifiedIssueKeys.Add(k);
            _hasSeededNotificationBaseline = true;
            return;
        }

        foreach (var (k, card) in currentIssueKeys)
        {
            if (_notifiedIssueKeys.Add(k) && DesktopNotificationsEnabled)
            {
                var isErr = card.RawDto?.LatestBackupAttempt?.State == OperationState.Failed;
                var msg = !string.IsNullOrWhiteSpace(card.AttentionBannerText)
                    ? card.AttentionBannerText
                    : $"{card.TaskName}: {card.StateLabel}";
                DesktopNotificationRequested?.Invoke($"Backup issue on {card.TaskName}", msg, isErr);
            }
        }
    }

    private void UpdateHomeAndTaskSummary()
    {
        UpdateTaskListStateKind();

        if (IsInitialLoading)
        {
            HomeExceptionHeadline = "Connecting...";
            HomeExceptionDetail = "";
            HomeExceptionActionLabel = "Refresh";
            HomeExceptionTone = "Neutral";
            HomeSingleAffectedJobId = string.Empty;
            return;
        }

        if (IsDemoMode)
        {
            HomeExceptionHeadline = "Service offline";
            HomeExceptionDetail = TaskCards.Count > 0
                ? $"Showing last saved status ({LastRefreshedText.ToLowerInvariant()})."
                : "Start Restic Desktop Worker in Windows Services.";
            HomeExceptionActionLabel = "Retry";
            HomeExceptionTone = "Bad";
            HomeSingleAffectedJobId = string.Empty;
            return;
        }

        if (TaskCards.Count == 0)
        {
            HomeExceptionHeadline = "No backup tasks yet";
            HomeExceptionDetail = "Choose folders and a schedule to protect your files.";
            HomeExceptionActionLabel = "New task";
            HomeExceptionTone = "Neutral";
            HomeSingleAffectedJobId = string.Empty;
            return;
        }

        var needingAttention = TaskCards.Where(c => c.NeedsAttention).ToList();
        var runningCount = TaskCards.Count(c => c.IsRunning || c.IsStarting);

        if (needingAttention.Count == 0)
        {
            HomeSingleAffectedJobId = string.Empty;
            HomeExceptionHeadline = runningCount > 0
                ? (runningCount == 1 ? "1 backup running" : $"{runningCount} backups running")
                : "All backups are up to date";
            HomeExceptionDetail = LastRefreshedAtUtc.HasValue
                ? $"Last checked at {LastRefreshedAtUtc.Value.ToLocalTime():HH:mm}"
                : string.Empty;
            HomeExceptionActionLabel = "View tasks";
            HomeExceptionTone = "Good";
        }
        else if (needingAttention.Count == 1)
        {
            var single = needingAttention[0];
            HomeSingleAffectedJobId = single.JobId;
            var headlineIssue = string.Equals(single.StateTone, "Good", StringComparison.OrdinalIgnoreCase) &&
                                !string.IsNullOrWhiteSpace(single.AttentionBannerText)
                ? single.AttentionBannerText
                : single.StateLabel;
            HomeExceptionHeadline = $"{single.TaskName}: {headlineIssue}";
            HomeExceptionDetail = !string.IsNullOrWhiteSpace(single.AttentionBannerText) &&
                                  !string.Equals(headlineIssue, single.AttentionBannerText, StringComparison.OrdinalIgnoreCase)
                ? single.AttentionBannerText
                : (LastRefreshedAtUtc.HasValue ? $"Last checked at {LastRefreshedAtUtc.Value.ToLocalTime():HH:mm}" : string.Empty);
            HomeExceptionActionLabel = single.HasPendingCleanup && string.Equals(single.StateTone, "Good", StringComparison.OrdinalIgnoreCase)
                ? "Review"
                : "View task";
            HomeExceptionTone = single.StateTone == "Bad" ? "Bad" : "Warning";
        }
        else
        {
            HomeSingleAffectedJobId = string.Empty;
            bool anyBad = needingAttention.Any(c => c.StateTone == "Bad");
            HomeExceptionHeadline = $"{needingAttention.Count} tasks need attention";
            HomeExceptionDetail = string.Join(", ", needingAttention.Take(3).Select(c => $"{c.TaskName}: {c.StateLabel}"));
            HomeExceptionActionLabel = "View issues";
            HomeExceptionTone = anyBad ? "Bad" : "Warning";
        }
    }

    [RelayCommand]
    public async Task OpenHomeExceptionAsync()
    {
        if (IsDemoMode)
        {
            await CheckWorkerConnectionAsync();
            return;
        }
        if (TaskCards.Count == 0)
        {
            await OpenJobWizardAsync();
            return;
        }
        if (!string.IsNullOrWhiteSpace(HomeSingleAffectedJobId))
        {
            FilterNeedsAttentionOnly = false;
            JobSearchQuery = string.Empty;
            var target = TaskCards.FirstOrDefault(c => string.Equals(c.JobId, HomeSingleAffectedJobId, StringComparison.OrdinalIgnoreCase));
            if (target != null && target.HasPendingCleanup && string.Equals(target.StateTone, "Good", StringComparison.OrdinalIgnoreCase))
            {
                // Opens cleanup preview only — NEVER calls CommitCleanupCommand (C02)
                await ReviewCleanupForTaskAsync(target);
                return;
            }
            if (target != null)
            {
                SelectedTask = target;
                target.IsExpanded = true;
            }
            SelectedTabIndex = 1;
            return;
        }
        if (AttentionTaskCount > 1)
        {
            JobSearchQuery = string.Empty;
            FilterNeedsAttentionOnly = true;
            SelectedTabIndex = 1;
            return;
        }
        SelectedTabIndex = 1;
    }

    // =========================================================================
    // TASK CARD ACTIONS (Routed strictly by JobId + RepositoryId)
    // =========================================================================

    [RelayCommand]
    public async Task StartTaskBackupAsync(TaskCardViewModel? card)
    {
        if (card == null) return;
        if (card.IsRunning || card.IsStarting || card.IsOfflineSnapshot) return;
        if (!_startingJobIds.Add(card.JobId)) return;

        card.IsStarting = true;
        card.RecomputeHeadlineState();
        IsBusyOperation = true;
        BusyOperationText = $"Starting backup for '{card.TaskName}'...";

        try
        {
            var idemKey = $"run-{card.JobId}-{Guid.NewGuid():N}";
            var response = await _ipcClient.SendCommandAsync(
                IpcCommands.QueueBackup,
                new { job_id = card.JobId, repository_id = card.RepositoryId },
                idempotencyKey: idemKey);

            if (!response.Accepted)
            {
                WorkspaceNotice = $"Backup could not be started for '{card.TaskName}': {_redactor.Redact(response.Message)}";
            }
            else
            {
                WorkspaceNotice = $"Starting backup for {card.TaskName}";
                if (!IsDemoMode)
                {
                    await CheckWorkerConnectionAsync();
                }
            }
        }
        catch (Exception ex)
        {
            WorkspaceNotice = $"Could not start backup for '{card.TaskName}': {_redactor.Redact(ex.Message)}";
        }
        finally
        {
            _startingJobIds.Remove(card.JobId);
            card.IsStarting = false;
            card.RecomputeHeadlineState();
            IsBusyOperation = false;
            BusyOperationText = string.Empty;
        }
    }

    [RelayCommand]
    public async Task CancelTaskRunAsync(TaskCardViewModel? card)
    {
        if (card == null || card.IsOfflineSnapshot || card.IsCancelling) return;
        bool confirmed = ConfirmPrompt(
            "Stop backup",
            $"Stop the current backup for '{card.TaskName}'?\n\nPreviously saved versions remain intact.");
        if (!confirmed) return;

        card.IsCancelling = true;
        try
        {
            var resp = await _ipcClient.SendCommandAsync(
                IpcCommands.CancelOperation,
                new { job_id = card.JobId, operation_id = card.ActiveOperationId });
            WorkspaceNotice = resp.Accepted
                ? $"Cancellation requested for '{card.TaskName}'."
                : $"Cancellation notice: {_redactor.Redact(resp.Message)}";
            if (resp.Accepted && !IsDemoMode)
            {
                await CheckWorkerConnectionAsync();
            }
        }
        catch (Exception ex)
        {
            WorkspaceNotice = $"Failed to cancel run for '{card.TaskName}': {_redactor.Redact(ex.Message)}";
        }
        finally
        {
            card.IsCancelling = false;
        }
    }

    [RelayCommand]
    public async Task OpenTaskLatestCopyAsync(TaskCardViewModel? card)
    {
        if (card == null) return;
        if (!card.MirrorEnabled)
        {
            WorkspaceNotice = $"Mirror disabled for '{card.TaskName}'. Use Restore.";
            return;
        }

        // Re-validate mirror boundary, ownership, committed metadata, and reparse points at click time (T08)
        bool valid = MirrorManager.ValidatePublishedLatestPath(
            card.MirrorConfiguredRootPath,
            card.JobId,
            out var validatedPath,
            out var committedState,
            out var isUnsafe,
            out var reason);

        if (!valid || isUnsafe || string.IsNullOrWhiteSpace(validatedPath) || committedState == null)
        {
            card.CanOpenCopy = false;
            card.IsMirrorUnsafe = isUnsafe;
            card.MirrorStatusLabel = isUnsafe ? "Blocked" : "Unavailable";
            card.MirrorStatusColor = isUnsafe ? "#B91C1C" : "#B45309";
            card.MirrorUnavailableReason = reason;
            card.RecomputeHeadlineState();
            WorkspaceNotice = $"Cannot open mirror for '{card.TaskName}': {reason}";
            return;
        }

        bool isOlderThanLatestComplete =
            !string.IsNullOrWhiteSpace(card.LastCompleteSnapshotId) &&
            !string.Equals(committedState.SnapshotId, card.LastCompleteSnapshotId, StringComparison.OrdinalIgnoreCase);

        if (isOlderThanLatestComplete)
        {
            var tz = AnalyticsAggregator.ResolveTimeZone(card.TimezoneId);
            var copyTimeUtc = card.MirrorCommittedSnapshotTimeUtc ?? committedState.PromotedAtUtc;
            var copyTimeText = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(copyTimeUtc, DateTimeKind.Utc), tz)
                .ToString("dd MMM yyyy, HH:mm", CultureInfo.InvariantCulture);
            var latestTimeText = (card.LastCompleteTimeUtc.HasValue
                ? TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(card.LastCompleteTimeUtc.Value, DateTimeKind.Utc), tz)
                    .ToString("dd MMM yyyy, HH:mm", CultureInfo.InvariantCulture)
                : card.LastCompleteSnapshotId) ?? "Unknown";

            OlderMirrorActionChoice choice;
            if (OlderMirrorPrompt == DefaultOlderMirrorPrompt && System.Windows.Application.Current != null)
            {
                var dlg = new Views.OlderCopyDialog(card.TaskName, copyTimeText, latestTimeText);
                if (System.Windows.Application.Current.MainWindow != null)
                {
                    dlg.Owner = System.Windows.Application.Current.MainWindow;
                }
                dlg.ShowDialog();
                choice = dlg.Choice;
            }
            else
            {
                choice = OlderMirrorPrompt(
                    "Older mirror",
                    $"Mirror for '{card.TaskName}': {copyTimeText}\n" +
                    $"Last successful backup: {latestTimeText}\n\n" +
                    $"Choose a version.");
            }

            if (choice == OlderMirrorActionChoice.RestoreVersion)
            {
                await OpenRestoreForTaskAsync(card);
                return;
            }
            if (choice == OlderMirrorActionChoice.Cancel)
            {
                return;
            }
        }

        if (!OpenDirectoryInExplorer(validatedPath))
        {
            WorkspaceNotice = $"Mirror unavailable: {validatedPath}";
        }
    }

    [RelayCommand]
    public async Task OpenRestoreForTaskAsync(TaskCardViewModel? card)
    {
        if (card == null) return;

        _restoreReturnTabIndex = SelectedTabIndex == 3 ? 1 : SelectedTabIndex;
        HasRestoreReturnContext = true;
        RestoreReturnLabel = _restoreReturnTabIndex == 0 ? "Back to Home" : "Back to tasks";

        SelectedTabIndex = 3;
        _restoreTargetRepositoryId = card.RepositoryId;

        _suppressFilterReload = true;
        try
        {
            var match = RestoreJobFilterOptions.FirstOrDefault(o =>
                string.Equals(o.RepositoryId, card.JobId, StringComparison.OrdinalIgnoreCase));
            if (match == null)
            {
                match = new RepositoryFilterOption(card.TaskName, card.JobId);
                RestoreJobFilterOptions.Add(match);
            }
            SelectedRestoreJobFilter = match;
        }
        finally
        {
            _suppressFilterReload = false;
        }

        if (_allWorkspaceSnapshots.Count == 0 && !IsDemoMode)
        {
            await LoadWorkspaceSnapshotsAsync();
        }
        else
        {
            ApplySnapshotFilter();
        }

        HasSucceededQuickRestore = false;
        UpdateRestoreReviewSummary();
    }

    [RelayCommand]
    public async Task OpenHistoryForTaskAsync(TaskCardViewModel? card)
    {
        if (card == null) return;
        _historyReturnTabIndex = SelectedTabIndex == 5 ? 1 : SelectedTabIndex;
        HasHistoryReturnContext = true;
        HistoryReturnLabel = _historyReturnTabIndex == 0 ? "Back to Home" : "Back to tasks";

        _suppressFilterReload = true;
        try
        {
            var match = HistoryJobFilterOptions.FirstOrDefault(o =>
                string.Equals(o.RepositoryId, card.JobId, StringComparison.OrdinalIgnoreCase));
            if (match == null)
            {
                match = new RepositoryFilterOption(card.TaskName, card.JobId);
                HistoryJobFilterOptions.Add(match);
            }
            SelectedHistoryJobFilter = match;
        }
        finally
        {
            _suppressFilterReload = false;
        }

        UpdateHistoryFilterFlags();
        SelectedTabIndex = 5;
        await LoadTaskHistoryAsync(append: false);
    }

    [RelayCommand]
    public async Task EditTaskAsync(TaskCardViewModel? card)
    {
        if (card?.RawJob == null || card.RawRevision == null) return;
        var vm = new JobWizardViewModel(_ipcClient, card.RawJob, card.RawRevision);
        var dialog = new Views.JobWizardDialog(vm);
        if (System.Windows.Application.Current?.MainWindow != null)
        {
            dialog.Owner = System.Windows.Application.Current.MainWindow;
        }
        if (dialog.ShowDialog() == true)
        {
            await CheckWorkerConnectionAsync();
        }
    }

    [RelayCommand]
    public async Task ToggleTaskPauseAsync(TaskCardViewModel? card)
    {
        if (card?.RawJob == null || card.RawRevision == null) return;
        var detail = JobDetails.FirstOrDefault(j => string.Equals(j.JobId, card.JobId, StringComparison.OrdinalIgnoreCase))
                     ?? new JobDetailRowViewModel
                     {
                         RawJob = card.RawJob,
                         RawRevision = card.RawRevision,
                         JobId = card.JobId,
                         DisplayName = card.TaskName,
                         RepositoryId = card.RepositoryId
                     };
        await ToggleJobPauseAsync(detail);
    }

    [RelayCommand]
    public async Task DeleteTaskAsync(TaskCardViewModel? card)
    {
        if (card == null) return;
        var detail = JobDetails.FirstOrDefault(j => string.Equals(j.JobId, card.JobId, StringComparison.OrdinalIgnoreCase))
                     ?? new JobDetailRowViewModel
                     {
                         JobId = card.JobId,
                         DisplayName = card.TaskName,
                         RepositoryId = card.RepositoryId
                     };
        await DeleteJobAsync(detail);
    }

    [RelayCommand]
    public void ToggleTaskExpanded(TaskCardViewModel? card)
    {
        if (card == null) return;
        card.IsExpanded = !card.IsExpanded;
    }

    [RelayCommand]
    public void ToggleSecondaryIssues(TaskCardViewModel? card)
    {
        if (card == null) return;
        card.IsSecondaryIssuesExpanded = !card.IsSecondaryIssuesExpanded;
    }

    [RelayCommand]
    public async Task ExecuteTaskNoticeActionAsync(TaskCardViewModel? card)
    {
        if (card == null || string.IsNullOrWhiteSpace(card.NoticeActionKey)) return;
        switch (card.NoticeActionKey)
        {
            case "ReviewCleanup":
                await ReviewCleanupForTaskAsync(card);
                break;
            case "RestoreVersion":
                await OpenRestoreForTaskAsync(card);
                break;
            case "ViewHistory":
                await OpenHistoryForTaskAsync(card);
                break;
            case "Reconnect":
                await CheckWorkerConnectionAsync();
                break;
            case "BackupNow":
                await StartTaskBackupAsync(card);
                break;
            case "ExpandDetails":
                card.IsExpanded = true;
                break;
        }
    }

    [RelayCommand]
    public void ReturnFromRestore()
    {
        SelectedTabIndex = _restoreReturnTabIndex;
        HasRestoreReturnContext = false;
    }

    [RelayCommand]
    public void ClearSnapshotTreeSearch() => SnapshotTreeSearchQuery = string.Empty;

    [RelayCommand]
    public void ViewAllHistory()
    {
        _historyReturnTabIndex = SelectedTabIndex == 5 ? 1 : SelectedTabIndex;
        HasHistoryReturnContext = true;
        HistoryReturnLabel = _historyReturnTabIndex == 0 ? "Back to Home" : "Back to tasks";
        SelectedTabIndex = 5;
    }

    [RelayCommand]
    public void OpenRecentActivityEntry(TaskHistoryRowViewModel? row)
    {
        _historyReturnTabIndex = SelectedTabIndex == 5 ? 1 : SelectedTabIndex;
        HasHistoryReturnContext = true;
        HistoryReturnLabel = _historyReturnTabIndex == 0 ? "Back to Home" : "Back to tasks";
        SelectedTabIndex = 5;
        if (row != null)
        {
            SelectedHistoryRow = HistoryRows.FirstOrDefault(r =>
                string.Equals(r.EntryId, row.EntryId, StringComparison.OrdinalIgnoreCase)) ?? row;
        }
    }

    [RelayCommand]
    public void CopySourcePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        CopyTextToClipboard(path);
        WorkspaceNotice = $"Path copied";
    }

    [RelayCommand]
    public async Task CopySourceFolderItemAsync(TaskSourceFolderItem? item)
    {
        if (item == null || string.IsNullOrWhiteSpace(item.Path)) return;
        CopyTextToClipboard(item.Path);
        item.JustCopied = true;
        WorkspaceNotice = "Path copied";
        await Task.Delay(1800);
        item.JustCopied = false;
    }

    [RelayCommand]
    public async Task ReviewCleanupForTaskAsync(TaskCardViewModel? card)
    {
        if (card == null) return;
        var repo = Repositories.FirstOrDefault(r => string.Equals(r.RepositoryId, card.RepositoryId, StringComparison.OrdinalIgnoreCase));
        if (repo == null)
        {
            SelectedTabIndex = 2;
            return;
        }
        SelectedTabIndex = 2;
        await PreviewRepoCleanupAsync(repo, card.JobId);
    }

    // =========================================================================
    // HISTORY WORKSPACE (Paged, Filtered, Detail View & Sanitized Copy)
    // =========================================================================

    private void SyncHistoryJobFilterOptions()
    {
        _suppressFilterReload = true;
        try
        {
            var currentId = SelectedHistoryJobFilter?.RepositoryId ?? string.Empty;
            var nameCounts = TaskCards
                .GroupBy(t => t.TaskName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

            HistoryJobFilterOptions.Clear();
            HistoryJobFilterOptions.Add(new("All tasks", string.Empty));
            foreach (var card in TaskCards)
            {
                var label = nameCounts.TryGetValue(card.TaskName, out var c) && c > 1
                    ? $"{card.TaskName}, {card.RepositoryName}"
                    : card.TaskName;
                HistoryJobFilterOptions.Add(new(label, card.JobId));
            }
            SelectedHistoryJobFilter = HistoryJobFilterOptions.FirstOrDefault(x => x.RepositoryId == currentId)
                                       ?? HistoryJobFilterOptions[0];
        }
        finally
        {
            _suppressFilterReload = false;
        }
        UpdateHistoryFilterFlags();
    }

    [RelayCommand]
    public Task RefreshHistoryAsync() => LoadTaskHistoryAsync(append: false);

    [RelayCommand]
    public Task LoadMoreHistoryAsync() => LoadTaskHistoryAsync(append: true);

    [RelayCommand]
    public async Task ClearHistoryFilterAsync()
    {
        _suppressFilterReload = true;
        try
        {
            SelectedHistoryJobFilter = HistoryJobFilterOptions[0];
            SelectedHistoryResultFilter = HistoryResultFilterOptions[0];
        }
        finally
        {
            _suppressFilterReload = false;
        }
        UpdateHistoryFilterFlags();
        await LoadTaskHistoryAsync(append: false);
    }

    [RelayCommand]
    public void ReturnFromHistory()
    {
        SelectedTabIndex = _historyReturnTabIndex;
        HasHistoryReturnContext = false;
    }

    [RelayCommand]
    public void CopySelectedHistoryDetails()
    {
        if (SelectedHistoryRow == null) return;
        var text = SelectedHistoryRow.BuildSanitizedCopyText(_redactor);
        CopyTextToClipboard(text);
        WorkspaceNotice = "Details copied";
    }

    [RelayCommand]
    public async Task ExecuteHistoryNextActionAsync()
    {
        var row = SelectedHistoryRow;
        if (row == null || !row.HasNextAction) return;

        var card = TaskCards.FirstOrDefault(c => string.Equals(c.JobId, row.JobId, StringComparison.OrdinalIgnoreCase));
        switch (row.PrimaryNextActionKey)
        {
            case "BackupNow":
                if (card != null) await StartTaskBackupAsync(card);
                else await RunJobNowAsync(row.JobId);
                break;
            case "ViewFolders":
                if (card != null)
                {
                    card.IsExpanded = true;
                    FilterNeedsAttentionOnly = false;
                    JobSearchQuery = string.Empty;
                    SelectedTask = card;
                    SelectedTabIndex = 1;
                }
                break;
            case "RestoreVersion":
                if (card != null)
                {
                    await OpenRestoreForTaskAsync(card);
                }
                else
                {
                    SelectedTabIndex = 3;
                }
                break;
            case "ReviewCleanup":
                if (card != null) await ReviewCleanupForTaskAsync(card);
                else SelectedTabIndex = 2;
                break;
        }
    }

    public async Task LoadTaskHistoryAsync(bool append = false, CancellationToken ct = default)
    {
        try
        {
            int nextPage = append ? (HistoryRows.Count / Math.Max(1, HistoryPageSize)) + 1 : 1;
            var payload = new
            {
                job_id = string.IsNullOrEmpty(SelectedHistoryJobFilter?.RepositoryId) ? null : SelectedHistoryJobFilter.RepositoryId,
                range_days = SelectedHistoryRangeOption?.Days ?? 30,
                result_filter = SelectedHistoryResultFilter?.FilterKey ?? "All",
                page = nextPage,
                page_size = HistoryPageSize
            };

            var resp = await _ipcClient.SendCommandAsync(IpcCommands.ListTaskHistory, payload, ct: ct);
            if (ct.IsCancellationRequested) return;

            var prevSelectedId = SelectedHistoryRow?.EntryId;

            if (resp.Accepted && !string.IsNullOrEmpty(resp.DetailsJson))
            {
                var page = JsonSerializer.Deserialize<TaskHistoryPageDto>(resp.DetailsJson);
                if (page == null) return;

                bool showTaskNameInRecent = TaskCards.Count > 1;
                if (!append) HistoryRows.Clear();
                foreach (var entry in page.Items)
                {
                    HistoryRows.Add(TaskBoardProjectionBuilder.BuildHistoryRow(entry, includeTaskNameInActivity: showTaskNameInRecent));
                }

                HistoryTotalCount = page.TotalCount;
                HistoryOffset = HistoryRows.Count;
                HistoryHasMore = page.HasMore;
                HistoryPaginationSummary = HistoryTotalCount switch
                {
                    0 => "No runs",
                    1 => "1 run",
                    var total when HistoryRows.Count >= total => $"{total} runs",
                    var total => $"{HistoryRows.Count} of {total} runs"
                };
            }
            else
            {
                // Fallback for older workers that only support ListOperations (T19)
                bool showTaskNameInRecent = TaskCards.Count > 1;
                if (!append) HistoryRows.Clear();
                var jobFilter = SelectedHistoryJobFilter?.RepositoryId ?? string.Empty;
                var resultFilter = SelectedHistoryResultFilter?.FilterKey ?? "All";

                var fallbackItems = ActivityOperations
                    .Where(op => string.IsNullOrEmpty(jobFilter) || string.Equals(op.JobId, jobFilter, StringComparison.OrdinalIgnoreCase))
                    .Where(op => string.Equals(resultFilter, "All", StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(op.State, resultFilter, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                foreach (var op in fallbackItems)
                {
                    bool hasErr = !string.IsNullOrWhiteSpace(op.ErrorSummary) && op.ErrorSummary != "—" && op.ErrorSummary != "-";
                    string cleanExplanation = hasErr
                        ? op.ErrorSummary
                        : (op.OperationType, op.State) switch
                        {
                            ("Backup", "Success") => "Backup completed",
                            ("Restore", "Success") => "Restore completed",
                            ("Verify", "Success") => "Verification completed",
                            (_, "Success") => $"{op.OperationType} completed",
                            (_, "Failed") => $"{op.OperationType} failed",
                            (_, "Cancelled") => $"{op.OperationType} cancelled",
                            _ => $"{op.OperationType} {op.State.ToLowerInvariant()}"
                        };

                    var parsedPhases = new List<OperationPhaseRecord>();
                    if (!string.IsNullOrWhiteSpace(op.PhasesSummary) && op.PhasesSummary != "—")
                    {
                        int phIdx = 0;
                        foreach (var segment in op.PhasesSummary.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        {
                            var parts = segment.Split(':', 2, StringSplitOptions.TrimEntries);
                            if (parts.Length == 2 &&
                                Enum.TryParse<PhaseName>(parts[0], true, out var pn) &&
                                Enum.TryParse<PhaseResult>(parts[1], true, out var pr))
                            {
                                parsedPhases.Add(new OperationPhaseRecord($"{op.OperationId}-p{phIdx++}", op.OperationId, pn, pr, UtcNowProvider(), null, null));
                            }
                        }
                    }

                    DateTime? startedUtc = DateTime.TryParse(op.StartedLocal, out var st) ? st.ToUniversalTime() : null;
                    int? parsedExit = int.TryParse(op.ExitCodeText, out var ec) ? ec : null;
                    var parsedOpType = Enum.TryParse<OperationType>(op.OperationType, true, out var ot) ? ot : OperationType.Backup;
                    var parsedOpState = Enum.TryParse<OperationState>(op.State, true, out var os) ? os : OperationState.Success;
                    var synthAttempts = new List<TaskHistoryAttemptDto>
                    {
                        new(op.OperationId, 1, parsedOpType, parsedOpState, startedUtc ?? UtcNowProvider(), null, parsedExit, hasErr ? op.ErrorSummary : null, null, null, parsedPhases)
                    };

                    var synthEntry = new TaskHistoryEntryDto(
                        EntryId: op.OperationId,
                        OccurrenceId: null,
                        JobId: op.JobId,
                        JobName: op.JobName,
                        RepositoryId: string.Empty,
                        RepositoryName: string.Empty,
                        TimezoneId: TimeZoneInfo.Local.Id,
                        ScheduledTimeUtc: null,
                        StartedTimeUtc: startedUtc,
                        EndedTimeUtc: null,
                        TriggerKind: op.OperationType == "Backup" ? "Manual" : op.OperationType,
                        ResultKind: op.State,
                        ResultLabel: op.State == "Success" ? "Completed" : op.State,
                        Explanation: cleanExplanation,
                        DurationSeconds: null,
                        ExitCode: parsedExit,
                        SnapshotId: null,
                        SnapshotCompleteness: null,
                        HasPendingCleanup: false,
                        Attempts: synthAttempts);
                    HistoryRows.Add(TaskBoardProjectionBuilder.BuildHistoryRow(synthEntry, includeTaskNameInActivity: showTaskNameInRecent));
                }

                HistoryTotalCount = HistoryRows.Count;
                HistoryOffset = HistoryRows.Count;
                HistoryHasMore = false;
                HistoryPaginationSummary = HistoryTotalCount switch
                {
                    0 => "No runs",
                    1 => "1 run",
                    var total => $"{total} runs"
                };
            }

            SelectedHistoryRow = !string.IsNullOrEmpty(prevSelectedId)
                ? HistoryRows.FirstOrDefault(r => r.EntryId == prevSelectedId) ?? HistoryRows.FirstOrDefault()
                : HistoryRows.FirstOrDefault();
            HasAnyHistoryRows = HistoryRows.Count > 0;

            // Update Recent Activity preview (up to 3 real entries, zero extra IPC traffic)
            if (!append && string.IsNullOrEmpty(SelectedHistoryJobFilter?.RepositoryId) &&
                string.Equals(SelectedHistoryResultFilter?.FilterKey, "All", StringComparison.OrdinalIgnoreCase))
            {
                RecentActivityItems.Clear();
                foreach (var row in HistoryRows.Take(3))
                {
                    RecentActivityItems.Add(row);
                }
                HasRecentActivity = RecentActivityItems.Count > 0;
            }
        }
        catch { }
    }

    // =========================================================================
    // RESTORE WORKSPACE (Snapshots, Tree Browser, Review Summary & Safe Restore)
    // =========================================================================

    [RelayCommand]
    public async Task LoadWorkspaceSnapshotsAsync()
    {
        try
        {
            object? payload = string.IsNullOrWhiteSpace(SnapshotFilterJobId) ? null : new { job_id = SnapshotFilterJobId };
            var resp = await _ipcClient.SendCommandAsync(IpcCommands.ListSnapshots, payload);
            ApplySnapshotsResponse(resp);
        }
        catch { }
    }

    private void ApplySnapshotsResponse(IpcResponseEnvelope resp)
    {
        if (!resp.Accepted || string.IsNullOrEmpty(resp.DetailsJson)) return;
        var snaps = JsonSerializer.Deserialize<List<SnapshotRecord>>(resp.DetailsJson) ?? new();

        _allWorkspaceSnapshots.Clear();
        // Never display confirmed-removed snapshots as restorable (T05)
        foreach (var s in snaps.Where(x => !x.IsRemoved).OrderByDescending(x => x.CapturedAtUtc ?? x.SnapshotTimeUtc))
        {
            var comp = string.IsNullOrWhiteSpace(s.CompletenessStatus) ? "unknown" : s.CompletenessStatus;
            _allWorkspaceSnapshots.Add(new SnapshotItemViewModel
            {
                SnapshotId = s.SnapshotId,
                RepositoryId = s.RepositoryId,
                JobId = s.JobId,
                ShortId = s.SnapshotId.Length > 8 ? s.SnapshotId[..8] : s.SnapshotId,
                FormattedTime = (s.CapturedAtUtc ?? s.SnapshotTimeUtc).ToLocalTime().ToString("dd MMM yyyy, HH:mm", CultureInfo.InvariantCulture),
                PathsSummary = s.Paths.Count > 0 ? string.Join(", ", s.Paths) : "—",
                SizeSummary = s.LogicalBytes > 0 ? AnalyticsAggregator.FormatBytes(s.LogicalBytes) : "N/A",
                CompletenessStatus = comp,
                IsPartialSnapshot = string.Equals(comp, "partial", StringComparison.OrdinalIgnoreCase),
                CompletenessLabel = comp.ToLowerInvariant() switch
                {
                    "complete" => "Complete",
                    "partial" => "Partial",
                    "failed" => "Failed",
                    _ => "Legacy"
                }
            });
        }

        // Preserve archived plan IDs so snapshots remain individually filterable after task deletion (T19)
        var knownFilterIds = RestoreJobFilterOptions.Select(f => f.RepositoryId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var archivedJobIds = _allWorkspaceSnapshots
            .Select(s => s.JobId)
            .Where(id => !string.IsNullOrWhiteSpace(id) && !knownFilterIds.Contains(id))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var archivedId in archivedJobIds)
        {
            RestoreJobFilterOptions.Add(new($"Archived task, {archivedId}", archivedId));
        }

        ApplySnapshotFilter();
    }

    private void ApplySnapshotFilter()
    {
        var previousId = SelectedWorkspaceSnapshot?.SnapshotId;
        var jobFilter = SelectedRestoreJobFilter?.RepositoryId ?? string.Empty;
        var repoFilter = _restoreTargetRepositoryId;
        var q = SnapshotSearchQuery?.Trim() ?? string.Empty;

        WorkspaceSnapshots.Clear();
        foreach (var s in _allWorkspaceSnapshots)
        {
            bool matchJob = string.IsNullOrEmpty(jobFilter) || string.Equals(s.JobId, jobFilter, StringComparison.OrdinalIgnoreCase);
            bool matchRepo = string.IsNullOrEmpty(repoFilter) || string.Equals(s.RepositoryId, repoFilter, StringComparison.OrdinalIgnoreCase);
            bool matchQuery = string.IsNullOrEmpty(q) ||
                              s.FormattedTime.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                              s.PathsSummary.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                              s.ShortId.Contains(q, StringComparison.OrdinalIgnoreCase);
            if (matchJob && matchRepo && matchQuery)
            {
                WorkspaceSnapshots.Add(s);
            }
        }

        HasAnySnapshots = WorkspaceSnapshots.Count > 0;
        if (!string.IsNullOrWhiteSpace(previousId))
        {
            SelectedWorkspaceSnapshot = WorkspaceSnapshots.FirstOrDefault(s => s.SnapshotId == previousId);
        }
        if (SelectedWorkspaceSnapshot == null && WorkspaceSnapshots.Count > 0)
        {
            SelectedWorkspaceSnapshot = WorkspaceSnapshots[0];
        }
        UpdateRestoreReviewSummary();
    }

    private void UpdateRestoreReviewSummary()
    {
        if (SelectedWorkspaceSnapshot == null)
        {
            SelectedRestoreReviewSummary = "Select a version.";
            HasSelectedRestorePartialWarning = false;
            SelectedRestorePartialWarning = string.Empty;
            return;
        }

        var checkedPaths = SnapshotTreeBuilder.CollectCheckedPaths(SnapshotTreeRoots);
        var scopeText = checkedPaths.Count > 0
            ? $"{checkedPaths.Count} selected {(checkedPaths.Count == 1 ? "item" : "items")}"
            : "Entire backup version";

        SelectedRestoreReviewSummary =
            $"{scopeText} from {SelectedWorkspaceSnapshot.FormattedTime}, version {SelectedWorkspaceSnapshot.ShortId}, to {QuickRestoreTargetDir}";

        if (SelectedWorkspaceSnapshot.IsPartialSnapshot)
        {
            HasSelectedRestorePartialWarning = true;
            SelectedRestorePartialWarning = "Partial backup. Some files were skipped. Select a complete version to restore all files.";
        }
        else
        {
            HasSelectedRestorePartialWarning = false;
            SelectedRestorePartialWarning = string.Empty;
        }
    }

    [RelayCommand]
    public void ClearSnapshotSearch() => SnapshotSearchQuery = string.Empty;

    [RelayCommand]
    public async Task BrowseSelectedSnapshotAsync()
    {
        if (SelectedWorkspaceSnapshot == null)
        {
            SnapshotBrowserStatus = "Select a version.";
            return;
        }

        IsBrowsingSnapshot = true;
        SnapshotBrowserStatus = $"Loading files...";
        try
        {
            var matchedJob = JobDetails.FirstOrDefault(j =>
                string.Equals(j.JobId, SelectedWorkspaceSnapshot.JobId, StringComparison.OrdinalIgnoreCase))
                ?? JobDetails.FirstOrDefault(j =>
                    SelectedWorkspaceSnapshot.PathsSummary.Contains(j.SourcePathsSummary, StringComparison.OrdinalIgnoreCase));

            var repoId = !string.IsNullOrWhiteSpace(SelectedWorkspaceSnapshot.RepositoryId)
                ? SelectedWorkspaceSnapshot.RepositoryId
                : matchedJob?.RepositoryId ?? Repositories.FirstOrDefault()?.RepositoryId;
            var jobId = !string.IsNullOrWhiteSpace(SelectedWorkspaceSnapshot.JobId)
                ? SelectedWorkspaceSnapshot.JobId
                : matchedJob?.JobId;

            var resp = await _ipcClient.SendCommandAsync(IpcCommands.ListSnapshotEntries, new
            {
                repository_id = repoId,
                job_id = jobId,
                snapshot_id = SelectedWorkspaceSnapshot.SnapshotId
            });

            if (!resp.Accepted || string.IsNullOrEmpty(resp.DetailsJson))
            {
                SnapshotBrowserStatus = $"Unable to browse snapshot contents: {_redactor.Redact(resp.Message)}";
                return;
            }

            using var doc = JsonDocument.Parse(resp.DetailsJson);
            var entriesJson = doc.RootElement.GetProperty("Entries").GetRawText();
            var nodes = JsonSerializer.Deserialize<List<ResticSnapshotNode>>(entriesJson) ?? new();

            SnapshotTreeSearchQuery = string.Empty;
            SnapshotTreeRoots.Clear();
            foreach (var treeRoot in SnapshotTreeBuilder.BuildTree(nodes))
            {
                SnapshotTreeRoots.Add(treeRoot);
            }
            HasAnySnapshotTreeEntries = SnapshotTreeRoots.Count > 0;
            SnapshotTreeBuilder.AttachSelectionChangedCallback(SnapshotTreeRoots, () =>
            {
                SnapshotSelectionSummary = SnapshotTreeBuilder.FormatSelectionSummary(SnapshotTreeRoots);
                UpdateRestoreReviewSummary();
            });
            SnapshotSelectionSummary = SnapshotTreeBuilder.FormatSelectionSummary(SnapshotTreeRoots);
            UpdateRestoreReviewSummary();

            SnapshotBrowserStatus = SnapshotTreeRoots.Count > 0
                ? $"Files from {SelectedWorkspaceSnapshot.FormattedTime}"
                : $"No files in this version.";
        }
        catch (Exception ex)
        {
            SnapshotBrowserStatus = $"Error browsing snapshot: {_redactor.Redact(ex.Message)}";
        }
        finally
        {
            IsBrowsingSnapshot = false;
        }
    }

    [RelayCommand]
    public void ClearJobSearch()
    {
        JobSearchQuery = string.Empty;
        FilterNeedsAttentionOnly = false;
    }

    [RelayCommand]
    public void ClearSnapshotSelection()
    {
        SnapshotTreeBuilder.SetCheckedAll(SnapshotTreeRoots, false);
        SnapshotSelectionSummary = SnapshotTreeBuilder.FormatSelectionSummary(SnapshotTreeRoots);
        UpdateRestoreReviewSummary();
    }

    [RelayCommand]
    public void DismissWorkspaceNotice() => WorkspaceNotice = string.Empty;

    [RelayCommand]
    public void DismissExportNotification() => ExportNotification = string.Empty;

    [RelayCommand]
    public void DismissOnboarding()
    {
        OnboardingDismissed = true;
        UpdateOnboardingState();
    }

    private void UpdateOnboardingState()
    {
        if (IsDemoMode || OnboardingDismissed)
        {
            ShowOnboardingChecklist = false;
            return;
        }

        StepStorageDone = Repositories.Count > 0;
        StepPlanDone = JobDetails.Count > 0 || Jobs.Count > 0 || TaskCards.Count > 0;
        StepFirstBackupDone = HasAnySnapshots ||
                              TaskCards.Any(c => c.LastCompleteTimeUtc.HasValue) ||
                              ActivityOperations.Any(o => string.Equals(o.OperationType, "Backup", StringComparison.OrdinalIgnoreCase) &&
                                                          string.Equals(o.State, "Success", StringComparison.OrdinalIgnoreCase));

        ShowOnboardingChecklist = !(StepStorageDone && StepPlanDone && StepFirstBackupDone);
        int completedCount = (StepStorageDone ? 1 : 0) + (StepPlanDone ? 1 : 0) + (StepFirstBackupDone ? 1 : 0);
        OnboardingSummaryText = completedCount switch
        {
            0 => "0 of 3 complete",
            1 => "1 of 3 complete",
            2 => "2 of 3 complete",
            _ => "Setup complete"
        };
    }

    [RelayCommand]
    public async Task RunFirstAvailableBackupAsync()
    {
        var firstCard = TaskCards.FirstOrDefault();
        if (firstCard != null)
        {
            await StartTaskBackupAsync(firstCard);
            return;
        }
        var firstJobId = JobDetails.FirstOrDefault()?.JobId ?? Jobs.FirstOrDefault()?.JobId;
        if (string.IsNullOrWhiteSpace(firstJobId))
        {
            await OpenQuickSetupAsync();
            return;
        }
        await RunJobNowAsync(firstJobId);
    }

    [RelayCommand]
    public void GenerateSafeQuickRestoreFolder()
    {
        QuickRestoreTargetDir = UiFriendlyHelpers.BuildSafeTimestampRestorePath();
    }

    [RelayCommand]
    public void OpenQuickRestoredFolder()
    {
        if (!HasSucceededQuickRestore || string.IsNullOrWhiteSpace(LastQuickRestoreDir)) return;
        OpenDirectoryInExplorer(LastQuickRestoreDir);
    }

    [RelayCommand]
    public void BrowseQuickRestoreFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Select restore folder",
            Multiselect = false
        };
        if (dialog.ShowDialog() == true)
        {
            QuickRestoreTargetDir = UiFriendlyHelpers.BuildSafeTimestampRestorePath(dialog.FolderName);
        }
    }

    [RelayCommand]
    public async Task ExecuteQuickRestoreAsync()
    {
        HasSucceededQuickRestore = false;

        if (SelectedWorkspaceSnapshot == null)
        {
            WorkspaceNotice = "Select a version.";
            return;
        }
        if (string.IsNullOrWhiteSpace(QuickRestoreTargetDir))
        {
            WorkspaceNotice = "Select a destination.";
            return;
        }

        var selectedPaths = SnapshotTreeBuilder.CollectCheckedPaths(SnapshotTreeRoots);
        var targetJob = JobDetails.FirstOrDefault(j =>
            string.Equals(j.JobId, SelectedWorkspaceSnapshot.JobId, StringComparison.OrdinalIgnoreCase))
            ?? JobDetails.FirstOrDefault(j =>
                SelectedWorkspaceSnapshot.PathsSummary.Contains(j.SourcePathsSummary, StringComparison.OrdinalIgnoreCase));

        var resolvedJobId = !string.IsNullOrWhiteSpace(SelectedWorkspaceSnapshot.JobId)
            ? SelectedWorkspaceSnapshot.JobId
            : targetJob?.JobId ?? string.Empty;
        var resolvedRepoId = !string.IsNullOrWhiteSpace(SelectedWorkspaceSnapshot.RepositoryId)
            ? SelectedWorkspaceSnapshot.RepositoryId
            : targetJob?.RepositoryId ?? Repositories.FirstOrDefault()?.RepositoryId ?? string.Empty;

        if (string.IsNullOrWhiteSpace(resolvedJobId) && string.IsNullOrWhiteSpace(resolvedRepoId))
        {
            WorkspaceNotice = "Task or storage unavailable for this version.";
            return;
        }

        IsBusyOperation = true;
        BusyOperationText = $"Restoring {SelectedWorkspaceSnapshot.ShortId} to '{QuickRestoreTargetDir}'...";
        WorkspaceNotice = BusyOperationText;
        try
        {
            var resp = await _ipcClient.SendCommandAsync(IpcCommands.ExecuteRestore, new
            {
                job_id = resolvedJobId,
                repository_id = resolvedRepoId,
                snapshot_id = SelectedWorkspaceSnapshot.SnapshotId,
                target_directory = QuickRestoreTargetDir,
                selected_paths = selectedPaths
            });

            if (resp.Accepted)
            {
                LastQuickRestoreDir = QuickRestoreTargetDir;
                HasSucceededQuickRestore = Directory.Exists(LastQuickRestoreDir);
                WorkspaceNotice = $"Restored to '{QuickRestoreTargetDir}'.";
            }
            else
            {
                HasSucceededQuickRestore = false;
                WorkspaceNotice = $"Restore failed — {resp.ErrorCode}: {_redactor.Redact(resp.Message)}";
            }
            await LoadOperationsAsync();
            await LoadTaskHistoryAsync(append: false);
        }
        finally
        {
            IsBusyOperation = false;
            BusyOperationText = string.Empty;
        }
    }

    [RelayCommand]
    public async Task LoadOperationsAsync()
    {
        try
        {
            var resp = await _ipcClient.SendCommandAsync(IpcCommands.ListOperations, new { limit = 100 });
            ApplyOperationsResponse(resp);
        }
        catch { }
    }

    private void ApplyOperationsResponse(IpcResponseEnvelope resp)
    {
        if (!resp.Accepted || string.IsNullOrEmpty(resp.DetailsJson)) return;
        using var doc = JsonDocument.Parse(resp.DetailsJson);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return;

        var jobNames = JobDetails.ToDictionary(j => j.JobId, j => j.DisplayName);
        ActivityOperations.Clear();

        foreach (var item in doc.RootElement.EnumerateArray())
        {
            var op = JsonSerializer.Deserialize<OperationRecord>(item.GetProperty("Operation").GetRawText());
            if (op == null) continue;
            var phases = item.TryGetProperty("Phases", out var pEl) && pEl.ValueKind == JsonValueKind.Array
                ? JsonSerializer.Deserialize<List<OperationPhaseRecord>>(pEl.GetRawText()) ?? new()
                : new();

            var dur = op.EndedAtUtc.HasValue
                ? AnalyticsAggregator.FormatDuration(Math.Max(0, (op.EndedAtUtc.Value - op.StartedAtUtc).TotalSeconds))
                : "In Progress";

            var phaseText = phases.Count > 0
                ? string.Join(" | ", phases.Select(p => $"{p.PhaseName}: {p.Result}"))
                : "—";

            ActivityOperations.Add(new OperationActivityRowViewModel
            {
                OperationId = op.OperationId,
                JobId = op.JobId,
                JobName = jobNames.TryGetValue(op.JobId, out var jn) ? jn : op.JobId,
                OperationType = op.OperationType.ToString(),
                State = op.State.ToString(),
                StartedLocal = op.StartedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
                DurationText = dur,
                ExitCodeText = op.ExitCode.HasValue ? op.ExitCode.Value.ToString() : "—",
                PhasesSummary = phaseText,
                ErrorSummary = string.IsNullOrWhiteSpace(op.ErrorSummary) ? "—" : _redactor.Redact(op.ErrorSummary)
            });
        }
        HasAnyOperations = ActivityOperations.Count > 0;
    }

    [RelayCommand]
    public async Task ToggleJobPauseAsync(JobDetailRowViewModel? jobRow)
    {
        if (jobRow?.RawJob == null || jobRow.RawRevision == null) return;
        bool targetEnabled = !jobRow.RawJob.Enabled;
        var revId = $"rev_{Guid.NewGuid():N}";
        var newJob = jobRow.RawJob with { Enabled = targetEnabled, CurrentScopeRevisionId = revId };
        var newSchedKind = targetEnabled
            ? (string.Equals(jobRow.RawRevision.Schedule.Kind, "paused", StringComparison.OrdinalIgnoreCase) ? "daily" : jobRow.RawRevision.Schedule.Kind)
            : "paused";
        var newRev = jobRow.RawRevision with
        {
            ScopeRevisionId = revId,
            Schedule = jobRow.RawRevision.Schedule with { Kind = newSchedKind },
            EffectiveFromUtc = UtcNowProvider()
        };

        var resp = await _ipcClient.SendCommandAsync(IpcCommands.SaveJob, new { job = newJob, revision = newRev });
        WorkspaceNotice = resp.Accepted
            ? $"Task '{jobRow.DisplayName}' {(targetEnabled ? "resumed" : "paused")}."
            : $"Failed updating job state: {_redactor.Redact(resp.Message)}";
        await CheckWorkerConnectionAsync();
    }

    [RelayCommand]
    public async Task EditJobAsync(JobDetailRowViewModel? jobRow)
    {
        if (jobRow?.RawJob == null || jobRow.RawRevision == null) return;
        var vm = new JobWizardViewModel(_ipcClient, jobRow.RawJob, jobRow.RawRevision);
        var dialog = new Views.JobWizardDialog(vm);
        if (System.Windows.Application.Current?.MainWindow != null)
        {
            dialog.Owner = System.Windows.Application.Current.MainWindow;
        }
        if (dialog.ShowDialog() == true)
        {
            await CheckWorkerConnectionAsync();
        }
    }

    [RelayCommand]
    public async Task DeleteJobAsync(JobDetailRowViewModel? jobRow)
    {
        if (jobRow == null) return;
        bool confirmed = ConfirmPrompt(
            "Delete Backup Task",
            $"Remove backup task '{jobRow.DisplayName}' from automatic schedules?\n\nYour previously saved snapshots on storage remain safe and untouched.");
        if (!confirmed) return;

        IsBusyOperation = true;
        BusyOperationText = $"Removing backup task '{jobRow.DisplayName}'...";
        try
        {
            var resp = await _ipcClient.SendCommandAsync(IpcCommands.DeleteJob, new { job_id = jobRow.JobId });
            WorkspaceNotice = resp.Accepted
                ? resp.Message
                : $"Could not remove task: {_redactor.Redact(resp.Message)}";
            if (resp.Accepted)
            {
                await CheckWorkerConnectionAsync();
            }
        }
        finally
        {
            IsBusyOperation = false;
            BusyOperationText = string.Empty;
        }
    }

    [RelayCommand]
    public async Task DeleteRepositoryAsync(RepositoryRowViewModel? repo)
    {
        if (repo == null) return;
        bool confirmed = ConfirmPrompt(
            "Remove Storage Location",
            $"Unlink storage location '{repo.Name}' from Restic Desktop?\n\nExisting backup files on your drive or cloud storage will NOT be deleted.");
        if (!confirmed) return;

        IsBusyOperation = true;
        BusyOperationText = $"Removing storage location '{repo.Name}'...";
        try
        {
            var resp = await _ipcClient.SendCommandAsync(IpcCommands.DeleteRepository, new { repository_id = repo.RepositoryId });
            WorkspaceNotice = resp.Accepted
                ? resp.Message
                : $"Could not remove storage location: {_redactor.Redact(resp.Message)}";
            if (resp.Accepted)
            {
                await CheckWorkerConnectionAsync();
            }
        }
        finally
        {
            IsBusyOperation = false;
            BusyOperationText = string.Empty;
        }
    }

    [RelayCommand]
    public async Task CheckRepositoryMetadataAsync(RepositoryRowViewModel? repo)
    {
        if (repo == null) return;
        IsBusyOperation = true;
        BusyOperationText = $"Verifying backup index for '{repo.Name}'...";
        WorkspaceNotice = BusyOperationText;
        try
        {
            var resp = await _ipcClient.SendCommandAsync(IpcCommands.CheckRepository, new { repository_id = repo.RepositoryId, read_data_subset = false });
            WorkspaceNotice = _redactor.Redact(resp.Message);
            await LoadOperationsAsync();
        }
        finally
        {
            IsBusyOperation = false;
            BusyOperationText = string.Empty;
        }
    }

    [RelayCommand]
    public async Task CheckRepositorySubsetAsync(RepositoryRowViewModel? repo)
    {
        if (repo == null) return;
        IsBusyOperation = true;
        BusyOperationText = $"Running 10% data verification on '{repo.Name}'...";
        WorkspaceNotice = BusyOperationText;
        try
        {
            var resp = await _ipcClient.SendCommandAsync(IpcCommands.CheckRepository, new { repository_id = repo.RepositoryId, read_data_subset = true });
            WorkspaceNotice = _redactor.Redact(resp.Message);
            await LoadOperationsAsync();
        }
        finally
        {
            IsBusyOperation = false;
            BusyOperationText = string.Empty;
        }
    }

    [RelayCommand]
    public async Task UnlockRepositoryAsync(RepositoryRowViewModel? repo)
    {
        if (repo == null) return;
        IsBusyOperation = true;
        BusyOperationText = $"Clearing stale locks on '{repo.Name}'...";
        WorkspaceNotice = BusyOperationText;
        try
        {
            var resp = await _ipcClient.SendCommandAsync(IpcCommands.UnlockRepository, new { repository_id = repo.RepositoryId });
            WorkspaceNotice = _redactor.Redact(resp.Message);
        }
        finally
        {
            IsBusyOperation = false;
            BusyOperationText = string.Empty;
        }
    }

    [RelayCommand]
    public async Task SyncRepoSnapshotsAsync(RepositoryRowViewModel? repo)
    {
        if (repo == null) return;
        IsBusyOperation = true;
        BusyOperationText = $"Syncing versions from '{repo.Name}'...";
        WorkspaceNotice = BusyOperationText;
        try
        {
            var resp = await _ipcClient.SendCommandAsync(IpcCommands.SyncSnapshots, new { repository_id = repo.RepositoryId });
            WorkspaceNotice = _redactor.Redact(resp.Message);
            if (resp.Accepted)
            {
                await CheckWorkerConnectionAsync();
            }
        }
        finally
        {
            IsBusyOperation = false;
            BusyOperationText = string.Empty;
        }
    }

    [RelayCommand]
    public Task PreviewRepoCleanupAsync(RepositoryRowViewModel? repo) => PreviewRepoCleanupAsync(repo, null);

    public async Task PreviewRepoCleanupAsync(RepositoryRowViewModel? repo, string? preferredJobId)
    {
        if (repo == null) return;
        var job = !string.IsNullOrWhiteSpace(preferredJobId)
            ? JobDetails.FirstOrDefault(j => string.Equals(j.JobId, preferredJobId, StringComparison.OrdinalIgnoreCase))
            : JobDetails.FirstOrDefault(j => j.RepositoryId == repo.RepositoryId);
        if (job == null)
        {
            WorkspaceNotice = $"No tasks use '{repo.Name}'.";
            return;
        }

        var resp = await _ipcClient.SendCommandAsync(IpcCommands.PreviewCleanup, new { job_id = job.JobId });
        if (resp.Accepted && !string.IsNullOrEmpty(resp.DetailsJson))
        {
            var plan = JsonSerializer.Deserialize<CleanupPlan>(resp.DetailsJson);
            if (plan != null)
            {
                HasPendingCleanupPlan = plan.TargetSnapshotIds.Count > 0;
                CleanupPlanId = HasPendingCleanupPlan ? plan.PlanId : string.Empty;
                CleanupPlanStatus = plan.Status;
                CleanupPlanReason = _redactor.Redact(plan.Reason);
                CleanupTargetCount = plan.TargetSnapshotIds.Count;
                CleanupRequiresForceConfirm = plan.Status == "HELD_FOR_REVIEW";
                WorkspaceNotice = CleanupPlanReason;
            }
        }
        else
        {
            WorkspaceNotice = $"Cleanup preview failed: {_redactor.Redact(resp.Message)}";
        }
    }

    [RelayCommand]
    public async Task CommitCleanupAsync()
    {
        if (!HasPendingCleanupPlan || CleanupTargetCount == 0 || string.IsNullOrWhiteSpace(CleanupPlanId)) return;
        var resp = await _ipcClient.SendCommandAsync(IpcCommands.CommitCleanup, new
        {
            plan_id = CleanupPlanId,
            prune = true,
            force_confirm = CleanupRequiresForceConfirm
        });
        WorkspaceNotice = _redactor.Redact(resp.Message);
        if (resp.Accepted)
        {
            HasPendingCleanupPlan = false;
            await CheckWorkerConnectionAsync();
        }
    }

    [RelayCommand]
    public void DismissCleanupPlan() => HasPendingCleanupPlan = false;

    [RelayCommand]
    public Task LoadAnalyticsAsync() => LoadAnalyticsAsync(CancellationToken.None);

    public async Task LoadAnalyticsAsync(CancellationToken ct)
    {
        await _analyticsLock.WaitAsync(ct);
        try
        {
            var payload = new
            {
                range_days = SelectedRangeOption?.Days ?? 30,
                repository_id = string.IsNullOrEmpty(SelectedRepositoryFilter?.RepositoryId) ? null : SelectedRepositoryFilter.RepositoryId,
                timezone_id = string.IsNullOrWhiteSpace(SelectedTimezone) ? "Asia/Jakarta" : SelectedTimezone,
                measure_whole_pipeline = MeasureWholePipeline
            };

            var analyticsResp = await _ipcClient.SendCommandAsync(IpcCommands.GetAnalytics, payload, ct: ct);
            if (ct.IsCancellationRequested || !analyticsResp.Accepted || string.IsNullOrEmpty(analyticsResp.DetailsJson))
                return;

            var bundle = JsonSerializer.Deserialize<AnalyticsResultBundle>(analyticsResp.DetailsJson);
            if (bundle == null) return;

            LocalCapacity = bundle.FormattedLocalCapacity;

            if (bundle.SizeObservedAtUtc.HasValue)
            {
                var repoPrefix = !string.IsNullOrEmpty(bundle.ObservedRepositoryName)
                    ? $"{bundle.ObservedRepositoryName}: "
                    : string.Empty;
                var deltaSuffix = !string.IsNullOrWhiteSpace(bundle.NetDeltaFormatted) &&
                                  !bundle.NetDeltaFormatted.Contains("unavailable", StringComparison.OrdinalIgnoreCase)
                    ? $", {bundle.NetDeltaFormatted}"
                    : string.Empty;
                var timeSuffix = $", updated {bundle.SizeObservedAtUtc.Value.ToLocalTime():d MMM, HH:mm}";
                RepositoryAnalyticsHeader = $"{repoPrefix}{bundle.FormattedRepositorySize}{deltaSuffix}{timeSuffix}";
            }
            else
            {
                RepositoryAnalyticsHeader = string.Empty;
            }
            RepositorySizeMethodNote = "Based on local cache";

            DailySuccessSummary = $"{bundle.SuccessCount} completed";
            DailyPartialSummary = $"{bundle.PartialCount} partial";
            DailyFailedSummary = $"{bundle.FailedCount} failed";
            DailyMissedSummary = $"{bundle.MissedCount} missed";
            DailyOtherSummary = bundle.UnknownCount > 0
                ? $"{bundle.PendingOrActiveCount} active, {bundle.CancelledOrInterruptedCount} cancelled, {bundle.UnknownCount} unknown"
                : $"{bundle.PendingOrActiveCount} active, {bundle.CancelledOrInterruptedCount} cancelled";
            AnalyticsCoverageSummary = $"{bundle.ExpectedOccurrences} scheduled, {bundle.ResolvedTrustedCount} completed, {bundle.ManualRunsCount} manual";
            AnalyticsDurationSubtitle = bundle.DurationScopeLabel;

            DailyOutcomeBars.Clear();
            HasAnyDailyData = bundle.DailyBuckets.Any(b => b.HasData);
            double maxDayCount = Math.Max(1, bundle.DailyBuckets.Select(b => b.SuccessCount + b.PartialCount + b.FailedCount + b.MissedCount).DefaultIfEmpty(1).Max());
            DailyChartMaxLabel = maxDayCount.ToString("0");
            DailyChartMidLabel = maxDayCount > 1 ? Math.Round(maxDayCount / 2.0).ToString("0") : string.Empty;
            const double maxBarPx = 110.0;

            int dailyN = bundle.DailyBuckets.Count;
            for (int i = 0; i < dailyN; i++)
            {
                var b = bundle.DailyBuckets[i];
                string axisTick = (dailyN <= 14 || i == 0 || i == dailyN - 1 || i % 5 == 0) ? b.DisplayDateLabel : string.Empty;
                int total = b.SuccessCount + b.PartialCount + b.FailedCount + b.MissedCount;
                if (total == 0)
                {
                    DailyOutcomeBars.Add(new DailyBarItem
                    {
                        DateLabel = b.DisplayDateLabel,
                        AxisLabel = axisTick,
                        PlaceholderHeight = b.HasData ? 6 : 3,
                        ToolTipText = b.HasData
                            ? $"{b.DateIso}: No resolved scheduled runs — Pending/Cancelled: {b.PendingOrActiveCount + b.CancelledOrInterruptedCount}"
                            : $"{b.DateIso}: Before schedule effective date"
                    });
                }
                else
                {
                    DailyOutcomeBars.Add(new DailyBarItem
                    {
                        DateLabel = b.DisplayDateLabel,
                        AxisLabel = axisTick,
                        SuccessHeight = Math.Round((b.SuccessCount / maxDayCount) * maxBarPx),
                        PartialHeight = Math.Round((b.PartialCount / maxDayCount) * maxBarPx),
                        FailedHeight = Math.Round((b.FailedCount / maxDayCount) * maxBarPx),
                        MissedHeight = Math.Round((b.MissedCount / maxDayCount) * maxBarPx),
                        ToolTipText = $"{b.DateIso} | Expected: {b.ExpectedOccurrences} | Success: {b.SuccessCount}, Partial: {b.PartialCount}, Failed: {b.FailedCount}, Missed: {b.MissedCount}"
                    });
                }
            }

            SizeObservationBars.Clear();
            long maxObsBytes = Math.Max(1, bundle.SizePoints.Where(p => p.Bytes.HasValue).Select(p => p.Bytes!.Value).DefaultIfEmpty(1).Max());
            bool hasSizeObs = bundle.SizePoints.Any(p => p.HasObservation && p.Bytes.HasValue);
            HasAnySizeData = hasSizeObs;
            SizeChartMaxLabel = hasSizeObs ? AnalyticsAggregator.FormatBytes(maxObsBytes) : "0 B";
            SizeChartMidLabel = hasSizeObs ? AnalyticsAggregator.FormatBytes(maxObsBytes / 2) : string.Empty;

            int sizeN = bundle.SizePoints.Count;
            for (int i = 0; i < sizeN; i++)
            {
                var sp = bundle.SizePoints[i];
                string axisTick = (sizeN <= 14 || i == 0 || i == sizeN - 1 || i % 5 == 0) ? sp.DisplayLabel : string.Empty;
                if (sp.HasObservation && sp.Bytes.HasValue)
                {
                    var h = Math.Max(12.0, Math.Round((sp.Bytes.Value / (double)maxObsBytes) * maxBarPx));
                    SizeObservationBars.Add(new SizeBarItem
                    {
                        DateLabel = sp.DisplayLabel,
                        AxisLabel = axisTick,
                        BarHeight = h,
                        BarColor = "#2563EB",
                        HasObservation = true,
                        ToolTipText = $"{sp.DateIso}: {sp.FormattedSize}, {sp.QuantityType} / {sp.Method}"
                    });
                }
                else
                {
                    SizeObservationBars.Add(new SizeBarItem
                    {
                        DateLabel = sp.DisplayLabel,
                        AxisLabel = axisTick,
                        BarHeight = 4,
                        BarColor = "#E2E8F0",
                        HasObservation = false,
                        ToolTipText = $"{sp.DateIso}: Not observed yet"
                    });
                }
            }

            JobDurationBars.Clear();
            double maxDur = Math.Max(0.1, bundle.JobDurations.Select(d => d.AverageDurationSeconds).DefaultIfEmpty(1).Max());
            HasAnyDurationSamples = bundle.JobDurations.Any(d => d.ValidSamplesCount > 0);
            const double maxWidthPx = 420.0;

            foreach (var d in bundle.JobDurations)
            {
                double w = d.ValidSamplesCount > 0 ? Math.Max(18.0, Math.Round((d.AverageDurationSeconds / maxDur) * maxWidthPx)) : 0;
                JobDurationBars.Add(new JobDurationBarItem
                {
                    JobName = d.JobName,
                    BarWidth = w,
                    BarColor = MeasureWholePipeline ? "#1D4ED8" : "#475569",
                    FormattedDuration = d.FormattedDuration,
                    SamplesSubtitle = d.ValidSamplesCount == 1 ? "1 run" : $"{d.ValidSamplesCount} runs",
                    ToolTipText = $"{d.JobName}: {d.FormattedDuration}, {d.ValidSamplesCount} runs"
                });
            }

            AnalyticsEvidenceRows.Clear();
            foreach (var row in bundle.EvidenceRows)
            {
                AnalyticsEvidenceRows.Add(row);
            }
        }
        catch { }
        finally
        {
            _analyticsLock.Release();
        }
    }

    private void HandleWorkerOfflineOrError(string? errorDetail)
    {
        IsInitialLoading = false;
        HasRefreshError = true;
        RefreshErrorMessage = _redactor.Redact(errorDetail ?? "Background service unreachable.");

        WorkerStatus = "Background Service Offline";
        WorkerStatusBg = "#FDF0F1";
        WorkerStatusFg = "#AE3439";
        ServiceConnectionFooterLabel = "Offline";
        IsServiceConnected = false;
        FooterTimeZoneLabel = AnalyticsAggregator.FormatUtcOffsetLabel(TimeZoneInfo.Local, UtcNowProvider());
        IsDemoMode = true;
        ShowOnboardingChecklist = false;
        EnvironmentLabel = "Offline";

        if (TaskCards.Count > 0)
        {
            // Preserve last cached values and clearly label them stale/unavailable (T01, C10)
            foreach (var card in TaskCards)
            {
                card.IsOfflineSnapshot = true;
                card.OfflineUpdatedText = LastRefreshedText;
                card.RecomputeHeadlineState();
            }
            DemoBannerMessage = $"Offline, last updated {LastRefreshedText.ToLowerInvariant()}";
        }
        else
        {
            DemoBannerMessage = "Start Restic Desktop Worker in Windows Services.";
        }

        UpdateHomeAndTaskSummary();
    }

    [RelayCommand]
    public async Task RunJobNowAsync(string jobId)
    {
        var matchingCard = TaskCards.FirstOrDefault(c => string.Equals(c.JobId, jobId, StringComparison.OrdinalIgnoreCase));
        if (matchingCard != null)
        {
            await StartTaskBackupAsync(matchingCard);
            return;
        }

        var targetRow = Jobs.FirstOrDefault(j => j.JobId == jobId);
        if (targetRow != null)
        {
            targetRow.LastBackupStatus = "Running...";
            targetRow.IsRunning = true;
        }
        IsBusyOperation = true;
        BusyOperationText = $"Backing up '{targetRow?.JobName ?? jobId}'...";

        try
        {
            var response = await _ipcClient.SendCommandAsync(IpcCommands.QueueBackup, new { job_id = jobId });
            if (response.Accepted && !IsDemoMode)
            {
                await CheckWorkerConnectionAsync();
            }
            else if (!response.Accepted)
            {
                WorkspaceNotice = $"Backup failed: {_redactor.Redact(response.Message)}";
            }
        }
        catch (Exception ex)
        {
            WorkspaceNotice = $"Backup error: {_redactor.Redact(ex.Message)}";
        }
        finally
        {
            if (targetRow != null) targetRow.IsRunning = false;
            IsBusyOperation = false;
            BusyOperationText = string.Empty;
        }
    }

    [RelayCommand]
    public async Task CancelRunningJobAsync(string jobId)
    {
        try
        {
            var resp = await _ipcClient.SendCommandAsync(IpcCommands.CancelOperation, new { job_id = jobId });
            ExportNotification = resp.Accepted ? resp.Message : $"Cancellation notice: {_redactor.Redact(resp.Message)}";
            WorkspaceNotice = ExportNotification;
        }
        catch (Exception ex)
        {
            ExportNotification = $"Failed to cancel operation: {_redactor.Redact(ex.Message)}";
        }
    }

    [RelayCommand]
    public async Task ExportWeeklyReportAsync()
    {
        try
        {
            var payload = new
            {
                range_days = SelectedRangeOption?.Days ?? 7,
                timezone_id = string.IsNullOrWhiteSpace(SelectedTimezone) ? "Asia/Jakarta" : SelectedTimezone
            };

            var resp = await _ipcClient.SendCommandAsync(IpcCommands.ExportReport, payload);
            if (resp.Accepted && !string.IsNullOrEmpty(resp.DetailsJson))
            {
                using var doc = JsonDocument.Parse(resp.DetailsJson);
                var sha = doc.RootElement.TryGetProperty("Sha256", out var s) ? s.GetString() ?? "" : "";
                var txtPath = doc.RootElement.TryGetProperty("TxtPath", out var p) ? p.GetString() ?? "" : "";
                var shaShort = sha.Length >= 12 ? sha[..12] : sha;
                ExportNotification = $"Weekly report saved to {Path.GetFileName(txtPath)}";
            }
            else
            {
                ExportNotification = $"Report export rejected — {resp.ErrorCode}: {_redactor.Redact(resp.Message)}";
            }
        }
        catch (Exception ex)
        {
            ExportNotification = $"Failed to export report: {_redactor.Redact(ex.Message)}";
        }
    }

    [RelayCommand]
    public async Task ExportDiagnosticsAsync()
    {
        try
        {
            var resp = await _ipcClient.SendCommandAsync(IpcCommands.ExportDiagnostics);
            ExportNotification = resp.Accepted ? _redactor.Redact(resp.Message) : $"Diagnostics export failed — {resp.ErrorCode}: {_redactor.Redact(resp.Message)}";
            WorkspaceNotice = ExportNotification;
        }
        catch (Exception ex)
        {
            ExportNotification = $"Diagnostics export error: {_redactor.Redact(ex.Message)}";
        }
    }

    [RelayCommand]
    public async Task OpenQuickSetupAsync()
    {
        var dialog = new Views.QuickSetupDialog();
        if (System.Windows.Application.Current?.MainWindow != null)
        {
            dialog.Owner = System.Windows.Application.Current.MainWindow;
        }
        if (dialog.ShowDialog() == true)
        {
            await CheckWorkerConnectionAsync();
        }
    }

    [RelayCommand]
    public async Task OpenRepositoryWizardAsync()
    {
        var dialog = new Views.RepositoryWizardDialog();
        if (System.Windows.Application.Current?.MainWindow != null)
        {
            dialog.Owner = System.Windows.Application.Current.MainWindow;
        }
        if (dialog.ShowDialog() == true)
        {
            await CheckWorkerConnectionAsync();
        }
    }

    [RelayCommand]
    public async Task OpenJobWizardAsync()
    {
        var dialog = new Views.JobWizardDialog();
        if (System.Windows.Application.Current?.MainWindow != null)
        {
            dialog.Owner = System.Windows.Application.Current.MainWindow;
        }
        if (dialog.ShowDialog() == true)
        {
            await CheckWorkerConnectionAsync();
        }
    }

    [RelayCommand]
    public void OpenRestoreJob(object? param)
    {
        string jobId = string.Empty;
        string jobName = string.Empty;
        if (param is TaskCardViewModel card)
        {
            _ = OpenRestoreForTaskAsync(card);
            return;
        }
        if (param is JobRowViewModel row)
        {
            jobId = row.JobId;
            jobName = row.JobName;
        }
        else if (param is JobDetailRowViewModel detail)
        {
            jobId = detail.JobId;
            jobName = detail.DisplayName;
        }

        var dialog = new Views.RestoreJobDialog(jobId, jobName);
        if (System.Windows.Application.Current?.MainWindow != null)
        {
            dialog.Owner = System.Windows.Application.Current.MainWindow;
        }
        dialog.ShowDialog();
    }
}
