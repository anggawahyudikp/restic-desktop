using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ResticDesktop.UI.ViewModels;

namespace ResticDesktop.UI;

public partial class MainWindow : Window
{
    private Views.TrayIconHelper? _trayIcon;

    public MainWindow()
    {
        InitializeComponent();
        Views.WindowBoundsHelper.Attach(this);
        ThemeManager.ApplyToWindow(this);

        ContentRendered += (_, _) =>
        {
            try
            {
                if (!AppDomain.CurrentDomain.FriendlyName.Contains("testhost", StringComparison.OrdinalIgnoreCase))
                {
                    _trayIcon ??= new Views.TrayIconHelper(this);
                }
            }
            catch { }
        };

        Closed += (_, _) =>
        {
            if (DataContext is MainViewModel vm)
            {
                vm.StopAutoRefresh();
            }
            _trayIcon?.Dispose();
            _trayIcon = null;
        };

        PreviewKeyDown += OnWindowPreviewKeyDown;
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            if (DataContext is MainViewModel vm && vm.SelectedTabIndex == 1)
            {
                vm.OpenSearchFilterBarCommand.Execute(null);
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    TaskSearchBox?.Focus();
                    TaskSearchBox?.SelectAll();
                }));
                e.Handled = true;
            }
        }
        else if (e.Key == Key.Escape && DataContext is MainViewModel escVm && escVm.SelectedTabIndex == 1)
        {
            if (!string.IsNullOrEmpty(escVm.JobSearchQuery) || escVm.FilterNeedsAttentionOnly || escVm.IsFilterBarPinned)
            {
                escVm.JobSearchQuery = string.Empty;
                escVm.FilterNeedsAttentionOnly = false;
                escVm.IsFilterBarPinned = false;
                e.Handled = true;
            }
        }
    }

    private void OnTaskRowRightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBoxItem item)
        {
            item.IsSelected = true;
            item.Focus();
        }
    }

    private void OnTaskSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ListBox list && list.SelectedItem is TaskCardViewModel task)
            list.ScrollIntoView(task);
    }

    private void OnMoreMenuButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.ContextMenu != null)
        {
            if (DataContext is MainViewModel vm && btn.DataContext is TaskCardViewModel task)
                vm.SelectedTask = task;
            btn.ContextMenu.PlacementTarget = btn;
            btn.ContextMenu.DataContext = btn.DataContext;
            btn.ContextMenu.Tag = DataContext;
            btn.ContextMenu.IsOpen = true;
        }
    }

    private void OnTaskCardContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.ContextMenu != null)
        {
            fe.ContextMenu.PlacementTarget = fe;
            fe.ContextMenu.DataContext = fe.DataContext;
            fe.ContextMenu.Tag = DataContext;
        }
    }

    private void OnTaskHeaderDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && sender is FrameworkElement fe && fe.DataContext is TaskCardViewModel card)
        {
            // Double-click may expand/collapse the task disclosure; never starts a backup, cancel, delete or cleanup.
            card.IsExpanded = !card.IsExpanded;
            e.Handled = true;
        }
    }

    private void OnSnapshotRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is MainViewModel vm && vm.SelectedWorkspaceSnapshot != null && !vm.IsBrowsingSnapshot)
        {
            vm.BrowseSelectedSnapshotCommand.Execute(null);
            e.Handled = true;
        }
    }
}
