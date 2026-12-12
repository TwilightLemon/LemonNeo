namespace LemonNeo.Desktop.Controls.Playback;

public interface IAudioVisualizerSource
{
    int FftSampleRate { get; }
    int FftBinCount { get; }
    bool TryGetFftData(Span<float> destination);
}
