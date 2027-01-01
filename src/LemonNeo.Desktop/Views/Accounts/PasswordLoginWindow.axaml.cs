using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Desktop.Services;

namespace LemonNeo.Desktop.Views.Accounts;

public partial class PasswordLoginWindow : Window
{
    private readonly IPasswordAuthenticationProvider _provider;
    private readonly LocalizationService _text;
    private CancellationToken _cancellation;
    private bool _waitingForCode;
    private bool _busy;

    public PasswordLoginWindow()
    {
        InitializeComponent();
        _provider = null!;
        _text = null!;
    }

    public PasswordLoginWindow(IPasswordAuthenticationProvider provider, LocalizationService text, string serviceName)
    {
        _provider = provider;
        _text = text;
        InitializeComponent();
        Title = text.Format(LanguageManager.Keys.WebLoginTitle, serviceName);
        Heading.Text = text[LanguageManager.Keys.PasswordLogin];
    }

    public async Task<AuthenticationState?> SignInAsync(Window owner, CancellationToken cancellationToken)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _cancellation = lifetime.Token;
        Closed += (_, _) => lifetime.Cancel();
        using var registration = cancellationToken.Register(() => Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible) Close(null);
        }));
        Opened += (_, _) => EmailInput.Focus();
        return await ShowDialog<AuthenticationState?>(owner);
    }

    private async void OnSubmit(object? sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (!_waitingForCode)
        {
            if (string.IsNullOrWhiteSpace(EmailInput.Text) || string.IsNullOrEmpty(PasswordInput.Text))
            {
                ShowError(_text[LanguageManager.Keys.PasswordLoginIncomplete]);
                return;
            }
        }
        else if (string.IsNullOrWhiteSpace(CodeInput.Text))
        {
            ShowError(_text[LanguageManager.Keys.VerificationCodeRequired]);
            return;
        }

        _busy = true;
        SubmitButton.IsEnabled = false;
        ErrorText.IsVisible = false;
        try
        {
            var result = _waitingForCode
                ? await _provider.ContinuePasswordSignInAsync(CodeInput.Text!.Trim(), _cancellation)
                : await _provider.BeginPasswordSignInAsync(EmailInput.Text!.Trim(), PasswordInput.Text!, _cancellation);
            if (result.State is { IsAuthenticated: true } state)
            {
                Close(state);
                return;
            }
            if (result.Challenge is { } challenge)
            {
                ShowChallenge(challenge);
                return;
            }
            ShowError(_text[LanguageManager.Keys.PasswordLoginFailed]);
        }
        catch (OperationCanceledException) when (_cancellation.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            ShowError(error.Message);
        }
        finally
        {
            _busy = false;
            SubmitButton.IsEnabled = true;
        }
    }

    private void ShowChallenge(PasswordSignInChallenge challenge)
    {
        _waitingForCode = true;
        CredentialsPanel.IsVisible = false;
        Intro.IsVisible = false;
        CodePanel.IsVisible = true;
        CodeMessage.Text = challenge.Destination is { Length: > 0 } destination
            ? _text.Format(LanguageManager.Keys.TwoFactorSms, destination)
            : _text[LanguageManager.Keys.TwoFactorPrompt];
        SubmitButton.Content = _text[LanguageManager.Keys.Verify];
        CodeInput.Focus();
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.IsVisible = true;
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
