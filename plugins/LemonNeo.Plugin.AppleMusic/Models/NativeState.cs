namespace LemonNeo.Plugin.AppleMusic;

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
