namespace LemonNeo.Desktop.ViewModels.Library;

/// <summary>Stable ranks for a single snapshot. Only the first and current pages retain UI rows.</summary>
internal sealed class HomeRanking(int count, Func<int, HomeRankingRow> create)
{
    private const int PageSize = 10;
    private HomeRankingRow[]? _first;
    private HomeRankingRow[]? _current;

    public int Page { get; private set; } = 1;
    public int PageCount => (count + PageSize - 1) / PageSize;
    public IReadOnlyList<HomeRankingRow> First => _first ??= Build(1);
    public IReadOnlyList<HomeRankingRow> Rows => Page == 1 ? First : _current ??= Build(Page);
    public HomeRankingRow? Leader => First.FirstOrDefault();
    public IEnumerable<HomeRankingRow> RunnersUp => Page == 1 ? Rows.Skip(1) : Rows;

    public bool MoveTo(int page)
    {
        if (page < 1 || page > PageCount || page == Page) return false;
        Page = page;
        _current = null;
        return true;
    }

    private HomeRankingRow[] Build(int page)
    {
        var start = (page - 1) * PageSize;
        return Enumerable.Range(start, Math.Min(PageSize, count - start)).Select(create).ToArray();
    }
}
