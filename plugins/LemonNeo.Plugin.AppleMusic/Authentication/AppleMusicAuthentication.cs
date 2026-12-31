using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;

namespace LemonNeo.Plugin.AppleMusic;

public sealed partial class AppleMusicPlugin
{
    private static readonly WebLoginOption Login = new("Apple Music", new Uri("https://music.apple.com/"));

    public Task<IReadOnlyList<AuthMethod>> GetAvailableMethodsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AuthMethod>>(
            _bridge is null ? [AuthMethod.Browser] : [AuthMethod.Browser, AuthMethod.Password]);

    public IReadOnlyList<WebLoginOption> CreateWebLoginOptions() => [Login];

    public Task<AuthenticationState> AuthenticateAsync(AuthenticationRequest request,
        CancellationToken cancellationToken = default) =>
        throw new ProviderException(request.Method == AuthMethod.Password
            ? "Use the interactive password sign-in for Apple Music."
            : "Sign in through the Apple Music website.");

    public async Task<PasswordSignInResult> BeginPasswordSignInAsync(string email, string password,
        CancellationToken cancellationToken = default)
    {
        var bridge = RequireBridge();
        try
        {
            var result = await bridge.BeginLoginAsync(email, password, cancellationToken);
            return await NativeStepAsync(result, email, cancellationToken);
        }
        catch (NativeBridgeException error)
        {
            throw new ProviderException(error.Message, error);
        }
    }

    public async Task<PasswordSignInResult> ContinuePasswordSignInAsync(string response,
        CancellationToken cancellationToken = default)
    {
        var bridge = RequireBridge();
        try
        {
            var result = await bridge.VerifyLoginAsync(response, cancellationToken);
            return await NativeStepAsync(result, "", cancellationToken);
        }
        catch (NativeBridgeException error)
        {
            throw new ProviderException(error.Message, error);
        }
    }

    private async Task<PasswordSignInResult> NativeStepAsync(NativeLoginState result, string email,
        CancellationToken cancellationToken)
    {
        if (result.Status == "twoFactor")
        {
            var prompt = result.SmsNumber is { Length: > 0 } number
                ? $"Enter the verification code Apple sent to {number}."
                : "Enter the verification code shown on your trusted Apple device.";
            return new PasswordSignInResult(null,
                new PasswordSignInChallenge(prompt, Secret: true, result.CodeSent, result.SmsNumber));
        }
        if (result is not { Status: "signedIn", UserToken.Length: > 0, Storefront.Length: 2 })
            throw new ProviderException("Apple Music returned an incomplete sign-in result.");

        var account = new SavedAccount(
            result.UserToken,
            result.Storefront.ToLowerInvariant(),
            result.AccountName ?? (email.Length > 0 ? email : "Apple Music"),
            result.AccountId ?? result.Storefront,
            null);
        await _sessionGate.WaitAsync(cancellationToken);
        try
        {
            await _vault.SetSecretAsync(NativeSessionKey, JsonSerializer.Serialize(account), cancellationToken);
            await _vault.DeleteSecretAsync(SessionKey, cancellationToken);
            _session = CreateSession(account);
            _nativeSignedIn = true;
            return new PasswordSignInResult(_session.State);
        }
        finally { _sessionGate.Release(); }
    }

    private NativeBridge RequireBridge() =>
        _bridge ?? throw new ProviderException("The Apple Music native helper is not installed.");
}
