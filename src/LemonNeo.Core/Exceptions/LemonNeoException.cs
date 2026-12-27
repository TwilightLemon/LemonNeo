namespace LemonNeo.Core.Exceptions;

public abstract class LemonNeoException(string message, Exception? innerException = null)
    : Exception(message, innerException);

public sealed class LibraryException(string message, Exception? innerException = null)
    : LemonNeoException(message, innerException);

public sealed class ProviderException(string message, Exception? innerException = null)
    : LemonNeoException(message, innerException);

public class PlaybackResolutionException(string message, Exception? innerException = null)
    : LemonNeoException(message, innerException);

public enum PlaybackIssue { Membership, Purchase, PreviewOnly, Unavailable, SourceError, RadioEmpty }

/// <summary>Automatic advancement may skip a restricted track, but stops on a service failure.</summary>
public sealed class PlaybackSourceUnavailableException(string message, Exception? innerException = null)
    : PlaybackResolutionException(message, innerException)
{
    public PlaybackIssue? Issue { get; init; }
}

public sealed class SyncException(string message, Exception? innerException = null)
    : LemonNeoException(message, innerException);
