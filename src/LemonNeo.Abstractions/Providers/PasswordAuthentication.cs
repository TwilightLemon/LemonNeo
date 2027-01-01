namespace LemonNeo.Abstractions.Providers;

/// <summary>A follow-up question in an interactive password sign-in, normally a two-factor code.</summary>
public sealed record PasswordSignInChallenge(
    string Prompt,
    bool Secret = true,
    bool CodeSent = false,
    string? Destination = null);

/// <summary>
///     One step of a password sign-in. State is set when signing in has completed;
///     otherwise Challenge describes what the next Continue call must answer.
/// </summary>
public sealed record PasswordSignInResult(
    AuthenticationState? State,
    PasswordSignInChallenge? Challenge = null);

/// <summary>
///     An account service that accepts a password and may require a second factor.
///     The provider owns the pending sign-in; passwords and verification codes are only
///     passed to the provider and are never exposed in account state.
/// </summary>
public interface IPasswordAuthenticationProvider : IAuthenticationProvider
{
    Task<PasswordSignInResult> BeginPasswordSignInAsync(
        string email,
        string password,
        CancellationToken cancellationToken = default);

    Task<PasswordSignInResult> ContinuePasswordSignInAsync(
        string response,
        CancellationToken cancellationToken = default);
}
