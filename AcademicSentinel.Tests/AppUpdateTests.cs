using System.Net;
using System.Net.Http;
using System.IO;
using System.Text.Json;
using AcademicSentinel.Client.Services.Updates;
using Xunit;

namespace AcademicSentinel.Tests;

public sealed class AppUpdateTests
{
    [Theory]
    [InlineData("1.0.0", "1.0.0.0", false)]
    [InlineData("1.0.0", "1.0", false)]
    [InlineData("1.1.0", "1.0.0.0", true)]
    [InlineData("1.10.0", "1.9.0.0", true)]
    [InlineData("1.2.0", "1.10.0.0", false)]
    [InlineData("2.0.0", "1.99.99.0", true)]
    public void Versions_compare_numerically_without_repeated_same_version_prompts(string published, string installed, bool newer)
        => Assert.Equal(newer, AppUpdateService.IsNewer(published, Version.Parse(installed)));

    [Fact]
    public async Task Newer_published_release_returns_its_download_and_notes()
    {
        using var http = new HttpClient(new StubHandler(_ => Response(Manifest())));
        using var service = new AppUpdateService(http);
        var result = await service.CheckAsync(new Version(1, 0, 0, 0));
        Assert.Equal(UpdateCheckStatus.Available, result.Status);
        Assert.Equal("Security and monitoring fixes.", result.Release.ReleaseNotes);
        Assert.EndsWith("/client-v1.1.0/AcademicSentinel-Windows-x64.zip", result.Release.DownloadUrl);
    }

    [Theory]
    [InlineData("1.1.0.0")]
    [InlineData("1.2.0.0")]
    public async Task Same_or_older_release_does_not_offer_a_downgrade(string installed)
    {
        using var http = new HttpClient(new StubHandler(_ => Response(Manifest())));
        using var service = new AppUpdateService(http);
        Assert.Equal(UpdateCheckStatus.UpToDate, (await service.CheckAsync(Version.Parse(installed))).Status);
    }

    [Theory]
    [InlineData(404)]
    [InlineData(429)]
    [InlineData(503)]
    public async Task Missing_release_or_host_outage_is_nonfatal(int status)
    {
        using var http = new HttpClient(new StubHandler(_ => new HttpResponseMessage((HttpStatusCode)status)));
        using var service = new AppUpdateService(http);
        Assert.Equal(UpdateCheckStatus.Unavailable, (await service.CheckAsync(new Version(1, 0))).Status);
    }

    [Fact]
    public async Task Network_failure_does_not_escape_into_the_login_UI()
    {
        using var http = new HttpClient(new StubHandler(_ => throw new HttpRequestException("Offline")));
        using var service = new AppUpdateService(http);
        Assert.Equal(UpdateCheckStatus.Unavailable, (await service.CheckAsync(new Version(1, 0))).Status);
    }

    [Fact]
    public async Task Cancellation_during_shutdown_is_nonfatal()
    {
        using var http = new HttpClient(new StubHandler(_ => throw new OperationCanceledException()));
        using var service = new AppUpdateService(http);
        Assert.Equal(UpdateCheckStatus.Unavailable, (await service.CheckAsync(new Version(1, 0))).Status);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("{}")]
    public async Task Malformed_manifest_is_not_presented_to_users(string body)
    {
        using var http = new HttpClient(new StubHandler(_ => Response(body)));
        using var service = new AppUpdateService(http);
        Assert.Equal(UpdateCheckStatus.Unavailable, (await service.CheckAsync(new Version(1, 0))).Status);
    }

    [Fact]
    public async Task Oversized_response_is_rejected()
    {
        using var http = new HttpClient(new StubHandler(_ => Response(new string('x', 70 * 1024))));
        using var service = new AppUpdateService(http);
        Assert.Equal(UpdateCheckStatus.Unavailable, (await service.CheckAsync(new Version(1, 0))).Status);
    }

    [Theory]
    [InlineData("downloadUrl", "https://attacker.example/update.exe")]
    [InlineData("downloadUrl", "http://github.com/DarryllPj77/AcademicSentinel/releases/download/client-v1.1.0/AcademicSentinel-Windows-x64.zip")]
    [InlineData("downloadUrl", "https://github.com/AnotherOwner/AcademicSentinel/releases/download/client-v1.1.0/AcademicSentinel-Windows-x64.zip")]
    [InlineData("releaseUrl", "file:///C:/Windows/System32/cmd.exe")]
    [InlineData("version", "1.2.0-beta")]
    [InlineData("version", "99.0.0")]
    [InlineData("sha256", "not-a-checksum")]
    public void Unexpected_links_and_invalid_metadata_cannot_launch_external_programs(string field, string value)
    {
        var fields = JsonSerializer.Deserialize<Dictionary<string, string>>(Manifest())!;
        fields[field] = value;
        Assert.Throws<InvalidDataException>(() => AppUpdateService.ParseManifest(JsonSerializer.Serialize(fields)));
    }

    [Fact]
    public async Task Check_uses_public_release_asset_without_forwarding_user_authentication()
    {
        using var http = new HttpClient(new StubHandler(request =>
        {
            Assert.Equal(AppUpdateService.ManifestUrl, request.RequestUri!.AbsoluteUri);
            Assert.Null(request.Headers.Authorization);
            Assert.Contains("AcademicSentinel/", request.Headers.UserAgent.ToString());
            return Response(Manifest());
        }));
        using var service = new AppUpdateService(http);
        Assert.Equal(UpdateCheckStatus.Available, (await service.CheckAsync(new Version(1, 0))).Status);
    }

    private static string Manifest() => JsonSerializer.Serialize(new
    {
        version = "1.1.0",
        downloadUrl = AppUpdateService.RepositoryUrl + "/releases/download/client-v1.1.0/" + AppUpdateService.PackageName,
        releaseUrl = AppUpdateService.RepositoryUrl + "/releases/tag/client-v1.1.0",
        releaseNotes = "Security and monitoring fixes.",
        sha256 = new string('a', 64)
    });

    private static HttpResponseMessage Response(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request));
    }
}
