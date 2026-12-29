using System.Windows;
using ResticDesktop.UI.ViewModels;

namespace ResticDesktop.UI.Views;

public partial class QuickSetupDialog : Window
{
    public QuickSetupDialog() : this(null) { }

    public QuickSetupDialog(QuickSetupViewModel? viewModel)
    {
        InitializeComponent();
        WindowBoundsHelper.Attach(this);
        ThemeManager.ApplyToWindow(this);

        if (viewModel != null)
        {
            DataContext = viewModel;
        }

        if (DataContext is QuickSetupViewModel vm)
        {
            vm.RequestClose += () =>
            {
                DialogResult = true;
                Close();
            };
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void OnNasPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is QuickSetupViewModel vm && sender is System.Windows.Controls.PasswordBox pb)
        {
            vm.NetworkPassword = pb.Password;
        }
    }
}
