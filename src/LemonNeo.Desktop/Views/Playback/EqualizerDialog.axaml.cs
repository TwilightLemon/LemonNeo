using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Tools;

namespace LemonNeo.Desktop.Views.Playback;

public partial class EqualizerDialog : Window
{
    public EqualizerDialog() => InitializeComponent();
    private bool _saving;

    private async void OnImport(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not ProfileEditorViewModel editor) return;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = LanguageManager.GetCurrentValue(LanguageManager.Keys.AutoEqImport),
                FileTypeFilter = [FilePickerFileTypes.TextPlain]
            });
            using var file = files.FirstOrDefault();
            if (file is null) return;
            await using var stream = await file.OpenReadAsync();
            using var reader = new StreamReader(stream);
            var buffer = new char[65537];
            var count = await reader.ReadBlockAsync(buffer.AsMemory());
            if (count == buffer.Length) { editor.ImportFailed(); return; }
            if (IsVisible) editor.ImportCorrection(Path.GetFileNameWithoutExtension(file.Name), new string(buffer, 0, count));
        }
        catch (Exception) { editor.ImportFailed(); }
    }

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
