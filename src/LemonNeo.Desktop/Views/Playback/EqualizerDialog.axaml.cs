using Avalonia.Controls;
using Avalonia.Interactivity;
using LemonNeo.Desktop.ViewModels.Tools;

namespace LemonNeo.Desktop.Views.Playback;

public partial class EqualizerDialog : Window
{
    public EqualizerDialog() => InitializeComponent();
    private bool _saving;

    private void OnCancel(object? sender, RoutedEventArgs args) => Close();

    private async void OnDone(object? sender, RoutedEventArgs args)
    {
        if (_saving || DataContext is not ProfileEditorViewModel editor) return;
        _saving = true;
        IsEnabled = false;
        bool saved;
        try { saved = await editor.CommitAsync(); }
        finally
        {
            _saving = false;
            IsEnabled = true;
        }
        if (saved) Close();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_saving) e.Cancel = true;
    }
}
