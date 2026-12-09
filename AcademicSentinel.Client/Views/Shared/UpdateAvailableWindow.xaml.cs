using System.Diagnostics;
using System.ComponentModel;
using System.Windows;
using AcademicSentinel.Client.Services;
using AcademicSentinel.Client.Services.Updates;

namespace AcademicSentinel.Client.Views.Shared;

public partial class UpdateAvailableWindow : Window
{
    private readonly AppUpdateManifest _release;
    private readonly InAppUpdateService _installer;
    private CancellationTokenSource _operation;
    private PreparedAppUpdate _prepared;
    private bool _closing;
    private bool _installing;

    public UpdateAvailableWindow(AppUpdateManifest release) : this(release, new InAppUpdateService()) { }

    internal UpdateAvailableWindow(AppUpdateManifest release, InAppUpdateService installer)
    {
        InitializeComponent();
        _release = release;
        _installer = installer;
        VersionText.Text = $"Version {release.Version} is available. You're using {AppUpdateService.DisplayVersion}.";
        ReleaseNotesText.Text = string.IsNullOrWhiteSpace(release.ReleaseNotes) ? "Improvements and fixes for Academic Sentinel." : release.ReleaseNotes;
        if (!_installer.IsSupported)
        {
            InstructionsText.Text = "Run the Academic Sentinel installer once to enable direct updates for this copy. After that, updates download and install inside the app.";
            UpdateButton.Content = "Get installer";
        }
    }

    private void Later_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_installing) e.Cancel = true;
        else
        {
            _closing = true;
            _operation?.Cancel();
        }
        base.OnClosing(e);
    }

    private async void Download_Click(object sender, RoutedEventArgs e)
    {
        if (UpdateNotificationService.IsExamOpen()) return;
        if (!_installer.IsSupported)
        {
            try
            {
                AppUpdateService.ValidateInstallMetadata(_release);
                Process.Start(new ProcessStartInfo(_release.InstallerUrl) { UseShellExecute = true });
                DownloadStatus.Text = "Run the installer once. Future updates can be installed here.";
            }
            catch (Exception) { DownloadStatus.Text = "The installer could not open. Check for updates and try again."; }
            return;
        }
        if (_prepared != null)
        {
            await InstallAsync();
            return;
        }
        _operation = new CancellationTokenSource();
        UpdateButton.IsEnabled = false;
        LaterButton.Content = "Cancel download";
        UpdateProgress.Visibility = Visibility.Visible;
        UpdateProgress.Value = 0;
        try
        {
            var progress = new Progress<AppUpdateProgress>(value =>
            {
                if (_closing) return;
                UpdateProgress.Value = value.Percent;
                DownloadStatus.Text = value.Message;
            });
            var prepared = await _installer.PrepareAsync(_release, progress, _operation.Token);
            if (_closing) return;
            _prepared = prepared;
            UpdateButton.Content = "Restart and install";
            DownloadStatus.Text = "Update verified and ready. Restart to install it, then sign in again.";
        }
        catch (OperationCanceledException) { if (!_closing) DownloadStatus.Text = "Download cancelled. The current app is unchanged."; }
        catch (Exception ex)
        {
            if (!_closing) DownloadStatus.Text = ex is InvalidOperationException or System.Security.Cryptography.CryptographicException
                ? ex.Message : "The update could not be downloaded or verified. The current app is unchanged. Try again.";
        }
        finally
        {
            _operation.Dispose();
            _operation = null;
            UpdateButton.IsEnabled = true;
            LaterButton.Content = "Later";
        }
    }

    private async Task InstallAsync()
    {
        _installing = true;
        UpdateButton.IsEnabled = false;
        LaterButton.IsEnabled = false;
        DownloadStatus.Text = "Preparing to restart and install...";
        var otherWindows = Application.Current.Windows.OfType<Window>().Where(w => w != this && w.IsEnabled).ToArray();
        foreach (var window in otherWindows) window.IsEnabled = false;
        try
        {
            using var installation = await _installer.QueueInstallationAsync(_prepared, CancellationToken.None);
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            DownloadStatus.Text = ex is InvalidOperationException or System.Security.Cryptography.CryptographicException
                ? ex.Message : "The update could not be installed. The current app is unchanged. Try again.";
            _prepared = null;
            UpdateButton.Content = "Update now";
            foreach (var window in otherWindows) window.IsEnabled = true;
            _installing = false;
            UpdateButton.IsEnabled = true;
            LaterButton.IsEnabled = true;
            // The server lock may already have been released before launching
            // the native updater failed. Do not leave a signed-out dashboard open.
            if (!SessionManager.IsLoggedIn && !UpdateNotificationService.IsExamOpen()
                && (Owner is Views.IMC.TeacherDashboard || Owner is Views.SAC.StudentDashboard))
            {
                var previousOwner = Owner;
                var login = new LoginWindow(Constants.AppMode.Role);
                login.Show();
                Owner = login;
                previousOwner.Close();
            }
        }
    }
}
