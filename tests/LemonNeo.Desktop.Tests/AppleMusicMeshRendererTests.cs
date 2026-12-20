using LemonNeo.Desktop.Controls.Backgrounds;
using SkiaSharp;
using Xunit;

namespace LemonNeo.Desktop.Tests;

public sealed class AppleMusicMeshRendererTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(128)]
    [InlineData(255)]
    public void GrayscaleArtworkStaysNeutralAndFollowsTheme(byte value)
    {
        var gray = new SKColor(value, value, value);
        using var artwork = Decode((_, _) => gray);
        using var dark = SKBitmap.FromImage(artwork.DarkImage);
        using var light = SKBitmap.FromImage(artwork.LightImage);

        var shadow = dark.GetPixel(0, 0);
        var highlight = light.GetPixel(0, 0);
        Assert.InRange(shadow.Red, 0, 48);
        Assert.InRange(highlight.Red, 215, 255);
        Assert.Equal(new SKColor(shadow.Red, shadow.Red, shadow.Red), shadow);
        Assert.Equal(new SKColor(highlight.Red, highlight.Red, highlight.Red), highlight);
    }

    [Fact]
    public void SparseGoldOnBlackTintsLightBackdropAndPreservesDarkArtwork()
    {
        var gold = new SKColor(255, 193, 56);
        using var artwork = Decode((x, _) => x % 16 == 0 ? gold : SKColors.Black);
        using var dark = SKBitmap.FromImage(artwork.DarkImage);
        using var light = SKBitmap.FromImage(artwork.LightImage);
        Assert.Equal(gold, dark.GetPixel(0, 0));
        Assert.Equal(SKColors.Black, dark.GetPixel(1, 0));

        var tint = light.GetPixel(8, 8);
        Assert.True(tint.Red > tint.Green && tint.Green > tint.Blue);
        Assert.InRange(tint.Red, 240, 255);
        Assert.InRange(tint.Blue, 215, 245);
    }

    [Fact]
    public void SparseLineArtRetainsSeparateWarmAndCoolRegionsOnDarkBackdrop()
    {
        var pink = new SKColor(255, 90, 144);
        var blue = new SKColor(60, 150, 255);
        using var artwork = Decode((x, y) => y % 16 != 0 ? SKColors.White : x < 64 ? pink : blue);
        using var dark = SKBitmap.FromImage(artwork.DarkImage);
        using var light = SKBitmap.FromImage(artwork.LightImage);
        Assert.Equal(pink, light.GetPixel(32, 0));
        Assert.Equal(blue, light.GetPixel(96, 0));
        Assert.Equal(SKColors.White, light.GetPixel(32, 8));

        var warm = dark.GetPixel(32, 8);
        var cool = dark.GetPixel(96, 8);
        Assert.True(warm.Red > warm.Blue && cool.Blue > cool.Red);
        Assert.InRange(warm.Red, 20, 60);
        Assert.InRange(cool.Blue, 20, 60);
    }

    private static AppleMusicMeshRenderer.DecodedArtwork Decode(Func<int, int, SKColor> pixel)
    {
        using var bitmap = new SKBitmap(128, 128);
        for (var y = 0; y < bitmap.Height; y++)
        for (var x = 0; x < bitmap.Width; x++)
            bitmap.SetPixel(x, y, pixel(x, y));
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return AppleMusicMeshRenderer.DecodeArtwork(new BackgroundArtworkFrame("test", data.ToArray()));
    }
}
