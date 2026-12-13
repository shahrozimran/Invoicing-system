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
    private bool _installingUpdate;

    private void SetUpUpdates()
    {
        SignInVersion.Text = $"Local demo · v{ReleaseClient.CurrentVersion}";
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
        if (_availableUpdate is { } available)
            OfferUpdate(available);
        else
            await CheckUpdatesAsync(showResult: true);
    }

    private async Task CheckUpdatesAsync(bool showResult)
    {
        if (_checkingForUpdate || _installingUpdate)
            return;
        _checkingForUpdate = true;
        if (showResult)
            SetUpdateButtons("Checking…", enabled: false);
        var cancellationToken = _updateCancellation.Token;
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
            if (showResult && !cancellationToken.IsCancellationRequested)
                MessageBox.Show(this, "Could not check GitHub for updates. Try again when you’re online.", "Updates",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        finally
        {
            _checkingForUpdate = false;
            if (!cancellationToken.IsCancellationRequested)
                SetUpdateButtons(_availableUpdate is { } update ? $"Update available · v{update.Version}" : "Check for updates", enabled: true);
        }
        if (!showResult || cancellationToken.IsCancellationRequested)
            return;
        if (_availableUpdate is { } release)
            OfferUpdate(release);
        else
            MessageBox.Show(this, $"You’re up to date with version {ReleaseClient.CurrentVersion}.", "Updates",
                MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void SetUpdateButtons(string label, bool enabled)
    {
        SignInUpdateButton.IsEnabled = WorkspaceUpdateButton.IsEnabled = enabled;
        SignInUpdateButton.Content = WorkspaceUpdateButton.Content = label;
        var style = (Style)FindResource(_availableUpdate is null ? "Secondary" : "Accent");
        SignInUpdateButton.Style = WorkspaceUpdateButton.Style = style;
    }

    private void OfferUpdate(AppRelease release)
    {
        if (_installingUpdate)
            return;
        if (_dirty || _busy)
        {
            ShowUpdateMessage("Save your draft and finish any work in progress before installing the update.");
            return;
        }

        var directory = WindowsUpdate.GetInstalledDirectory();
        if (directory is null)
        {
            OfferInstallerForPortableCopy(release);
            return;
        }
        if (WindowsUpdate.HasAnotherInstance(directory))
        {
            ShowUpdateMessage("Close the other FBR Invoicing windows before installing the update.");
            return;
        }
        if (!AdminDialogs.Confirm(this, $"Update to v{release.Version}",
            "FBR Invoicing will update this installation and reopen. Your saved invoices, tasks, and files will be kept.",
            "Install update"))
            return;

        _installingUpdate = true;
        string? installer = null;
        var handedOff = false;
        try
        {
            installer = DownloadWithProgress(release);
            if (installer is null)
                return;
            if (WindowsUpdate.HasAnotherInstance(directory))
            {
                ShowUpdateMessage("Close the other FBR Invoicing windows and try again.");
                return;
            }
            using var process = Process.Start(WindowsUpdate.CreateInstallCommand(installer, directory, Environment.ProcessId));
            if (process is null)
                throw new InvalidOperationException("Windows could not start the update.");
            handedOff = true;
            Close();
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            ShowUpdateMessage("Windows could not start the update. The installed version is still available.");
        }
        finally
        {
            _installingUpdate = false;
            if (!handedOff && installer is not null)
                WindowsUpdate.DeleteDownload(installer);
        }
    }

    private string? DownloadWithProgress(AppRelease release)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_updateCancellation.Token);
        var (dialog, panel) = AdminDialogs.CreateDialog(this, $"Downloading v{release.Version}");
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

    private void OfferInstallerForPortableCopy(AppRelease release)
    {
        if (!AdminDialogs.Confirm(this, $"Version {release.Version} available",
            "This copy is running from a folder outside the Windows installation. Run the installer once to enable in-app updates.",
            "Download installer"))
            return;
        try
        {
            using var browser = Process.Start(new ProcessStartInfo(release.DownloadUrl.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Win32Exception)
        {
            ShowUpdateMessage("Windows could not open the download in your browser.");
        }
    }

    private void ShowUpdateMessage(string message) =>
        MessageBox.Show(this, message, "Updates", MessageBoxButton.OK, MessageBoxImage.Information);
}
