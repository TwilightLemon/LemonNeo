using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Platform;
using LemonNeo.Abstractions.Providers;

namespace LemonNeo.Desktop.Controls.Shared;

internal sealed record SourceIconLayer(Geometry Geometry, IBrush? Brush);

internal sealed class SourceIconAsset(Rect viewBox, IReadOnlyList<SourceIconLayer> layers)
{
    public static SourceIconAsset Empty { get; } = new(new Rect(0, 0, 16, 16), []);
    public Rect ViewBox { get; } = viewBox;
    public IReadOnlyList<SourceIconLayer> Layers { get; } = layers;
}

/// <summary>
///     Parses and caches host fallback or provider-owned SVG marks. Platform artwork is supplied by
///     plugins; only the local and generic marks live in the desktop assembly.
/// </summary>
internal static class SourceIconCatalog
{
    private const string AssetRoot = "avares://LemonNeo.Desktop/Resources/Icons/Source.";
    private const int MaxSvgLength = 256 * 1024;
    private static readonly Lazy<ProviderIcon?> Local = new(() => Read("local"));
    private static readonly Lazy<SourceIconAsset> Generic =
        new(() => Load(Read("unknown")) ?? SourceIconAsset.Empty);
    private static readonly ConcurrentDictionary<ProviderIcon, Lazy<SourceIconAsset>> Cache = new();

    public static ProviderIcon? LocalIcon => Local.Value;

    public static SourceIconAsset Get(ProviderIcon? icon)
    {
        if (icon is null || string.IsNullOrWhiteSpace(icon.Svg) || icon.Svg.Length > MaxSvgLength)
            return Generic.Value;
        return Cache.GetOrAdd(icon, key => new Lazy<SourceIconAsset>(() => Load(key) ?? Generic.Value)).Value;
    }

    private static ProviderIcon? Read(string name)
    {
        try
        {
            using var stream = AssetLoader.Open(new Uri(AssetRoot + name + ".svg"));
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return new ProviderIcon(reader.ReadToEnd());
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"Host source icon '{name}' could not be loaded: {exception.Message}");
            return null;
        }
    }

    private static SourceIconAsset? Load(ProviderIcon? icon)
    {
        if (icon is null) return null;
        try
        {
            return Parse(icon.Svg);
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"Provider source icon could not be parsed: {exception.Message}");
            return null;
        }
    }

    /// <summary>
    ///     Provider artwork uses only path data, viewBox, fill and fill-rule. Rejecting other
    ///     elements keeps an invalid icon from rendering incompletely; callers fall back to generic.
    /// </summary>
    internal static SourceIconAsset Parse(string svg)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
        using var reader = XmlReader.Create(new StringReader(svg), settings);
        var root = XDocument.Load(reader).Root ?? throw new InvalidDataException("The SVG is empty.");
        if (root.Name.LocalName != "svg")
            throw new InvalidDataException($"Expected an SVG root element, found '{root.Name.LocalName}'.");

        var viewBox = ParseViewBox((string?)root.Attribute("viewBox"));
        var layers = new List<SourceIconLayer>();
        foreach (var element in root.Elements())
        {
            if (element.Name.LocalName != "path")
                throw new InvalidDataException($"Unsupported SVG element '{element.Name.LocalName}'.");
            var layer = ParsePath(element);
            if (layer is not null) layers.Add(layer);
        }

        if (layers.Count == 0)
            throw new InvalidDataException("The SVG contains no visible paths.");
        if (layers.Count > 128)
            throw new InvalidDataException("The SVG contains too many paths.");
        return new SourceIconAsset(viewBox, layers);
    }

    private static SourceIconLayer? ParsePath(XElement element)
    {
        if (element.Attribute("transform") is not null || element.Attribute("style") is not null)
            throw new InvalidDataException("SVG path transforms and inline styles are not supported.");
        if (element.Attribute("stroke") is { } stroke &&
            !string.Equals(stroke.Value.Trim(), "none", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Stroke-based SVG icons are not supported.");

        var data = (string?)element.Attribute("d");
        if (string.IsNullOrWhiteSpace(data))
            throw new InvalidDataException("An SVG path is missing its path data.");
        var fill = ((string?)element.Attribute("fill"))?.Trim();
        if (string.Equals(fill, "none", StringComparison.OrdinalIgnoreCase)) return null;

        IBrush? brush = string.IsNullOrEmpty(fill) ||
                        string.Equals(fill, "currentColor", StringComparison.OrdinalIgnoreCase)
            ? null
            : new ImmutableSolidColorBrush(Color.Parse(fill));
        var geometry = PathGeometry.Parse(data);
        geometry.FillRule = string.Equals((string?)element.Attribute("fill-rule"), "evenodd",
            StringComparison.OrdinalIgnoreCase)
            ? FillRule.EvenOdd
            : FillRule.NonZero;
        return new SourceIconLayer(geometry, brush);
    }

    private static Rect ParseViewBox(string? value)
    {
        var parts = value?.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
        if (parts is not { Length: 4 } ||
            !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ||
            !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) ||
            !double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var width) ||
            !double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var height) ||
            width <= 0 || height <= 0)
            throw new InvalidDataException($"Invalid SVG viewBox '{value}'.");
        return new Rect(x, y, width, height);
    }
}
