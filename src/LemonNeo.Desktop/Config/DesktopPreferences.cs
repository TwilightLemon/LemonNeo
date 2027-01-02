using Avalonia.Input;
using LemonNeo.Abstractions.Settings;
using LemonNeo.Application.Library;

namespace LemonNeo.Desktop.Config;

/// <summary>Desktop owns entity defaults and validation; the host owns loading and persistence.</summary>
public static class DesktopPreferences
{
    public static void Register(ISettingsScope settings)
    {
        settings.Register(nameof(SearchPreferences), new SearchPreferences());
        settings.Register(nameof(FeedbackPreferences), new FeedbackPreferences(), value => value with
        {
            Accounts = (value.Accounts ?? []).Where(a => a is { Listening: true } &&
                !string.IsNullOrWhiteSpace(a.ProviderId) && !string.IsNullOrWhiteSpace(a.UserId)).ToArray()
        });
        settings.Register(nameof(TrackExportPreferences), new TrackExportPreferences(), value => value with
        {
            Directory = NormalizeOptionalPath(value.Directory),
            FileNameFormat = string.IsNullOrWhiteSpace(value.FileNameFormat)
                ? TrackExportService.DefaultFileNameFormat
                : value.FileNameFormat.Trim()
        });
        settings.Register(nameof(UpdatePreferences), new UpdatePreferences());
        settings.Register(nameof(MainWindowPreferences), new MainWindowPreferences(), MainWindowPreferences.Normalize);
        settings.Register(nameof(DesktopStoragePreferences), new DesktopStoragePreferences(), value => value with
        {
            LibraryDirectory = NormalizeOptionalPath(value.LibraryDirectory),
            CacheDirectory = NormalizeOptionalPath(value.CacheDirectory)
        });
        settings.Register(nameof(LibraryPreferences), new LibraryPreferences(), value => value with
        {
            PinnedPlaylists = (value.PinnedPlaylists ?? []).Distinct().ToArray(),
            Grouping = Enum.IsDefined(value.Grouping) ? value.Grouping : PlaylistGrouping.Manual,
            PlaylistFolders = value.PlaylistFolders ?? [],
            RecentPlaylists = (value.RecentPlaylists ?? []).Distinct().Take(5).ToArray(),
            PlaylistOrder = (value.PlaylistOrder ?? []).Distinct().ToArray(),
            PlaylistSortModes = (value.PlaylistSortModes ?? []).Where(pair =>
                    pair.Key != Guid.Empty && Enum.IsDefined(pair.Value) && pair.Value != TrackSort.Manual)
                .ToDictionary(pair => pair.Key, pair => pair.Value)
        });
        settings.Register(nameof(AppearancePreferences), new AppearancePreferences(), value => value with
        {
            Theme = Enum.IsDefined(value.Theme) ? value.Theme : ThemePreference.System,
            ThemeColor = Enum.IsDefined(value.ThemeColor) ? value.ThemeColor : ThemeColorPreset.Classic
        });
        settings.Register(nameof(VisualEffectsPreferences), new VisualEffectsPreferences(), value => value with
        {
            AudioVisualizerStripCount = Math.Clamp(value.AudioVisualizerStripCount, 2, 256),
            AppleMusicMeshPresetSlot = Math.Clamp(value.AppleMusicMeshPresetSlot, -1, 4),
            AppleMusicMeshFrameRateLimit = NormalizeFrameRate(value.AppleMusicMeshFrameRateLimit),
            AppleMusicMeshRenderScale = NormalizeScale(value.AppleMusicMeshRenderScale, .125, 1, .4),
            AppleMusicMeshRotationScale = NormalizeScale(value.AppleMusicMeshRotationScale, 0, 2, 1),
            AppleMusicMeshBassPulseScale = NormalizeScale(value.AppleMusicMeshBassPulseScale, 0, 2, .2),
            AppleMusicMeshBlurScale = NormalizeScale(value.AppleMusicMeshBlurScale, 0, 3, 1.6)
        });
        settings.Register(nameof(LanguagePreferences), new LanguagePreferences(), value => value with
        {
            Language = Enum.IsDefined(value.Language) ? value.Language : LanguagePreference.System
        });
        static LyricsPreferences NormalizeLyrics(LyricsPreferences value) => value with
        {
            FontSize = double.IsFinite(value.FontSize) ? Math.Clamp(value.FontSize, 16, 100) : 24,
            Alignment = Enum.IsDefined(value.Alignment) ? value.Alignment : LyricAlignment.Center,
            AnimationStyle = Math.Max(0, value.AnimationStyle),
            LyricFontFamilies = value.LyricFontFamilies ?? ""
        };
        settings.Register(nameof(LyricsPreferences), new LyricsPreferences(), NormalizeLyrics);
        settings.Register(nameof(LyricEffectsPreferences), new LyricEffectsPreferences(), value =>
            value.Display is null ? value : value with { Display = NormalizeLyrics(value.Display) });
        settings.Register(nameof(DesktopLyricsPreferences), new DesktopLyricsPreferences(), value => value.NormalizeFont() with
        {
            LineCount = Math.Clamp(value.LineCount, 1, 2),
            ToolbarSize = DesktopLyricsPreferences.NormalizeToolbarSize(value.ToolbarSize),
            WindowWidth = double.IsFinite(value.WindowWidth) ? Math.Clamp(value.WindowWidth, 48, 3000) : 760,
            WindowHeight = double.IsFinite(value.WindowHeight) ? Math.Clamp(value.WindowHeight, 48, 3000) : 300,
            DisplayMode = Enum.IsDefined(value.DisplayMode) ? value.DisplayMode : LyricDisplayMode.Horizontal,
            LyricFontFamilies = value.LyricFontFamilies ?? ""
        });
        settings.Register(nameof(KeyboardShortcutPreferences), new KeyboardShortcutPreferences(),
            value => value with { Bindings = NormalizeBindings(value.Bindings) });
    }

    private static IReadOnlyDictionary<string, string> NormalizeBindings(
        IReadOnlyDictionary<string, string>? bindings)
    {
        var result = new Dictionary<string, string>();
        if (bindings is null) return result;
        foreach (var (id, value) in bindings)
        {
            if (string.IsNullOrEmpty(value))
            {
                // Empty records an explicit "disabled" choice.
                result[id] = "";
                continue;
            }

            try
            {
                _ = KeyGesture.Parse(value);
                result[id] = value;
            }
            catch (FormatException)
            {
                // Drop entries that no longer parse instead of failing startup.
            }
            catch (ArgumentException)
            {
                // Drop entries that no longer parse instead of failing startup.
            }
        }

        return result;
    }

    private static string? NormalizeOptionalPath(string? path)
    {
        return string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path);
    }

    private static int NormalizeFrameRate(int value)
    {
        return value is -1 or 30 or 60 or 120 or 144 or 240 ? value : 120;
    }

    private static double NormalizeScale(double value, double minimum, double maximum, double fallback)
    {
        return double.IsFinite(value) ? Math.Clamp(value, minimum, maximum) : fallback;
    }
}
