namespace CreatorPulse.Domain;

public enum SocialPlatform { Instagram, YouTube }
public enum ConnectionStatus { Connected, ReauthorizationRequired, Disconnected }

public sealed record SocialAccount(string Id, string ExternalId, SocialPlatform Platform, string Name, string Handle, string ProfileImage, ConnectionStatus Status, long? Followers, string Mode, DateTimeOffset? LastSyncedAtUtc = null);
public sealed record ContentItem(string Id, string ExternalId, string AccountId, SocialPlatform Platform, string Title, string Format, string Thumbnail, DateOnly PublishedAt, long? Views, long? Likes, long? Comments, double? Reach, double? EngagementRate, string[] Topics);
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
    public string Name { get; set; } = string.Empty;
    public string Handle { get; set; } = string.Empty;
    public string ProfileImage { get; set; } = string.Empty;
    public long? Followers { get; set; }
    public string Mode { get; set; } = "Demo";
    public string[] GrantedScopes { get; set; } = [];
    public ConnectionStatus Status { get; set; }
    public DateTimeOffset? TokenExpiresAtUtc { get; set; }
    public DateTimeOffset? LastSyncedAtUtc { get; set; }
}

public sealed class SocialAccountCredential
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid SocialAccountId { get; init; }
    public string EncryptedAccessToken { get; set; } = string.Empty;
    public string? EncryptedRefreshToken { get; set; }
    public DateTimeOffset? ExpiresAtUtc { get; set; }
}

public sealed class SocialContent
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid SocialAccountId { get; init; }
    public string ExternalId { get; init; } = string.Empty;
    public SocialPlatform Platform { get; init; }
    public string Title { get; set; } = string.Empty;
    public string Format { get; set; } = string.Empty;
    public string Thumbnail { get; set; } = string.Empty;
    public DateTimeOffset PublishedAtUtc { get; init; }
    public string[] Topics { get; init; } = [];
}

public sealed class MetricSnapshot
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid SocialContentId { get; init; }
    public DateTimeOffset CapturedAtUtc { get; init; }
    public long? Views { get; set; }
    public long? Likes { get; init; }
    public long? Comments { get; init; }
    public double? Reach { get; set; }
    public double? EngagementRate { get; init; }
}

public sealed class SynchronizationHistory
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid SocialAccountId { get; init; }
    public DateTimeOffset StartedAtUtc { get; init; }
    public DateTimeOffset? CompletedAtUtc { get; set; }
    public string Status { get; set; } = "Running";
    public string? Error { get; set; }
}
