using System.Windows;
using ResticDesktop.UI.ViewModels;

namespace ResticDesktop.UI.Views;

public partial class RestoreJobDialog : Window
{
    public RestoreJobDialog(string jobId = "", string jobName = "")
    {
        InitializeComponent();
        WindowBoundsHelper.Attach(this);
        ThemeManager.ApplyToWindow(this);
        var vm = new RestoreJobViewModel(null, jobId, jobName);
        DataContext = vm;
        vm.RequestClose += () =>
        {
            DialogResult = true;
            Close();
        };
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
