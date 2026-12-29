using CommunityToolkit.Mvvm.ComponentModel;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Application.Playback;
using LemonNeo.Core.Music;
using LemonNeo.Desktop.Config;
using LemonNeo.Desktop.Services;

namespace LemonNeo.Desktop.ViewModels.Accounts;

/// <summary>Lives for one sign-in, independently of the lifetime of the accounts page.</summary>
public sealed class AccountFeedback : ObservableObject, IDisposable
{
    private readonly DesktopContext _context;
    private readonly DiscoveryAccount _account;
    private AccountFeedbackOptions _options;
    private CancellationTokenSource? _listening;
    private long _enabledAt;
    private readonly List<Task> _reports = [];
    private bool _warned;

    internal AccountFeedback(DesktopContext context, DiscoveryAccount account, string userId)
    {
        _context = context;
        _account = account;
        _options = context.Settings.Get<FeedbackPreferences>().For(account.Provider.Id, userId);
        if (_options.Listening) EnableReporting();
    }

    public bool SupportsListening => _account.Provider is IListeningHistoryProvider;

    public bool Listening
    {
        get => _options.Listening;
        set
        {
            if (!SupportsListening || Listening == value || !_account.IsValid) return;
            Cancel(ref _listening);
            if (value) EnableReporting();
            Save(_options with { Listening = value });
            OnPropertyChanged();
        }
    }

    private CancellationTokenSource OpenSession() => CancellationTokenSource.CreateLinkedTokenSource(_account.Token);

    private void EnableReporting()
    {
        _enabledAt = Environment.TickCount64;
        _listening = OpenSession();
        _warned = false;
    }

    private void Save(AccountFeedbackOptions options)
    {
        _options = options;
        _context.Settings.Apply<FeedbackPreferences>(value => value.Update(options));
        _ = PersistAsync();
    }

    private async Task PersistAsync()
    {
        try { await _context.Host.Settings.SaveAsync(_account.Token); }
        catch (Exception)
        {
            if (_account.IsValid) Warn(LanguageManager.Keys.FeedbackSaveFailed);
        }
    }

    internal void Report(ListeningSegment segment)
    {
        _reports.RemoveAll(task => task.IsCompleted);
        if (_listening is null || segment.StartedAt < _enabledAt || !_account.IsValid ||
            _account.Provider is not IListeningHistoryProvider provider ||
            provider.PlaybackProviderId != segment.ProviderId ||
            provider.Id != segment.Record.Recording.Namespace || _reports.Count >= 4) return;
        _reports.Add(SendAsync(ct => provider.ReportListeningAsync(_options.UserId, segment.Record, ct), _listening.Token, false));
    }

    internal Task PendingAsync() => Task.WhenAll(_reports);

    internal void Dismiss(MusicItemId id)
    {
        _reports.RemoveAll(task => task.IsCompleted);
        if (_account.Provider is IRadioFeedbackProvider provider && id.ProviderId == provider.Id && _account.IsValid)
            _reports.Add(SendAsync(ct => provider.DismissRecommendationAsync(_options.UserId, id, ct), _account.Token, true));
    }

    private async Task SendAsync(Func<CancellationToken, Task> action, CancellationToken token, bool radio)
    {
        try { await Task.Run(() => action(token), token); }
        catch (Exception)
        {
            if (token.IsCancellationRequested || !_account.IsValid || (!radio && _warned)) return;
            if (!radio) _warned = true;
            Warn(radio ? LanguageManager.Keys.RadioDismissFailed : LanguageManager.Keys.ListeningFailed);
        }
    }

    private void Warn(Irihi.Lingua.LinguaKey key) =>
        _context.Notifications.Show(_context.Text.Format(key, _account.Name), NotificationLevel.Warning);

    private static void Cancel(ref CancellationTokenSource? source)
    {
        source?.Cancel();
        source?.Dispose();
        source = null;
    }

    public void Dispose() => Cancel(ref _listening);
}
