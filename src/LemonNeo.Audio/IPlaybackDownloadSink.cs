namespace LemonNeo.Audio;

/// <summary>
///     Receives the original encoded audio bytes from the player's existing network
///     request. The host owns this sink and its lifetime; players never persist audio.
/// </summary>
public interface IPlaybackDownloadSink : IDisposable
{
    /// <summary>
    ///     Reports the full response size. Null or non-positive lengths disable
    ///     caching of live/unbounded streams. May arrive after Write or Complete.
    /// </summary>
    void SetExpectedLength(long? length);

    /// <summary>
    ///     Consumes all bytes in the chunk synchronously without retaining its memory.
    ///     The player owns the underlying buffer and may reuse it after this returns.
    ///     Chunks must be ordered, contiguous bytes of the same playback download.
    /// </summary>
    void Write(ReadOnlySpan<byte> chunk);

    /// <summary>
    ///     Signals the end of the download. The host publishes only when the received
    ///     byte count matches a positive expected length; disconnects are incomplete.
    /// </summary>
    void Complete();

    /// <summary>Discards an interrupted or failed download.</summary>
    void Abort();
}
