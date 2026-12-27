using Avalonia;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using LemonNeo.Desktop.Services;

namespace LemonNeo.Desktop.Controls.Shared;

public sealed class Artwork : TemplatedControl
{
    public static readonly StyledProperty<IImage?> SourceProperty =
        AvaloniaProperty.Register<Artwork, IImage?>(nameof(Source));

    public static readonly StyledProperty<Uri?> SourceUriProperty =
        AvaloniaProperty.Register<Artwork, Uri?>(nameof(SourceUri));

    // Keep list thumbnails small. Cover grids request their own cache size before Viewbox and DPI scaling.
    public static readonly StyledProperty<int> DecodeWidthProperty =
        AvaloniaProperty.Register<Artwork, int>(nameof(DecodeWidth), 128, validate: static width => width > 0);

    public static readonly StyledProperty<ArtworkService?> LoaderProperty =
        AvaloniaProperty.Register<Artwork, ArtworkService?>(nameof(Loader));

    private bool _attached;
    private bool _nearViewport;
    private LoadedArtwork? _loadedArtwork;
    private CancellationTokenSource? _request;

    // Set by the list/card templates before attachment. Immediate artwork (e.g. the player) is unaffected.
    public bool DeferOffscreen { get; set; }

    public IImage? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public Uri? SourceUri
    {
        get => GetValue(SourceUriProperty);
        set => SetValue(SourceUriProperty, value);
    }

    public int DecodeWidth
    {
        get => GetValue(DecodeWidthProperty);
        set => SetValue(DecodeWidthProperty, value);
    }

    public ArtworkService? Loader
    {
        get => GetValue(LoaderProperty);
        set => SetValue(LoaderProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SourceUriProperty || change.Property == LoaderProperty ||
            change.Property == DecodeWidthProperty) RefreshArtwork();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        if (DeferOffscreen) EffectiveViewportChanged += OnViewportChanged;
        RefreshArtwork();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        EffectiveViewportChanged -= OnViewportChanged;
        _nearViewport = false;
        RefreshArtwork();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        var near = e.EffectiveViewport.Inflate(96).Intersects(new Rect(Bounds.Size));
        if (_nearViewport == near) return;
        _nearViewport = near;
        RefreshArtwork();
    }

    private void RefreshArtwork()
    {
        _request?.Cancel();
        _request = null;
        if (_loadedArtwork is { } previous)
        {
            _loadedArtwork = null;
            if (ReferenceEquals(Source, previous.Bitmap)) Source = null;
            previous.Dispose();
        }

        if (!_attached || DeferOffscreen && !_nearViewport || SourceUri is not { } uri || Loader is not { } loader)
            return;
        var request = _request = new CancellationTokenSource();
        _ = LoadArtworkAsync(loader, uri, request);
    }

    private async Task LoadArtworkAsync(ArtworkService loader, Uri uri, CancellationTokenSource request)
    {
        LoadedArtwork? artwork = null;
        try
        {
            // Rapidly recycled rows should not enqueue network or decoder work.
            if (DeferOffscreen && !loader.IsLoaded(uri, DecodeWidth)) await Task.Delay(80, request.Token);
            artwork = await loader.LoadAsync(uri, request.Token, DecodeWidth);
            // Virtualized rows can be detached or rebound while their shared request is running.
            if (!_attached || request.IsCancellationRequested || !ReferenceEquals(_request, request)) return;
            _loadedArtwork = artwork;
            Source = artwork?.Bitmap;
            artwork = null;
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            artwork?.Dispose();
            if (ReferenceEquals(_request, request)) _request = null;
            request.Dispose();
        }
    }
}
