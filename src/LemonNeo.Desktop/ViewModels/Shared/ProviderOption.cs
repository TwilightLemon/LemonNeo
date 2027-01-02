using LemonNeo.Abstractions.Providers;

namespace LemonNeo.Desktop.ViewModels.Shared;

public sealed record ProviderOption(string? Id, string Name, ProviderIcon? Icon = null);
