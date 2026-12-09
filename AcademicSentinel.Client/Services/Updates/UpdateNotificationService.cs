using System.Windows;
using System.Windows.Threading;
using AcademicSentinel.Client.Views.IMC;
using AcademicSentinel.Client.Views.SAC;
using AcademicSentinel.Client.Views.Shared;

namespace AcademicSentinel.Client.Services.Updates;

public sealed class UpdateNotificationService : IDisposable
{
    private readonly AppUpdateService _updates;
    private readonly Func<bool> _examOpen;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly SemaphoreSlim _checkLock = new(1, 1);
    private readonly RoutedEventHandler _windowLoaded;
    private DateTime _nextCheck;
    private AppUpdateManifest _pending;
    private string _notifiedVersion;
    private UpdateAvailableWindow _notification;
    private bool _disposed;

    public UpdateNotificationService(AppUpdateService updates = null, Func<bool> examOpen = null)
    {
        _updates = updates ?? new AppUpdateService();
        _examOpen = examOpen ?? IsExamOpen;
        _timer.Tick += OnTick;
        _windowLoaded = (_, _) => TryShowNotification();
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, _windowLoaded);
        Application.Current.Activated += OnActivated;
    }

    public void Start()
    {
        _timer.Start();
        _ = CheckAsync(false);
    }

    public static bool IsExamOpen() => Application.Current.Windows.OfType<Window>().Any(window =>
        window.IsVisible && (window is SecureAssessmentClientWindow || window is LiveSessionMonitoringWindow));

    private static Window ActiveSafeWindow() => Application.Current.Windows.OfType<Window>().FirstOrDefault(window =>
        window.IsActive && window.IsVisible && window.WindowState != WindowState.Minimized
        && (window is LoginWindow || window is TeacherDashboard || window is StudentDashboard));

    public async Task<UpdateCheckResult> CheckAsync(bool manual)
    {
        if (_disposed || !await _checkLock.WaitAsync(0))
            return new(UpdateCheckStatus.Unavailable);
        try
        {
            var result = await _updates.CheckAsync(AppUpdateService.CurrentVersion, _shutdown.Token);
            if (_disposed) return result;
            _nextCheck = DateTime.UtcNow.AddMinutes(result.Status == UpdateCheckStatus.Unavailable ? 5 : 30);
            if (result.Status == UpdateCheckStatus.Available)
            {
                _pending = result.Release;
                if (manual) _notifiedVersion = null;
                TryShowNotification();
            }
            else if (result.Status == UpdateCheckStatus.UpToDate)
            {
                _pending = null;
            }
            return result;
        }
        finally { _checkLock.Release(); }
    }

    private void OnActivated(object sender, EventArgs e) => TryShowNotification();

    private void OnTick(object sender, EventArgs e)
    {
        TryShowNotification();
        if (DateTime.UtcNow >= _nextCheck) _ = CheckAsync(false);
    }

    public void TryShowNotification()
    {
        if (_disposed) return;
        if (_examOpen())
        {
            // A session can start while a modeless update notice is still open.
            if (_notification != null)
            {
                _notification.Close();
                _notifiedVersion = null;
            }
            return;
        }
        var owner = ActiveSafeWindow();
        if (_pending == null || _notification != null || owner == null
            || _notifiedVersion == _pending.Version) return;
        _notifiedVersion = _pending.Version;
        _notification = new UpdateAvailableWindow(_pending) { Owner = owner };
        _notification.Closed += (_, _) => _notification = null;
        _notification.Show();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        Application.Current.Activated -= OnActivated;
        _shutdown.Cancel();
        _notification?.Close();
        _updates.Dispose();
        // A pending HTTP check can still release its semaphore while exiting.
    }
}
