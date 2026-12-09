using System.Net;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AcademicSentinel.Client.Services.Updates;

public sealed class AppUpdateManifest
{
    public string Version { get; set; } = "";
    public string DownloadUrl { get; set; } = "";
    public string ReleaseUrl { get; set; } = "";
    public string ReleaseNotes { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public string InstallerUrl { get; set; } = "";
    public string UpdatePackageName { get; set; } = "";
    public string UpdatePackageSha256 { get; set; } = "";
}

public enum UpdateCheckStatus { Available, UpToDate, Unavailable }
public sealed record UpdateCheckResult(UpdateCheckStatus Status, AppUpdateManifest Release = null);

public sealed class AppUpdateService : IDisposable
{
    public const string RepositoryUrl = "https://github.com/DarryllPj77/AcademicSentinel";
    public const string PackageName = "AcademicSentinel-Windows-x64.zip";
    public const string ManifestName = "academic-sentinel-update.json";
    public const string InstallerName = "AcademicSentinel-Setup.exe";
    public const string ManifestUrl = RepositoryUrl + "/releases/latest/download/" + ManifestName;
    public static Version CurrentVersion => typeof(AppUpdateService).Assembly.GetName().Version ?? new Version(1, 0, 0, 0);
    public static string DisplayVersion => CurrentVersion.ToString(3);
    private readonly HttpClient _http;
    private readonly bool _ownsClient;

    public AppUpdateService(HttpClient http = null)
    {
        _ownsClient = http == null;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 64 * 1024 };
    }

    public async Task<UpdateCheckResult> CheckAsync(Version currentVersion, CancellationToken cancellationToken = default)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, ManifestUrl);
            request.Headers.UserAgent.ParseAdd("AcademicSentinel/" + DisplayVersion);
            request.Headers.CacheControl = new() { NoCache = true };
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            // There may not be a published desktop release yet.
            if (response.StatusCode == HttpStatusCode.NotFound)
                return new(UpdateCheckStatus.Unavailable);
            response.EnsureSuccessStatusCode();
            await response.Content.LoadIntoBufferAsync(64 * 1024, cancellationToken);
            var release = ParseManifest(await response.Content.ReadAsStringAsync(cancellationToken));
            return new(IsNewer(release.Version, currentVersion) ? UpdateCheckStatus.Available : UpdateCheckStatus.UpToDate, release);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidDataException or IOException)
        {
            // An update outage must never block login, exams, or logout.
            return new(UpdateCheckStatus.Unavailable);
        }
    }

    public static AppUpdateManifest ParseManifest(string json)
    {
        var release = JsonSerializer.Deserialize<AppUpdateManifest>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        if (release == null || !Regex.IsMatch(release.Version ?? "", @"^\d+\.\d+\.\d+$")
            || !Version.TryParse(release.Version, out _)
            || !Regex.IsMatch(release.Sha256 ?? "", @"\A[0-9a-fA-F]{64}\z"))
            throw new InvalidDataException("The app release metadata is invalid.");

        var tag = "client-v" + release.Version;
        // Only the project's own HTTPS release links can be opened by the app.
        if (release.DownloadUrl != RepositoryUrl + "/releases/download/" + tag + "/" + PackageName
            || release.ReleaseUrl != RepositoryUrl + "/releases/tag/" + tag)
            throw new InvalidDataException("The app release links do not belong to this project.");
        release.ReleaseNotes ??= "";
        return release;
    }

    public static bool IsNewer(string publishedVersion, Version currentVersion)
    {
        var published = Version.Parse(publishedVersion);
        return Normalize(published) > Normalize(currentVersion);
    }

    public static void ValidateInstallMetadata(AppUpdateManifest release)
    {
        ParseManifest(JsonSerializer.Serialize(release));
        if (release.InstallerUrl != RepositoryUrl + "/releases/download/client-v" + release.Version + "/" + InstallerName
            || release.UpdatePackageName != "AcademicSentinel-" + release.Version + "-full.nupkg"
            || !Regex.IsMatch(release.UpdatePackageSha256 ?? "", @"\A[0-9a-fA-F]{64}\z"))
            throw new InvalidDataException("This release does not include a valid in-app update package.");
    }

    private static Version Normalize(Version version) => new(version.Major, version.Minor,
        Math.Max(0, version.Build), Math.Max(0, version.Revision));

    public void Dispose() { if (_ownsClient) _http.Dispose(); }
}
