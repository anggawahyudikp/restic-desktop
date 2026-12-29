using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using ResticDesktop.Engine;
using ResticDesktop.Storage;

namespace ResticDesktop.UI.ViewModels;

public partial class SnapshotTreeNodeViewModel : ObservableObject
{
    private bool _isUpdatingChecks;

    public string Name { get; init; } = string.Empty;
    public string TreePath { get; init; } = string.Empty;
    public bool IsDirectory { get; init; }
    public long? SizeBytes { get; init; }
    public string FormattedSize => IsDirectory ? "Folder" : (SizeBytes.HasValue ? AnalyticsAggregator.FormatBytes(SizeBytes.Value) : "-");
    public ObservableCollection<SnapshotTreeNodeViewModel> Children { get; } = new();
    public SnapshotTreeNodeViewModel? Parent { get; set; }

    [ObservableProperty] private bool _isExpanded = true;
    [ObservableProperty] private bool _isChecked = false;
    [ObservableProperty] private bool _isVisibleInFilter = true;

    partial void OnIsCheckedChanged(bool value)
    {
        if (_isUpdatingChecks) return;
        SetCheckedRecursive(value);
        Parent?.UpdateCheckFromChildren();
    }

    private void SetCheckedRecursive(bool isChecked)
    {
        _isUpdatingChecks = true;
        try
        {
            IsChecked = isChecked;
            foreach (var child in Children)
            {
                child.SetCheckedRecursive(isChecked);
            }
        }
        finally
        {
            _isUpdatingChecks = false;
        }
    }

    private void UpdateCheckFromChildren()
    {
        _isUpdatingChecks = true;
        try
        {
            IsChecked = Children.Count > 0 && Children.All(c => c.IsChecked);
        }
        finally
        {
            _isUpdatingChecks = false;
        }
        Parent?.UpdateCheckFromChildren();
    }
}

public static class SnapshotTreeBuilder
{
    public static List<SnapshotTreeNodeViewModel> BuildTree(IEnumerable<ResticSnapshotNode> flatNodes)
    {
        var roots = new List<SnapshotTreeNodeViewModel>();
        var nodeLookup = new Dictionary<string, SnapshotTreeNodeViewModel>(StringComparer.OrdinalIgnoreCase);

        var sortedNodes = flatNodes
            .Where(n => !string.IsNullOrWhiteSpace(n.Path) && n.Path.Trim('/') != string.Empty)
            .OrderBy(n => ("/" + n.Path.Trim('/')).Count(c => c == '/'))
            .ThenBy(n => n.Type != "dir")
            .ThenBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var item in sortedNodes)
        {
            var normalized = "/" + item.Path.Trim('/');
            if (nodeLookup.ContainsKey(normalized)) continue;

            var lastSlash = normalized.LastIndexOf('/');
            var parentPath = lastSlash > 0 ? normalized[..lastSlash] : string.Empty;
            var name = string.IsNullOrWhiteSpace(item.Name)
                ? (lastSlash >= 0 ? normalized[(lastSlash + 1)..] : normalized)
                : item.Name;

            var vm = new SnapshotTreeNodeViewModel
            {
                Name = name,
                TreePath = normalized,
                IsDirectory = string.Equals(item.Type, "dir", StringComparison.OrdinalIgnoreCase),
                SizeBytes = item.SizeBytes,
                IsExpanded = normalized.Count(c => c == '/') <= 2
            };

            if (!string.IsNullOrEmpty(parentPath) && nodeLookup.TryGetValue(parentPath, out var parentVm))
            {
                vm.Parent = parentVm;
                parentVm.Children.Add(vm);
            }
            else
            {
                roots.Add(vm);
            }

            nodeLookup[normalized] = vm;
        }

        return roots;
    }

    public static List<string> CollectCheckedPaths(IEnumerable<SnapshotTreeNodeViewModel> nodes)
    {
        var selected = new List<string>();
        foreach (var node in nodes)
        {
            if (node.IsChecked)
            {
                selected.Add(node.TreePath);
            }
            else if (node.Children.Count > 0)
            {
                selected.AddRange(CollectCheckedPaths(node.Children));
            }
        }
        return selected;
    }

    public static void SetCheckedAll(IEnumerable<SnapshotTreeNodeViewModel> nodes, bool isChecked)
    {
        foreach (var node in nodes)
        {
            node.IsChecked = isChecked;
        }
    }

    public static void AttachSelectionChangedCallback(IEnumerable<SnapshotTreeNodeViewModel> nodes, Action onSelectionChanged)
    {
        foreach (var node in nodes)
        {
            node.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(SnapshotTreeNodeViewModel.IsChecked))
                {
                    onSelectionChanged();
                }
            };
            if (node.Children.Count > 0)
            {
                AttachSelectionChangedCallback(node.Children, onSelectionChanged);
            }
        }
    }

    public static string FormatSelectionSummary(IEnumerable<SnapshotTreeNodeViewModel> nodes)
    {
        int count = CollectCheckedPaths(nodes).Count;
        return count switch
        {
            0 => "0 items checked — restore all files",
            1 => "1 item checked",
            _ => $"{count} items checked"
        };
    }

    public static int ApplyFilter(IEnumerable<SnapshotTreeNodeViewModel> roots, string? query)
    {
        var q = query?.Trim() ?? string.Empty;
        int matchCount = 0;

        bool Visit(SnapshotTreeNodeViewModel node)
        {
            bool selfMatches = string.IsNullOrEmpty(q) ||
                               node.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                               node.TreePath.Contains(q, StringComparison.OrdinalIgnoreCase);
            bool anyChildMatches = false;
            foreach (var child in node.Children)
            {
                if (Visit(child)) anyChildMatches = true;
            }

            bool visible = selfMatches || anyChildMatches;
            node.IsVisibleInFilter = visible;
            if (!string.IsNullOrEmpty(q) && anyChildMatches)
            {
                node.IsExpanded = true;
            }
            if (selfMatches && !string.IsNullOrEmpty(q))
            {
                matchCount++;
            }
            return visible;
        }

        foreach (var root in roots)
        {
            Visit(root);
        }
        return matchCount;
    }
}
