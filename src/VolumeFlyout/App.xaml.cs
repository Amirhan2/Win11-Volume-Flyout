using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using VolumeFlyout.Audio;
using VolumeFlyout.Input;
using VolumeFlyout.Media;
using VolumeFlyout.Services;
using VolumeFlyout.Tray;
using VolumeFlyout.Ui;

namespace VolumeFlyout;

public partial class App : Application
{
    private const string MutexName = @"Global\VolumeFlyout.SingleInstance";

    private Mutex? _mutex;
    private VolumeService? _volume;
    private SmtcService? _media;
    private VolumeKeyHook? _hook;
    private FlyoutController? _flyout;
    private TrayIconHost? _tray;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (!AcquireSingleInstance())
        {
            Shutdown();
            return;
        }

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log.Error("AppDomain unhandled", args.ExceptionObject as Exception);

        Log.Info("Starting");

        var startup = new StartupService();
        var settings = new SettingsStore();

        _volume = new VolumeService();
        _media = new SmtcService();
        _hook = new VolumeKeyHook();
        _flyout = new FlyoutController(_volume, _media, settings, _hook);
        _tray = new TrayIconHost(startup, settings);

        _tray.ShowRequested += (_, _) => _flyout?.Show();
        _tray.ExitRequested += (_, _) => Shutdown();

        _tray.AppearanceChanged += (_, acrylic) =>
        {
            settings.Current.Appearance = acrylic ? "acrylic" : "glass";
            settings.Save();
            _flyout?.ApplyAppearance(acrylic);
        };

        _tray.HideOsdChanged += (_, hide) =>
        {
            settings.Current.HideNativeOsd = hide;
            settings.Save();
            _hook?.SetEnabled(hide);
        };

        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        var autoStart = e.Args.Any(a => string.Equals(a, "--autostart", StringComparison.OrdinalIgnoreCase));
        if (!autoStart)
        {
            // запуск вручную — сразу показываем, что приложение живо
            Dispatcher.BeginInvoke(new Action(() => _flyout.Show()), DispatcherPriority.ApplicationIdle);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Log.Info("Exiting");

        SystemEvents.PowerModeChanged -= OnPowerModeChanged;

        _tray?.Dispose();
        _flyout?.Dispose();
        _hook?.Dispose();
        _media?.Dispose();
        _volume?.Dispose();

        if (_mutex is not null)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch
            {
                // ignore
            }

            _mutex.Dispose();
        }

        base.OnExit(e);
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Resume)
        {
            return;
        }

        Log.Info("Resume from sleep — refreshing services");

        Dispatcher.BeginInvoke(() =>
        {
            _volume?.Refresh();
            _ = _media?.RefreshAsync();
            _tray?.RefreshIcon();
        });
    }

    private bool AcquireSingleInstance()
    {
        _mutex = new Mutex(false, MutexName);

        try
        {
            return _mutex.WaitOne(TimeSpan.Zero, false);
        }
        catch (AbandonedMutexException)
        {
            // предыдущий экземпляр упал — забираем владение
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("AcquireSingleInstance", ex);
            return true;
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Dispatcher unhandled", e.Exception);
        e.Handled = true;
    }
}
