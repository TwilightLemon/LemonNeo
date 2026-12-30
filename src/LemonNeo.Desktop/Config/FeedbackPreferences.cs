namespace LemonNeo.Desktop.Config;

public sealed record AccountFeedbackOptions(string ProviderId, string UserId, bool Listening);

public sealed record FeedbackPreferences
{
    public AccountFeedbackOptions[] Accounts { get; init; } = [];

    public AccountFeedbackOptions For(string providerId, string userId) =>
        Accounts.FirstOrDefault(a => a.ProviderId == providerId && a.UserId == userId)
        ?? new(providerId, userId, false);

    public FeedbackPreferences Update(AccountFeedbackOptions value) => this with
    {
        Accounts = Accounts.Where(a => a.ProviderId != value.ProviderId || a.UserId != value.UserId)
            .Append(value).Where(a => a.Listening).ToArray()
    };
}
