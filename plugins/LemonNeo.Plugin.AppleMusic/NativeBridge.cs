using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace LemonNeo.Plugin.AppleMusic;

internal sealed class NativeBridgeException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

internal sealed record NativeLoginState(
    string Status,
    string? AccountName,
    string? AccountId,
    string? Storefront,
    string? UserToken,
    bool CodeSent,
    string? SmsNumber);

internal sealed record NativeSessionStatus(
    bool SignedIn,
    string? AccountName,
    string? AccountId,
    string? Storefront,
    bool HasStoreSession,
    string? UserToken);

internal sealed record NativeStream(
    string StreamId,
    Uri Uri,
    string Quality,
    int SampleRate,
    int Channels,
    int BitsPerSample,
    long DurationMs,
    string Codec);

/// <summary>
///     Owns the headless Rust helper that performs Apple's native account sign-in,
///     FairPlay key exchange and ALAC decoding. The helper exposes only loopback WAV URLs.
/// </summary>
internal sealed class NativeBridge : IAsyncDisposable
{
    private readonly string _executable;
    private readonly string _dataDirectory;
    private readonly IWebProxy? _proxy;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _startGate = new(1, 1);
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly object _pendingGate = new();
    private readonly Dictionary<long, PendingRequest> _pending = [];
    private Process? _process;
    private long _nextId;
    private bool _disposed;

    public NativeBridge(string executable, string dataDirectory, IWebProxy? proxy, ILogger logger)
    {
        _executable = executable;
        _dataDirectory = dataDirectory;
        _proxy = proxy;
        _logger = logger;
    }

    public static string? FindExecutable()
    {
        var fileName = OperatingSystem.IsWindows()
            ? "lemonneo-apple-music-bridge.exe"
            : "lemonneo-apple-music-bridge";
        var rid = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux";
        var architecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture switch
        {
            System.Runtime.InteropServices.Architecture.X64 => "x64",
            System.Runtime.InteropServices.Architecture.Arm64 => "arm64",
            System.Runtime.InteropServices.Architecture.X86 => "x86",
            System.Runtime.InteropServices.Architecture.Arm => "arm",
            _ => "unknown"
        };
        var directory = Path.GetDirectoryName(typeof(NativeBridge).Assembly.Location)!;
        return new[]
        {
            Path.Combine(directory, "native", $"{rid}-{architecture}", fileName),
            Path.Combine(directory, "native", fileName),
            Path.Combine(directory, fileName)
        }.FirstOrDefault(File.Exists);
    }

    public async Task<NativeLoginState> BeginLoginAsync(string email, string password,
        CancellationToken cancellationToken = default)
    {
        var root = await RequestAsync("beginLogin", new { email, password }, cancellationToken);
        return ParseLogin(root);
    }

    public async Task<NativeLoginState> VerifyLoginAsync(string code,
        CancellationToken cancellationToken = default)
    {
        var root = await RequestAsync("verifyLogin", new { code }, cancellationToken);
        return ParseLogin(root);
    }

    public async Task<NativeSessionStatus> GetSessionStatusAsync(CancellationToken cancellationToken = default)
    {
        var root = await RequestAsync("sessionStatus", null, cancellationToken);
        return new NativeSessionStatus(
            root.TryGetProperty("signedIn", out var signedIn) && signedIn.GetBoolean(),
            ReadString(root, "accountName"),
            ReadString(root, "accountId"),
            ReadString(root, "storefront"),
            root.TryGetProperty("hasStoreSession", out var store) && store.GetBoolean(),
            ReadString(root, "userToken"));
    }

    public Task SignOutAsync(CancellationToken cancellationToken = default) =>
        RequestAsync("signOut", null, cancellationToken);

    public Task CancelLoginAsync(CancellationToken cancellationToken = default) =>
        RequestAsync("cancelLogin", null, cancellationToken);

    public async Task<NativeStream> OpenStreamAsync(string songId, string quality,
        CancellationToken cancellationToken = default)
    {
        var root = await RequestAsync("openStream", new { songId, quality }, cancellationToken);
        var url = ReadString(root, "url") ?? throw InvalidResponse();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !uri.IsLoopback || uri.Scheme != Uri.UriSchemeHttp)
            throw InvalidResponse();
        return new NativeStream(
            ReadString(root, "streamId") ?? throw InvalidResponse(),
            uri,
            ReadString(root, "quality") ?? throw InvalidResponse(),
            ReadInt32(root, "sampleRate") ?? 0,
            ReadInt32(root, "channels") ?? 0,
            ReadInt32(root, "bitsPerSample") ?? 0,
            ReadInt64(root, "durationMs") ?? 0,
            ReadString(root, "codec") ?? "");
    }

    public Task CloseStreamAsync(string streamId, CancellationToken cancellationToken = default) =>
        RequestAsync("closeStream", new { streamId }, cancellationToken);

    private static NativeLoginState ParseLogin(JsonElement root) =>
        new(
            ReadString(root, "status") ?? throw InvalidResponse(),
            ReadString(root, "accountName"),
            ReadString(root, "accountId"),
            ReadString(root, "storefront"),
            ReadString(root, "userToken"),
            root.TryGetProperty("codeSent", out var codeSent) && codeSent.GetBoolean(),
            ReadString(root, "smsNumber"));

    private async Task<JsonElement> RequestAsync(string method, object? parameters,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await EnsureStartedAsync(cancellationToken);
        Process? process;
        lock (_pendingGate)
        {
            process = _process;
        }
        if (process is null || process.HasExited)
            throw new NativeBridgeException("helperExited", "The Apple Music helper is not running.");

        var id = Interlocked.Increment(ref _nextId);
        var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_pendingGate)
            _pending[id] = new PendingRequest(process, completion);
        try
        {
            var line = JsonSerializer.Serialize(new { id, method, @params = parameters ?? new { } });
            await _writeGate.WaitAsync(cancellationToken);
            try
            {
                await process.StandardInput.WriteLineAsync(line);
                await process.StandardInput.FlushAsync(cancellationToken);
            }
            finally
            {
                _writeGate.Release();
            }
            return await completion.Task.WaitAsync(cancellationToken);
        }
        catch
        {
            lock (_pendingGate)
                _pending.Remove(id);
            throw;
        }
    }

    private async Task EnsureStartedAsync(CancellationToken cancellationToken)
    {
        if (_process is { HasExited: false })
            return;
        await _startGate.WaitAsync(cancellationToken);
        try
        {
            if (_process is { HasExited: false })
                return;
            Directory.CreateDirectory(_dataDirectory);
            var start = new ProcessStartInfo
            {
                FileName = _executable,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            start.ArgumentList.Add("--data-dir");
            start.ArgumentList.Add(_dataDirectory);
            ConfigureProxy(start);

            var process = new Process { StartInfo = start, EnableRaisingEvents = true };
            if (!process.Start())
                throw new NativeBridgeException("helperStart", "Could not start the Apple Music helper.");
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_pendingGate)
                _process = process;
            _ = Task.Run(() => ReadOutputAsync(process, ready));
            _ = Task.Run(() => DrainErrorsAsync(process));
            try
            {
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            }
            catch (TimeoutException)
            {
                StopProcess(process);
                throw new NativeBridgeException("helperStart", "The Apple Music helper did not start in time.");
            }
        }
        finally
        {
            _startGate.Release();
        }
    }

    private void ConfigureProxy(ProcessStartInfo start)
    {
        if (_proxy is null) return;
        var destination = new Uri("https://amp-api.music.apple.com/");
        if (_proxy.IsBypassed(destination)) return;
        var address = _proxy.GetProxy(destination);
        if (address is null || address == destination) return;
        // reqwest reads the conventional proxy variables when no explicit proxy is set.
        start.Environment["HTTPS_PROXY"] = address.AbsoluteUri;
    }

    private async Task ReadOutputAsync(Process process, TaskCompletionSource ready)
    {
        try
        {
            while (await process.StandardOutput.ReadLineAsync() is { } line)
            {
                if (line.Length == 0) continue;
                JsonDocument document;
                try
                {
                    document = JsonDocument.Parse(line);
                }
                catch (JsonException)
                {
                    _logger.LogWarning("The Apple Music helper wrote an invalid response.");
                    continue;
                }
                using (document)
                {
                    var root = document.RootElement;
                    if (root.TryGetProperty("event", out var kind) && kind.ValueEquals("ready"))
                    {
                        ready.TrySetResult();
                        continue;
                    }
                    if (!root.TryGetProperty("id", out var idValue) || !idValue.TryGetInt64(out var id))
                        continue;
                    TaskCompletionSource<JsonElement>? completion;
                    lock (_pendingGate)
                        completion = _pending.Remove(id, out var pending) ? pending.Completion : null;
                    if (completion is null) continue;
                    if (root.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True)
                    {
                        var result = root.TryGetProperty("result", out var value) ? value.Clone() : default;
                        completion.TrySetResult(result);
                    }
                    else
                    {
                        var code = "helperError";
                        var message = "The Apple Music helper failed.";
                        if (root.TryGetProperty("error", out var error))
                        {
                            code = ReadString(error, "code") ?? code;
                            message = ReadString(error, "message") ?? message;
                        }
                        completion.TrySetException(new NativeBridgeException(code, message));
                    }
                }
            }
        }
        catch (Exception error)
        {
            _logger.LogWarning(error, "The Apple Music helper output reader stopped.");
        }
        finally
        {
            List<TaskCompletionSource<JsonElement>> pending = [];
            lock (_pendingGate)
            {
                if (ReferenceEquals(_process, process))
                    _process = null;
                foreach (var (id, request) in _pending.ToList())
                {
                    if (!ReferenceEquals(request.Process, process)) continue;
                    pending.Add(request.Completion);
                    _pending.Remove(id);
                }
            }
            var error = new NativeBridgeException("helperExited", "The Apple Music helper stopped.");
            foreach (var completion in pending)
                completion.TrySetException(error);
            ready.TrySetException(error);
        }
    }

    private async Task DrainErrorsAsync(Process process)
    {
        try
        {
            while (await process.StandardError.ReadLineAsync() is { } line)
                if (line.Length > 0) _logger.LogDebug("Apple Music helper: {Line}", line);
        }
        catch (Exception error)
        {
            _logger.LogDebug(error, "The Apple Music helper error reader stopped.");
        }
    }

    private void FailPending(Exception error)
    {
        List<TaskCompletionSource<JsonElement>> pending;
        lock (_pendingGate)
        {
            pending = _pending.Values.Select(request => request.Completion).ToList();
            _pending.Clear();
        }
        foreach (var completion in pending)
            completion.TrySetException(error);
    }

    private static void StopProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        var process = _process;
        _process = null;
        if (process is not null)
        {
            StopProcess(process);
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (TimeoutException) { }
            process.Dispose();
        }
        FailPending(new NativeBridgeException("helperStopped", "The Apple Music helper was stopped."));
    }

    private static string? ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? ReadInt32(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetInt32(out var result) ? result : null;

    private static long? ReadInt64(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetInt64(out var result) ? result : null;

    private static NativeBridgeException InvalidResponse() =>
        new("helperResponse", "The Apple Music helper returned an invalid stream.");

    private readonly record struct PendingRequest(Process Process, TaskCompletionSource<JsonElement> Completion);
}
