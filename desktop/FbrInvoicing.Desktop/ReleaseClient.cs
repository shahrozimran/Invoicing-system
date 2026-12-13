using System.Net;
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
        GitHubRelease[] releases;
        try
        {
            releases = await _http.GetFromJsonAsync<GitHubRelease[]>(
                $"https://api.github.com/repos/{Repository}/releases?per_page=40", cancellationToken) ?? [];
        }
        catch (HttpRequestException error) when (error.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
        {
            return await CheckLatestLinkAsync(installed, cancellationToken);
        }
        AppRelease? latest = null;
        foreach (var release in releases)
        {
            if (release.Draft || release.Prerelease || ParseVersion(release.Tag) is not { } version
                || version <= installed || (latest is not null && version <= latest.Version))
                continue;

            var name = InstallerName(version);
            var expected = DownloadUrl(version);
            if (release.Assets?.Any(asset => asset.Name == name && asset.State == "uploaded" && asset.Size > 0
                && asset.DownloadUrl == expected.AbsoluteUri) == true)
                latest = new AppRelease(version, expected);
        }
        return latest;
    }

    private async Task<AppRelease?> CheckLatestLinkAsync(Version installed, CancellationToken cancellationToken)
    {
        var latestUrl = new Uri($"https://github.com/{Repository}/releases/latest");
        using var request = new HttpRequestMessage(HttpMethod.Head, latestUrl);
        using var response = await _http.SendAsync(request, cancellationToken);
        var location = response.Headers.Location;
        if (response.StatusCode is not (HttpStatusCode.Found or HttpStatusCode.TemporaryRedirect) || location is null)
            throw new HttpRequestException("GitHub’s latest release link was unavailable.", null, response.StatusCode);
        var target = new Uri(latestUrl, location);
        var prefix = $"https://github.com/{Repository}/releases/tag/";
        if (!target.AbsoluteUri.StartsWith(prefix, StringComparison.Ordinal)
            || ParseVersion(target.AbsoluteUri[prefix.Length..]) is not { } version)
            throw new HttpRequestException("GitHub did not return a published release tag.");
        if (version <= installed)
            return null;

        var download = DownloadUrl(version);
        using var assetRequest = new HttpRequestMessage(HttpMethod.Head, download);
        using var asset = await _http.SendAsync(assetRequest, cancellationToken);
        if (!asset.IsSuccessStatusCode && asset.StatusCode is not (HttpStatusCode.Found or HttpStatusCode.TemporaryRedirect))
            throw new HttpRequestException("The Windows installer for this release was unavailable.", null, asset.StatusCode);
        return new AppRelease(version, download);
    }

    private static Version? ParseVersion(string? tag) =>
        tag is { Length: > 1 } && tag[0] == 'v' && Version.TryParse(tag[1..], out var version)
        && version.Build >= 0 && version.Revision < 0 && tag == $"v{version}" ? version : null;

    private static string InstallerName(Version version) => $"FBR-Invoicing-Setup-{version}-win-x64.exe";

    private static Uri DownloadUrl(Version version) =>
        new($"https://github.com/{Repository}/releases/download/v{version}/{InstallerName(version)}");

    public void Dispose() => _http.Dispose();

    private sealed record GitHubRelease([property: JsonPropertyName("tag_name")] string? Tag, bool Draft,
        [property: JsonPropertyName("prerelease")] bool Prerelease, GitHubAsset[]? Assets);
    private sealed record GitHubAsset(string Name, string State, long Size,
        [property: JsonPropertyName("browser_download_url")] string? DownloadUrl);
}

internal sealed record AppRelease(Version Version, Uri DownloadUrl);
