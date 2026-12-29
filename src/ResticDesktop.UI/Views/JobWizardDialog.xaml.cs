using System.Windows;
using ResticDesktop.UI.ViewModels;

namespace ResticDesktop.UI.Views;

public partial class JobWizardDialog : Window
{
    public JobWizardDialog() : this(null) { }

    public JobWizardDialog(JobWizardViewModel? viewModel)
    {
        InitializeComponent();
        WindowBoundsHelper.Attach(this);
        ThemeManager.ApplyToWindow(this);
        if (viewModel != null)
        {
            DataContext = viewModel;
        }

        if (DataContext is JobWizardViewModel vm)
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
        if (DataContext is JobWizardViewModel vm && sender is System.Windows.Controls.PasswordBox pb)
        {
            vm.NetworkPassword = pb.Password;
        }
    }
}
