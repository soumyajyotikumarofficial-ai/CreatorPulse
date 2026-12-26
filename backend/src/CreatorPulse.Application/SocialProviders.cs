using CreatorPulse.Domain;

namespace CreatorPulse.Application;

public interface ISocialAccountProvider
{
    SocialPlatform Platform { get; }
    Task<IReadOnlyList<SocialAccount>> GetAccountsAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<ContentItem>> GetContentAsync(string accountId, CancellationToken cancellationToken);
}

public interface ISocialDataRepository
{
    Task<IReadOnlyList<SocialAccount>> GetAccountsAsync(Guid userId, CancellationToken cancellationToken);
    Task<SocialAccount?> GetAccountAsync(Guid userId, string externalId, CancellationToken cancellationToken);
    Task<IReadOnlyList<ContentItem>> GetContentAsync(
        Guid userId,
        string? accountExternalId,
        SocialPlatform? platform,
        DateOnly? fromDate,
        DateOnly? throughDate,
        CancellationToken cancellationToken);
    Task<ContentItem?> GetContentItemAsync(Guid userId, string externalId, CancellationToken cancellationToken);
    Task SeedDemoDataAsync(CancellationToken cancellationToken);
}

public sealed class SimulatedInstagramProvider : ISocialAccountProvider
{
    public SocialPlatform Platform => SocialPlatform.Instagram;

    public Task<IReadOnlyList<SocialAccount>> GetAccountsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SocialAccount>>(
        [
            new SocialAccount("ig-arjun", "ig-arjun", SocialPlatform.Instagram, "Arjun Creates", "@arjun.creates", "https://images.unsplash.com/photo-1500648767791-00dcc994a43e?w=200", ConnectionStatus.Connected, 128400, "Demo"),
            new SocialAccount("ig-food", "ig-food", SocialPlatform.Instagram, "Spice Story", "@spicestory", "https://images.unsplash.com/photo-1494790108377-be9c29b29330?w=200", ConnectionStatus.Connected, 86500, "Demo")
        ]);

    public Task<IReadOnlyList<ContentItem>> GetContentAsync(string accountId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ContentItem>>([]);
}

public sealed class SimulatedYouTubeProvider : ISocialAccountProvider
{
    public SocialPlatform Platform => SocialPlatform.YouTube;

    public Task<IReadOnlyList<SocialAccount>> GetAccountsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SocialAccount>>(
        [
            new SocialAccount("yt-tech", "yt-tech", SocialPlatform.YouTube, "Arjun Tech Lab", "@ArjunTechLab", "https://images.unsplash.com/photo-1506794778202-cad84cf45f1d?w=200", ConnectionStatus.Connected, 742000, "Demo"),
            new SocialAccount("yt-travel", "yt-travel", SocialPlatform.YouTube, "Bengal on Wheels", "@BengalOnWheels", "https://images.unsplash.com/photo-1500530855697-b586d89ba3ee?w=200", ConnectionStatus.Connected, 219000, "Demo")
        ]);

    public Task<IReadOnlyList<ContentItem>> GetContentAsync(string accountId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ContentItem>>([]);
}

