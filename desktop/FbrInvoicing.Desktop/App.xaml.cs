using System.Windows;

namespace FbrInvoicing.Desktop;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (!e.Args.Contains("--verify-cloud-service", StringComparer.Ordinal))
        {
            new MainWindow().Show();
            return;
        }

        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            using var api = new InvoicingApi();
            await api.VerifyCloudAsync();
            Shutdown(0);
        }
        catch (Exception error) when (FbrInvoicing.Desktop.MainWindow.IsConnectionOrApiError(error)
            || error is System.IO.IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Shutdown(1);
        }
    }
}
