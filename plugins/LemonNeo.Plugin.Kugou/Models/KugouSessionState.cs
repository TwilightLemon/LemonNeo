using System.Text.Json;
using LemonNeo.Abstractions.Providers;

namespace LemonNeo.Plugin.Kugou;

internal sealed record KugouSessionState(string UserId, string Token, string Mid, string? T1)
{
    public override string ToString() => nameof(KugouSessionState);

    public static (KugouSessionState, AccountSettings) ReadAuthorization(JsonElement data, string mid)
    {
        var profile = data.Field("userinfo", "user_info", "profile");
        var account = data.Field("account");
        var id = UserIdOf(data) ?? UserIdOf(account) ?? UserIdOf(profile);
        var token = data.Text("token") ?? account.Text("token") ?? profile.Text("token");
        if (id is null || !KugouTrackMapper.ValidId(id) || token is null ||
            UserIdOf(profile) is { } profileId && profileId != id ||
            UserIdOf(account) is { } accountId && accountId != id)
            throw new QrCodeLoginException(QrCodeLoginFailure.IncompleteAccount);

        var session = new KugouSessionState(id, token, mid, data.Text("t1") ?? account.Text("t1") ?? profile.Text("t1"));
        return (session, ReadProfile(data, id));
    }

    public static string? UserIdOf(JsonElement value) => value.Text("userid", "user_id", "userId", "uid");

    public static AccountSettings ReadProfile(JsonElement data, string id)
    {
        var profile = data.Field("userinfo", "user_info", "profile");
        var name = profile.Text("nickname", "nick_name", "username", "userName")
                   ?? data.Text("nickname", "nick_name", "username", "userName");
        var picture = profile.Text("pic", "avatar", "user_pic", "userPic", "avatarUrl")
                      ?? data.Text("pic", "avatar", "user_pic", "userPic", "avatarUrl");
        return new AccountSettings(id, name, KugouTrackMapper.Artwork(picture)?.AbsoluteUri);
    }
}
