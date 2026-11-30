namespace VolumeFlyout.Audio;

public sealed class VolumeChangedEventArgs : EventArgs
{
    public VolumeChangedEventArgs(int percent, bool isMuted)
    {
        Percent = percent;
        IsMuted = isMuted;
    }

    public int Percent { get; }

    public bool IsMuted { get; }
}
