using LemonNeo.Desktop.Controls.Playback;
using Xunit;

namespace LemonNeo.Desktop.Tests;

public sealed class SpectrumTests
{
    [Theory]
    [InlineData(44100, 2048, 96)]
    [InlineData(48000, 512, 36)]
    [InlineData(192000, 128, 256)]
    [InlineData(16000, 512, 64)]
    public void EachAudibleBinFeedsExactlyOneColumn(int rate, int bins, int columns)
    {
        var edges = AudioVisualizerProcessor.BinEdges(bins, rate, columns);
        var bars = new float[columns];
        var fft = new float[bins];
        for (var i = 0; i < bins; i++)
        {
            fft[i] = 1;
            AudioVisualizerProcessor.DownsampleLog(fft, edges, bars);
            fft[i] = 0;
            var hz = rate * (double)i / (2 * bins);
            if (hz is < 20 or >= 20000)
            {
                Assert.DoesNotContain(bars, value => value != 0);
                continue;
            }
            Assert.Single(bars, value => value > 0);
            var index = Array.FindIndex(bars, value => value > 0);
            Assert.InRange(hz, FrequencyAxis.Hertz((double)index / columns),
                FrequencyAxis.Hertz((index + 1d) / columns));
        }
    }
}
