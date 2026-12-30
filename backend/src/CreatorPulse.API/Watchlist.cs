using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using CreatorPulse.Domain;
using CreatorPulse.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using CreatorPulse.Application;

namespace CreatorPulse.API;

public sealed record Channel(string ChannelId, string Name, string? Image, long? Subscribers, string Updated,
    string? Title = null,string? Published = null,long? Views = null,long? Likes = null,long? Comments = null);
public sealed record WatchRequest(string Handle);

public static class Watchlist
{
    static Task<bool> Owns(CreatorPulseDbContext db, ClaimsPrincipal user, Guid id)
    {
        var owner = Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
        return db.SocialAccounts.AnyAsync(a => a.Id == id && a.UserId == owner &&
            a.Platform == SocialPlatform.YouTube && a.Mode == "Live");
    }

    public static void MapWatchlist(this WebApplication app)
    {
        var group = app.MapGroup("/api/accounts/{id:guid}/competitors").RequireAuthorization();
        group.MapGet("/suggestion", async (Guid id, ClaimsPrincipal user, CreatorPulseDbContext db,
            ISocialDataRepository repository, IConfiguration config, IHttpClientFactory clients,
            IMemoryCache cache, CancellationToken ct) =>
        {
            if (!await Owns(db,user,id)) return Results.NotFound();
            var owner = Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
            var account = await repository.GetAccountAsync(owner,id.ToString(),ct);
            if (account is null || string.IsNullOrWhiteSpace(config["YouTube:ApiKey"])) return Results.NoContent();
            var posts = await repository.GetContentAsync(owner,id.ToString(),null,null,null,ct);
            var query = SearchTerms(posts.Take(12).Select(p => p.Title));
            if (posts.Count > 0 && query.Length == 0) return Results.NoContent();
            var cacheKey = ("creator-pick", owner, id, query);
            var suggestion = await cache.GetOrCreateAsync(cacheKey, async entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(15);
                using var client = clients.CreateClient();
                client.Timeout = TimeSpan.FromSeconds(12);
                try
                {
                    var channel = query.Length == 0
                        ? await Lookup(client,config,"forHandle","MrBeast",ct)
                        : await RelatedChannel(client,config,query,account.ExternalId,ct);
                    if (channel == null || channel.ChannelId == account.ExternalId) return null;
                    entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(24);
                    return new SuggestedChannel(channel,query);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested &&
                    ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException)
                {
                    return null;
                }
            });
            return suggestion is null ? Results.NoContent() : Results.Ok(suggestion);
        });
        group.MapGet("", async (Guid id, ClaimsPrincipal user, CreatorPulseDbContext db) =>
        {
            if (!await Owns(db,user,id)) return Results.NotFound();
            return Results.Ok(await db.Database.SqlQuery<Channel>(
                $"SELECT ChannelId,Name,Image,Subscribers,Updated,Title,Published,Views,Likes,Comments FROM Watchlist LEFT JOIN CompetitorVideos USING(AccountId,ChannelId) WHERE AccountId={id} ORDER BY Subscribers DESC").ToListAsync());
        });
        group.MapDelete("/{channel}", async (Guid id, string channel, ClaimsPrincipal user, CreatorPulseDbContext db) =>
        {
            if (!await Owns(db,user,id)) return Results.NotFound();
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM Watchlist WHERE AccountId={id} AND ChannelId={channel}");
            return Results.NoContent();
        }).AddEndpointFilter<CsrfValidationEndpointFilter>();
        group.MapPost("", async (Guid id, WatchRequest input, ClaimsPrincipal user, CreatorPulseDbContext db,
            IConfiguration config, IHttpClientFactory clients, CancellationToken ct) =>
        {
            if (!await Owns(db,user,id)) return Results.NotFound();
            var handle = Regex.Replace(input.Handle?.Trim() ?? "", @"^https://(www\.)?youtube\.com/", "").TrimEnd('/');
            if (!Regex.IsMatch(handle, @"^@?[\w.-]{1,60}$")) return Results.BadRequest();
            using var client = clients.CreateClient();
            try
            {
                var row = await Lookup(client,config,"forHandle",handle,ct);
                if (row == null) return Results.NotFound();
                var limit = Math.Clamp(config.GetValue("Watchlist:Limit",5),1,20);
                var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT OR IGNORE INTO Watchlist SELECT {id},{row.ChannelId},{row.Name},{row.Image},{row.Subscribers},{row.Updated}
                    WHERE (SELECT COUNT(*) FROM Watchlist WHERE AccountId={id}) < {limit}
                    """, ct);
                if (inserted == 1) await SaveVideo(db,id,row,ct);
                return inserted == 1 ? Results.Ok(row) : Results.Conflict();
            }
            catch (HttpRequestException) { return Results.StatusCode(503); }
        }).AddEndpointFilter<CsrfValidationEndpointFilter>();
    }

    public sealed record SuggestedChannel(Channel Channel, string Query);

    public static string SearchTerms(IEnumerable<string> titles)
    {
        var skip = "the and for with how this that from your you shorts short viral trending youtube video videos vlog new".Split(' ');
        return string.Join(" ", titles.SelectMany(title => Regex.Matches(title.ToLowerInvariant(), @"[\p{L}\p{M}]{3,}")
                .Select(m => m.Value).Where(w => w.Length <= 30 && !skip.Contains(w)).Distinct())
            .GroupBy(w => w).OrderByDescending(g => g.Count()).Take(3).Select(g => g.Key));
    }

    static async Task<Channel?> RelatedChannel(HttpClient client, IConfiguration config, string query, string ownId, CancellationToken ct)
    {
        var results = await PublicItems(client, config["YouTube:ApiKey"]!,
            "search?part=snippet&type=video&maxResults=10&q=" + Uri.EscapeDataString(query), ct);
        foreach (var video in results.EnumerateArray())
        {
            var channelId = video.GetProperty("snippet").GetProperty("channelId").GetString();
            if (string.IsNullOrWhiteSpace(channelId) || channelId == ownId) continue;
            return await Lookup(client,config,"id",channelId,ct);
        }
        return null;
    }

    static async Task<Channel?> Lookup(HttpClient client, IConfiguration config, string filter, string value, CancellationToken ct)
    {
        var key = config["YouTube:ApiKey"];
        if (string.IsNullOrWhiteSpace(key)) throw new HttpRequestException();
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"https://youtube.googleapis.com/youtube/v3/channels?part=snippet,statistics,contentDetails&{filter}={Uri.EscapeDataString(value)}");
        request.Headers.Add("X-Goog-Api-Key",key);
        using var response = await client.SendAsync(request,ct);
        response.EnsureSuccessStatusCode();
        var data = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        foreach (var item in data.GetProperty("items").EnumerateArray())
        {
            var stats = item.GetProperty("statistics");
            var snippet = item.GetProperty("snippet");
            long? subscribers = stats.TryGetProperty("hiddenSubscriberCount",out var hidden) && !hidden.GetBoolean()
                && stats.TryGetProperty("subscriberCount",out var count) && long.TryParse(count.GetString(),out var n) ? n : null;
            var channel = new Channel(item.GetProperty("id").GetString()!,snippet.GetProperty("title").GetString()!,
                snippet.GetProperty("thumbnails").GetProperty("default").GetProperty("url").GetString(),
                subscribers,DateTimeOffset.UtcNow.ToString("O"));
            try
            {
                var uploads = item.GetProperty("contentDetails").GetProperty("relatedPlaylists").GetProperty("uploads").GetString()!;
                var list = await PublicItems(client,key,"playlistItems?part=contentDetails&maxResults=1&playlistId="+Uri.EscapeDataString(uploads),ct);
                if (list.GetArrayLength()==0) return channel;
                var videoId = list[0].GetProperty("contentDetails").GetProperty("videoId").GetString()!;
                var videos = await PublicItems(client,key,"videos?part=snippet,statistics&id="+Uri.EscapeDataString(videoId),ct);
                if (videos.GetArrayLength()==0) return channel;
                var video = videos[0].GetProperty("snippet");
                var counts = videos[0].GetProperty("statistics");
                long? Count(string name) => counts.TryGetProperty(name,out var v) && long.TryParse(v.GetString(),out var value) ? value : null;
                return channel with {Title=video.GetProperty("title").GetString(),Published=video.GetProperty("publishedAt").GetString(),
                    Views=Count("viewCount"),Likes=Count("likeCount"),Comments=Count("commentCount")};
            }
            catch (Exception) when (!ct.IsCancellationRequested) { return channel; }
        }
        return null;
    }

    static async Task<JsonElement> PublicItems(HttpClient client,string key,string path,CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,"https://youtube.googleapis.com/youtube/v3/"+path);
        request.Headers.Add("X-Goog-Api-Key",key);
        using var response = await client.SendAsync(request,ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("items");
    }

    static Task<int> SaveVideo(CreatorPulseDbContext db,Guid id,Channel row,CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT OR REPLACE INTO CompetitorVideos SELECT {id},{row.ChannelId},{row.Title},{row.Published},{row.Views},{row.Likes},{row.Comments}
            WHERE EXISTS(SELECT 1 FROM Watchlist WHERE AccountId={id} AND ChannelId={row.ChannelId})
            """,ct);

    public static async Task Refresh(CreatorPulseDbContext db, Guid id, HttpClient client, IConfiguration config, CancellationToken ct)
    {
        var channels = await db.Database.SqlQuery<string>($"SELECT ChannelId AS Value FROM Watchlist WHERE AccountId={id}").ToListAsync(ct);
        var failures = 0;
        foreach (var channel in channels)
        {
            try
            {
                var row = await Lookup(client,config,"id",channel,ct);
                if (row == null) { failures++; continue; }
                await SaveVideo(db,id,row,ct);
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE Watchlist SET Name={row.Name},Image={row.Image},Subscribers={row.Subscribers},Updated={row.Updated} WHERE AccountId={id} AND ChannelId={channel}",ct);
            }
            catch (HttpRequestException ex) when ((int?)ex.StatusCode is 403 or 429)
            {
                failures++;
                break; // avoid repeated quota errors
            }
            catch (Exception) when (!ct.IsCancellationRequested) { failures++; }
        }
        if (failures != 0) throw new InvalidOperationException("Some public channels were unavailable.");
    }
}
