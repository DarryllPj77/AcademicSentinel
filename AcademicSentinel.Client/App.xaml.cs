using AcademicSentinel.Client.Constants;
using AcademicSentinel.Client.Views.Shared;
using System.Windows;

namespace AcademicSentinel.Client
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            try
            {
                _ = ApiEndpoints.BaseUrl;
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    "The server configuration could not be loaded. Check server.json beside AcademicSentinel.exe " +
                    "and the ACADEMIC_SENTINEL_SERVER_URL environment variable.\n\n" +
                    (ex.InnerException ?? ex).Message,
                    "Academic Sentinel", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown();
                return;
            }

            ShutdownMode = ShutdownMode.OnExplicitShutdown;

            var consent = new ConsentWindow();
            bool? result = consent.ShowDialog();

            if (result != true)
            {
                Shutdown();
                return;
            }

            ShutdownMode = ShutdownMode.OnLastWindowClose;

            // Add AppMode for separating student and teacher login
            var login = new LoginWindow(AppMode.Role);
            login.Show();
        }
    }
}
