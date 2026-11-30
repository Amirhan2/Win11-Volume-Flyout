using System.Windows.Threading;
using VolumeFlyout.Audio;
using VolumeFlyout.Input;
using VolumeFlyout.Interop;
using VolumeFlyout.Media;
using VolumeFlyout.Services;

namespace VolumeFlyout.Ui;

/// <summary>
/// Единственный владелец окна: показывает его по событиям громкости,
/// держит 2.5 с после последней активности и не прячет, пока курсор внутри.
/// </summary>
public sealed class FlyoutController : IDisposable
{
    private const int HideDelayMs = 2500;
    private const int KeyVolumeStep = 2;

    private readonly FlyoutViewModel _vm;
    private readonly VolumeService _volume;
    private readonly SmtcService _media;
    private readonly VolumeKeyHook _hook;
    private readonly DispatcherTimer _watchdog;
    private readonly DispatcherTimer _mediaTick;
    private FlyoutWindow _window;
    private bool _acrylic;
    private long _hideAt;
    private bool _isOpen;
    private bool _disposed;

    public FlyoutController(VolumeService volume, SmtcService media, SettingsStore settings, VolumeKeyHook hook)
    {
        _volume = volume;
        _media = media;
        _hook = hook;
        _vm = new FlyoutViewModel();
        _acrylic = settings.Current.IsAcrylic;
        _window = new FlyoutWindow(_acrylic) { DataContext = _vm };

        _vm.UserChangedPercent += OnUserChangedPercent;
        _vm.UserToggledMute += OnUserToggledMute;
        _vm.UserTogglePlayPause += OnUserTogglePlayPause;
        _vm.UserSkipNext += OnUserSkipNext;
        _vm.UserSkipPrevious += OnUserSkipPrevious;
        _vm.UserSeek += OnUserSeek;

        _volume.Changed += OnVolumeChanged;
        _media.SnapshotChanged += OnMediaChanged;

        _hook.Intercept = ShouldInterceptKey;
        _hook.KeyPressed += OnKeyPressed;
        _hook.SetEnabled(settings.Current.HideNativeOsd);

        _watchdog = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(100)
        };
        _watchdog.Tick += OnWatchdogTick;

        _mediaTick = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _mediaTick.Tick += OnMediaTick;

        _vm.ApplyFromService(_volume.Percent, _volume.IsMuted);
        _vm.ApplyMedia(_media.Current, false);
        _window.Prewarm();

        _ = _media.InitializeAsync();
    }

    /// <summary>Смена оформления живьём: AllowsTransparency нельзя менять у живого окна — пересоздаём.</summary>
    public void ApplyAppearance(bool acrylic)
    {
        acrylic &= WindowInterop.IsBackdropSupported;

        if (_disposed || acrylic == _acrylic)
        {
            return;
        }

        _acrylic = acrylic;

        var old = _window;
        _window = new FlyoutWindow(_acrylic) { DataContext = _vm };
        _window.Prewarm();

        if (_isOpen)
        {
            _window.ShowFlyout();
        }

        old.Close();
        Log.Info($"Appearance = {(acrylic ? "acrylic" : "glass")}");
    }

    /// <summary>Показать карточку (или продлить её жизнь, если она уже открыта).</summary>
    public void Show()
    {
        if (_disposed)
        {
            return;
        }

        var wasOpen = _isOpen;
        _hideAt = Environment.TickCount64 + HideDelayMs;
        _isOpen = true;

        if (!wasOpen)
        {
            // Показываем медиа-блок и на паузе: удобно вернуть музыку после паузы,
            // а не искать плеер. Полоска остаётся компактной только когда сессии нет.
            var snapshot = _media.Current;
            _vm.ApplyMedia(snapshot, snapshot is not null);
        }

        _window.ShowFlyout();

        if (!_watchdog.IsEnabled)
        {
            _watchdog.Start();
        }

        UpdateMediaTicker();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        _vm.UserChangedPercent -= OnUserChangedPercent;
        _vm.UserToggledMute -= OnUserToggledMute;
        _vm.UserTogglePlayPause -= OnUserTogglePlayPause;
        _vm.UserSkipNext -= OnUserSkipNext;
        _vm.UserSkipPrevious -= OnUserSkipPrevious;
        _vm.UserSeek -= OnUserSeek;

        _volume.Changed -= OnVolumeChanged;
        _media.SnapshotChanged -= OnMediaChanged;

        _hook.Intercept = null;
        _hook.KeyPressed -= OnKeyPressed;

        _watchdog.Stop();
        _watchdog.Tick -= OnWatchdogTick;
        _mediaTick.Stop();
        _mediaTick.Tick -= OnMediaTick;

        _window.Close();
    }

    private void OnUserChangedPercent(object? sender, int percent)
    {
        _volume.SetPercent(percent);
        Extend();
    }

    private void OnUserToggledMute(object? sender, EventArgs e)
    {
        _volume.ToggleMute();

        // Своё изменение подавлено в сервисе — читаем состояние явно.
        _vm.ApplyFromService(_volume.Percent, _volume.IsMuted);
        Extend();
    }

    private void OnUserTogglePlayPause(object? sender, EventArgs e)
    {
        _ = _media.TogglePlayPauseAsync();
        Extend();
    }

    private void OnUserSkipNext(object? sender, EventArgs e)
    {
        _ = _media.SkipNextAsync();
        Extend();
    }

    private void OnUserSkipPrevious(object? sender, EventArgs e)
    {
        _ = _media.SkipPreviousAsync();
        Extend();
    }

    private void OnUserSeek(object? sender, double seconds)
    {
        _ = _media.SeekAsync(TimeSpan.FromSeconds(seconds));
        _vm.PositionSeconds = seconds;
        Extend();
    }

    private bool ShouldInterceptKey(uint vk) => vk switch
    {
        NativeMethods.VK_VOLUME_MUTE or NativeMethods.VK_VOLUME_UP or NativeMethods.VK_VOLUME_DOWN => true,
        // Медиа-клавиши глотаем только когда есть кому их отдать — иначе пусть работают как обычно.
        NativeMethods.VK_MEDIA_PLAY_PAUSE or NativeMethods.VK_MEDIA_NEXT_TRACK
            or NativeMethods.VK_MEDIA_PREV_TRACK or NativeMethods.VK_MEDIA_STOP => _media.Current is not null,
        _ => false
    };

    private void OnKeyPressed(uint vk)
    {
        if (_disposed)
        {
            return;
        }

        switch (vk)
        {
            case NativeMethods.VK_VOLUME_MUTE:
                _volume.ToggleMute();
                _vm.ApplyFromService(_volume.Percent, _volume.IsMuted);
                break;

            case NativeMethods.VK_VOLUME_UP:
                StepVolume(KeyVolumeStep);
                break;

            case NativeMethods.VK_VOLUME_DOWN:
                StepVolume(-KeyVolumeStep);
                break;

            case NativeMethods.VK_MEDIA_PLAY_PAUSE:
                _ = _media.TogglePlayPauseAsync();
                break;

            case NativeMethods.VK_MEDIA_NEXT_TRACK:
                _ = _media.SkipNextAsync();
                break;

            case NativeMethods.VK_MEDIA_PREV_TRACK:
                _ = _media.SkipPreviousAsync();
                break;

            case NativeMethods.VK_MEDIA_STOP:
                // Стоп = пауза: сессия остаётся живой, музыку можно вернуть с карточки.
                if (_media.Current?.IsPlaying == true)
                {
                    _ = _media.TogglePlayPauseAsync();
                }
                break;
        }

        Show();
    }

    private void StepVolume(int delta)
    {
        var percent = Math.Clamp(_volume.Percent + delta, 0, 100);
        _volume.SetPercent(percent);
        _vm.ApplyFromService(percent, _volume.IsMuted);
    }

    private void OnVolumeChanged(object? sender, VolumeChangedEventArgs e)
    {
        _vm.ApplyFromService(e.Percent, e.IsMuted);
        Show();
    }

    private void OnMediaChanged(object? sender, EventArgs e)
    {
        var snapshot = _media.Current;

        // Блок живёт, пока есть сессия — в том числе на паузе, и не схлопывается под курсором.
        _vm.ApplyMedia(snapshot, snapshot is not null);

        if (_isOpen)
        {
            UpdateMediaTicker();
        }
    }

    private void OnMediaTick(object? sender, EventArgs e)
    {
        var snapshot = _media.Current;
        if (snapshot is null)
        {
            return;
        }

        var elapsed = snapshot.Position + (DateTimeOffset.UtcNow - snapshot.CapturedAt);
        var total = snapshot.Duration.TotalSeconds;
        var seconds = total > 0 ? Math.Clamp(elapsed.TotalSeconds, 0, total) : elapsed.TotalSeconds;
        _vm.PositionSeconds = seconds;
    }

    private void UpdateMediaTicker()
    {
        var shouldTick = _isOpen && _vm.HasMedia && _vm.IsPlaying && _vm.DurationSeconds > 0.5;

        if (shouldTick)
        {
            if (!_mediaTick.IsEnabled)
            {
                _mediaTick.Start();
            }
        }
        else if (_mediaTick.IsEnabled)
        {
            _mediaTick.Stop();
        }
    }

    private void Extend()
    {
        if (_isOpen)
        {
            _hideAt = Environment.TickCount64 + HideDelayMs;
        }
    }

    private void OnWatchdogTick(object? sender, EventArgs e)
    {
        if (!_isOpen)
        {
            _watchdog.Stop();
            return;
        }

        if (_window.IsPointerOver)
        {
            _hideAt = Environment.TickCount64 + HideDelayMs;
        }

        if (Environment.TickCount64 >= _hideAt)
        {
            Hide();
        }
    }

    private void Hide()
    {
        _isOpen = false;
        _watchdog.Stop();
        _mediaTick.Stop();
        _window.HideFlyout();
    }
}
