using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace FbrInvoicing.Desktop;

internal static class WindowsUpdate
{
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\FBRInvoicing.Windows_is1";
    private const long MaxInstallerBytes = 512L * 1024 * 1024;
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(30)
    };

    public static WindowsInstallation? FindInstallation()
    {
        using var key = Registry.CurrentUser.OpenSubKey(UninstallKey);
        if (key?.GetValue("InstallLocation") is not string path || !Path.IsPathFullyQualified(path))
            return null;

        var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        Version.TryParse(key.GetValue("DisplayVersion") as string, out var version);
        return new WindowsInstallation(directory, version);
    }

    public static bool IsRunningFrom(string directory) =>
        string.Equals(directory, Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), StringComparison.OrdinalIgnoreCase);

    public static bool HasAnotherInstance(string directory)
    {
        var exe = Path.Combine(directory, "FbrInvoicing.Desktop.exe");
        var running = Process.GetProcessesByName("FbrInvoicing.Desktop");
        try
        {
            foreach (var process in running)
            {
                if (process.Id == Environment.ProcessId)
                    continue;
                try
                {
                    if (!process.HasExited && string.Equals(process.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                catch (InvalidOperationException) { }
                catch (Win32Exception)
                {
                    // Have the installer keep its own file-in-use checks for processes we cannot inspect.
                }
            }
            return false;
        }
        finally
        {
            foreach (var process in running)
                process.Dispose();
        }
    }

    public static async Task<string> DownloadAsync(AppRelease release, IProgress<int?> progress, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(15));
        var token = deadline.Token;
        var name = $"FBR-Invoicing-Setup-{release.Version}-win-x64.exe";
        var expectedUrl = $"https://github.com/{ReleaseClient.Repository}/releases/download/v{release.Version}/{name}";
        if (!string.Equals(release.DownloadUrl.AbsoluteUri, expectedUrl, StringComparison.Ordinal))
            throw new InvalidDataException("GitHub did not return the expected installer address.");

        var checksum = await ReadChecksumAsync(new Uri(expectedUrl + ".sha256"), name, token);
        var folder = Path.Combine(Path.GetTempPath(), $"FBR-Invoicing-update-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        var installer = Path.Combine(folder, name);
        try
        {
            await DownloadInstallerAsync(release.DownloadUrl, installer, checksum, progress, token);
            // Preserve the Internet zone that a browser download would have assigned.
            await File.WriteAllTextAsync(installer + ":Zone.Identifier", $"[ZoneTransfer]\r\nZoneId=3\r\nHostUrl={expectedUrl}\r\n", token);
            token.ThrowIfCancellationRequested();
            return installer;
        }
        catch
        {
            DeleteDownload(installer);
            throw;
        }
    }

    public static ProcessStartInfo CreateInstallCommand(string installer, WindowsInstallation? installation, int closingProcessId)
    {
        var start = new ProcessStartInfo(installer) { UseShellExecute = true };
        foreach (var argument in new[] { "/SILENT", "/SP-", "/NORESTART", "/NOCLOSEAPPLICATIONS", "/LOG" })
            start.ArgumentList.Add(argument);
        start.ArgumentList.Add($"/FBRWaitForPid={closingProcessId}");
        if (installation is null)
            start.ArgumentList.Add("/FBRBootstrap=1");
        else
        {
            start.ArgumentList.Add("/DIR=" + installation.Directory);
            start.ArgumentList.Add("/FBRUpdate=1");
        }
        return start;
    }

    internal static bool IsSafeRedirect(Uri address) =>
        address.Scheme == Uri.UriSchemeHttps && address.IsDefaultPort && address.UserInfo.Length == 0
        && address.Host is "github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com";

    internal static byte[] ParseChecksum(string line, string name)
    {
        var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || parts[0].Length != 64 || !parts[0].All(Uri.IsHexDigit) || parts[1] != name)
            throw new InvalidDataException("GitHub did not return a checksum for this installer.");
        return Convert.FromHexString(parts[0]);
    }

    private static async Task<byte[]> ReadChecksumAsync(Uri address, string name, CancellationToken token)
    {
        using var response = await OpenReleaseAssetAsync(address, token);
        await using var content = await response.Content.ReadAsStreamAsync(token);
        var buffer = new byte[512];
        var length = await content.ReadAtLeastAsync(buffer, buffer.Length, false, token);
        if (length == buffer.Length)
            throw new InvalidDataException("The installer checksum is too large.");
        return ParseChecksum(System.Text.Encoding.ASCII.GetString(buffer, 0, length), name);
    }

    private static async Task DownloadInstallerAsync(Uri address, string installer, byte[] checksum, IProgress<int?> progress,
        CancellationToken token)
    {
        using var response = await OpenReleaseAssetAsync(address, token);
        var length = response.Content.Headers.ContentLength;
        if (length is 0 or > MaxInstallerBytes)
            throw new InvalidDataException("GitHub returned an invalid installer size.");
        await using var input = await response.Content.ReadAsStreamAsync(token);
        await using var file = new FileStream(installer, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, useAsync: true);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[128 * 1024];
        var percent = -1;
        long total = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, token)) != 0)
        {
            total += read;
            if (total > MaxInstallerBytes)
                throw new InvalidDataException("GitHub returned an invalid installer size.");
            hash.AppendData(buffer, 0, read);
            await file.WriteAsync(buffer.AsMemory(0, read), token);
            var next = length is > 0 ? Math.Min(100, (int)(total * 100 / length.Value)) : -1;
            if (next != percent)
            {
                percent = next;
                progress.Report(percent);
            }
        }
        if (total == 0 || (length is not null && total != length.Value) ||
            !CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), checksum))
            throw new InvalidDataException("The installer failed its checksum check. Please try again.");
    }

    private static async Task<HttpResponseMessage> OpenReleaseAssetAsync(Uri address, CancellationToken token)
    {
        for (var redirects = 0; redirects <= 5 && IsSafeRedirect(address); redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.UserAgent.ParseAdd("FBR-Invoicing/" + ReleaseClient.CurrentVersion);
            var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if (response.IsSuccessStatusCode)
                return response;
            var status = response.StatusCode;
            var location = response.Headers.Location;
            response.Dispose();
            if (location is null || status is not (HttpStatusCode.MovedPermanently or HttpStatusCode.Found
                or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect))
                throw new HttpRequestException("GitHub could not return the release download.", null, status);
            address = new Uri(address, location);
        }
        throw new InvalidDataException("GitHub returned an unexpected download address.");
    }

    public static void DeleteDownload(string installer)
    {
        try
        {
            File.Delete(installer);
            Directory.Delete(Path.GetDirectoryName(installer)!);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

internal sealed record WindowsInstallation(string Directory, Version? Version)
{
    public string Executable => Path.Combine(Directory, "FbrInvoicing.Desktop.exe");
}
