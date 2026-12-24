namespace CreatorPulse.Domain;

public enum SocialPlatform { Instagram, YouTube }
public enum ConnectionStatus { Connected, ReauthorizationRequired, Disconnected }

public sealed record SocialAccount(string Id, SocialPlatform Platform, string Name, string Handle, string ProfileImage, ConnectionStatus Status, long? Followers, string Mode);
public sealed record ContentItem(string Id, string AccountId, SocialPlatform Platform, string Title, string Format, string Thumbnail, DateOnly PublishedAt, long? Views, long? Likes, long? Comments, double? Reach, double? EngagementRate, string[] Topics);
public sealed record MetricPoint(string Date, double Value);
public sealed record CommentInsight(string Text, string Sentiment, int Count);
public sealed record Recommendation(string Title, string Action, string Evidence, string Priority);
public sealed record DailyBriefing(string Summary, Recommendation[] Recommendations, CommentInsight[] Sentiment, string[] EmergingTopics);

public sealed class ConnectedSocialAccount
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid UserId { get; init; }
    public string ExternalId { get; init; } = string.Empty;
    public SocialPlatform Platform { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Handle { get; init; } = string.Empty;
    public string ProfileImage { get; init; } = string.Empty;
    public long? Followers { get; init; }
    public string Mode { get; init; } = "Demo";
    public string[] GrantedScopes { get; init; } = [];
    public ConnectionStatus Status { get; init; }
    public DateTimeOffset? TokenExpiresAtUtc { get; init; }
    public DateTimeOffset? LastSyncedAtUtc { get; init; }
}

public sealed class SocialAccountCredential
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid SocialAccountId { get; init; }
    public string EncryptedAccessToken { get; init; } = string.Empty;
    public string? EncryptedRefreshToken { get; init; }
    public DateTimeOffset? ExpiresAtUtc { get; init; }
}

public sealed class SocialContent
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid SocialAccountId { get; init; }
    public string ExternalId { get; init; } = string.Empty;
    public SocialPlatform Platform { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Format { get; init; } = string.Empty;
    public string Thumbnail { get; init; } = string.Empty;
    public DateTimeOffset PublishedAtUtc { get; init; }
    public string[] Topics { get; init; } = [];
}

public sealed class MetricSnapshot
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid SocialContentId { get; init; }
    public DateTimeOffset CapturedAtUtc { get; init; }
    public long? Views { get; init; }
    public long? Likes { get; init; }
    public long? Comments { get; init; }
    public double? Reach { get; init; }
    public double? EngagementRate { get; init; }
}

public sealed class SynchronizationHistory
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid SocialAccountId { get; init; }
    public DateTimeOffset StartedAtUtc { get; init; }
    public DateTimeOffset? CompletedAtUtc { get; init; }
    public string Status { get; init; } = "Running";
    public string? Error { get; init; }
}
