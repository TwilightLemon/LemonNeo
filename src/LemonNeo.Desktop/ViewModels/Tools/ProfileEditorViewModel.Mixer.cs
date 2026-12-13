using System.Collections.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LemonNeo.Application.Playback;
using LemonNeo.Core.Playback;
using LemonNeo.Desktop.Services;
using Keys = LemonNeo.Desktop.Services.LanguageManager.Keys;

namespace LemonNeo.Desktop.ViewModels.Tools;

public sealed partial class ProfileEditorViewModel
{
    private string? _outputKey;
    [ObservableProperty] private string _deviceName = "";
    [ObservableProperty] private HeadphoneCorrection? _correction;
    [ObservableProperty] private IReadOnlyList<string> _bandOptions = [];
    [ObservableProperty] private decimal _effectivePreamp;
    public bool HasOutput => _outputKey != null;
    public bool CanEditCorrection => EffectsEnabled && HasOutput;
    public bool HasCorrection => Correction != null;
    public bool ShowCombined => EffectsEnabled && Correction is { Enabled: true, Strength: > 0 };
    public bool Parametric => _profile.Parametric;
    public bool CanAddBand => Parametric && _profile.Bands.Length < EqBand.MaximumBands;
    public bool CanRemoveBand => Parametric && _profile.Bands.Length > 1;
    public IReadOnlyList<string> EqModes => [_context.Text[Keys.GraphicEq], _context.Text[Keys.ParametricEq]];
    public IReadOnlyList<string> FilterNames => [_context.Text[Keys.PeakFilter], _context.Text[Keys.LowShelf], _context.Text[Keys.HighShelf]];
    public IReadOnlyList<string> CrossfeedNames => [_context.Text[Keys.Off], _context.Text[Keys.MixerLight],
        _context.Text[Keys.MixerNatural], _context.Text[Keys.MixerStrong]];
    public IReadOnlyList<string> CompressionNames => [_context.Text[Keys.Off], _context.Text[Keys.MixerLight], _context.Text[Keys.MixerNight]];

    public int EqMode
    {
        get => Parametric ? 1 : 0;
        set
        {
            if (_reading || value is < 0 or > 1 || value == EqMode) return;
            var bands = _profile.Bands;
            if (value == 1 && bands.IsEmpty)
            {
                bands = [.. CurveGains.Select((gain, i) => new EqBand(DecodeProfile.BandFrequencies[i], gain,
                    EqualizerResponse.QualityFactor)).Where(b => b.Gain != 0)];
                if (bands.IsEmpty) bands = [new(1000, 0, 1)];
            }
            Write(_profile with { Parametric = value == 1, Bands = bands });
        }
    }

    public ImmutableArray<EqBand> ParametricBands
    {
        get => Parametric ? _profile.Bands : [];
        set
        {
            if (Parametric && !value.IsDefaultOrEmpty && !value.SequenceEqual(_profile.Bands))
                Write(_profile with { Bands = value });
        }
    }

    private EqBand CurrentBand => Parametric && (uint)SelectedBandIndex < _profile.Bands.Length
        ? _profile.Bands[SelectedBandIndex] : new(1000, 0, 1);

    public int FilterIndex
    {
        get => (int)CurrentBand.Filter;
        set { if (value is >= 0 and <= 2) ChangeBand(CurrentBand with { Filter = (EqFilter)value }); }
    }

    public decimal? BandFrequency
    {
        get => (decimal)CurrentBand.Frequency;
        set { if (value is >= 20 and <= 20000) ChangeBand(CurrentBand with { Frequency = (double)value }); }
    }

    public decimal? BandQ
    {
        get => (decimal)CurrentBand.Q;
        set { if (value is >= .1m and <= 20) ChangeBand(CurrentBand with { Q = (double)value }); }
    }

    private void ChangeBand(EqBand next)
    {
        if (Parametric && (uint)SelectedBandIndex < _profile.Bands.Length && next != CurrentBand)
            ParametricBands = _profile.Bands.SetItem(SelectedBandIndex, next);
    }

    [RelayCommand]
    private void AddBand()
    {
        if (!CanAddBand) return;
        var hz = Enumerable.Range(0, 121).Select(i => Math.Round(20 * Math.Pow(1000, i / 120d)))
            .MaxBy(f => _profile.Bands.Min(b => Math.Abs(Math.Log(b.Frequency / f))));
        ParametricBands = _profile.Bands.Add(new(hz, 0, 1));
        SelectedBandIndex = _profile.Bands.Length - 1;
    }

    [RelayCommand]
    private void RemoveBand()
    {
        if (CanRemoveBand && (uint)SelectedBandIndex < _profile.Bands.Length)
            ParametricBands = _profile.Bands.RemoveAt(SelectedBandIndex);
    }

    [RelayCommand]
    private void ResetEffects() => Write(_profile with
    {
        AutoPreamp = true, PreampDb = 0, WidthPercent = 100,
        Compression = CompressionMode.Off, Crossfeed = CrossfeedLevel.Off
    });

    public bool AutoPreamp
    {
        get => _profile.AutoPreamp;
        set { if (value != AutoPreamp) Write(_profile with { AutoPreamp = value }); }
    }

    public decimal? Preamp
    {
        get => (decimal)_profile.PreampDb;
        set { if (!AutoPreamp && value is >= -30 and <= 12) Write(_profile with { PreampDb = (double)value }); }
    }

    public decimal? WidthPercent
    {
        get => _profile.WidthPercent;
        set { if (value is >= 0 and <= 150) Write(_profile with { WidthPercent = (int)value }); }
    }

    public int CrossfeedIndex
    {
        get => (int)_profile.Crossfeed;
        set { if (value is >= 0 and <= 3) Write(_profile with { Crossfeed = (CrossfeedLevel)value }); }
    }

    public int CompressionIndex
    {
        get => (int)_profile.Compression;
        set { if (value is >= 0 and <= 2) Write(_profile with { Compression = (CompressionMode)value }); }
    }

    internal void SetOutput(string? key, string label)
    {
        DeviceName = label;
        if (_outputKey == key) return;
        _outputKey = key;
        OnPropertyChanged(nameof(HasOutput));
        OnPropertyChanged(nameof(CanEditCorrection));
        RefreshValues();
    }

    public bool CorrectionEnabled
    {
        get => Correction?.Enabled == true;
        set { if (Correction != null && value != Correction.Enabled) SetCorrection(Correction with { Enabled = value }); }
    }

    public decimal? CorrectionStrength
    {
        get => Correction?.Strength ?? 100;
        set
        {
            if (Correction != null && value is >= 0 and <= 100 && value != Correction.Strength)
                SetCorrection(Correction with { Strength = (int)value });
        }
    }

    internal void ImportCorrection(string name, string text)
    {
        try { SetCorrection(AutoEqImport.Parse(name, text)); }
        catch (FormatException) { ImportFailed(); }
    }

    internal void ImportFailed() => EqualizerNotifications.Show(_context.Text[Keys.AutoEqInvalid], NotificationLevel.Error);

    [RelayCommand]
    private void ClearCorrection() => SetCorrection(null);

    private void SetCorrection(HeadphoneCorrection? correction)
    {
        if (!_dialogOpen || _reading || !EffectsEnabled || _outputKey is null) return;
        var current = _draft.Corrections ?? _settings.Get<DecodePreferences>().Corrections;
        Preview(_draft with
        {
            Corrections = correction == null ? current.Remove(_outputKey) : current.SetItem(_outputKey, correction)
        });
    }

    private void RefreshBand()
    {
        OnPropertyChanged(nameof(SelectedGain));
        OnPropertyChanged(nameof(BandQ));
        OnPropertyChanged(nameof(BandFrequency));
        OnPropertyChanged(nameof(FilterIndex));
    }

    [ObservableProperty] private bool _stereo = true;
    partial void OnStereoChanged(bool value) => RefreshPreamp();
    partial void OnPreviewSampleRateChanged(int value) => RefreshPreamp();

    private void RefreshPreamp()
    {
        var profile = _profile with { Correction = Correction, WidthPercent = Stereo ? _profile.WidthPercent : 100 };
        EffectivePreamp = (decimal)Math.Round(new EqualizerResponse(profile, PreviewSampleRate).PreampDb(), 2);
        OnPropertyChanged(nameof(Preamp));
    }

    private void RefreshMixer(DecodePreferences prefs)
    {
        Correction = _outputKey is null ? null : (_draft.Corrections ?? prefs.Corrections).GetValueOrDefault(_outputKey);
        var index = SelectedBandIndex;
        if (!Parametric) BandOptions = FrequencyLabels;
        else
        {
            var labels = _profile.Bands.Select((band, i) => $"#{i + 1} · {band.Frequency:0} Hz").ToArray();
            if (!BandOptions.SequenceEqual(labels)) BandOptions = labels;
        }
        SelectedBandIndex = Math.Clamp(index, 0, BandOptions.Count - 1);
        foreach (var key in new[] { nameof(Parametric), nameof(ParametricBands), nameof(EqMode), nameof(CanAddBand),
            nameof(CanRemoveBand), nameof(AutoPreamp), nameof(WidthPercent), nameof(CrossfeedIndex),
            nameof(CompressionIndex), nameof(HasCorrection), nameof(ShowCombined), nameof(CanEditCorrection),
            nameof(CorrectionEnabled), nameof(CorrectionStrength) })
            OnPropertyChanged(key);
        RefreshBand();
        RefreshPreamp();
    }
}
