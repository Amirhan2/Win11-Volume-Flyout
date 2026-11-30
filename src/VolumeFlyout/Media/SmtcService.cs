using System.IO;
using System.Security.Cryptography;
using System.Windows.Media.Imaging;
using VolumeFlyout.Services;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace VolumeFlyout.Media;

/// <summary>
/// Обёртка над Windows SMTC (System Media Transport Controls).
/// Держит кэш последнего снимка: карточка показывает его синхронно, без ожидания WinRT.
/// </summary>
public sealed class SmtcService : IDisposable
{
    private const int MaxArtCache = 8;
    private const int ArtDecodeWidth = 128;
    private const int MaxArtworkBytes = 16 * 1024 * 1024;

    // Через сколько перечитывать сессию после смены трека: плееры обновляют
    // текст и миниатюру не одновременно, а событие о новой обложке могут не прислать.
    private static readonly int[] SettleDelays = { 400, 1200, 3000 };

    private readonly SynchronizationContext _ui;
    private readonly object _gate = new();

    // Ключ — хэш содержимого картинки, а не название трека: плееры часто обновляют
    // текст раньше миниатюры, и кэш по названию навсегда закреплял старую обложку.
    private readonly Dictionary<string, BitmapSource> _artCache = new(StringComparer.Ordinal);

    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private MediaSnapshot? _current;
    private CancellationTokenSource? _settle;
    private int _refreshing;
    private int _refreshQueued;
    private bool _disposed;

    public SmtcService()
    {
        _ui = SynchronizationContext.Current ?? new SynchronizationContext();
    }

    /// <summary>Кэш обновился (всегда вызывается в UI-потоке).</summary>
    public event EventHandler? SnapshotChanged;

    public MediaSnapshot? Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public async Task InitializeAsync()
    {
        try
        {
            var manager = await GlobalSystemMediaTransportControlsSessionManager
                .RequestAsync()
                .AsTask()
                .WaitAsync(TimeSpan.FromSeconds(3));

            if (_disposed)
            {
                return;
            }

            _manager = manager;
            manager.CurrentSessionChanged += OnCurrentSessionChanged;
            manager.SessionsChanged += OnSessionsChanged;

            AttachSession(manager.GetCurrentSession());
            await RefreshAsync();

            Log.Info($"SMTC ready, session = {_session?.SourceAppUserModelId ?? "none"}");
        }
        catch (Exception ex)
        {
            Log.Error("SMTC initialize", ex);
        }
    }

    public async Task RefreshAsync()
    {
        if (_disposed)
        {
            return;
        }

        if (Interlocked.Exchange(ref _refreshing, 1) == 1)
        {
            // Событие пришло, пока идёт обновление — перечитаем сразу после него,
            // иначе можно потерять смену трека или обложки.
            Interlocked.Exchange(ref _refreshQueued, 1);
            return;
        }

        try
        {
            await RefreshCoreAsync();
        }
        finally
        {
            Interlocked.Exchange(ref _refreshing, 0);

            if (Interlocked.Exchange(ref _refreshQueued, 0) == 1 && !_disposed)
            {
                _ = RefreshAsync();
            }
        }
    }

    private async Task RefreshCoreAsync()
    {
        try
        {
            var session = _session;
            if (session is null)
            {
                SetCurrent(null);
                return;
            }

            GlobalSystemMediaTransportControlsSessionMediaProperties? props = null;
            try
            {
                props = await session.TryGetMediaPropertiesAsync();
            }
            catch (Exception ex)
            {
                // сеанс мог закрыться между вызовами
                Log.Error("TryGetMediaProperties", ex);
            }

            if (props is null)
            {
                SetCurrent(null);
                return;
            }

            var info = session.GetPlaybackInfo();
            var timeline = session.GetTimelineProperties();

            var duration = timeline.EndTime - timeline.StartTime;
            if (duration < TimeSpan.Zero)
            {
                duration = TimeSpan.Zero;
            }

            var title = props.Title?.Trim() ?? string.Empty;
            var artist = (props.Artist ?? props.AlbumArtist ?? string.Empty).Trim();
            var sessionId = session.SourceAppUserModelId ?? "unknown";
            var sourceApp = AppDisplayName.Resolve(sessionId);

            var artwork = await LoadArtworkAsync(props.Thumbnail);

            var snapshot = new MediaSnapshot(
                sessionId,
                title,
                artist,
                sourceApp,
                artwork,
                info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                info.Controls?.IsPlayPauseToggleEnabled ?? true,
                info.Controls?.IsPreviousEnabled ?? false,
                info.Controls?.IsNextEnabled ?? false,
                info.Controls?.IsPlaybackPositionEnabled ?? false,
                timeline.Position - timeline.StartTime,
                duration,
                DateTimeOffset.UtcNow);

            SetCurrent(snapshot);
        }
        catch (Exception ex)
        {
            Log.Error("SMTC refresh", ex);
        }
    }

    public async Task TogglePlayPauseAsync()
    {
        var session = _session;
        if (session is null)
        {
            return;
        }

        try
        {
            await session.TryTogglePlayPauseAsync();
        }
        catch (Exception ex)
        {
            Log.Error("TryTogglePlayPause", ex);
        }

        await RefreshAsync();
    }

    public async Task SkipNextAsync()
    {
        var session = _session;
        if (session is null)
        {
            return;
        }

        try
        {
            await session.TrySkipNextAsync();
        }
        catch (Exception ex)
        {
            Log.Error("TrySkipNext", ex);
        }

        await RefreshAsync();
    }

    public async Task SkipPreviousAsync()
    {
        var session = _session;
        if (session is null)
        {
            return;
        }

        try
        {
            await session.TrySkipPreviousAsync();
        }
        catch (Exception ex)
        {
            Log.Error("TrySkipPrevious", ex);
        }

        await RefreshAsync();
    }

    public async Task SeekAsync(TimeSpan position)
    {
        var session = _session;
        if (session is null)
        {
            return;
        }

        try
        {
            await session.TryChangePlaybackPositionAsync(position.Ticks);
        }
        catch (Exception ex)
        {
            Log.Error("TryChangePlaybackPosition", ex);
        }

        await RefreshAsync();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        _settle?.Cancel();
        _settle?.Dispose();
        _settle = null;

        if (_manager is not null)
        {
            _manager.CurrentSessionChanged -= OnCurrentSessionChanged;
            _manager.SessionsChanged -= OnSessionsChanged;
            _manager = null;
        }

        AttachSession(null);

        lock (_gate)
        {
            _artCache.Clear();
        }
    }

    private void OnCurrentSessionChanged(
        GlobalSystemMediaTransportControlsSessionManager sender,
        CurrentSessionChangedEventArgs args)
    {
        Post(() =>
        {
            AttachSession(sender.GetCurrentSession());
            _ = RefreshAsync();
        });
    }

    private void OnSessionsChanged(
        GlobalSystemMediaTransportControlsSessionManager sender,
        SessionsChangedEventArgs args)
    {
        Post(() =>
        {
            var current = sender.GetCurrentSession();
            if (!ReferenceEquals(current, _session))
            {
                AttachSession(current);
            }

            _ = RefreshAsync();
        });
    }

    private void OnMediaPropertiesChanged(
        GlobalSystemMediaTransportControlsSession sender,
        MediaPropertiesChangedEventArgs args) => Post(() => _ = RefreshAsync());

    private void OnPlaybackInfoChanged(
        GlobalSystemMediaTransportControlsSession sender,
        PlaybackInfoChangedEventArgs args) => Post(() => _ = RefreshAsync());

    private void OnTimelinePropertiesChanged(
        GlobalSystemMediaTransportControlsSession sender,
        TimelinePropertiesChangedEventArgs args) => Post(() => _ = RefreshAsync());

    private void Post(Action action) => _ui.Post(_ => action(), null);

    private void AttachSession(GlobalSystemMediaTransportControlsSession? session)
    {
        if (_session is not null)
        {
            _session.MediaPropertiesChanged -= OnMediaPropertiesChanged;
            _session.PlaybackInfoChanged -= OnPlaybackInfoChanged;
            _session.TimelinePropertiesChanged -= OnTimelinePropertiesChanged;
        }

        _session = session;

        if (_session is not null)
        {
            _session.MediaPropertiesChanged += OnMediaPropertiesChanged;
            _session.PlaybackInfoChanged += OnPlaybackInfoChanged;
            _session.TimelinePropertiesChanged += OnTimelinePropertiesChanged;
        }
    }

    private void SetCurrent(MediaSnapshot? snapshot)
    {
        MediaSnapshot? previous;

        lock (_gate)
        {
            previous = _current;
            _current = snapshot;
        }

        if (snapshot is not null && IsTrackChanged(previous, snapshot))
        {
            // Плееры нередко обновляют текст раньше миниатюры, а событие о новой
            // обложке может не прийти вовсе. Догоняем несколькими перечитываниями.
            ScheduleSettleRefresh();
        }

        SnapshotChanged?.Invoke(this, EventArgs.Empty);
    }

    private static bool IsTrackChanged(MediaSnapshot? previous, MediaSnapshot current)
        => previous is null
           || !string.Equals(previous.SessionId, current.SessionId, StringComparison.Ordinal)
           || !string.Equals(previous.Title, current.Title, StringComparison.Ordinal)
           || !string.Equals(previous.Artist, current.Artist, StringComparison.Ordinal);

    private void ScheduleSettleRefresh()
    {
        _settle?.Cancel();
        _settle?.Dispose();

        var cts = new CancellationTokenSource();
        _settle = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                foreach (var delay in SettleDelays)
                {
                    await Task.Delay(delay, cts.Token);
                    Post(() => _ = RefreshAsync());
                }
            }
            catch (OperationCanceledException)
            {
                // трек сменился снова — расписание перезапущено
            }
        });
    }

    private async Task<BitmapSource?> LoadArtworkAsync(IRandomAccessStreamReference? reference)
    {
        if (reference is null)
        {
            return null;
        }

        try
        {
            using var winrtStream = await reference.OpenReadAsync();
            if (winrtStream.Size == 0 || winrtStream.Size > MaxArtworkBytes)
            {
                return null;
            }

            byte[] bytes;
            using (var stream = winrtStream.AsStreamForRead())
            using (var buffer = new MemoryStream((int)winrtStream.Size))
            {
                await stream.CopyToAsync(buffer);
                bytes = buffer.ToArray();
            }

            var hash = Convert.ToHexString(SHA256.HashData(bytes));

            lock (_gate)
            {
                if (_artCache.TryGetValue(hash, out var cached))
                {
                    return cached;
                }
            }

            using var source = new MemoryStream(bytes, writable: false);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;

            // IgnoreImageCache нельзя: при потоковом источнике WPF падает в ImagingCache.RemoveFromCache(null).
            image.DecodePixelWidth = ArtDecodeWidth;
            image.StreamSource = source;
            image.EndInit();
            image.Freeze();

            lock (_gate)
            {
                if (_artCache.Count >= MaxArtCache)
                {
                    _artCache.Clear();
                }

                _artCache[hash] = image;
            }

            return image;
        }
        catch (Exception ex)
        {
            Log.Error("LoadArtwork", ex);
            return null;
        }
    }
}
