using System.Windows;

namespace FbrInvoicing.Desktop;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (!e.Args.Contains("--verify-local-demo", StringComparer.Ordinal))
        {
            new MainWindow().Show();
            return;
        }

        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            if (!InstalledDemo.IsInstalled)
            {
                Shutdown(2);
                return;
            }
            await InstalledDemo.EnsureReadyAsync();
            using var api = new InvoicingApi();
            var session = await api.SignInAsync("DEV-ALPHA", "InvoiceDemo-26!");
            if (session.Company is null)
            {
                Shutdown(3);
                return;
            }
            await api.GetTodoAsync();
            Shutdown(0);
        }
        catch (Exception error) when (FbrInvoicing.Desktop.MainWindow.IsConnectionOrApiError(error)
            || error is System.IO.IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Shutdown(1);
        }
    }
}
