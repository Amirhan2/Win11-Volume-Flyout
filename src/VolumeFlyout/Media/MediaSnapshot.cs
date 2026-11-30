using System.Windows.Media.Imaging;

namespace VolumeFlyout.Media;

/// <summary>Иммутабельный снимок текущего медиа-сеанса — безопасно передавать в UI-поток.</summary>
public sealed record MediaSnapshot(
    string SessionId,
    string Title,
    string Artist,
    string SourceApp,
    BitmapSource? Artwork,
    bool IsPlaying,
    bool CanPlayPause,
    bool CanPrevious,
    bool CanNext,
    bool CanSeek,
    TimeSpan Position,
    TimeSpan Duration,
    DateTimeOffset CapturedAt);
