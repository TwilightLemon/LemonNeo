using CommunityToolkit.Mvvm.ComponentModel;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Desktop.Services;

namespace LemonNeo.Desktop.ViewModels.Metadata;

public sealed partial class MetadataSourceOption(string sourceNamespace, bool isSelected, IProviderRegistry providers)
    : ObservableObject
{
    [ObservableProperty] private bool _isSelected = isSelected;
    public string Namespace { get; } = sourceNamespace;
    public string Name => SourceNameResolver.Resolve(Namespace, providers);
    public string? Icon => SourceNameResolver.Icon(Namespace, providers);
    internal void RefreshName() => OnPropertyChanged(nameof(Name));
}
