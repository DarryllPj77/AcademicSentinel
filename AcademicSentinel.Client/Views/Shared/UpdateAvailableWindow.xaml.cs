using System.Diagnostics;
using System.Windows;
using AcademicSentinel.Client.Services.Updates;

namespace AcademicSentinel.Client.Views.Shared;

public partial class UpdateAvailableWindow : Window
{
    private readonly AppUpdateManifest _release;

    public UpdateAvailableWindow(AppUpdateManifest release)
    {
        InitializeComponent();
        _release = release;
        VersionText.Text = $"Version {release.Version} is available. You're using {AppUpdateService.DisplayVersion}.";
        ReleaseNotesText.Text = string.IsNullOrWhiteSpace(release.ReleaseNotes) ? "Improvements and fixes for Academic Sentinel." : release.ReleaseNotes;
    }

    private void Later_Click(object sender, RoutedEventArgs e) => Close();

    private void Download_Click(object sender, RoutedEventArgs e)
    {
        if (UpdateNotificationService.IsExamOpen())
        {
            DownloadStatus.Text = "Finish your session before downloading the update.";
            return;
        }
        try
        {
            // Revalidate at the boundary before handing a URL to the operating system.
            AppUpdateService.ParseManifest(System.Text.Json.JsonSerializer.Serialize(_release));
            Process.Start(new ProcessStartInfo(_release.DownloadUrl) { UseShellExecute = true });
            DownloadStatus.Text = "The download opened in your browser. You can keep using this version until your session ends.";
        }
        catch (Exception)
        {
            DownloadStatus.Text = "The download could not open. Check your internet connection and try again.";
        }
    }
}
