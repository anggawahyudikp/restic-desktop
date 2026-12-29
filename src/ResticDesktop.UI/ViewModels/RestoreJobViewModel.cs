using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ResticDesktop.Core.Ipc;
using ResticDesktop.Core.Models;
using ResticDesktop.Engine;
using ResticDesktop.Storage;

namespace ResticDesktop.UI.ViewModels;

public partial class SnapshotItemViewModel : ObservableObject
{
    [ObservableProperty] private string _snapshotId = string.Empty;
    [ObservableProperty] private string _repositoryId = string.Empty;
    [ObservableProperty] private string _jobId = string.Empty;
    [ObservableProperty] private string _shortId = string.Empty;
    [ObservableProperty] private string _formattedTime = string.Empty;
    [ObservableProperty] private string _pathsSummary = string.Empty;
    [ObservableProperty] private string _sizeSummary = string.Empty;
    [ObservableProperty] private string _completenessStatus = "unknown";
    [ObservableProperty] private string _completenessLabel = "Unknown";
    [ObservableProperty] private bool _isPartialSnapshot = false;
    public string FriendlyDisplay => $"{FormattedTime}  •  {SizeSummary}";
}

public partial class RestoreJobViewModel : ObservableObject
{
    private readonly IIpcClient _ipcClient;

    [ObservableProperty] private string _jobId = string.Empty;
    [ObservableProperty] private string _jobName = string.Empty;
    [ObservableProperty] private string _targetDirectory = UiFriendlyHelpers.BuildSafeTimestampRestorePath();
    [ObservableProperty] private string _selectedSubPathsText = string.Empty;
    [ObservableProperty] private SnapshotItemViewModel? _selectedSnapshot;

    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private string _statusColor = "#146C3E";
    [ObservableProperty] private string _browserStatusMessage = "Select files or restore all.";
    [ObservableProperty] private string _treeSelectionSummary = "0 items checked — restore all files";
    [ObservableProperty] private bool _hasSnapshotTreeEntries = false;
    [ObservableProperty] private string _lastSucceededRestoreDir = string.Empty;
    [ObservableProperty] private bool _hasSucceededRestore = false;
    [ObservableProperty] private bool _isLoading = false;
    [ObservableProperty] private bool _isBrowsingEntries = false;
    [ObservableProperty] private bool _isExecuting = false;
    [ObservableProperty] private bool _isSuccess = false;

    public ObservableCollection<SnapshotItemViewModel> Snapshots { get; } = new();
    public ObservableCollection<SnapshotTreeNodeViewModel> SnapshotTreeRoots { get; } = new();

    public event Action? RequestClose;

    public RestoreJobViewModel() : this(null, string.Empty, string.Empty) { }

    public RestoreJobViewModel(IIpcClient? ipcClient, string jobId, string jobName)
    {
        _ipcClient = ipcClient ?? new NamedPipeIpcClient("local-installation-01");
        JobId = jobId;
        JobName = string.IsNullOrEmpty(jobName) ? jobId : jobName;

        if (!string.IsNullOrEmpty(jobId))
        {
            _ = LoadSnapshotsAsync();
        }
    }

    [RelayCommand]
    public async Task LoadSnapshotsAsync()
    {
        IsLoading = true;
        StatusMessage = "Loading versions...";
        StatusColor = "#0B5FA5";

        try
        {
            Snapshots.Clear();
            SnapshotTreeRoots.Clear();
            HasSnapshotTreeEntries = false;
            TreeSelectionSummary = SnapshotTreeBuilder.FormatSelectionSummary(SnapshotTreeRoots);
            var response = await _ipcClient.SendCommandAsync(IpcCommands.ListSnapshots, new { job_id = JobId });

            if (response.Accepted && !string.IsNullOrEmpty(response.DetailsJson))
            {
                var snapList = JsonSerializer.Deserialize<List<SnapshotRecord>>(response.DetailsJson);
                if (snapList != null && snapList.Count > 0)
                {
                    foreach (var s in snapList.Where(x => !x.IsRemoved).OrderByDescending(s => s.SnapshotTimeUtc))
                    {
                        var shortId = s.SnapshotId.Length > 8 ? s.SnapshotId[..8] : s.SnapshotId;
                        var sizeStr = s.LogicalBytes > 0
                            ? AnalyticsAggregator.FormatBytes(s.LogicalBytes)
                            : "N/A";
                        var comp = string.IsNullOrWhiteSpace(s.CompletenessStatus) ? "unknown" : s.CompletenessStatus;

                        Snapshots.Add(new SnapshotItemViewModel
                        {
                            SnapshotId = s.SnapshotId,
                            RepositoryId = s.RepositoryId,
                            JobId = s.JobId,
                            ShortId = shortId,
                            FormattedTime = (s.CapturedAtUtc ?? s.SnapshotTimeUtc).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
                            PathsSummary = s.Paths != null && s.Paths.Count > 0 ? string.Join(", ", s.Paths) : "-",
                            SizeSummary = sizeStr,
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

                    SelectedSnapshot = Snapshots.FirstOrDefault();
                    StatusMessage = Snapshots.Count == 1 ? "Found 1 recorded snapshot." : $"Found {Snapshots.Count} recorded snapshots.";
                    StatusColor = "#146C3E";
                }
                else
                {
                    StatusMessage = "No versions available";
                    StatusColor = "#8A5B00";
                }
            }
            else
            {
                StatusMessage = $"Unable to retrieve snapshots: {response.Message}";
                StatusColor = "#B4342F";
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error contacting Worker Service: {ex.Message}";
            StatusColor = "#B4342F";
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    public async Task BrowseSnapshotEntriesAsync()
    {
        if (SelectedSnapshot == null)
        {
            BrowserStatusMessage = "Select a version.";
            return;
        }

        IsBrowsingEntries = true;
        BrowserStatusMessage = $"Loading files...";
        try
        {
            var resp = await _ipcClient.SendCommandAsync(IpcCommands.ListSnapshotEntries, new
            {
                repository_id = string.IsNullOrWhiteSpace(SelectedSnapshot.RepositoryId) ? null : SelectedSnapshot.RepositoryId,
                job_id = JobId,
                snapshot_id = SelectedSnapshot.SnapshotId
            });

            if (!resp.Accepted || string.IsNullOrEmpty(resp.DetailsJson))
            {
                BrowserStatusMessage = $"Unable to list archive entries: {resp.Message}";
                return;
            }

            using var doc = JsonDocument.Parse(resp.DetailsJson);
            var nodes = JsonSerializer.Deserialize<List<ResticSnapshotNode>>(doc.RootElement.GetProperty("Entries").GetRawText()) ?? new();

            SnapshotTreeRoots.Clear();
            foreach (var rootNode in SnapshotTreeBuilder.BuildTree(nodes))
            {
                SnapshotTreeRoots.Add(rootNode);
            }
            HasSnapshotTreeEntries = SnapshotTreeRoots.Count > 0;
            SnapshotTreeBuilder.AttachSelectionChangedCallback(SnapshotTreeRoots, () =>
                TreeSelectionSummary = SnapshotTreeBuilder.FormatSelectionSummary(SnapshotTreeRoots));
            TreeSelectionSummary = SnapshotTreeBuilder.FormatSelectionSummary(SnapshotTreeRoots);

            BrowserStatusMessage = SnapshotTreeRoots.Count > 0
                ? $"Select files or leave all unchecked to restore everything."
                : "No files in this version.";
        }
        catch (Exception ex)
        {
            BrowserStatusMessage = $"Error listing snapshot tree: {ex.Message}";
        }
        finally
        {
            IsBrowsingEntries = false;
        }
    }

    [RelayCommand]
    public void ClearTreeSelection()
    {
        SnapshotTreeBuilder.SetCheckedAll(SnapshotTreeRoots, false);
        TreeSelectionSummary = SnapshotTreeBuilder.FormatSelectionSummary(SnapshotTreeRoots);
    }

    [RelayCommand]
    public void PickSafeSubfolder()
    {
        TargetDirectory = UiFriendlyHelpers.BuildSafeTimestampRestorePath();
    }

    [RelayCommand]
    public void OpenRestoredFolder()
    {
        UiFriendlyHelpers.OpenFolderInExplorer(LastSucceededRestoreDir);
    }

    [RelayCommand]
    public void BrowseTargetFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Select restore folder",
            Multiselect = false
        };
        if (dialog.ShowDialog() == true)
        {
            TargetDirectory = UiFriendlyHelpers.BuildSafeTimestampRestorePath(dialog.FolderName);
        }
    }

    [RelayCommand]
    public async Task ExecuteRestoreAsync()
    {
        StatusMessage = string.Empty;

        if (SelectedSnapshot == null)
        {
            StatusMessage = "Select a version.";
            StatusColor = "#B4342F";
            return;
        }

        if (string.IsNullOrWhiteSpace(TargetDirectory))
        {
            StatusMessage = "Select a destination.";
            StatusColor = "#B4342F";
            return;
        }

        var fullTarget = System.IO.Path.GetFullPath(TargetDirectory);
        if (fullTarget.Equals(System.IO.Path.GetPathRoot(fullTarget), StringComparison.OrdinalIgnoreCase))
        {
            StatusMessage = "Restore target cannot be a drive volume root such as C:\\. Pick a clean empty subfolder.";
            StatusColor = "#B4342F";
            return;
        }

        IsExecuting = true;
        StatusMessage = $"Restoring snapshot {SelectedSnapshot.ShortId} to '{TargetDirectory}'...";
        StatusColor = "#0B5FA5";

        try
        {
            var treeChecked = SnapshotTreeBuilder.CollectCheckedPaths(SnapshotTreeRoots);
            var textFilters = SelectedSubPathsText
                .Split(new[] { ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(p => !string.IsNullOrWhiteSpace(p));

            var selectedPaths = treeChecked
                .Concat(textFilters)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var payload = new
            {
                job_id = string.IsNullOrWhiteSpace(JobId) ? SelectedSnapshot.JobId : JobId,
                repository_id = string.IsNullOrWhiteSpace(SelectedSnapshot.RepositoryId) ? null : SelectedSnapshot.RepositoryId,
                snapshot_id = SelectedSnapshot.SnapshotId,
                target_directory = TargetDirectory,
                selected_paths = selectedPaths
            };

            var response = await _ipcClient.SendCommandAsync(IpcCommands.ExecuteRestore, payload);

            if (response.Accepted)
            {
                IsSuccess = true;
                LastSucceededRestoreDir = TargetDirectory;
                HasSucceededRestore = System.IO.Directory.Exists(LastSucceededRestoreDir);
                StatusMessage = $"Restored {SelectedSnapshot.ShortId} to '{TargetDirectory}'.";
                StatusColor = "#146C3E";
            }
            else
            {
                StatusMessage = $"Restore failed — {response.ErrorCode}: {response.Message}";
                StatusColor = "#B4342F";
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error contacting Worker Service — fail-closed: {ex.Message}";
            StatusColor = "#B4342F";
        }
        finally
        {
            IsExecuting = false;
        }
    }

    [RelayCommand]
    public void CloseDialog() => RequestClose?.Invoke();
}
