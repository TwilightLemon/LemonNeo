using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Desktop.Config;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Accounts;
using LemonNeo.Desktop.Views.Accounts;
using Xunit;

namespace LemonNeo.Desktop.Tests;

[Collection("Avalonia")]
public sealed class QrCodeLoginTests
{
    [Fact]
    public async Task DialogUsesLocalizedInstructionsAndDisposesSupersededAttempts()
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(App));
        await session.Dispatch<bool>(async () =>
        {
            using var text = new LocalizationService();
            var provider = new Provider();
            var preference = text.Preference;
            try
            {
                foreach (var (language, refresh) in new[]
                         {
                             (LanguagePreference.Chinese, "刷新二维码"), (LanguagePreference.English, "Refresh code")
                         })
                {
                    text.Apply(language);
                    await using var model = new QrCodeLoginViewModel(provider, text, default);
                    var dialog = new QrCodeLoginWindow { DataContext = model };
                    dialog.Show();
                    try
                    {
                        Assert.Contains("Scanner", model.Instruction);
                        Assert.Contains(dialog.GetVisualDescendants().OfType<Button>(),
                            button => Equals(button.Content, refresh));
                        model.RefreshCodeCommand.Execute(null);
                        Assert.True(model.HasCode, model.Status);
                        var image = Assert.Single(dialog.GetVisualDescendants().OfType<Image>());
                        Assert.Same(model.Code, image.Source);
                        Assert.True(image.IsEffectivelyVisible);
                        var first = Assert.IsType<Attempt>(provider.Active);
                        model.RefreshCodeCommand.Execute(null);
                        await first.Closed.Task.WaitAsync(TimeSpan.FromSeconds(2));
                    }
                    finally
                    {
                        dialog.Close();
                    }
                }
                Assert.True(provider.Active!.Closed.Task.IsCompletedSuccessfully);
            }
            finally
            {
                text.Apply(preference);
            }
            return true;
        }, CancellationToken.None);
    }

    [Fact]
    public async Task NetworkRetryKeepsTheDisplayedCodeAndCompletesTheSameAttempt()
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(App));
        await session.Dispatch<bool>(async () =>
        {
            using var text = new LocalizationService();
            var provider = new Provider { LoadFailures = 1 };
            var checks = 0;
            provider.Check = () => ++checks switch
            {
                1 => QrCodeLoginStatus.Scanned,
                2 => throw new QrCodeLoginException(QrCodeLoginFailure.Network),
                _ => QrCodeLoginStatus.Authenticated
            };
            await using var model = new QrCodeLoginViewModel(provider, text, default, TimeSpan.FromMilliseconds(10));
            var signedIn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var messages = new List<string>();
            var images = new List<object?>();
            model.Authenticated += () => signedIn.TrySetResult();
            model.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(model.Status)) messages.Add(model.Status);
                if (args.PropertyName == nameof(model.Code)) images.Add(model.Code);
            };
            model.RefreshCodeCommand.Execute(null);
            await signedIn.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(2, provider.Requests);
            Assert.Same(model.Code, Assert.Single(images));
            Assert.Contains(text[LanguageManager.Keys.QrConfirm], messages);
            Assert.Equal(2, messages.Count(message => message == text[LanguageManager.Keys.QrReconnecting]));
            Assert.Equal(3, checks);
            return true;
        }, CancellationToken.None);
    }

    [Fact]
    public async Task PermanentFailuresStopPollingAndShowTheCorrectStage()
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(App));
        await session.Dispatch<bool>(async () =>
        {
            using var text = new LocalizationService();
            var provider = new Provider { LoadFailures = 2 };
            await using var model = new QrCodeLoginViewModel(provider, text, default, TimeSpan.FromMilliseconds(10));
            var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            model.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(model.IsLoading) && !model.IsLoading) failed.TrySetResult();
            };
            model.RefreshCodeCommand.Execute(null);
            await failed.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(text[LanguageManager.Keys.QrLoadNetwork], model.Status);
            Assert.False(model.HasCode);
            var checks = 0;
            provider.Check = () =>
            {
                checks++;
                throw new QrCodeLoginException(QrCodeLoginFailure.IncompleteAccount);
            };
            model.RefreshCodeCommand.Execute(null);
            await provider.Active!.Closed.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(text[LanguageManager.Keys.QrIncompleteAccount], model.Status);
            Assert.False(model.HasCode);
            Assert.Equal(1, checks);
            return true;
        }, CancellationToken.None);
    }

    private sealed class Provider : IQrCodeAuthenticationProvider
    {
        public string ScannerName => "Scanner";
        public AuthenticationState State => new(false);
        public Attempt? Active { get; private set; }
        public int LoadFailures { get; init; }
        public int Requests { get; private set; }
        public Func<QrCodeLoginStatus> Check { get; set; } = () => QrCodeLoginStatus.Waiting;

        public Task<IQrCodeLoginSession> BeginQrCodeLoginAsync(CancellationToken cancellationToken = default)
        {
            if (++Requests <= LoadFailures) throw new QrCodeLoginException(QrCodeLoginFailure.Network);
            Active = new Attempt(Check);
            return Task.FromResult<IQrCodeLoginSession>(Active);
        }

        public Task<IReadOnlyList<AuthMethod>> GetAvailableMethodsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AuthMethod>>([AuthMethod.QrCode]);
        public Task<AuthenticationState> AuthenticateAsync(AuthenticationRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task SignOutAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class Attempt(Func<QrCodeLoginStatus> check) : IQrCodeLoginSession
    {
        public ReadOnlyMemory<byte> Image { get; } = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jRZkAAAAASUVORK5CYII=");
        public TaskCompletionSource Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<QrCodeLoginStatus> CheckAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(check());

        public ValueTask DisposeAsync()
        {
            Closed.TrySetResult();
            return ValueTask.CompletedTask;
        }
    }
}
