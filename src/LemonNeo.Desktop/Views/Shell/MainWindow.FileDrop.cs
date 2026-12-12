using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using LemonNeo.Application.Library;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Library;
using LemonNeo.Desktop.ViewModels.Shell;
using LemonNeo.Desktop.Views.Library;

namespace LemonNeo.Desktop.Views.Shell;

public partial class MainWindow
{
    private sealed record FileDrop(IDataTransfer Transfer, List<string> Files, List<string> Folders, bool HasAudio);

    private FileDrop? _fileDrop;
    private LibraryView? _dropView;
    private bool _dragInside;

    private void AttachFileDrop()
    {
        DragDrop.AddDragEnterHandler(this, OnFileDrag);
        DragDrop.AddDragOverHandler(this, OnFileDrag);
        DragDrop.AddDropHandler(this, OnFileDrag);
        DragDrop.AddDragLeaveHandler(this, (_, _) =>
        {
            // Avalonia also sends leave/enter pairs when crossing child controls.
            _dragInside = false;
            Dispatcher.UIThread.Post(() =>
            {
                if (!_dragInside) ClearFileDrop();
            });
        });
        Closed += (_, _) => ClearFileDrop();
    }

    private static FileDrop ReadFileDrop(IDataTransfer transfer, FolderImportService importer)
    {
        var files = new List<string>();
        var folders = new List<string>();
        foreach (var item in transfer.TryGetFiles() ?? [])
        {
            if (item.TryGetLocalPath() is not { } path) continue;
            if (item is IStorageFolder) folders.Add(path);
            else if (item is IStorageFile) files.Add(path);
        }
        return new(transfer, files, folders, files.Any(importer.IsSupportedFile));
    }

    private async void OnFileDrag(object? sender, DragEventArgs args)
    {
        var canCopy = args.DragEffects.HasFlag(DragDropEffects.Copy);
        args.DragEffects = DragDropEffects.None;
        if (!canCopy || DataContext is not MainViewModel { CanInteract: true, Navigation.IsNavigating: false } vm ||
            vm.Navigation.Current is LibraryViewModel { IsLibrary: true, CanInteract: false })
        {
            ClearFileDrop();
            return;
        }

        if (_fileDrop?.Transfer != args.DataTransfer)
        {
            ClearFileDrop();
            try
            {
                _fileDrop = ReadFileDrop(args.DataTransfer, vm.SharedContext.Host.Get<FolderImportService>());
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                                  or ArgumentException or System.Runtime.InteropServices.COMException)
            {
                // The source may have withdrawn its data during the drag.
                return;
            }
        }
        _dragInside = true;
        var drop = _fileDrop;
        if (!drop.HasAudio && drop.Folders.Count == 0)
        {
            if (args.RoutedEvent == DragDrop.DropEvent) ClearFileDrop();
            return;
        }

        args.DragEffects = DragDropEffects.Copy;
        args.Handled = true;
        var view = drop.HasAudio && vm.Navigation.Current is LibraryViewModel { CanEditPlaylist: true } &&
                   vm.Navigation.Host.NavigationStack.LastOrDefault() is ContentPage { Content: LibraryView library }
            ? library : null;
        if (_dropView != view) _dropView?.EndFileDrop();
        _dropView = view;
        var (itemId, after) = view?.PreviewFileDrop(args, PlaybackBar) ?? default;
        if (args.RoutedEvent == DragDrop.DropEvent)
        {
            ClearFileDrop();
            await vm.ImportDropAsync(drop.Files, drop.Folders, itemId, after,
                (name, existing, tracks) => ReviewIncomingAsync(vm, name, existing, tracks));
            return;
        }

        DropFoldersHint.IsVisible = drop.Folders.Count > 0;
        DropTracksHint.IsVisible = drop.HasAudio;
        if (drop.HasAudio)
        {
            var text = vm.SharedContext.Text;
            var playlist = vm.FileDropPlaylist;
            var key = playlist is null ? LanguageManager.Keys.DropCreatePlaylist :
                itemId is null ? LanguageManager.Keys.DropTracksAtStart : LanguageManager.Keys.DropTracks;
            DropTracksLabel.Text = text.Format(key, playlist?.Name ?? text[LanguageManager.Keys.DefaultImportPlaylist]);
        }
        ShellRoot.Classes.Set("dropping", true);
    }

    private void ClearFileDrop()
    {
        _dragInside = false;
        _fileDrop = null;
        _dropView?.EndFileDrop();
        _dropView = null;
        ShellRoot.Classes.Set("dropping", false);
    }
}
