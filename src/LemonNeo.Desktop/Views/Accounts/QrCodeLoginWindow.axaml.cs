using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Accounts;

namespace LemonNeo.Desktop.Views.Accounts;

public partial class QrCodeLoginWindow : Window
{
    public QrCodeLoginWindow()
    {
        InitializeComponent();
    }

    internal async Task<bool> SignInAsync(Window owner, IQrCodeAuthenticationProvider provider,
        LocalizationService text, string serviceName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Title = text.Format(LanguageManager.Keys.WebLoginTitle, serviceName);
        await using var model = new QrCodeLoginViewModel(provider, text, cancellationToken);
        DataContext = model;
        model.Authenticated += () => Close(true);
        Opened += (_, _) => model.RefreshCodeCommand.Execute(null);
        using var registration = cancellationToken.Register(() => Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible) Close(false);
        }));
        return await ShowDialog<bool>(owner);
    }

    private void OnCancel(object? sender, RoutedEventArgs args) => Close(false);
}
