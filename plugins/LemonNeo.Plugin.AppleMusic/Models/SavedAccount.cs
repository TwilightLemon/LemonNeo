namespace LemonNeo.Plugin.AppleMusic;

internal sealed record SavedAccount(string UserToken, string Storefront, string? Name, string? ProfileId, Uri? Avatar)
{
    public override string ToString() => "[Apple Music account]";
}
