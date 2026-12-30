using CommunityToolkit.Mvvm.ComponentModel;
using LemonNeo.Core.Library;
using LemonNeo.Desktop.Services;

namespace LemonNeo.Desktop.ViewModels.Library;

public sealed record PlaylistDestination(string? ProviderId, string Name, bool IsOnline);

public sealed partial class PlaylistDialogViewModel : ObservableObject
{
    [ObservableProperty] private string? _description;
    [ObservableProperty] private bool _synchronize;
    [ObservableProperty] private string? _artworkError;

    private readonly Playlist? _playlist;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasArtwork), nameof(PreviewArtworkUri))]
    private Uri? _artworkUri;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanSave))]
    private bool _isChoosingArtwork;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasFolder))]
    private string? _folderPath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLocalDestination), nameof(CanSave))]
    private PlaylistDestination? _selectedDestination;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanSave))]
    private string _name = "";

    public PlaylistDialogViewModel(Playlist? playlist = null, ArtworkService? artworkLoader = null,
        Uri? artworkUri = null, bool canEditDetails = true, IReadOnlyList<PlaylistDestination>? destinations = null,
        bool canEditArtwork = true)
    {
        _playlist = playlist;
        IsNew = playlist is null;
        ArtworkLoader = artworkLoader;
        ArtworkUri = artworkUri;
        CanEditDetails = canEditDetails;
        Destinations = destinations is { Count: > 0 } ? destinations : [new(null, "", false)];
        _selectedDestination = IsNew ? Destinations[0] : null;
        CanEditArtwork = canEditArtwork;
        Name = playlist?.Name ?? "";
        Description = playlist?.Description;
    }

    public bool IsNew { get; }
    public bool CanEditDetails { get; }
    public bool CanEditArtwork { get; }
    public IReadOnlyList<PlaylistDestination> Destinations { get; }
    public bool HasDestinationChoice => IsNew && Destinations.Count > 1;
    public bool IsLocalDestination => IsNew && SelectedDestination?.IsOnline != true;
    public bool ShowArtworkEditor => !IsNew && CanEditArtwork;
    public ArtworkService? ArtworkLoader { get; }
    public bool HasArtwork => ArtworkUri is not null;
    public Uri? PreviewArtworkUri => ArtworkUri ?? PlaylistArtworkFiles.FirstTrackArtwork(_playlist);
    public bool ArtworkChanged { get; private set; }
    public bool CanSave => !IsChoosingArtwork && !string.IsNullOrWhiteSpace(Name) &&
                           (!IsNew || SelectedDestination is not null);
    public bool HasFolder => FolderPath is not null;

    partial void OnSelectedDestinationChanged(PlaylistDestination? value)
    {
        if (value?.IsOnline != true) return;
        FolderPath = null;
        Synchronize = false;
    }

    public void SetArtwork(Uri? file)
    {
        ArtworkUri = file;
        ArtworkChanged = true;
        ArtworkError = null;
    }

    public void SelectFolder(string directoryPath)
    {
        if (!IsNew) return;
        var folder = new DirectoryInfo(directoryPath);
        FolderPath = folder.FullName;
        SelectedDestination = Destinations.FirstOrDefault(item => !item.IsOnline) ?? Destinations[0];
        Name = string.IsNullOrEmpty(folder.Name) ? folder.FullName : folder.Name;
    }
}
