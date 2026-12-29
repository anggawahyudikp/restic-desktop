using System.Windows;
using ResticDesktop.UI.ViewModels;

namespace ResticDesktop.UI.Views;

public partial class OlderCopyDialog : Window
{
    public OlderMirrorActionChoice Choice { get; private set; } = OlderMirrorActionChoice.Cancel;

    public OlderCopyDialog(string taskName, string copyDateText, string latestDateText)
    {
        InitializeComponent();
        ThemeManager.ApplyToWindow(this);

        TxtTitle.Text = $"{taskName}: folder copy is behind";
        TxtBody.Text = "A newer complete backup is available. Restore the latest version to a new folder, or open the older folder copy.";
        TxtCopyDate.Text = copyDateText;
        TxtLatestDate.Text = latestDateText;
    }

    private void OnRestoreLatestClick(object sender, RoutedEventArgs e)
    {
        Choice = OlderMirrorActionChoice.RestoreVersion;
        DialogResult = true;
    }

    private void OnOpenOlderClick(object sender, RoutedEventArgs e)
    {
        Choice = OlderMirrorActionChoice.OpenOlderCopy;
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        Choice = OlderMirrorActionChoice.Cancel;
        DialogResult = false;
    }
}
