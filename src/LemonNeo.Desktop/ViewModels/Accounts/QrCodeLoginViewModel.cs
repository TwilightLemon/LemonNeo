using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Desktop.Services;

namespace LemonNeo.Desktop.ViewModels.Accounts;

internal sealed partial class QrCodeLoginViewModel(IQrCodeAuthenticationProvider provider, LocalizationService text,
    CancellationToken cancellationToken, TimeSpan? pollInterval = null) : ObservableObject, IAsyncDisposable
{
    private readonly TimeSpan _interval = pollInterval ?? TimeSpan.FromSeconds(2);
    private CancellationTokenSource? _attempt;
    private Task _polling = Task.CompletedTask;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasCode))]
    private Bitmap? _code;

    [ObservableProperty] private string _status = "";
    [ObservableProperty] private bool _isLoading;

    public string Instruction => text.Format(LanguageManager.Keys.QrScanWith, provider.ScannerName);
    public bool HasCode => Code is not null;
    public event Action? Authenticated;

    [RelayCommand]
    private void RefreshCode()
    {
        _attempt?.Cancel();
        _attempt?.Dispose();
        _attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _polling = PollAsync(_polling, _attempt.Token);
    }

    private async Task PollAsync(Task previous, CancellationToken token)
    {
        ClearCode();
        IsLoading = true;
        Status = "";
        try
        {
            await previous;
            token.ThrowIfCancellationRequested();
            await using var session = await RetryNetworkAsync(provider.BeginQrCodeLoginAsync, 1, token);
            token.ThrowIfCancellationRequested();
            using var stream = new MemoryStream(session.Image.ToArray(), writable: false);
            Code = new Bitmap(stream);
            Status = "";
            IsLoading = false;
            while (true)
            {
                await Task.Delay(_interval, token);
                var status = await RetryNetworkAsync(session.CheckAsync, 3, token);
                token.ThrowIfCancellationRequested();
                switch (status)
                {
                    case QrCodeLoginStatus.Waiting:
                        Status = "";
                        break;
                    case QrCodeLoginStatus.Scanned:
                        Status = text[LanguageManager.Keys.QrConfirm];
                        break;
                    case QrCodeLoginStatus.Expired:
                        ClearCode();
                        Status = text[LanguageManager.Keys.QrExpired];
                        return;
                    case QrCodeLoginStatus.Authenticated:
                        Authenticated?.Invoke();
                        return;
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            if (token.IsCancellationRequested) return;
            Status = FailureMessage(error as QrCodeLoginException);
            ClearCode();
        }
        finally
        {
            if (!token.IsCancellationRequested) IsLoading = false;
        }
    }

    private async Task<T> RetryNetworkAsync<T>(Func<CancellationToken, Task<T>> request, int retries,
        CancellationToken token)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await request(token);
            }
            catch (QrCodeLoginException error) when (error.Reason == QrCodeLoginFailure.Network && attempt < retries)
            {
                token.ThrowIfCancellationRequested();
                Status = text[LanguageManager.Keys.QrReconnecting];
                await Task.Delay(_interval, token);
            }
        }
    }

    private string FailureMessage(QrCodeLoginException? error) => error?.Reason switch
    {
        QrCodeLoginFailure.Network => text[HasCode ? LanguageManager.Keys.QrCheckNetwork : LanguageManager.Keys.QrLoadNetwork],
        QrCodeLoginFailure.VerificationRequired => text[LanguageManager.Keys.QrVerification],
        QrCodeLoginFailure.Rejected => text.Format(LanguageManager.Keys.QrRejected, error.Code),
        QrCodeLoginFailure.IncompleteAccount => text[LanguageManager.Keys.QrIncompleteAccount],
        QrCodeLoginFailure.Storage => text[LanguageManager.Keys.QrStorageFailed],
        _ => text[HasCode ? LanguageManager.Keys.QrCheckFailed : LanguageManager.Keys.QrLoadFailed]
    };

    private void ClearCode()
    {
        var previous = Code;
        Code = null;
        previous?.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        _attempt?.Cancel();
        await _polling;
        _attempt?.Dispose();
        ClearCode();
    }
}
