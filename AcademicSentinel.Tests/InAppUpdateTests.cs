using System.IO;
using System.Security.Cryptography;
using AcademicSentinel.Client.Constants;
using AcademicSentinel.Client.Services.Updates;
using Xunit;

namespace AcademicSentinel.Tests;

public sealed class InAppUpdateTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "AcademicSentinelUpdate-" + Guid.NewGuid().ToString("N"));
    private readonly FakeBackend _backend;
    private bool _safe = true;
    private int _signOuts;
    private readonly List<string> _order = new();

    public InAppUpdateTests()
    {
        Directory.CreateDirectory(_directory);
        var package = Path.Combine(_directory, "update.nupkg");
        File.WriteAllText(package, "verified package bytes");
        _backend = new FakeBackend(package, _order);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private AppUpdateManifest Release(string version = "99.0.0") => new()
    {
        Version = version,
        DownloadUrl = $"{AppUpdateService.RepositoryUrl}/releases/download/client-v{version}/{AppUpdateService.PackageName}",
        ReleaseUrl = $"{AppUpdateService.RepositoryUrl}/releases/tag/client-v{version}",
        Sha256 = new string('a', 64),
        InstallerUrl = $"{AppUpdateService.RepositoryUrl}/releases/download/client-v{version}/{AppUpdateService.InstallerName}",
        UpdatePackageName = $"AcademicSentinel-{version}-full.nupkg",
        UpdatePackageSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(_backend.PackagePath)))
    };

    private InAppUpdateService Service(Action? exclusive = null) => new(_backend, () => _safe, () =>
    {
        Assert.True(InAppUpdateService.IsApplying);
        _signOuts++;
        _order.Add("sign-out");
        return Task.CompletedTask;
    }, exclusive);

    [Fact]
    public async Task Download_verifies_package_without_signing_out_or_installing()
    {
        var result = await Service().PrepareAsync(Release(), null!, CancellationToken.None);
        Assert.Equal("99.0.0", result.Release.Version);
        Assert.Equal(0, _signOuts);
        Assert.Equal(0, _backend.Queued);
    }

    [Fact]
    public async Task Corrupt_download_is_rejected_without_signing_out()
    {
        var release = Release();
        File.WriteAllText(_backend.PackagePath, "corrupt payload");
        await Assert.ThrowsAsync<CryptographicException>(() => Service().PrepareAsync(release, null!, CancellationToken.None));
        Assert.Equal(0, _signOuts);
        Assert.Equal(0, _backend.Queued);
    }

    [Fact]
    public async Task Tampering_after_download_is_rechecked_before_installation()
    {
        var service = Service();
        var prepared = await service.PrepareAsync(Release(), null!, CancellationToken.None);
        File.AppendAllText(_backend.PackagePath, "changed after verification");
        await Assert.ThrowsAsync<CryptographicException>(() => service.QueueInstallationAsync(prepared, CancellationToken.None));
        Assert.Equal(0, _signOuts);
        Assert.Equal(0, _backend.Queued);
        Assert.False(InAppUpdateService.IsApplying);
    }

    [Fact]
    public async Task Exam_open_blocks_download_without_touching_authentication()
    {
        _safe = false;
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service().PrepareAsync(Release(), null!, CancellationToken.None));
        Assert.Equal(0, _backend.Downloads);
        Assert.Equal(0, _signOuts);
    }

    [Fact]
    public async Task Session_started_during_download_blocks_installation()
    {
        _backend.OnDownload = () => _safe = false;
        var service = Service();
        var prepared = await service.PrepareAsync(Release(), null!, CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.QueueInstallationAsync(prepared, CancellationToken.None));
        Assert.Equal(0, _signOuts);
        Assert.Equal(0, _backend.Queued);
        Assert.False(InAppUpdateService.IsApplying);
    }

    [Fact]
    public async Task Cancelled_download_does_not_queue_an_install()
    {
        using var cancellation = new CancellationTokenSource();
        _backend.OnDownload = cancellation.Cancel;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service().PrepareAsync(Release(), null!, cancellation.Token));
        Assert.Equal(0, _signOuts);
        Assert.Equal(0, _backend.Queued);
    }

    [Fact]
    public async Task Cancelled_restart_does_not_sign_out_or_queue_an_install()
    {
        var service = Service();
        var prepared = await service.PrepareAsync(Release(), null!, CancellationToken.None);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.QueueInstallationAsync(prepared, new CancellationToken(true)));
        Assert.Equal(0, _signOuts);
        Assert.Equal(0, _backend.Queued);
        Assert.False(InAppUpdateService.IsApplying);
    }

    [Fact]
    public async Task Restart_releases_server_login_before_starting_the_updater()
    {
        var service = Service();
        var prepared = await service.PrepareAsync(Release(), null!, CancellationToken.None);
        using (await service.QueueInstallationAsync(prepared, CancellationToken.None))
        {
            Assert.Equal(new[] { "download", "sign-out", "queue-install" }, _order);
            Assert.True(InAppUpdateService.IsApplying);
        }
        Assert.False(InAppUpdateService.IsApplying);
    }

    [Fact]
    public async Task Concurrent_installation_is_rejected()
    {
        var service = Service();
        var prepared = await service.PrepareAsync(Release(), null!, CancellationToken.None);
        using (await service.QueueInstallationAsync(prepared, CancellationToken.None))
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.QueueInstallationAsync(prepared, CancellationToken.None));
            Assert.Equal(1, _signOuts);
            Assert.Equal(1, _backend.Queued);
        }
    }

    [Fact]
    public async Task Other_running_copy_blocks_installation_before_sign_out()
    {
        var service = Service(() => throw new InvalidOperationException("Another instance is running"));
        var prepared = await service.PrepareAsync(Release(), null!, CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.QueueInstallationAsync(prepared, CancellationToken.None));
        Assert.Equal(0, _signOuts);
        Assert.Equal(0, _backend.Queued);
        Assert.False(InAppUpdateService.IsApplying);
    }

    [Fact]
    public async Task Failure_to_start_updater_releases_the_installation_gate()
    {
        _backend.OnQueue = () => throw new IOException("Updater could not start");
        var service = Service();
        var prepared = await service.PrepareAsync(Release(), null!, CancellationToken.None);
        await Assert.ThrowsAsync<IOException>(() => service.QueueInstallationAsync(prepared, CancellationToken.None));
        Assert.False(InAppUpdateService.IsApplying);
    }

    [Fact]
    public async Task Unmanaged_development_copy_requires_bootstrap_installer()
    {
        _backend.IsInstalled = false;
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service().PrepareAsync(Release(), null!, CancellationToken.None));
        Assert.Equal(0, _backend.Downloads);
    }

    [Fact]
    public async Task Downgrade_is_rejected_before_download()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service().PrepareAsync(Release("1.0.0"), null!, CancellationToken.None));
        Assert.Equal(0, _backend.Downloads);
    }

    [Theory]
    [InlineData("installer")]
    [InlineData("filename")]
    [InlineData("checksum")]
    public async Task Invalid_install_metadata_cannot_reach_the_updater(string field)
    {
        var release = Release();
        if (field == "installer") release.InstallerUrl = "https://other.example/install.exe";
        if (field == "filename") release.UpdatePackageName = "../outside.nupkg";
        if (field == "checksum") release.UpdatePackageSha256 = "invalid";
        await Assert.ThrowsAsync<InvalidDataException>(() => Service().PrepareAsync(release, null!, CancellationToken.None));
        Assert.Equal(0, _backend.Downloads);
    }

    [Fact]
    public void Custom_server_configuration_survives_replacement_of_versioned_files()
    {
        var current = Path.Combine(_directory, "current");
        Directory.CreateDirectory(current);
        var bundled = Path.Combine(current, "server.json");
        File.WriteAllText(bundled, "{\"ServerUrl\":\"https://custom.example.com\"}");
        Assert.Equal("https://custom.example.com", ServerConfiguration.LoadBaseUrl(null!, current, _directory));
        File.WriteAllText(bundled, "{\"ServerUrl\":\"https://new-default.example.com\"}");
        Assert.Equal("https://custom.example.com", ServerConfiguration.LoadBaseUrl(null!, current, _directory));
    }

    [Fact]
    public void Environment_override_does_not_overwrite_saved_server_selection()
    {
        File.WriteAllText(Path.Combine(_directory, "server.json"), "{\"ServerUrl\":\"https://saved.example.com\"}");
        Assert.Equal("https://override.example.com", ServerConfiguration.LoadBaseUrl("https://override.example.com", _directory, _directory));
        Assert.Equal("https://saved.example.com", ServerConfiguration.LoadBaseUrl(null!, _directory, _directory));
    }

    private sealed class FakeBackend(string path, List<string> order) : IAppUpdateBackend
    {
        public string PackagePath { get; } = path;
        public bool IsInstalled { get; set; } = true;
        public Version InstalledVersion => AppUpdateService.CurrentVersion;
        public int Downloads { get; private set; }
        public int Queued { get; private set; }
        public Action? OnDownload { get; set; }
        public Action? OnQueue { get; set; }
        public Task<PreparedAppUpdate> DownloadAsync(AppUpdateManifest release, IProgress<AppUpdateProgress> progress, CancellationToken cancellationToken)
        {
            Downloads++;
            order.Add("download");
            OnDownload?.Invoke();
            return Task.FromResult(new PreparedAppUpdate(release, PackagePath, () =>
            {
                OnQueue?.Invoke();
                Queued++;
                order.Add("queue-install");
            }));
        }
    }
}
