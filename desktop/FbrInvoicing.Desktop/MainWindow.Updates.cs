using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace FbrInvoicing.Desktop;

public partial class MainWindow
{
    private readonly ReleaseClient _releases = new();
    private readonly CancellationTokenSource _updateCancellation = new();
    private readonly DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromMinutes(30) };
    private AppRelease? _availableUpdate;
    private bool _checkingForUpdate;
    private bool _showUpdateResult;
    private bool _installingUpdate;

    private void SetUpUpdates()
    {
        SignInVersion.Text = $"{(_api.IsHosted ? "Cloud pilot" : "Local demo")} · v{ReleaseClient.CurrentVersion}";
        Loaded += async (_, _) =>
        {
            _updateTimer.Start();
            await CheckUpdatesAsync(showResult: false);
        };
        _updateTimer.Tick += async (_, _) => await CheckUpdatesAsync(showResult: false);
        Closed += (_, _) =>
        {
            _updateTimer.Stop();
            _updateCancellation.Cancel();
            _releases.Dispose();
            _updateCancellation.Dispose();
        };
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (_installingUpdate)
            return;
        if (_checkingForUpdate || _availableUpdate is null)
            await CheckUpdatesAsync(showResult: true);
        else
            InstallUpdate(_availableUpdate);
    }

    private async Task CheckUpdatesAsync(bool showResult)
    {
        if (_installingUpdate)
            return;
        if (showResult)
        {
            _showUpdateResult = true;
            SetUpdateButtons("Checking…", enabled: false);
        }
        if (_checkingForUpdate)
            return;
        _checkingForUpdate = true;
        var cancellationToken = _updateCancellation.Token;
        bool showOutcome;
        try
        {
            _availableUpdate = await _releases.CheckAsync(ReleaseClient.CurrentVersion, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException)
        {
            if (_showUpdateResult && !cancellationToken.IsCancellationRequested)
                MessageBox.Show(this, "Could not check GitHub for updates. Try again when you’re online.", "Updates",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        finally
        {
            _checkingForUpdate = false;
            showOutcome = _showUpdateResult;
            _showUpdateResult = false;
            if (!cancellationToken.IsCancellationRequested)
                SetUpdateButtons(_availableUpdate is { } update ? $"Update available · v{update.Version}" : "Check for updates", enabled: true);
        }
        if (!showOutcome || cancellationToken.IsCancellationRequested)
            return;
        if (_availableUpdate is { } release)
            InstallUpdate(release);
        else if (WindowsUpdate.FindInstallation() is { Version: { } version } installed
            && version >= ReleaseClient.CurrentVersion && !WindowsUpdate.IsRunningFrom(installed.Directory)
            && File.Exists(installed.Executable))
            SwitchToInstallation(installed);
        else
            ShowUpdateMessage($"You’re up to date with version {ReleaseClient.CurrentVersion}.");
    }

    private void SetUpdateButtons(string label, bool enabled)
    {
        SignInUpdateButton.IsEnabled = WorkspaceUpdateButton.IsEnabled = enabled;
        SignInUpdateButton.Content = WorkspaceUpdateButton.Content = label;
        var style = (Style)FindResource(_availableUpdate is null ? "Secondary" : "Accent");
        SignInUpdateButton.Style = WorkspaceUpdateButton.Style = style;
    }

    private bool CanRestartForUpdate()
    {
        if (_installingUpdate)
            return false;
        if (!_dirty && !_busy)
            return true;
        ShowUpdateMessage("Save your draft and finish any work in progress before updating.");
        return false;
    }

    private void InstallUpdate(AppRelease release)
    {
        if (!CanRestartForUpdate())
            return;

        var installation = WindowsUpdate.FindInstallation();
        if (installation is null)
        {
            // Older release installers do not implement the first-time in-app setup command.
            if (release.Version < new Version(1, 0, 8))
            {
                ShowUpdateMessage("First-time in-app setup requires version 1.0.8 or later.");
                return;
            }
            if (!AdminDialogs.Confirm(this, $"Set up v{release.Version}",
                "Set up the Windows installation and reopen it automatically. Your saved local data will be available there.",
                "Continue"))
                return;
        }
        else
        {
            if (WindowsUpdate.HasAnotherInstance(installation.Directory))
            {
                ShowUpdateMessage("Close the other FBR Invoicing windows in the Windows installation, then retry.");
                return;
            }
            if (!WindowsUpdate.IsRunningFrom(installation.Directory) && installation.Version >= release.Version
                && File.Exists(installation.Executable))
            {
                SwitchToInstallation(installation);
                return;
            }
        }

        _installingUpdate = true;
        string? installer = null;
        var handedOff = false;
        try
        {
            installer = DownloadWithProgress(release);
            if (installer is null)
                return;
            if (installation is not null && WindowsUpdate.HasAnotherInstance(installation.Directory))
            {
                ShowUpdateMessage("Close the other FBR Invoicing windows and try again.");
                return;
            }
            using var process = Process.Start(WindowsUpdate.CreateInstallCommand(installer, installation, Environment.ProcessId));
            if (process is null)
                throw new InvalidOperationException("Windows could not start the update.");
            handedOff = true;
            Close();
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            ShowUpdateMessage("Windows could not start the update. Try again when you’re ready.");
        }
        finally
        {
            _installingUpdate = false;
            if (!handedOff && installer is not null)
                WindowsUpdate.DeleteDownload(installer);
        }
    }

    private void SwitchToInstallation(WindowsInstallation installation)
    {
        if (!CanRestartForUpdate() || !AdminDialogs.Confirm(this, "Open installed app",
            $"Version {installation.Version} is already installed. Open it with this PC’s saved data?", "Open app"))
            return;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(installation.Executable)
            {
                WorkingDirectory = installation.Directory,
                UseShellExecute = true
            });
            if (process is not null)
                Close();
        }
        catch (Win32Exception)
        {
            ShowUpdateMessage("Windows could not open the installed app.");
        }
    }

    private string? DownloadWithProgress(AppRelease release)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_updateCancellation.Token);
        var (dialog, panel) = AdminDialogs.CreateDialog(this, $"Updating to v{release.Version}");
        panel.Children.Add(new TextBlock
        {
            Text = "FBR Invoicing will reopen when the update is ready.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16)
        });
        var status = new TextBlock { Text = "Connecting to GitHub…", Margin = new Thickness(0, 0, 0, 10) };
        var bar = new ProgressBar { Minimum = 0, Maximum = 100, IsIndeterminate = true, Height = 8 };
        var cancel = new Button { Content = "Cancel", Style = (Style)FindResource("Secondary"),
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        panel.Children.Add(status);
        panel.Children.Add(bar);
        panel.Children.Add(cancel);
        var working = true;
        string? installer = null;
        string? errorMessage = null;
        var progress = new Progress<int?>(percent =>
        {
            if (!working || percent is not { } value || cancellation.IsCancellationRequested)
                return;
            status.Text = value == 100 ? "Verifying installer…" : $"Downloading… {value}%";
            bar.IsIndeterminate = false;
            bar.Value = value;
        });
        void Cancel()
        {
            cancellation.Cancel();
            cancel.IsEnabled = false;
            status.Text = "Cancelling…";
        }
        cancel.Click += (_, _) => Cancel();
        dialog.Closing += (_, e) =>
        {
            if (working)
            {
                e.Cancel = true;
                Cancel();
            }
        };
        dialog.Loaded += async (_, _) =>
        {
            try
            {
                installer = await WindowsUpdate.DownloadAsync(release, progress, cancellation.Token);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException
                or UnauthorizedAccessException or OperationCanceledException)
            {
                errorMessage = error is InvalidDataException ? error.Message : "The update could not be downloaded. Please try again.";
            }
            finally
            {
                working = false;
                dialog.Close();
            }
        };
        dialog.ShowDialog();
        if (errorMessage is not null)
            ShowUpdateMessage(errorMessage);
        return installer;
    }

    private void ShowUpdateMessage(string message) =>
        MessageBox.Show(this, message, "Updates", MessageBoxButton.OK, MessageBoxImage.Information);
}
