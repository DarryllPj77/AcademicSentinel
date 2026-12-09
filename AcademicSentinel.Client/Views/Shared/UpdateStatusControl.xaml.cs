using System.Windows;
using System.Windows.Controls;
using AcademicSentinel.Client.Services.Updates;

namespace AcademicSentinel.Client.Views.Shared;

public partial class UpdateStatusControl : UserControl
{
    public UpdateStatusControl()
    {
        InitializeComponent();
        VersionLabel.Text = "v" + AppUpdateService.DisplayVersion;
    }

    private async void Check_Click(object sender, RoutedEventArgs e)
    {
        var updates = App.Updates;
        if (updates == null) return;
        CheckButton.IsEnabled = false;
        CheckButton.Content = "Checking...";
        try
        {
            var result = await updates.CheckAsync(true);
            CheckButton.Content = result.Status switch
            {
                UpdateCheckStatus.Available => "Update available",
                UpdateCheckStatus.UpToDate => "You're up to date",
                _ => "Couldn't check. Retry"
            };
        }
        finally { CheckButton.IsEnabled = true; }
    }
}
