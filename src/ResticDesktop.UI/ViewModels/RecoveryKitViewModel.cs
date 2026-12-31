using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ResticDesktop.Core.Ipc;

namespace ResticDesktop.UI.ViewModels;

public partial class RecoveryKitViewModel : ObservableObject
{
    private readonly IIpcClient _ipcClient;

    [ObservableProperty] private string _exportPassword = string.Empty;
    [ObservableProperty] private string _exportConfirmPassword = string.Empty;
    [ObservableProperty] private string _importFilePath = string.Empty;
    [ObservableProperty] private string _importPassword = string.Empty;

    [ObservableProperty] private string _statusMessage = "Export or import keys.";
    [ObservableProperty] private string _statusColor = "#475569";
    [ObservableProperty] private bool _isBusy = false;

    public bool DidImportSucceed { get; private set; }

    public RecoveryKitViewModel() : this(null) { }

    public RecoveryKitViewModel(IIpcClient? ipcClient)
    {
        _ipcClient = ipcClient ?? new NamedPipeIpcClient("local-installation-01");
    }

    [RelayCommand]
    public void BrowseImportFile()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Select Recovery Kit File",
            Filter = "Restic Recovery Kit (*.rkit;*.json)|*.rkit;*.json|All Files (*.*)|*.*"
        };
        if (dialog.ShowDialog() == true)
        {
            ImportFilePath = dialog.FileName;
        }
    }

    [RelayCommand]
    public async Task ExportRecoveryKitAsync()
    {
        if (string.IsNullOrWhiteSpace(ExportPassword) || ExportPassword.Length < 4)
        {
            SetError("Use at least 4 characters.");
            return;
        }
        if (ExportPassword != ExportConfirmPassword)
        {
            SetError("Passwords do not match.");
            return;
        }

        var saveDialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Save Encrypted Recovery Kit",
            Filter = "Restic Recovery Kit (*.rkit)|*.rkit|JSON File (*.json)|*.json",
            FileName = $"ResticDesktop_RecoveryKit_{DateTime.Now:yyyy-MM-dd}.rkit"
        };
        if (saveDialog.ShowDialog() != true) return;

        await ExecuteExportToPathAsync(saveDialog.FileName);
    }

    public async Task<bool> ExecuteExportToPathAsync(string targetFilePath)
    {
        if (string.IsNullOrWhiteSpace(ExportPassword) || ExportPassword.Length < 4 || ExportPassword != ExportConfirmPassword)
        {
            SetError("Valid matching export passwords of 4+ characters are required.");
            return false;
        }

        IsBusy = true;
        StatusMessage = "Encrypting kit...";
        StatusColor = "#1D4ED8";

        try
        {
            var resp = await _ipcClient.SendCommandAsync(IpcCommands.ExportRecoveryKit, new { export_password = ExportPassword });
            if (!resp.Accepted || string.IsNullOrWhiteSpace(resp.DetailsJson))
            {
                SetError($"Export failed: {resp.Message}");
                return false;
            }

            using var doc = JsonDocument.Parse(resp.DetailsJson);
            var pkgJson = doc.RootElement.TryGetProperty("PackageJson", out var pkgEl) ? pkgEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(pkgJson))
            {
                SetError("Worker returned an empty recovery kit package.");
                return false;
            }

            await File.WriteAllTextAsync(targetFilePath, pkgJson);
            StatusMessage = $"Kit saved to {Path.GetFileName(targetFilePath)}. Store it securely.";
            StatusColor = "#15803D";
            return true;
        }
        catch (Exception ex)
        {
            SetError($"Background service error: {ex.Message}");
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task<bool> ImportRecoveryKitAsync()
    {
        if (string.IsNullOrWhiteSpace(ImportFilePath) || !File.Exists(ImportFilePath))
        {
            SetError("Select a .rkit file.");
            return false;
        }
        if (string.IsNullOrWhiteSpace(ImportPassword))
        {
            SetError("Enter the kit password.");
            return false;
        }

        IsBusy = true;
        StatusMessage = "Restoring keys...";
        StatusColor = "#1D4ED8";

        try
        {
            var pkgJson = await File.ReadAllTextAsync(ImportFilePath);
            var resp = await _ipcClient.SendCommandAsync(IpcCommands.ImportRecoveryKit, new
            {
                package_json = pkgJson,
                import_password = ImportPassword
            });

            if (resp.Accepted)
            {
                DidImportSucceed = true;
                StatusMessage = resp.Message;
                StatusColor = "#15803D";
                return true;
            }

            SetError(resp.Message);
            return false;
        }
        catch (Exception ex)
        {
            SetError($"Import error: {ex.Message}");
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void SetError(string msg)
    {
        StatusMessage = msg;
        StatusColor = "#B91C1C";
    }
}
