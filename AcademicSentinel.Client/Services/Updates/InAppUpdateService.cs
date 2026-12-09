using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using AcademicSentinel.Client.Views.IMC;
using AcademicSentinel.Client.Views.SAC;
using AcademicSentinel.Client.Views.Shared;
using Velopack;
using Velopack.Locators;

namespace AcademicSentinel.Client.Services.Updates;

public sealed record AppUpdateProgress(int Percent, string Message);

public sealed class PreparedAppUpdate
{
    public AppUpdateManifest Release { get; }
    internal string PackagePath { get; }
    internal Action QueueInstallation { get; }
    internal PreparedAppUpdate(AppUpdateManifest release, string path, Action queue)
        => (Release, PackagePath, QueueInstallation) = (release, path, queue);
}

internal interface IAppUpdateBackend
{
    bool IsInstalled { get; }
    Version InstalledVersion { get; }
    Task<PreparedAppUpdate> DownloadAsync(AppUpdateManifest release, IProgress<AppUpdateProgress> progress, CancellationToken cancellationToken);
}

public sealed class InAppUpdateService
{
    private readonly IAppUpdateBackend _backend;
    private readonly Func<bool> _canInstall;
    private readonly Func<Task> _signOut;
    private readonly Action _ensureExclusive;
    private static int _applying;
    public static bool IsApplying => Volatile.Read(ref _applying) != 0;
    public bool IsSupported => _backend.IsInstalled;

    public InAppUpdateService() : this(new VelopackUpdateBackend(), CanInstallNow,
        SessionManager.LogoutAsync, EnsureOnlyOneInstance) { }

    internal InAppUpdateService(IAppUpdateBackend backend, Func<bool> canInstall, Func<Task> signOut, Action ensureExclusive = null)
        => (_backend, _canInstall, _signOut, _ensureExclusive) = (backend, canInstall, signOut, ensureExclusive ?? (() => { }));

    private static bool CanInstallNow() => Application.Current != null
        && !UpdateNotificationService.IsExamOpen()
        && Application.Current.Windows.OfType<Window>().Where(w => w.IsVisible).All(w =>
            w is LoginWindow || w is TeacherDashboard || w is StudentDashboard || w is UpdateAvailableWindow);

    private void EnsureSafe()
    {
        if (!_canInstall())
            throw new InvalidOperationException("Finish your session and return to the login screen or dashboard before updating.");
    }

    public async Task<PreparedAppUpdate> PrepareAsync(AppUpdateManifest release, IProgress<AppUpdateProgress> progress, CancellationToken cancellationToken)
    {
        EnsureSafe();
        if (!IsSupported)
            throw new InvalidOperationException("Run the Academic Sentinel installer once to enable in-app updates.");
        AppUpdateService.ValidateInstallMetadata(release);
        if (!AppUpdateService.IsNewer(release.Version, _backend.InstalledVersion))
            throw new InvalidOperationException("This update is not newer than the installed app.");
        var prepared = await _backend.DownloadAsync(release, progress, cancellationToken);
        progress?.Report(new(100, "Verifying update..."));
        await VerifyPackageAsync(prepared.PackagePath, release.UpdatePackageSha256, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return prepared;
    }

    public async Task<IDisposable> QueueInstallationAsync(PreparedAppUpdate prepared, CancellationToken cancellationToken)
    {
        if (Interlocked.CompareExchange(ref _applying, 1, 0) != 0)
            throw new InvalidOperationException("An app update is already being installed.");
        bool queued = false;
        try
        {
            EnsureSafe();
            _ensureExclusive();
            AppUpdateService.ValidateInstallMetadata(prepared.Release);
            await VerifyPackageAsync(prepared.PackagePath, prepared.Release.UpdatePackageSha256, cancellationToken);
            EnsureSafe();
            cancellationToken.ThrowIfCancellationRequested();
            await _signOut();
            EnsureSafe();
            cancellationToken.ThrowIfCancellationRequested();
            prepared.QueueInstallation();
            queued = true;
            return new InstallationLease();
        }
        finally
        {
            if (!queued) Interlocked.Exchange(ref _applying, 0);
        }
    }

    private sealed class InstallationLease : IDisposable
    {
        private int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) Interlocked.Exchange(ref _applying, 0);
        }
    }

    internal static async Task VerifyPackageAsync(string path, string expectedSha256, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken));
        if (!string.Equals(hash, expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new CryptographicException("Update verification failed. The current app has not been changed. Check for updates and try again.");
    }

    private static void EnsureOnlyOneInstance()
    {
        var currentPath = Environment.ProcessPath;
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(currentPath)))
        {
            using (process)
            {
                if (process.Id == Environment.ProcessId) continue;
                try
                {
                    if (string.Equals(process.MainModule?.FileName, currentPath, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Close the other Academic Sentinel app instances on this computer before installing the update.");
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    throw new InvalidOperationException("Close other Academic Sentinel instances before updating.");
                }
            }
        }
    }
}

internal sealed class VelopackUpdateBackend : IAppUpdateBackend
{
    private readonly IVelopackLocator _locator;
    private readonly Func<string, UpdateManager> _createManager;
    public VelopackUpdateBackend() : this(VelopackLocator.Current) { }
    internal VelopackUpdateBackend(IVelopackLocator locator, Func<string, UpdateManager> createManager = null)
    {
        _locator = locator;
        _createManager = createManager ?? (feed => new UpdateManager(feed, new UpdateOptions
        {
            ExplicitChannel = "win", AllowVersionDowngrade = false, MaximumDeltasBeforeFallback = -1
        }, locator));
    }
    public bool IsInstalled => _locator?.CurrentlyInstalledVersion != null && File.Exists(_locator.UpdateExePath);
    public Version InstalledVersion => Version.TryParse(_locator?.CurrentlyInstalledVersion?.ToString(), out var version)
        ? version : AppUpdateService.CurrentVersion;

    public async Task<PreparedAppUpdate> DownloadAsync(AppUpdateManifest release, IProgress<AppUpdateProgress> progress, CancellationToken cancellationToken)
    {
        // Pin feed and package to the same release, even if a newer release is published mid-download.
        var feed = AppUpdateService.RepositoryUrl + "/releases/download/client-v" + release.Version;
        var manager = _createManager(feed);
        var update = await manager.CheckForUpdatesAsync().WaitAsync(cancellationToken);
        var asset = update?.TargetFullRelease;
        if (asset == null || asset.PackageId != "AcademicSentinel" || asset.Version.ToString() != release.Version
            || asset.FileName != release.UpdatePackageName || asset.Type != VelopackAssetType.Full
            || !string.Equals(asset.SHA256, release.UpdatePackageSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The update feed does not match the published release. Try checking for updates again.");
        await manager.DownloadUpdatesAsync(update, percent => progress?.Report(new(percent, $"Downloading update... {percent}%")), cancellationToken);
        var packagePath = Path.Combine(_locator.PackagesDir, asset.FileName);
        return new(release, packagePath, () => manager.WaitExitThenApplyUpdates(asset, silent: false, restart: true));
    }
}
