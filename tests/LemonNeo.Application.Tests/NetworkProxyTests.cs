using LemonNeo.Abstractions.Networking;
using LemonNeo.Abstractions.Settings;
using LemonNeo.Infrastructure.Networking;
using Xunit;

namespace LemonNeo.Application.Tests;

public sealed class NetworkProxyTests
{
    [Theory]
    [InlineData("http://127.0.0.1:43123/audio")]
    [InlineData("http://localhost:43123/audio")]
    [InlineData("http://[::1]:43123/audio")]
    public void GeneratedLoopbackStreamsNeverUseTheConfiguredProxy(string address)
    {
        using var proxy = new NetworkProxy(new SettingsService());
        Assert.True(proxy.IsBypassed(new Uri(address)));
        Assert.False(proxy.IsBypassed(new Uri("https://amp-api.music.apple.com/")));
    }

    private sealed class SettingsService : IAppSettingsService, ISettingsScope
    {
        private readonly Dictionary<Type, object> _values = [];

        public ISettingsScope ForPackage(string packageId) => this;
        public string PackageId => PackageNames.Application;

        public void Register<T>(string entityName, T defaults, Func<T, T>? normalize = null) where T : class
        {
            object value = typeof(T) == typeof(NetworkPreferences)
                ? new NetworkPreferences(NetworkProxyMode.Custom, "http://proxy.test:8080")
                : defaults;
            _values.TryAdd(typeof(T), value);
        }

        public Task RegisterAsync<T>(string entityName, T defaults, Func<T, T>? normalize = null,
            CancellationToken cancellationToken = default) where T : class
        {
            Register(entityName, defaults, normalize);
            return Task.CompletedTask;
        }

        public T Get<T>() where T : class => (T)_values[typeof(T)];
        public void Apply<T>(Func<T, T> update) where T : class =>
            _values[typeof(T)] = update(Get<T>());
        public IDisposable Subscribe<T>(Action<T> onChanged) where T : class => new Subscription();

        public Task LoadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Start()
        {
        }

        public Task StopAsync() => Task.CompletedTask;
        public Task SaveAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ReleasePackageAsync(string packageId, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        private sealed class Subscription : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }
}
