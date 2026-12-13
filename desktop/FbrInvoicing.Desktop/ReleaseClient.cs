using System.Net.Http;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json.Serialization;

namespace FbrInvoicing.Desktop;

internal sealed class ReleaseClient : IDisposable
{
    internal const string Repository = "shahrozimran/Invoicing-system";
    private readonly HttpClient _http;

    public ReleaseClient(HttpMessageHandler? handler = null)
    {
        _http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(12),
            MaxResponseContentBufferSize = 4 * 1024 * 1024
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("FBR-Invoicing/" + CurrentVersion);
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        _http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
    }

    public static Version CurrentVersion { get; } =
        Assembly.GetExecutingAssembly().GetName().Version is { } version
            ? new Version(version.Major, version.Minor, Math.Max(0, version.Build))
            : new Version(1, 0, 0);

    public async Task<AppRelease?> CheckAsync(Version installed, CancellationToken cancellationToken = default)
    {
        var releases = await _http.GetFromJsonAsync<GitHubRelease[]>(
            $"https://api.github.com/repos/{Repository}/releases?per_page=40", cancellationToken) ?? [];
        AppRelease? latest = null;
        foreach (var release in releases)
        {
            if (release.Draft || release.Prerelease || release.Tag is not { Length: > 1 } tag || tag[0] != 'v'
                || !Version.TryParse(tag[1..], out var version) || version.Build < 0 || version.Revision >= 0
                || tag != $"v{version}" || version <= installed || (latest is not null && version <= latest.Version))
                continue;

            var name = $"FBR-Invoicing-Setup-{version}-win-x64.exe";
            var expected = $"https://github.com/{Repository}/releases/download/{tag}/{name}";
            if (release.Assets?.Any(asset => asset.Name == name && asset.State == "uploaded" && asset.Size > 0
                && asset.DownloadUrl == expected) == true)
                latest = new AppRelease(version, new Uri(expected));
        }
        return latest;
    }

    public void Dispose() => _http.Dispose();

    private sealed record GitHubRelease([property: JsonPropertyName("tag_name")] string? Tag, bool Draft,
        [property: JsonPropertyName("prerelease")] bool Prerelease, GitHubAsset[]? Assets);
    private sealed record GitHubAsset(string Name, string State, long Size,
        [property: JsonPropertyName("browser_download_url")] string? DownloadUrl);
}

internal sealed record AppRelease(Version Version, Uri DownloadUrl);
