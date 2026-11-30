using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using VolumeFlyout.Services;

namespace VolumeFlyout.Audio;

/// <summary>
/// Следит за системной громкостью устройства вывода по умолчанию.
/// Событие <see cref="Changed"/> приходит в UI-поток.
/// </summary>
public sealed class VolumeService : IDisposable
{
    /// <summary>Свой GUID контекста — по нему отфильтровываем собственные изменения.</summary>
    private static readonly Guid SelfContext = new("8f1d6a52-3c4b-4d7e-9a11-5b0c2e7d4a63");

    private readonly MMDeviceEnumerator _enumerator;
    private readonly SynchronizationContext _ui;
    private readonly MMDeviceNotificationClient? _notifications;
    private readonly object _gate = new();

    private MMDevice? _device;
    private AudioEndpointVolume? _volume;
    private long _suppressUntil;
    private bool _disposed;

    public VolumeService()
    {
        _ui = SynchronizationContext.Current ?? new SynchronizationContext();
        _enumerator = new MMDeviceEnumerator();

        try
        {
            _notifications = _enumerator.CreateNotificationClient(true);
            _notifications.DefaultDeviceChanged += OnDefaultDeviceChanged;
            _notifications.DeviceRemoved += OnDeviceRemoved;
        }
        catch (Exception ex)
        {
            Log.Error("CreateNotificationClient", ex);
            _notifications = null;
        }

        Attach();
    }

    public event EventHandler<VolumeChangedEventArgs>? Changed;

    public int Percent
    {
        get
        {
            lock (_gate)
            {
                try
                {
                    return _volume is null ? 0 : (int)Math.Round(_volume.MasterVolumeLevelScalar * 100.0);
                }
                catch
                {
                    return 0;
                }
            }
        }
    }

    public bool IsMuted
    {
        get
        {
            lock (_gate)
            {
                try
                {
                    return _volume?.Mute ?? false;
                }
                catch
                {
                    return false;
                }
            }
        }
    }

    public void SetPercent(int percent)
    {
        percent = Math.Clamp(percent, 0, 100);

        lock (_gate)
        {
            if (_volume is null)
            {
                return;
            }

            _suppressUntil = Environment.TickCount64 + 250;

            try
            {
                // как в системном поведении: поднятие громкости снимает mute
                if (percent > 0 && _volume.Mute)
                {
                    _volume.Mute = false;
                }

                _volume.MasterVolumeLevelScalar = percent / 100f;
            }
            catch (Exception ex)
            {
                Log.Error("SetPercent", ex);
            }
        }
    }

    public void ToggleMute()
    {
        lock (_gate)
        {
            if (_volume is null)
            {
                return;
            }

            _suppressUntil = Environment.TickCount64 + 250;

            try
            {
                _volume.Mute = !_volume.Mute;
            }
            catch (Exception ex)
            {
                Log.Error("ToggleMute", ex);
            }
        }
    }

    /// <summary>Переподключиться к устройству по умолчанию (например, после выхода из сна).</summary>
    public void Refresh()
    {
        if (!_disposed)
        {
            Attach();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        try
        {
            if (_notifications is not null)
            {
                _notifications.DefaultDeviceChanged -= OnDefaultDeviceChanged;
                _notifications.DeviceRemoved -= OnDeviceRemoved;
                _notifications.Dispose();
            }
        }
        catch (Exception ex)
        {
            Log.Error("DisposeNotificationClient", ex);
        }

        lock (_gate)
        {
            DetachLocked();
        }

        try
        {
            _enumerator.Dispose();
        }
        catch
        {
            // ignore
        }
    }

    private void Attach()
    {
        lock (_gate)
        {
            DetachLocked();

            try
            {
                _device = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                _volume = _device.AudioEndpointVolume;
                _volume.NotificationGuid = SelfContext;
                _volume.OnVolumeNotification += HandleNotification;
            }
            catch (Exception ex)
            {
                Log.Error("Attach", ex);
                _device = null;
                _volume = null;
            }
        }
    }

    private void DetachLocked()
    {
        if (_volume is not null)
        {
            try
            {
                _volume.OnVolumeNotification -= HandleNotification;
            }
            catch
            {
                // ignore
            }

            try
            {
                _volume.Dispose();
            }
            catch
            {
                // ignore
            }

            _volume = null;
        }

        if (_device is not null)
        {
            try
            {
                _device.Dispose();
            }
            catch
            {
                // ignore
            }

            _device = null;
        }
    }

    /// <summary>Вызывается COM-потоком Core Audio — не блокируем его.</summary>
    private void HandleNotification(AudioVolumeNotificationData data)
    {
        try
        {
            if (data.EventContext == SelfContext)
            {
                return;
            }

            if (Environment.TickCount64 < Volatile.Read(ref _suppressUntil))
            {
                return;
            }

            var args = new VolumeChangedEventArgs(
                (int)Math.Round(data.MasterVolume * 100.0),
                data.Muted);

            _ui.Post(_ => Changed?.Invoke(this, args), null);
        }
        catch (Exception ex)
        {
            Log.Error("HandleNotification", ex);
        }
    }

    private void Reattach()
    {
        _ui.Post(_ =>
        {
            if (!_disposed)
            {
                Attach();
            }
        }, null);
    }

    private string? CurrentDeviceId
    {
        get
        {
            lock (_gate)
            {
                return _device?.ID;
            }
        }
    }

    private void OnDefaultDeviceChanged(object? sender, DefaultDeviceChangedEventArgs e)
    {
        if (e.Flow == DataFlow.Render && e.Role == Role.Multimedia)
        {
            Reattach();
        }
    }

    private void OnDeviceRemoved(object? sender, DeviceNotificationEventArgs e)
    {
        if (!string.IsNullOrEmpty(e.DeviceId) &&
            string.Equals(e.DeviceId, CurrentDeviceId, StringComparison.OrdinalIgnoreCase))
        {
            Reattach();
        }
    }
}
