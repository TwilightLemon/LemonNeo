using System.Net;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using QRCoder;

namespace LemonNeo.Plugin.Kugou;

public sealed partial class KugouUserPlugin
{
    private const string DeviceName = "LemonNeo";
    private const string QrSourceAppId = "2919";
    private static readonly string QrLink =
        $"https://h5.kugou.com/apps/loginQRCode/html/index.html?appid={KugouRequestSigner.AppId}&";
    private const string WebLogin = "https://m.kugou.com/loginReg.php?act=login";

    // The official page uses a visibility flag for WeChat, QQ, mobile and app sign-in, in that order.
    private static readonly IReadOnlyList<WebLoginOption> WebLoginOptions =
    [
        new("QQ", new Uri(WebLogin + "&logintype=0100")),
        new("微信 / WeChat", new Uri(WebLogin + "&logintype=1000")),
        new("酷狗账号 / Kugou", new Uri(WebLogin + "&logintype=account"))
    ];

    private CancellationTokenSource? _qrAttempt;
    private readonly Lock _attemptLock = new();

    // Enable only for local WebView acceptance testing until a real session has been verified.
    private readonly bool _webEnabled = Environment.GetEnvironmentVariable("LEMONNEO_KUGOU_WEB_LOGIN") == "1";

    public string ScannerName => "酷狗概念版";

    public Task<IReadOnlyList<AuthMethod>> GetAvailableMethodsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<AuthMethod>>(_webEnabled
            ? [AuthMethod.QrCode, AuthMethod.Browser] : [AuthMethod.QrCode]);
    }

    public Task<AuthenticationState> AuthenticateAsync(AuthenticationRequest request,
        CancellationToken cancellationToken = default) =>
        throw new ProviderException("Use interactive sign-in to connect a Kugou account.");

    public IReadOnlyList<WebLoginOption> CreateWebLoginOptions() =>
        _webEnabled ? WebLoginOptions : [];

    public async Task<AuthenticationState?> CompleteWebLoginAsync(WebLoginRequest request,
        CancellationToken cancellationToken = default)
    {
        if (!_webEnabled || !WebLoginOptions.Contains(request.Option)) return null;
        var session = ReadWebSession(request.Cookies);
        if (session is null) return null;
        await CompleteLoginAsync(session, null, cancellationToken);
        return State;
    }

    private KugouSessionState? ReadWebSession(IReadOnlyList<Cookie> cookies)
    {
        var origins = cookies.Where(cookie => !cookie.Expired && cookie.Value.Length > 0)
            .GroupBy(cookie => cookie.Domain.TrimStart('.').ToLowerInvariant());
        foreach (var origin in origins)
        {
            if (origin.Key is not
                ("kugou.com" or "m.kugou.com" or "login-user.kugou.com" or "openplat-user.kugou.com" or
                 "m3ws.kugou.com")) continue;

            string? Value(string name) =>
                origin.FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value;

            // The official web SDK stores the account ID and token together in the KuGoo cookie.
            if (Value("KuGoo") is { } composite)
            {
                var fields = composite.Split('&');
                var id = ReadCookieField(fields, "KugooID=");
                var ticket = ReadCookieField(fields, "t=");
                if (KugouTrackMapper.ValidId(id) && !string.IsNullOrWhiteSpace(ticket))
                    return new KugouSessionState(id!, ticket, Api.Mid, null);
            }

            var userId = Value("userid") ?? Value("KugooID");
            var token = Value("token") ?? Value("KuGooToken");
            if (KugouTrackMapper.ValidId(userId) && !string.IsNullOrWhiteSpace(token))
                return new KugouSessionState(userId!, token, Api.Mid, Value("t1"));
        }
        return null;
    }

    private static string? ReadCookieField(string[] fields, string prefix)
    {
        var field = fields.FirstOrDefault(value => value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        return field is null ? null : Uri.UnescapeDataString(field[prefix.Length..]);
    }

    public async Task<IQrCodeLoginSession> BeginQrCodeLoginAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var attempt = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        ReplaceAttempt(attempt);
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(attempt.Token, cancellationToken);
            var response = await Api.RequestAsync("v2/qrcode", linked.Token, web: true, query: new()
            {
                ["appid"] = "1001", ["type"] = "1", ["plat"] = "4", ["srcappid"] = QrSourceAppId,
                ["qrcode_txt"] = QrLink
            });
            if (response.Field("data").Text("qrcode", "key") is not { Length: <= 256 } key)
                throw new ProviderException("Kugou did not return a login code.");

            // Render the same official URL even when the service omits qrcode_img.
            var link = QrLink + "qrcode=" + Uri.EscapeDataString(key);
            var image = PngByteQRCodeHelper.GetQRCode(link, QRCodeGenerator.ECCLevel.M, 8);
            linked.Token.ThrowIfCancellationRequested();
            return new QrLogin(this, attempt, key, image);
        }
        catch
        {
            EndAttempt(attempt);
            throw;
        }
    }

    private void ReplaceAttempt(CancellationTokenSource? attempt)
    {
        lock (_attemptLock)
        {
            _qrAttempt?.Cancel();
            _qrAttempt = attempt;
        }
    }

    private void EndAttempt(CancellationTokenSource attempt)
    {
        lock (_attemptLock)
        {
            if (ReferenceEquals(_qrAttempt, attempt)) _qrAttempt = null;
            attempt.Cancel();
            attempt.Dispose();
        }
    }

    private sealed class QrLogin(KugouUserPlugin owner, CancellationTokenSource attempt, string key, byte[] image)
        : IQrCodeLoginSession
    {
        private int _disposed;
        public ReadOnlyMemory<byte> Image => image;

        public async Task<QrCodeLoginStatus> CheckAsync(CancellationToken cancellationToken = default)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(attempt.Token, cancellationToken);
            linked.Token.ThrowIfCancellationRequested();
            var response = await owner.Api.RequestAsync("v2/get_userinfo_qrcode", linked.Token,
                web: true, query: new()
                {
                    ["plat"] = "4", ["srcappid"] = QrSourceAppId, ["qrcode"] = key, ["dev"] = DeviceName
                });
            var data = response.Field("data");
            linked.Token.ThrowIfCancellationRequested();
            switch (data.Number("status") ?? response.Number("status"))
            {
                case 0: return QrCodeLoginStatus.Expired;
                case 1: return QrCodeLoginStatus.Waiting;
                case 2: return QrCodeLoginStatus.Scanned;
                case 4:
                    var (session, account) = KugouSessionState.ReadAuthorization(data, owner.Api.Mid);
                    await owner.CompleteLoginAsync(session, account, linked.Token);
                    return QrCodeLoginStatus.Authenticated;
                default: throw new ProviderException("Unexpected Kugou QR login status.");
            }
        }

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) owner.EndAttempt(attempt);
            return ValueTask.CompletedTask;
        }
    }
}
