using Avalonia;
using Avalonia.Controls;
using LemonNeo.Desktop.Controls.Navigation;
using Xunit;

namespace LemonNeo.Desktop.Tests;

[Collection("Avalonia")]
public sealed class PageViewportTests(AvaloniaFixture fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task OnlyPendingRegionsRestoreWhenDataArrives(bool userScrolled) =>
        fixture.Session.Dispatch<bool>(async () =>
        {
            var menu = Region("Menu");
            var results = Region("Results");
            var nested = Region("Editor");
            nested.Classes.Clear();
            var view = new UserControl { Content = new StackPanel { Children = { nested, menu, results } } };
            NameScope.SetNameScope(view, new NameScope());
            var window = new Window { Content = view, Width = 480, Height = 430 };
            window.Show();
            try
            {
                menu.Offset = new(0, 120);
                results.Offset = new(0, 540);
                nested.Offset = new(0, 60);
                var snapshot = new PageViewport(view).Capture();
                Assert.Equal(2, snapshot.Offsets.Count);

                menu.Offset = results.Offset = nested.Offset = default;
                results.Content = new Border { Height = 180 };
                var loaded = new TaskCompletionSource();
                var viewport = new PageViewport(view, snapshot);
                var restoring = viewport.RestoreAsync(loaded.Task);
                Assert.Equal(120, menu.Offset.Y);
                Assert.Equal(0, results.Offset.Y);
                Assert.Equal(540, viewport.Capture().Offsets[new(-1, "Results")].Y);

                menu.Offset = new(0, 30);
                if (userScrolled)
                {
                    results.Offset = new(0, 25);
                    window.UpdateLayout();
                    Assert.Equal(25, results.Offset.Y);
                }
                results.Content = new Border { Height = 1000 };
                loaded.SetResult();
                await restoring;
                Assert.Equal(30, menu.Offset.Y);
                Assert.Equal(userScrolled ? 25 : 540, results.Offset.Y);
                Assert.Equal(0, nested.Offset.Y);
                return true;
            }
            finally { window.Close(); }
        }, CancellationToken.None);

    [Fact]
    public Task DetachingStopsPendingRestoreWithoutCancellingProvider() =>
        fixture.Session.Dispatch<bool>(async () =>
        {
            var region = Region("Results");
            var view = new UserControl { Content = region };
            NameScope.SetNameScope(view, new NameScope());
            var window = new Window { Content = view, Width = 480, Height = 430 };
            window.Show();
            try
            {
                region.Offset = new(0, 410);
                var saved = new PageViewport(view).Capture();
                region.Offset = default;
                await new PageViewport(view, saved with { Scope = "different" }).RestoreAsync(Task.CompletedTask);
                Assert.Equal(0, region.Offset.Y);
                region.Content = null;
                var provider = new TaskCompletionSource();
                var restoring = new PageViewport(view, saved).RestoreAsync(provider.Task);
                Assert.False(restoring.IsCompleted);
                window.Content = null;
                await restoring.WaitAsync(TimeSpan.FromSeconds(2));
                Assert.False(provider.Task.IsCompleted);
                provider.SetResult();
                return true;
            }
            finally { window.Close(); }
        }, CancellationToken.None);

    private static ScrollViewer Region(string name) => new()
    {
        Name = name, Classes = { "pageScroll" }, Height = 100, Content = new Border { Height = 1000 }
    };
}
