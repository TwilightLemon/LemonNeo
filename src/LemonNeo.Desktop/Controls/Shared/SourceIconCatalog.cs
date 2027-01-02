using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Svg;
using Microsoft.Extensions.Logging;
using Svg;
using Svg.Model;

namespace LemonNeo.Desktop.Controls.Shared;

/// <summary>UI-thread cache of static images for the current application.</summary>
internal sealed class SourceIconCatalog(ILogger<SourceIconCatalog> logger)
{
    private const string Unknown = "avares://LemonNeo.Desktop/Resources/Icons/Source.unknown.svg";
    internal const string Local = "avares://LemonNeo.Desktop/Resources/Icons/Source.local.svg";
    private readonly Dictionary<(string Path, Color Color), IImage?> _images = [];

    public IImage? Get(string? path, Color color)
    {
        path ??= Unknown;
        if (_images.TryGetValue((path, color), out var image)) return image;
        try
        {
            using var stream = path is Unknown or Local ? AssetLoader.Open(new Uri(path)) : File.OpenRead(path);
            var options = new SvgDocumentLoadOptions
            {
                ProcessingMode = SvgProcessingMode.SecureStatic,
                ExternalResources = SvgExternalResourcePolicy.Disabled
            };
            var tint = System.Drawing.Color.FromArgb(color.A, color.R, color.G, color.B);
            var source = SvgSource.Load(stream, new SvgParameters(null, null, tint, options));
            if (source?.Picture is null) throw new InvalidDataException("Empty platform icon.");
            image = new Avalonia.Svg.SvgImage { Source = source };
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Could not display platform icon {Path}", path);
            image = path == Unknown ? null : Get(Unknown, color);
        }
        return _images[(path, color)] = image;
    }
}
