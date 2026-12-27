using LemonNeo.Desktop.Controls.Navigation;
using LemonNeo.Desktop.ViewModels.Shared;

namespace LemonNeo.Desktop.Services;

internal readonly record struct PageKey(string Route, Guid? Playlist = null, DiscoveryAccount? Account = null);

internal sealed record NavigationEntry(PageKey Key, PageViewModel? Transient = null,
    object? ModelState = null, PageViewState? ViewState = null);

internal enum NavigationDirection { New, Back, Forward }

/// <summary>One timeline with a cursor. Revisits start from the last snapshot, then evolve independently.</summary>
internal sealed class NavigationHistory(Action<PageViewModel> retire)
{
    private const int Capacity = 20;
    private readonly List<NavigationEntry> _entries = [new(new(DesktopRoutes.Library))];
    private readonly List<NavigationEntry> _recent = [];
    private int _index;

    public NavigationEntry Current => _entries[_index];
    public int Count => Math.Max(0, _entries.Count - 1);
    public NavigationEntry? Back => _index > 0 ? _entries[_index - 1] : null;
    public NavigationEntry? Forward => _index + 1 < _entries.Count ? _entries[_index + 1] : null;

    public NavigationEntry? Visit(PageKey key) => Current.Transient is null && Current.Key == key ? null :
        _recent.Find(entry => entry.Key == key) ?? new NavigationEntry(key);

    public void Commit(NavigationDirection direction, NavigationEntry destination, object? model, PageViewState view)
    {
        var snapshot = Current with { ModelState = model, ViewState = view };
        _entries[_index] = snapshot;
        if (snapshot.Transient is null)
        {
            _recent.RemoveAll(entry => entry.Key == snapshot.Key);
            _recent.Add(snapshot);
            if (_recent.Count > Capacity) _recent.RemoveAt(0);
        }

        switch (direction)
        {
            case NavigationDirection.Back:
                _index--;
                break;
            case NavigationDirection.Forward:
                _index++;
                break;
            case NavigationDirection.New:
                while (_entries.Count > _index + 1) RemoveAt(_entries.Count - 1);
                _entries.Add(destination);
                _index++;
                if (_index > Capacity) RemoveAt(0);
                break;
        }
    }

    public void RemoveMissingPlaylists(HashSet<Guid> ids)
    {
        bool Missing(NavigationEntry entry) => entry.Key.Playlist is { } id && !ids.Contains(id);
        _recent.RemoveAll(Missing);
        for (var i = _entries.Count - 1; i >= 0; i--)
            if (i != _index && Missing(_entries[i])) RemoveAt(i);
    }

    public void RemoveAccount(DiscoveryAccount account)
    {
        _recent.RemoveAll(entry => entry.Key.Account == account);
        for (var i = _entries.Count - 1; i >= 0; i--)
            if (i != _index && _entries[i].Key.Account == account) RemoveAt(i);

        // Returning from an expired session can leave the library on both sides of the removed visits.
        if (Current.Key.Route == DesktopRoutes.Library && Back?.Key == Current.Key) RemoveAt(_index - 1);
    }

    private void RemoveAt(int index)
    {
        var removed = _entries[index];
        _entries.RemoveAt(index);
        if (index < _index) _index--;
        // Editors and catalog details each belong to exactly one visit.
        if (removed.Transient is { } page)
        {
            if (removed.Key.Account?.Token.IsCancellationRequested == true) page.CancelOperationCommand.Execute(null);
            retire(page);
        }
    }

    public void Clear()
    {
        _entries.Clear();
        _recent.Clear();
        _index = 0;
    }
}
