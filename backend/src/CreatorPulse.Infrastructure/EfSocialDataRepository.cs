using System.Security.Cryptography;
using System.Text;
using CreatorPulse.Application;
using CreatorPulse.Domain;
using Microsoft.EntityFrameworkCore;

namespace CreatorPulse.Infrastructure;

public sealed class EfSocialDataRepository(CreatorPulseDbContext dbContext) : ISocialDataRepository
{
    public static Guid DemoUserId => StableGuid("creatorpulse-demo-user");

    public async Task<IReadOnlyList<SocialAccount>> GetAccountsAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        var storedAccounts = await dbContext.SocialAccounts.AsNoTracking()
            .Where(account => account.UserId == userId)
            .OrderBy(account => account.Platform)
            .ThenBy(account => account.Name)
            .ToArrayAsync(cancellationToken);
        return storedAccounts.Select(ToSocialAccount).ToArray();
    }

    public async Task<SocialAccount?> GetAccountAsync(
        Guid userId,
        string accountId,
        CancellationToken cancellationToken)
    {
        Guid.TryParse(accountId, out var internalId);
        var account = await dbContext.SocialAccounts.AsNoTracking()
            .FirstOrDefaultAsync(item =>
                item.UserId == userId &&
                (internalId != Guid.Empty ? item.Id == internalId : item.ExternalId == accountId),
                cancellationToken);
        return account is null ? null : ToSocialAccount(account);
    }

    public async Task<IReadOnlyList<ContentItem>> GetContentAsync(
        Guid userId,
        string? accountId,
        SocialPlatform? platform,
        DateOnly? fromDate,
        DateOnly? throughDate,
        CancellationToken cancellationToken)
    {
        IQueryable<SocialContent> query = dbContext.SocialContent.AsNoTracking();
        if (accountId is not null)
        {
            Guid.TryParse(accountId, out var internalId);
            var resolvedAccountId = await dbContext.SocialAccounts.AsNoTracking()
                .Where(account => account.UserId == userId &&
                    (internalId != Guid.Empty ? account.Id == internalId : account.ExternalId == accountId))
                .Select(account => (Guid?)account.Id)
                .FirstOrDefaultAsync(cancellationToken);
            if (resolvedAccountId is null)
            {
                return [];
            }

            query = query.Where(item => item.SocialAccountId == resolvedAccountId.Value);
        }

        if (platform is not null)
        {
            query = query.Where(item => item.Platform == platform);
        }

        var ownedAccountIds = dbContext.SocialAccounts.AsNoTracking()
            .Where(account => account.UserId == userId)
            .Select(account => account.Id);
        query = query.Where(item => ownedAccountIds.Contains(item.SocialAccountId));

        var storedContent = (await query.ToArrayAsync(cancellationToken))
            .Where(item => fromDate is null ||
                DateOnly.FromDateTime(item.PublishedAtUtc.UtcDateTime) >= fromDate.Value)
            .Where(item => throughDate is null ||
                DateOnly.FromDateTime(item.PublishedAtUtc.UtcDateTime) <= throughDate.Value)
            .OrderByDescending(item => item.PublishedAtUtc)
            .ToArray();
        if (storedContent.Length == 0)
        {
            return [];
        }

        var contentIds = storedContent.Select(item => item.Id).ToArray();
        var accountIds = storedContent.Select(item => item.SocialAccountId).Distinct().ToArray();
        var storedAccounts = await dbContext.SocialAccounts.AsNoTracking()
            .Where(account => accountIds.Contains(account.Id))
            .ToDictionaryAsync(account => account.Id, account => account, cancellationToken);
        var snapshots = (await dbContext.MetricSnapshots.AsNoTracking()
            .Where(snapshot => contentIds.Contains(snapshot.SocialContentId))
            .ToArrayAsync(cancellationToken))
            .OrderByDescending(snapshot => snapshot.CapturedAtUtc);
        var latestSnapshotByContent = snapshots
            .GroupBy(snapshot => snapshot.SocialContentId)
            .ToDictionary(group => group.Key, group => group.First());

        return storedContent.Select(item => ToContentItem(
            item,
            latestSnapshotByContent.GetValueOrDefault(item.Id),
            storedAccounts[item.SocialAccountId])).ToArray();
    }

    public async Task<ContentItem?> GetContentItemAsync(
        Guid userId,
        string contentId,
        CancellationToken cancellationToken)
    {
        var matchingContent = await GetContentAsync(userId, null, null, null, null, cancellationToken);
        Guid.TryParse(contentId, out var internalId);
        return matchingContent.FirstOrDefault(item =>
            string.Equals(item.Id, contentId, StringComparison.OrdinalIgnoreCase) ||
            (internalId == Guid.Empty && string.Equals(item.ExternalId, contentId, StringComparison.OrdinalIgnoreCase)));
    }

    public async Task SeedDemoDataAsync(CancellationToken cancellationToken)
    {
        var userId = DemoUserId;
        var demoUser = await dbContext.Users
            .FirstOrDefaultAsync(user => user.Id == userId, cancellationToken);
        if (demoUser is null)
        {
            demoUser = new CreatorPulseUser
            {
                Id = userId,
                UserName = "demo@creatorpulse.local",
                NormalizedUserName = "DEMO@CREATORPULSE.LOCAL",
                Email = "demo@creatorpulse.local",
                NormalizedEmail = "DEMO@CREATORPULSE.LOCAL",
                EmailConfirmed = true,
                DisplayName = "Demo Creator",
                SecurityStamp = Guid.NewGuid().ToString("N"),
                ConcurrencyStamp = Guid.NewGuid().ToString("N")
            };
            dbContext.Users.Add(demoUser);
        }
        else
        {
            demoUser.UserName ??= "demo@creatorpulse.local";
            demoUser.NormalizedUserName ??= "DEMO@CREATORPULSE.LOCAL";
            demoUser.NormalizedEmail ??= "DEMO@CREATORPULSE.LOCAL";
            demoUser.SecurityStamp ??= Guid.NewGuid().ToString("N");
            demoUser.ConcurrencyStamp ??= Guid.NewGuid().ToString("N");
        }

        if (await dbContext.SocialAccounts.AnyAsync(cancellationToken))
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            return;
        }

        var accounts = new[]
        {
            CreateAccount(userId, "ig-arjun", SocialPlatform.Instagram, "Arjun Creates", "@arjun.creates", "https://images.unsplash.com/photo-1500648767791-00dcc994a43e?w=200", 128400),
            CreateAccount(userId, "ig-food", SocialPlatform.Instagram, "Spice Story", "@spicestory", "https://images.unsplash.com/photo-1494790108377-be9c29b29330?w=200", 86500),
            CreateAccount(userId, "yt-tech", SocialPlatform.YouTube, "Arjun Tech Lab", "@ArjunTechLab", "https://images.unsplash.com/photo-1506794778202-cad84cf45f1d?w=200", 742000),
            CreateAccount(userId, "yt-travel", SocialPlatform.YouTube, "Bengal on Wheels", "@BengalOnWheels", "https://images.unsplash.com/photo-1500530855697-b586d89ba3ee?w=200", 219000)
        };
        var accountIds = accounts.ToDictionary(account => account.ExternalId, account => account.Id);
        dbContext.SocialAccounts.AddRange(accounts);

        var seedContent = new[]
        {
            new ContentSeed("ig-1", "ig-arjun", SocialPlatform.Instagram, "A cinematic 30-day creator reset", "Reel", "https://images.unsplash.com/photo-1516035069371-29a1b244cc32?w=800", new DateOnly(2026,12,12), 28400,6200,486,84200,7.8,["creator workflow","consistency"]),
            new ContentSeed("ig-2", "ig-arjun", SocialPlatform.Instagram, "My first minimalist workspace", "Carousel", "https://images.unsplash.com/photo-1497366754035-f200968a6e72?w=800", new DateOnly(2026,12,8), 19200,4100,312,61800,6.9,["workspace","minimalism"]),
            new ContentSeed("ig-3", "ig-food", SocialPlatform.Instagram, "5-minute Bengali mustard fish", "Reel", "https://images.unsplash.com/photo-1565299624946-b28f40a0ae38?w=800", new DateOnly(2026,12,14), 42100,9100,782,126000,9.1,["Bengali food","quick recipes"]),
            new ContentSeed("yt-1", "yt-tech", SocialPlatform.YouTube, "I Built a $500 AI Creator Desk", "Video", "https://images.unsplash.com/photo-1498050108023-c5249f4df085?w=800", new DateOnly(2026,12,10), 412000,18400,1248,null,4.6,["AI setup","budget tech"]),
            new ContentSeed("yt-2", "yt-tech", SocialPlatform.YouTube, "Stop Buying These Gadgets", "Short", "https://images.unsplash.com/photo-1518770660439-4636190af475?w=800", new DateOnly(2026,12,15), 186000,9900,681,null,5.7,["gadgets","buying guide"]),
            new ContentSeed("yt-3", "yt-travel", SocialPlatform.YouTube, "A Rainy Sunday in Kolkata", "Video", "https://images.unsplash.com/photo-1564507592333-c60657eea523?w=800", new DateOnly(2026,12,11), 298000,15200,928,null,5.4,["Kolkata","travel"])
        };

        foreach (var seed in seedContent)
        {
            var contentId = StableGuid(seed.Id);
            var capturedAt = seed.PublishedAt.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            dbContext.SocialContent.Add(new SocialContent
            {
                Id = contentId,
                SocialAccountId = accountIds[seed.AccountId],
                ExternalId = seed.Id,
                Platform = seed.Platform,
                Title = seed.Title,
                Format = seed.Format,
                Thumbnail = seed.Thumbnail,
                PublishedAtUtc = capturedAt,
                Topics = seed.Topics
            });
            dbContext.MetricSnapshots.Add(new MetricSnapshot
            {
                Id = StableGuid($"{seed.Id}-snapshot"),
                SocialContentId = contentId,
                CapturedAtUtc = capturedAt,
                Views = seed.Views,
                Likes = seed.Likes,
                Comments = seed.Comments,
                Reach = seed.Reach,
                EngagementRate = seed.EngagementRate
            });
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static ConnectedSocialAccount CreateAccount(
        Guid userId,
        string externalId,
        SocialPlatform platform,
        string name,
        string handle,
        string profileImage,
        long followers) =>
        new()
        {
            Id = StableGuid(externalId),
            UserId = userId,
            ExternalId = externalId,
            Platform = platform,
            Name = name,
            Handle = handle,
            ProfileImage = profileImage,
            Followers = followers,
            Status = ConnectionStatus.Connected,
            Mode = "Demo"
        };

    private static SocialAccount ToSocialAccount(ConnectedSocialAccount account) =>
        new(account.Id.ToString(), account.ExternalId, account.Platform, account.Name, account.Handle, account.ProfileImage,
            account.Status, account.Followers, account.Mode, account.LastSyncedAtUtc);

    private static ContentItem ToContentItem(SocialContent item, MetricSnapshot? snapshot, ConnectedSocialAccount account) =>
        new(item.Id.ToString(), item.ExternalId, account.Id.ToString(), item.Platform, item.Title, item.Format, item.Thumbnail,
            DateOnly.FromDateTime(item.PublishedAtUtc.UtcDateTime),
            snapshot?.Views, snapshot?.Likes, snapshot?.Comments, snapshot?.Reach, snapshot?.EngagementRate, item.Topics);

    private static Guid StableGuid(string value) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes(value)).AsSpan(0, 16));

    private sealed record ContentSeed(
        string Id,
        string AccountId,
        SocialPlatform Platform,
        string Title,
        string Format,
        string Thumbnail,
        DateOnly PublishedAt,
        long? Views,
        long? Likes,
        long? Comments,
        double? Reach,
        double? EngagementRate,
        string[] Topics);
}
