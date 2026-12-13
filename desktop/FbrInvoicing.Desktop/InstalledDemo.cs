using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;

namespace FbrInvoicing.Desktop;

internal static class InstalledDemo
{
    private const string ApiUrl = "http://127.0.0.1:5075";
    private const string Host = "127.0.0.1";
    private const string Port = "55436";
    private const string Database = "fbr_desktop_demo";
    private const string Username = "fbrdemo";
    private static readonly HttpClient Health = new() { Timeout = TimeSpan.FromSeconds(1) };
    private static readonly string InstallRoot = Path.Combine(AppContext.BaseDirectory, "Demo");
    private static readonly string ApiPath = Path.Combine(InstallRoot, $"Api-{ReleaseClient.CurrentVersion}", "FbrInvoicing.Api.exe");
    private static readonly string PostgresBin = Path.Combine(InstallRoot, "PostgreSQL-17.12", "bin");

    public static bool IsInstalled => File.Exists(ApiPath);

    public static async Task EnsureReadyAsync()
    {
        if (!IsInstalled)
            return;
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FbrInvoicing", "Demo");
        Directory.CreateDirectory(root);
        using var gate = await TakeStartupLockAsync(Path.Combine(root, "installed-startup.lock"));

        var pidFile = Path.Combine(root, "installed-api.pid");
        using var managed = ReadInstalledProcess(pidFile);
        if (managed is not null && !managed.HasExited &&
            !string.Equals(managed.MainModule?.FileName, ApiPath, StringComparison.OrdinalIgnoreCase))
        {
            // Only a helper launched by this installation is eligible for replacement.
            managed.Kill();
            await managed.WaitForExitAsync();
        }
        if (await IsHealthyAsync())
            return;
        if (managed is not null && !managed.HasExited)
        {
            await WaitForApiAsync(managed);
            return;
        }

        var data = Path.Combine(root, "postgres-data");
        var passwordFile = Path.Combine(root, "postgres-password.txt");
        var initialized = File.Exists(Path.Combine(data, "PG_VERSION"));
        if (!File.Exists(passwordFile))
        {
            if (initialized)
                throw new InvalidDataException("The local demo database password file is missing.");
            await File.WriteAllTextAsync(passwordFile, Convert.ToHexString(RandomNumberGenerator.GetBytes(24)));
        }
        var password = (await File.ReadAllTextAsync(passwordFile)).Trim();
        if (password.Length != 48 || !password.All(Uri.IsHexDigit))
            throw new InvalidDataException("The local demo database password file is invalid.");
        if (!initialized)
        {
            await RunRequiredAsync("initdb.exe",
                ["-D", data, "-U", Username, "--encoding=UTF8", "--locale=C", "--auth=scram-sha-256", $"--pwfile={passwordFile}"]);
        }
        if ((await RunAsync("pg_ctl.exe", ["status", "-D", data])).Code != 0)
        {
            await RunRequiredAsync("pg_ctl.exe",
                ["start", "-D", data, "-o", $"-p {Port} -h {Host}", "-l", Path.Combine(root, "postgres.log"), "-w", "-t", "35"]);
        }
        var databaseArgs = new[] { "-h", Host, "-p", Port, "-U", Username, "-w" };
        var found = await RunRequiredAsync("psql.exe", [.. databaseArgs, "-d", "postgres", "-X", "-qAt", "-v", "ON_ERROR_STOP=1",
            "-c", $"select 1 from pg_database where datname = '{Database}'"], password);
        if (found.Trim() != "1")
            await RunRequiredAsync("createdb.exe", [.. databaseArgs, Database], password);

        var start = StartInfo(ApiPath, ["--urls", ApiUrl]);
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        start.Environment["DOTNET_ENVIRONMENT"] = "Development";
        start.Environment["ConnectionStrings__Invoicing"] =
            $"Host={Host};Port={Port};Database={Database};Username={Username};Password={password}";
        start.Environment["DevelopmentLogin__Enabled"] = "true";
        start.Environment["DevelopmentLogin__SeedPassword"] = "InvoiceDemo-26!";
        using var api = Process.Start(start) ?? throw new InvalidDataException("Windows could not start the local invoicing server.");
        await File.WriteAllTextAsync(pidFile, api.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        await WaitForApiAsync(api);
    }

    private static async Task<FileStream> TakeStartupLockAsync(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (attempt < 240) { await Task.Delay(250); }
        }
    }

    private static Process? ReadInstalledProcess(string pidFile)
    {
        if (!File.Exists(pidFile) || !int.TryParse(File.ReadAllText(pidFile), out var id))
            return null;
        Process? process = null;
        try
        {
            process = Process.GetProcessById(id);
            var path = process.MainModule?.FileName;
            if (path is not null && path.StartsWith(InstallRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                && Path.GetFileName(path).Equals("FbrInvoicing.Api.exe", StringComparison.OrdinalIgnoreCase))
                return process;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        process?.Dispose();
        return null;
    }

    private static async Task WaitForApiAsync(Process process)
    {
        for (var attempt = 0; attempt < 60 && !process.HasExited; attempt++)
        {
            if (await IsHealthyAsync())
                return;
            await Task.Delay(400);
        }
        throw new InvalidDataException("The local invoicing server did not become ready.");
    }

    private static async Task<bool> IsHealthyAsync()
    {
        try
        {
            using var response = await Health.GetAsync(ApiUrl + "/health/ready");
            return response.IsSuccessStatusCode;
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    private static async Task<string> RunRequiredAsync(string name, string[] args, string? password = null)
    {
        var (code, output) = await RunAsync(name, args, password);
        if (code != 0)
            throw new InvalidDataException($"The local database could not start ({name}). Check the local demo postgres.log.");
        return output;
    }

    private static async Task<(int Code, string Output)> RunAsync(string name, string[] args, string? password = null)
    {
        var start = StartInfo(Path.Combine(PostgresBin, name), args);
        // pg_ctl can leave inherited stream handles open in the detached PostgreSQL server.
        var capture = name == "psql.exe";
        start.RedirectStandardOutput = capture;
        start.RedirectStandardError = capture;
        if (password is not null)
            start.Environment["PGPASSWORD"] = password;
        using var process = Process.Start(start) ?? throw new InvalidDataException($"Windows could not start {name}.");
        var output = capture ? process.StandardOutput.ReadToEndAsync() : Task.FromResult("");
        var errors = capture ? process.StandardError.ReadToEndAsync() : Task.CompletedTask;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
                process.Kill();
            throw new InvalidDataException($"The local database did not respond ({name}).");
        }
        await errors;
        return (process.ExitCode, await output);
    }

    private static ProcessStartInfo StartInfo(string path, string[] args)
    {
        var start = new ProcessStartInfo(path)
        {
            WorkingDirectory = Path.GetDirectoryName(path)!,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var arg in args)
            start.ArgumentList.Add(arg);
        return start;
    }
}
