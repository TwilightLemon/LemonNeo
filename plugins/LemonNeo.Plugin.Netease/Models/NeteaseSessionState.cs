namespace LemonNeo.Plugin.Netease;

internal sealed record NeteaseSessionState(string Cookie, DateTimeOffset NextRefresh, bool Verified = false)
{
    public override string ToString() => nameof(NeteaseSessionState);
}
