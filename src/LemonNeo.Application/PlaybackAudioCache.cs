using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using LemonNeo.Audio;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;
using Microsoft.Extensions.Logging;

namespace LemonNeo.Application;

/// <summary>Audio indexed by one namespace-kind-id identity and its actual quality.</summary>
public sealed class PlaybackAudioCache(Func<string> getCacheDirectory, ILogger<PlaybackAudioCache> logger)
{
    private const int FormatVersion = 1;
    public string DirectoryPath => Path.Combine(Path.GetFullPath(getCacheDirectory()), "Music");

    public async Task<FilePlaybackSource?> TryGetAsync(
        ExternalMusicId identifier, AudioQuality quality, CancellationToken cancellationToken = default)
    {
        var directory = DirectoryPath;
        var entry = await TryGetEntryAsync(directory, MusicCacheIdentity.Normalize(identifier), quality,
            cancellationToken);
        return entry is null
            ? null
            : new FilePlaybackSource(Path.Combine(directory, entry.FileName))
            {
                Quality = entry.Quality,
                BitrateKbps = entry.BitrateKbps
            };
    }

    private async Task<CacheEntry?> TryGetEntryAsync(
        string directory, ExternalMusicId identifier, AudioQuality quality, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var indexPath = GetIndexPath(directory, identifier, quality);
        if (!File.Exists(indexPath)) return null;
        try
        {
            var entry = JsonSerializer.Deserialize<CacheEntry>(
                await File.ReadAllTextAsync(indexPath, cancellationToken));
            if (entry is null || entry.FormatVersion != FormatVersion || entry.Length <= 0 ||
                entry.Identifier != identifier || entry.Quality != quality || quality == AudioQuality.Automatic ||
                !IsDigest(entry.Sha256) || string.IsNullOrEmpty(entry.FileName) ||
                entry.FileName != entry.Sha256 + AudioExtension(Path.GetExtension(entry.FileName)))
            {
                RemoveIndex(indexPath);
                return null;
            }

            var path = Path.Combine(directory, entry.FileName);
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (file.Length != entry.Length ||
                Convert.ToHexStringLower(await SHA256.HashDataAsync(file, cancellationToken)) != entry.Sha256)
            {
                RemoveIndex(indexPath);
                return null;
            }

            logger.LogInformation("Found host-cached audio at {Path}.", path);
            return entry;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogWarning(exception, "Could not read the audio cache; resolving a fresh playback source.");
            RemoveIndex(indexPath);
            return null;
        }
    }

    public DownloadWriter? Start(ExternalMusicId identifier, HttpPlaybackSource source, AudioEngine? engine = null)
    {
        // Unknown quality must never be cached under the requested quality.
        var quality = source.Quality is { } supplied && supplied != AudioQuality.Automatic && Enum.IsDefined(supplied)
            ? source.Quality
            : null;
        identifier = MusicCacheIdentity.Normalize(identifier);
        var directory = DirectoryPath;
        try
        {
            Directory.CreateDirectory(directory);
            return new DownloadWriter(directory, identifier, quality, source.BitrateKbps,
                actual => GetIndexPath(directory, identifier, actual),
                AudioExtension(Path.GetExtension(source.Uri.AbsolutePath)), logger, engine);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "Could not write the audio cache. Streaming playback continues.");
            return null;
        }
    }

    /// <summary>Corrects a previously verified cached resource's metadata without copying audio or creating aliases.</summary>
    public async Task RefreshAudioInfoAsync(ExternalMusicId identifier, FilePlaybackSource source,
        AudioStreamInfo? info,
        CancellationToken cancellationToken = default)
    {
        if (info is null || source.Quality is not { } previous) return;
        var quality = AudioQualities.Resolve(info, previous);
        var bitrate = info.BitrateKbps is > 0 ? info.BitrateKbps : source.BitrateKbps;
        if (quality == previous && bitrate == source.BitrateKbps) return;
        identifier = MusicCacheIdentity.Normalize(identifier);
        var directory = DirectoryPath;
        var previousPath = GetIndexPath(directory, identifier, previous);
        string? temporaryPath = null;
        try
        {
            // Discovery already checked the audio digest; only read the small index again.
            var entry = JsonSerializer.Deserialize<CacheEntry>(
                await File.ReadAllTextAsync(previousPath, cancellationToken));
            if (entry is null || entry.FormatVersion != FormatVersion || entry.Identifier != identifier ||
                entry.Quality != previous || Path.Combine(directory, entry.FileName) != source.Path) return;
            if (quality is { } actual)
            {
                temporaryPath = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".json.part");
                await File.WriteAllTextAsync(temporaryPath,
                    JsonSerializer.Serialize(entry with { Quality = actual, BitrateKbps = bitrate }),
                    cancellationToken);
                File.Move(temporaryPath, GetIndexPath(directory, identifier, actual), true);
            }

            if (quality != previous) RemoveIndex(previousPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogDebug(exception, "Could not update cached audio measurements.");
        }
        finally
        {
            if (temporaryPath is not null) RemoveIndex(temporaryPath);
        }
    }

    public void Invalidate(ExternalMusicId identifier, AudioQuality quality)
    {
        var directory = DirectoryPath;
        RemoveIndex(GetIndexPath(directory, identifier, quality));
    }

    private static string GetIndexPath(string directory, ExternalMusicId identifier, AudioQuality quality)
    {
        var identity = JsonSerializer.Serialize(new
            { MusicId = MusicCacheIdentity.GetKey(identifier), Quality = quality });
        return Path.Combine(directory,
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity))) + ".json");
    }

    private void RemoveIndex(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "Could not remove an invalid audio cache index {Path}.", path);
        }
    }

    private static bool IsDigest(string? value)
    {
        return value is { Length: 64 } && value.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');
    }

    private static string AudioExtension(string extension)
    {
        return extension.ToLowerInvariant() switch
        {
            ".mp3" or ".mp2" or ".mp1" or ".flac" or ".wav" or ".ogg" or ".aiff" or
                ".aif" or ".m4a" or ".mp4" or ".aac" or ".wma" or ".opus" => extension.ToLowerInvariant(),
            _ => ".audio"
        };
    }

    private sealed record CacheEntry(
        int FormatVersion,
        ExternalMusicId Identifier,
        AudioQuality Quality,
        int? BitrateKbps,
        string FileName,
        long Length,
        string Sha256);

    public sealed class DownloadWriter : IPlaybackDownloadSink
    {
        private readonly string _directory;
        private readonly string _extension;
        private readonly object _gate = new();
        private readonly Func<AudioQuality, string> _getIndexPath;
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private readonly ExternalMusicId _identifier;
        private readonly ILogger _logger;
        private readonly string _temporaryIndexPath;
        private readonly string _temporaryPath;
        private int? _bitrateKbps;
        private bool _closed;
        private bool _ended;
        private long? _expectedLength;
        private FileStream? _file;
        private bool _metadataReady;
        private AudioQuality? _quality;
        private long _written;
        private readonly AudioEngine? _engine;
        private readonly byte[] _prefix = new byte[12];
        private Channel<ArraySegment<byte>>? _wave;
        private bool _publishWave;
        private volatile bool _aborted;
        private int _queuedBytes;

        internal DownloadWriter(string directory, ExternalMusicId identifier, AudioQuality? quality, int? bitrateKbps,
            Func<AudioQuality, string> getIndexPath, string extension, ILogger logger, AudioEngine? engine)
        {
            _directory = directory;
            _identifier = identifier;
            _quality = quality;
            _bitrateKbps = bitrateKbps;
            _getIndexPath = getIndexPath;
            _extension = extension;
            _logger = logger;
            _engine = engine;
            var temporaryId = Guid.NewGuid().ToString("N");
            _temporaryPath = Path.Combine(directory, temporaryId + ".part");
            _temporaryIndexPath = Path.Combine(directory, temporaryId + ".json.part");
            try
            {
                _file = new FileStream(_temporaryPath, FileMode.CreateNew, FileAccess.Write,
                    FileShare.Read, 65536, FileOptions.SequentialScan);
            }
            catch
            {
                _hash.Dispose();
                throw;
            }
        }

        public void SetExpectedLength(long? length)
        {
            lock (_gate)
            {
                if (_closed) return;
                if (length is null or <= 0 || (_expectedLength is not null && _expectedLength != length))
                {
                    Close();
                    return;
                }

                _expectedLength = length;
                if (_written > length) Close();
                else if (_ended) Publish();
            }
        }

        public void Write(ReadOnlySpan<byte> chunk)
        {
            lock (_gate)
            {
                if (_closed) return;
                if (_ended)
                {
                    Close();
                    return;
                }

                try
                {
                    if (_expectedLength is { } expected && chunk.Length > expected - _written)
                    {
                        Close();
                        return;
                    }

                    if (_engine != null && _written < _prefix.Length)
                    {
                        var take = Math.Min(chunk.Length, _prefix.Length - (int)_written);
                        chunk[..take].CopyTo(_prefix.AsSpan((int)_written));
                        _written += take;
                        chunk = chunk[take..];
                        if (_written < _prefix.Length) return;
                        if (_prefix.AsSpan(0, 4).SequenceEqual("RIFF"u8) &&
                            _prefix.AsSpan(8).SequenceEqual("WAVE"u8))
                        {
                            _file!.Dispose();
                            _file = null;
                            var queue = _wave = Channel.CreateBounded<ArraySegment<byte>>(new BoundedChannelOptions(2048)
                                { SingleReader = true });
                            _ = Task.Run(() => EncodeWaveAsync(queue));
                        }
                        WriteBlock(_prefix);
                    }
                    _written += chunk.Length;
                    if (!_closed && !chunk.IsEmpty) WriteBlock(chunk);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                                      or ObjectDisposedException)
                {
                    Close();
                    _logger.LogWarning(exception, "Could not save downloaded audio. Streaming playback continues.");
                }
            }
        }

        private void WriteBlock(ReadOnlySpan<byte> bytes)
        {
            if (_wave == null)
            {
                _file!.Write(bytes);
                _hash.AppendData(bytes);
                return;
            }

            // The BASS callback owns the input buffer. Never wait on the encoder in that callback.
            if (Interlocked.Add(ref _queuedBytes, bytes.Length) > 32 * 1024 * 1024)
            {
                Close();
                return;
            }
            var buffer = ArrayPool<byte>.Shared.Rent(bytes.Length);
            bytes.CopyTo(buffer);
            if (_wave.Writer.TryWrite(new(buffer, 0, bytes.Length))) return;
            ArrayPool<byte>.Shared.Return(buffer);
            Close();
        }

        private async Task EncodeWaveAsync(Channel<ArraySegment<byte>> queue)
        {
            try
            {
                using var writer = new WaveFileWriter(_engine, _temporaryPath);
                await foreach (var bytes in queue.Reader.ReadAllAsync())
                {
                    try
                    {
                        if (_aborted) return;
                        writer.Write(bytes.AsSpan());
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(bytes.Array!);
                        Interlocked.Add(ref _queuedBytes, -bytes.Count);
                    }
                }
                if (!_publishWave || _quality is not { } quality) return;
                writer.Finish();
                writer.Verify(CancellationToken.None);
                string digest;
                long length;
                using (var file = File.OpenRead(_temporaryPath))
                {
                    length = file.Length;
                    digest = Convert.ToHexStringLower(SHA256.HashData(file));
                }
                PublishFile(digest, writer.Encoded ? ".flac" : ".wav", length, quality,
                    writer.Encoded ? writer.Bitrate(length) : _bitrateKbps);
            }
            catch (Exception error)
            {
                _logger.LogWarning(error, "Could not cache streamed WAV audio. Playback continues.");
            }
            finally
            {
                queue.Writer.TryComplete();
                while (queue.Reader.TryRead(out var unused)) ArrayPool<byte>.Shared.Return(unused.Array!);
                DeleteTemporary(_temporaryPath);
                DeleteTemporary(_temporaryIndexPath);
            }
        }

        public void Complete()
        {
            lock (_gate)
            {
                if (_closed) return;
                _ended = true;
                if (_expectedLength is not null) Publish();
            }
        }

        public void Abort()
        {
            Dispose();
        }

        public void Dispose()
        {
            lock (_gate)
            {
                Close();
            }
        }

        public void SetAudioInfo(AudioStreamInfo? info)
        {
            lock (_gate)
            {
                if (_closed || _metadataReady) return;
                _quality = AudioQualities.Resolve(info, _quality);
                if (info?.BitrateKbps is > 0) _bitrateKbps = info.BitrateKbps;
                if (_quality is null)
                {
                    Close();
                    return;
                }

                _metadataReady = true;
                if (_ended && _expectedLength is not null) Publish();
            }
        }

        private void Publish()
        {
            // Fast downloads can finish while the decoder is still opening the stream.
            if (!_metadataReady || _quality is not { } quality) return;
            if (_written != _expectedLength)
            {
                Close();
                return;
            }

            if (_wave != null)
            {
                // Only signal EOF to the worker once length, metadata and download EOF all agree.
                _publishWave = true;
                Close();
                return;
            }

            try
            {
                if (_engine != null && _written < _prefix.Length) WriteBlock(_prefix.AsSpan(0, (int)_written));
                var digest = Convert.ToHexStringLower(_hash.GetHashAndReset());
                _file!.Flush(true);
                _file.Dispose();
                _file = null;
                PublishFile(digest, _extension, _written, quality, _bitrateKbps);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(exception, "Could not finalize the audio cache. Streaming playback continues.");
            }
            finally
            {
                Close();
            }
        }

        private void PublishFile(string digest, string extension, long length, AudioQuality quality, int? bitrate)
        {
            var fileName = digest + extension;
            File.Move(_temporaryPath, Path.Combine(_directory, fileName), true);
            var entry = JsonSerializer.Serialize(new CacheEntry(FormatVersion, _identifier, quality, bitrate,
                fileName, length, digest));
            File.WriteAllText(_temporaryIndexPath, entry);
            File.Move(_temporaryIndexPath, _getIndexPath(quality), true);
            _logger.LogInformation("Cached downloaded audio at {Path}.", Path.Combine(_directory, fileName));
        }

        private void Close()
        {
            if (_closed) return;
            _closed = true;
            try
            {
                _file?.Dispose();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }

            _file = null;
            _hash.Dispose();
            if (_wave != null)
            {
                _aborted = !_publishWave;
                _wave.Writer.TryComplete();
                return; // The worker owns both temporary paths until all handles are closed.
            }
            DeleteTemporary(_temporaryPath);
            DeleteTemporary(_temporaryIndexPath);
        }

        private static void DeleteTemporary(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
