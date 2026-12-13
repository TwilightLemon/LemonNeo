using LemonNeo.Core.Playback;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Tools;
using Xunit;

namespace LemonNeo.Desktop.Tests;

public sealed class MixerPresetTests
{
    [Fact]
    public void BuiltInsHaveDistinctNamesAndCurvesAndFitTheBandEditor()
    {
        using var text = new LocalizationService();
        var presets = ProfileEditorViewModel.BuiltInPresets(text);
        Assert.Equal(DecodeProfile.Flat, presets[0].Gains);
        Assert.Equal(presets.Count, presets.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        foreach (var preset in presets)
        {
            Assert.False(preset.Custom);
            Assert.False(string.IsNullOrWhiteSpace(preset.Name));
            Assert.Equal(DecodeProfile.BandFrequencies.Length, preset.Gains.Length);
            Assert.All(preset.Gains, gain => Assert.InRange(gain, -12, 12));
            Assert.Single(presets, p => preset.Gains.SequenceEqual(p.Gains));
        }
    }

    [Theory]
    [InlineData(44100)]
    [InlineData(48000)]
    [InlineData(96000)]
    public void CombinedResponseRemainsModerateAcrossTheSpectrum(int rate)
    {
        using var text = new LocalizationService();
        foreach (var preset in ProfileEditorViewModel.BuiltInPresets(text))
        {
            var response = new EqualizerResponse(preset.Gains, rate);
            for (var i = 0; i <= 1000; i++)
            {
                var hz = 20 * Math.Pow(1000, i / 1000d);
                Assert.InRange(response.GainAt(hz), -7, 5.5);
            }
        }
    }
}
