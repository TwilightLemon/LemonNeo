using LemonNeo.Core.Exceptions;

namespace LemonNeo.Abstractions.Providers;

public enum QrCodeLoginFailure
{
    Network,
    VerificationRequired,
    Rejected,
    IncompleteAccount,
    Storage
}

/// <summary>Safe to display without exposing a sign-in URL, credentials or response body.</summary>
public sealed class QrCodeLoginException(QrCodeLoginFailure reason, int? code = null)
    : LemonNeoException($"QR sign-in failed ({reason}, code {code}).")
{
    public QrCodeLoginFailure Reason { get; } = reason;
    public int? Code { get; } = code;
}

public enum QrCodeLoginStatus
{
    Waiting,
    Scanned,
    Expired,
    Authenticated
}

/// <summary>A single sign-in attempt. Disposing it cancels pending checks and invalidates the code.</summary>
public interface IQrCodeLoginSession : IAsyncDisposable
{
    ReadOnlyMemory<byte> Image { get; }

    /// <summary>Authenticated means the provider has verified and saved the account.</summary>
    Task<QrCodeLoginStatus> CheckAsync(CancellationToken cancellationToken = default);
}

public interface IQrCodeAuthenticationProvider : IAuthenticationProvider
{
    string ScannerName { get; }
    Task<IQrCodeLoginSession> BeginQrCodeLoginAsync(CancellationToken cancellationToken = default);
}
