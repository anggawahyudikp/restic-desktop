using System.Windows;
using ResticDesktop.UI.ViewModels;

namespace ResticDesktop.UI.Views;

public partial class RecoveryKitDialog : Window
{
    public RecoveryKitDialog()
    {
        InitializeComponent();
        WindowBoundsHelper.Attach(this);
        ThemeManager.ApplyToWindow(this);
    }

    private void OnExportPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is RecoveryKitViewModel vm)
            vm.ExportPassword = TxtExportPassword.Password;
    }

    private void OnExportConfirmChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is RecoveryKitViewModel vm)
            vm.ExportConfirmPassword = TxtExportConfirm.Password;
    }

    private void OnImportPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is RecoveryKitViewModel vm)
            vm.ImportPassword = TxtImportPassword.Password;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is RecoveryKitViewModel vm && vm.DidImportSucceed)
        {
            DialogResult = true;
        }
        Close();
    }
}
