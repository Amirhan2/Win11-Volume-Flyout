using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Media.Imaging;
using VolumeFlyout.Media;

namespace VolumeFlyout.Ui;

public sealed class FlyoutViewModel : INotifyPropertyChanged
{
    private int _percent;
    private bool _isMuted;
    private bool _suppressUserEvents;

    private bool _hasMedia;
    private string _title = string.Empty;
    private string _artistLine = string.Empty;
    private BitmapSource? _artwork;
    private bool _isPlaying;
    private bool _canPlayPause = true;
    private bool _canPrevious;
    private bool _canNext;
    private bool _canSeek;
    private double _durationSeconds;
    private double _positionSeconds;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Пользователь подвинул слайдер (не программное обновление).</summary>
    public event EventHandler<int>? UserChangedPercent;

    public event EventHandler? UserToggledMute;

    public event EventHandler? UserTogglePlayPause;

    public event EventHandler? UserSkipNext;

    public event EventHandler? UserSkipPrevious;

    public event EventHandler<double>? UserSeek;

    // ---------- громкость ----------

    public int Percent
    {
        get => _percent;
        set
        {
            var clamped = Math.Clamp(value, 0, 100);
            if (_percent == clamped)
            {
                return;
            }

            _percent = clamped;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PercentText));
            OnPropertyChanged(nameof(Glyph));

            if (!_suppressUserEvents)
            {
                UserChangedPercent?.Invoke(this, _percent);
            }
        }
    }

    public bool IsMuted
    {
        get => _isMuted;
        private set
        {
            if (_isMuted == value)
            {
                return;
            }

            _isMuted = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Glyph));
        }
    }

    public string PercentText => _percent.ToString(CultureInfo.InvariantCulture);

    /// <summary>Segoe Fluent Icons / Segoe MDL2 Assets.</summary>
    public string Glyph
    {
        get
        {
            if (_isMuted || _percent == 0)
            {
                return "\uE74F"; // Mute
            }

            return _percent switch
            {
                < 34 => "\uE992",  // Volume0
                < 67 => "\uE993",  // Volume1
                _ => "\uE995",     // Volume3
            };
        }
    }

    // ---------- медиа ----------

    public bool HasMedia
    {
        get => _hasMedia;
        private set => Set(ref _hasMedia, value);
    }

    public string Title
    {
        get => _title;
        private set => Set(ref _title, value);
    }

    public string ArtistLine
    {
        get => _artistLine;
        private set => Set(ref _artistLine, value);
    }

    public BitmapSource? Artwork
    {
        get => _artwork;
        private set => Set(ref _artwork, value);
    }

    public bool IsPlaying
    {
        get => _isPlaying;
        private set
        {
            if (Set(ref _isPlaying, value))
            {
                OnPropertyChanged(nameof(PlayPauseGlyph));
            }
        }
    }

    public bool CanPrevious
    {
        get => _canPrevious;
        private set => Set(ref _canPrevious, value);
    }

    public bool CanPlayPause
    {
        get => _canPlayPause;
        private set => Set(ref _canPlayPause, value);
    }

    public bool CanNext
    {
        get => _canNext;
        private set => Set(ref _canNext, value);
    }

    public bool CanSeek
    {
        get => _canSeek;
        private set => Set(ref _canSeek, value);
    }

    public double DurationSeconds
    {
        get => _durationSeconds;
        private set
        {
            if (Set(ref _durationSeconds, value))
            {
                OnPropertyChanged(nameof(DurationText));
                OnPropertyChanged(nameof(HasDuration));
            }
        }
    }

    public double PositionSeconds
    {
        get => _positionSeconds;
        set
        {
            if (Set(ref _positionSeconds, value))
            {
                OnPropertyChanged(nameof(PositionText));
            }
        }
    }

    public bool HasDuration => _durationSeconds > 0.5;

    public string PositionText => FormatTime(_positionSeconds);

    public string DurationText => FormatTime(_durationSeconds);

    public string PlayPauseGlyph => _isPlaying ? "\uE769" : "\uE768";

    public void ApplyFromService(int percent, bool isMuted)
    {
        _suppressUserEvents = true;
        try
        {
            IsMuted = isMuted;
            Percent = percent;
        }
        finally
        {
            _suppressUserEvents = false;
        }
    }

    /// <summary>
    /// <paramref name="showMedia"/> — показывать ли блок. Сейчас он включён всегда, пока есть
    /// сессия (в том числе на паузе); выключен только когда медиа-сессии нет вообще.
    /// </summary>
    public void ApplyMedia(MediaSnapshot? snapshot, bool showMedia)
    {
        if (snapshot is null)
        {
            Title = string.Empty;
            ArtistLine = string.Empty;
            Artwork = null;
            IsPlaying = false;
            CanPlayPause = true;
            CanPrevious = false;
            CanNext = false;
            CanSeek = false;
            DurationSeconds = 0;
            PositionSeconds = 0;
            HasMedia = false;
            return;
        }

        Title = string.IsNullOrWhiteSpace(snapshot.Title) ? snapshot.SourceApp : snapshot.Title;
        ArtistLine = BuildArtistLine(snapshot);
        Artwork = snapshot.Artwork;
        IsPlaying = snapshot.IsPlaying;
        CanPlayPause = snapshot.CanPlayPause;
        CanPrevious = snapshot.CanPrevious;
        CanNext = snapshot.CanNext;
        CanSeek = snapshot.CanSeek;
        DurationSeconds = snapshot.Duration.TotalSeconds;
        PositionSeconds = Math.Clamp(snapshot.Position.TotalSeconds, 0, Math.Max(0, snapshot.Duration.TotalSeconds));
        HasMedia = showMedia;
    }

    public void RequestToggleMute() => UserToggledMute?.Invoke(this, EventArgs.Empty);

    public void RequestTogglePlayPause() => UserTogglePlayPause?.Invoke(this, EventArgs.Empty);

    public void RequestSkipNext() => UserSkipNext?.Invoke(this, EventArgs.Empty);

    public void RequestSkipPrevious() => UserSkipPrevious?.Invoke(this, EventArgs.Empty);

    public void RequestSeek(double seconds) => UserSeek?.Invoke(this, Math.Max(0, seconds));

    private static string BuildArtistLine(MediaSnapshot snapshot)
    {
        if (!string.IsNullOrWhiteSpace(snapshot.Artist))
        {
            return snapshot.Artist;
        }

        return snapshot.SourceApp;
    }

    private static string FormatTime(double seconds)
    {
        if (double.IsNaN(seconds) || seconds <= 0)
        {
            return "0:00";
        }

        var span = TimeSpan.FromSeconds(seconds);
        return span.TotalHours >= 1
            ? $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}"
            : $"{span.Minutes}:{span.Seconds:00}";
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
