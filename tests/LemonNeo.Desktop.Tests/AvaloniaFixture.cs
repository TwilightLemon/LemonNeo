using Avalonia.Headless;
using Xunit;

namespace LemonNeo.Desktop.Tests;

// Lingua publishes culture changes to all live views. Keep them on the same UI thread.
[CollectionDefinition("Avalonia", DisableParallelization = true)]
public sealed class AvaloniaCollection : ICollectionFixture<AvaloniaFixture>;

public sealed class AvaloniaFixture : IAsyncLifetime
{
    public HeadlessUnitTestSession Session { get; } = HeadlessUnitTestSession.StartNew(typeof(App));

    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync() => await Session.DisposeAsync();
}
