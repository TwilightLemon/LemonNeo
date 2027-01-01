using System.Net;
using LemonNeo.Abstractions.Plugins;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Abstractions.Settings;
using LemonNeo.Abstractions.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace LemonNeo.Plugin.Tests;

internal sealed class TestPluginContext : IPluginContext, ISettingsScope, ICredentialVault, IHttpClientFactory
{
    private readonly Dictionary<Type, object> _settings = [];
    public Dictionary<string, string> Secrets { get; } = [];
    public List<IMusicProvider> Providers { get; } = [];
    public string PackageId => typeof(TestPluginContext).Assembly.GetName().Name![..^".Tests".Length];
    public ILoggerFactory LoggerFactory => NullLoggerFactory.Instance;
    public IHttpClientFactory HttpClientFactory => this;
    public List<TestHandler> ClientHandlers { get; } = [];
    public HttpClient CreateClient(string name)
    {
        var handler = new TestHandler(_ => throw new InvalidOperationException(name));
        ClientHandlers.Add(handler);
        return new HttpClient(handler);
    }

    public IWebProxy NetworkProxy => HttpClient.DefaultProxy;
    public ISettingsScope Settings => this;
    public ICredentialVault Credentials => this;
    public string? CacheRoot { get; init; }
    public string CacheDirectory => CacheRoot ?? throw new NotSupportedException();

    public void RegisterProvider(IMusicProvider provider) => Providers.Add(provider);
    public void Register<T>(string entityName, T defaults, Func<T, T>? normalize = null) where T : class =>
        _settings.TryAdd(typeof(T), defaults);

    public Task RegisterAsync<T>(string entityName, T defaults, Func<T, T>? normalize = null,
        CancellationToken cancellationToken = default) where T : class
    {
        Register(entityName, defaults, normalize);
        return Task.CompletedTask;
    }

    public T Get<T>() where T : class => (T)_settings[typeof(T)];
    public void Apply<T>(Func<T, T> update) where T : class => _settings[typeof(T)] = update(Get<T>());
    public IDisposable Subscribe<T>(Action<T> onChanged) where T : class => throw new NotSupportedException();
    public Task<string?> GetSecretAsync(string key, CancellationToken cancellationToken = default) =>
        Task.FromResult(Secrets.GetValueOrDefault(key));

    public Task SetSecretAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Secrets[key] = value;
        return Task.CompletedTask;
    }

    public Task DeleteSecretAsync(string key, CancellationToken cancellationToken = default)
    {
        Secrets.Remove(key);
        return Task.CompletedTask;
    }
}

internal sealed class TestHandler(Func<HttpRequestMessage, string> respond, byte[]? audioHeader = null) : HttpMessageHandler
{
    internal bool IsDisposed { get; private set; }

    protected override void Dispose(bool disposing)
    {
        IsDisposed = true;
        base.Dispose(disposing);
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = audioHeader is not null && request.Headers.Range is not null
                ? new ByteArrayContent(audioHeader) : new StringContent(respond(request))
        });
    }
}
