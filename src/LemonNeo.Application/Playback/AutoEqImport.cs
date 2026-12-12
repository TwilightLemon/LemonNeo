using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using LemonNeo.Core.Playback;

namespace LemonNeo.Application.Playback;

/// <summary>AutoEq's Equalizer APO ParametricEQ text export, using invariant units.</summary>
public static partial class AutoEqImport
{
    [GeneratedRegex(@"^Preamp:\s*([+-]?[\d.]+)\s*dB$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PreampLine();

    [GeneratedRegex(@"^Filter\s*\d*\s*:\s*ON\s+(PK|LSC?|HSC?)\s+Fc\s+([\d.]+)\s*Hz\s+Gain\s+([+-]?[\d.]+)\s*dB\s+Q\s+([\d.]+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FilterLine();

    [GeneratedRegex(@"^Filter\s*\d*\s*:\s*OFF\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DisabledLine();

    public static HeadphoneCorrection Parse(string name, string text)
    {
        var filters = ImmutableArray.CreateBuilder<EqBand>();
        double? preamp = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Split('#', 2)[0].Trim();
            if (line.Length == 0 || DisabledLine().IsMatch(line)) continue;
            var gain = PreampLine().Match(line);
            if (gain.Success && preamp is null)
            {
                preamp = Number(gain, 1);
                continue;
            }
            var filter = FilterLine().Match(line);
            if (!filter.Success || filters.Count >= EqBand.MaximumBands) throw new FormatException();
            var kind = char.ToUpperInvariant(filter.Groups[1].Value[0]) switch
            {
                'L' => EqFilter.LowShelf, 'H' => EqFilter.HighShelf, _ => EqFilter.Peak
            };
            filters.Add(new(Number(filter, 2), Number(filter, 3), Number(filter, 4), kind));
        }
        var result = new HeadphoneCorrection(name, filters.ToImmutable(), preamp ?? 0);
        return result.Normalize() ?? throw new FormatException();
    }

    private static double Number(Match match, int group) =>
        double.Parse(match.Groups[group].Value, NumberStyles.Float, CultureInfo.InvariantCulture);
}
