using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Music;
using LemonNeo.Desktop.Resources.Themes;
using LemonNeo.Desktop.ViewModels.Accounts;

namespace LemonNeo.Desktop.Services;

/// <summary>A new instance identifies each login, including re-login to the same user id.</summary>
public sealed partial class DiscoveryAccount : ObservableObject, IDisposable
{
    private readonly LocalizationService _text;
    private readonly DesktopNavigation _navigation;
    private readonly string? _userId;
    private readonly CancellationTokenSource _session = new();
    [ObservableProperty] private bool _isSelected;

    internal DiscoveryAccount(IDiscoveryProvider provider, DesktopNavigation navigation, DesktopContext context)
    {
        Provider = provider;
        _userId = provider.State.UserId;
        _navigation = navigation;
        _text = context.Text;
        Theme = new DiscoveryTheme(provider.Id);
        var color = Theme.Accent.Color;
        Tint = new SolidColorBrush(Color.FromArgb(38, color.R, color.G, color.B));
        Token = _session.Token;
        if (!string.IsNullOrWhiteSpace(_userId) && provider is IListeningHistoryProvider or IRadioFeedbackProvider)
            Feedback = new AccountFeedback(context, this, _userId);
        _text.Changed += LanguageChanged;
    }

    public IDiscoveryProvider Provider { get; }
    internal AccountFeedback? Feedback { get; }
    internal DiscoveryTheme Theme { get; }
    public SolidColorBrush Accent => Theme.Accent;
    public IBrush Tint { get; }
    public string Name => Provider.Id switch
    {
        MusicIdNamespaces.KugouMusic => _text[LanguageManager.Keys.SourceKugou],
        MusicIdNamespaces.NeteaseMusic => _text[LanguageManager.Keys.SourceNetease],
        MusicIdNamespaces.QQMusic => _text[LanguageManager.Keys.SourceQQMusic],
        _ => Provider.Descriptor.Name
    };
    internal CancellationToken Token { get; }
    internal bool IsValid => !Token.IsCancellationRequested && Provider.State is { IsAuthenticated: true } state &&
                             state.UserId == _userId;

    [RelayCommand]
    private Task OpenAsync() => _navigation.OpenDiscoveryAsync(this);

    private void LanguageChanged(object? sender, EventArgs args) => OnPropertyChanged(nameof(Name));

    public void Dispose()
    {
        _text.Changed -= LanguageChanged;
        _session.Cancel();
        Feedback?.Dispose();
        _session.Dispose();
    }
}
