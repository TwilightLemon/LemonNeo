using LemonNeo.Desktop.Config;
using Xunit;

namespace LemonNeo.Desktop.Tests;

public sealed class MainWindowPreferencesTests
{
    [Fact]
    public void DefaultLayoutKeepsPlayingWhenClosed()
    {
        var layout = new MainWindowPreferences();
        Assert.False(layout.ExitOnClose);
        Assert.False(layout.IsMaximized);
        Assert.Equal(230, layout.SidebarWidth);
        Assert.Equal(layout, MainWindowPreferences.Normalize(layout));
    }

    [Fact]
    public void InvalidSizesRevertToDefaultsWithoutChangingCloseBehavior()
    {
        var invalid = new MainWindowPreferences(-1, double.PositiveInfinity, double.NaN, true, true);
        Assert.Equal(new MainWindowPreferences(IsMaximized: true, ExitOnClose: true),
            MainWindowPreferences.Normalize(invalid));
    }

    [Theory]
    [InlineData(120, 200)]
    [InlineData(320, 320)]
    [InlineData(600, 420)]
    public void SidebarWidthIsBoundedIndependentlyOfWindowSize(double requested, double expected)
    {
        var layout = MainWindowPreferences.Normalize(new MainWindowPreferences(Width: 880, SidebarWidth: requested));
        Assert.Equal(expected, layout.SidebarWidth);
        Assert.Equal(260, MainWindowPreferences.SidebarLimit(layout.Width));
        Assert.Equal(420, MainWindowPreferences.SidebarLimit(1180));
    }
}
