namespace LemonNeo.Desktop.ViewModels.Shared;

/// <summary>One user-driven continuation for the current page's visible scroll region.</summary>
public interface IPagedList
{
    bool CanLoadMore { get; }
    Task LoadMoreAsync();
}
