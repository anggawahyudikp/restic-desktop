using System.Windows;
using ResticDesktop.UI.ViewModels;

namespace ResticDesktop.UI.Views;

public partial class RepositoryWizardDialog : Window
{
    public bool IsSaved { get; private set; } = false;

    public RepositoryWizardDialog()
    {
        InitializeComponent();
        WindowBoundsHelper.Attach(this);
        ThemeManager.ApplyToWindow(this);
        if (DataContext is RepositoryWizardViewModel vm)
        {
            vm.PasswordGenerated += pwd =>
            {
                TxtPassword.Password = pwd;
                TxtPasswordConfirm.Password = pwd;
            };
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is RepositoryWizardViewModel vm)
        {
            vm.RepositoryPassword = TxtPassword.Password;
        }
    }

    private void OnPasswordConfirmChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is RepositoryWizardViewModel vm)
        {
            vm.RepositoryPasswordConfirm = TxtPasswordConfirm.Password;
        }
    }

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is RepositoryWizardViewModel vm)
        {
            var success = await vm.SaveRepositoryToStorageAsync();
            if (success)
            {
                IsSaved = true;
                DialogResult = true;
                Close();
            }
            else
            {
                MessageBox.Show(
                    string.IsNullOrEmpty(vm.ValidationError) ? "Failed to save repository configuration." : vm.ValidationError,
                    "Repository Save Failed",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning
                );
            }
        }
    }
}
