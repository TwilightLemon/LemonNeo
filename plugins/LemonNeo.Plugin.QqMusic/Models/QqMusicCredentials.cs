namespace LemonNeo.Plugin.QqMusic;

internal sealed record QqMusicCredentials(string Cookie, string UserId, long Gtk, string MobileUid)
{
    public override string ToString() => nameof(QqMusicCredentials);
}
