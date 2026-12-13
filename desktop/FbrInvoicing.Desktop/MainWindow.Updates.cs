using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;

namespace FbrInvoicing.Desktop;

public partial class MainWindow
{
    private readonly ReleaseClient _releases = new();
    private readonly CancellationTokenSource _updateCancellation = new();
    private readonly DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromMinutes(30) };
    private AppRelease? _availableUpdate;
    private bool _checkingForUpdate;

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
        if (_availableUpdate is { } available)
            OfferUpdate(available);
        else
            await CheckUpdatesAsync(showResult: true);
    }

    private async Task CheckUpdatesAsync(bool showResult)
    {
        if (_checkingForUpdate)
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
        if (!AdminDialogs.Confirm(this, $"Version {release.Version} available",
            "Download the installer from GitHub. Save your work and close FBR Invoicing before running it.", "Download installer"))
            return;
        try
        {
            using var browser = Process.Start(new ProcessStartInfo(release.DownloadUrl.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Win32Exception)
        {
            MessageBox.Show(this, "Windows could not open the download in your browser.", "Updates",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}
