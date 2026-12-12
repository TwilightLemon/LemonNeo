namespace LemonNeo.Desktop.Controls.Playback;

/// <summary>The logarithmic frequency axis shared by the spectrum and EQ response.</summary>
internal static class FrequencyAxis
{
    public const double LowHz = 20;
    public const double HighHz = 20000;
    public static double Position(double hertz) => Math.Log(hertz / LowHz, HighHz / LowHz);
    public static double Hertz(double position) => LowHz * Math.Pow(HighHz / LowHz, position);
}
