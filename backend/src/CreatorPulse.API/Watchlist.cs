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
    string? Title = null,string? Published = null,long? Views = null,long? Likes = null,long? Comments = null,long? Posts = null);
public sealed record WatchRequest(string Handle);

public static class Watchlist
{
    static Task<bool> Owns(CreatorPulseDbContext db, ClaimsPrincipal user, Guid id)
    {
        var owner = Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
        return db.SocialAccounts.AnyAsync(a => a.Id == id && a.UserId == owner &&
            a.Mode == "Live");
    }

    public static void MapWatchlist(this WebApplication app)
    {
        var group = app.MapGroup("/api/accounts/{id:guid}/competitors").RequireAuthorization();
        app.MapGet("/api/accounts/{id:guid}/original/{post:guid}", (Guid id,Guid post, ClaimsPrincipal user,
            InstagramDiscovery service,CancellationToken ct)=>service.Original(id,post,user,ct)).RequireAuthorization();
        app.MapGet("/api/trending", Discovery.Trending).RequireAuthorization();
        app.MapGet("/api/accounts/{id:guid}/hashtag", (Guid id,string tag, ClaimsPrincipal user,
            InstagramDiscovery service,CancellationToken ct)=>service.Hashtag(id,tag,user,ct)).RequireAuthorization();
        group.MapGet("/suggestions", Discovery.Peers);
        group.MapGet("", async (Guid id, ClaimsPrincipal user, CreatorPulseDbContext db) =>
        {
            if (!await Owns(db,user,id)) return Results.NotFound();
            return Results.Ok(await db.Database.SqlQuery<Channel>(
                $"SELECT ChannelId,Name,Image,Subscribers,Updated,Title,Published,Views,Likes,Comments,Posts FROM Watchlist LEFT JOIN CompetitorVideos USING(AccountId,ChannelId) WHERE AccountId={id} ORDER BY Subscribers DESC NULLS LAST").ToListAsync());
        });
        group.MapDelete("/{channel}", async (Guid id, string channel, ClaimsPrincipal user, CreatorPulseDbContext db) =>
        {
            if (!await Owns(db,user,id)) return Results.NotFound();
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM Watchlist WHERE AccountId={id} AND ChannelId={channel}");
            return Results.NoContent();
        }).AddEndpointFilter<CsrfValidationEndpointFilter>();
        group.MapPost("", async (Guid id, WatchRequest input, InstagramDiscovery instagram, ClaimsPrincipal user, CreatorPulseDbContext db,
            IConfiguration config, IHttpClientFactory clients, CancellationToken ct) =>
        {
            if (!await Owns(db,user,id)) return Results.NotFound();
            var handle = Regex.Replace(input.Handle?.Trim() ?? "", @"^https://(www\.)?youtube\.com/", "").TrimEnd('/');
            if (!Regex.IsMatch(handle, @"^@?[\w.-]{1,60}$")) return Results.BadRequest();
            using var client = clients.CreateClient();
            try
            {
                var byId = Regex.IsMatch(handle, "^UC[A-Za-z0-9_-]{22}$");
                var account = await db.SocialAccounts.SingleAsync(a=>a.Id==id,ct);
                var row = account.Platform==SocialPlatform.Instagram ?
                    await instagram.Lookup(account,handle.TrimStart('@').ToLowerInvariant(),ct) :
                    await Lookup(client,config,byId ? "id" : "forHandle",handle,ct);
                if (row == null) return Results.NotFound();
                if (await db.SocialAccounts.AnyAsync(a=>a.Id==id && a.ExternalId==row.ChannelId,ct))
                    return Results.BadRequest();
                var limit = Math.Clamp(config.GetValue("Watchlist:Limit",5),1,20);
                var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO Watchlist(AccountId,ChannelId,Name,Image,Subscribers,Updated,Posts) SELECT {id},{row.ChannelId},{row.Name},{row.Image},{row.Subscribers},{row.Updated},{row.Posts}
                    WHERE (SELECT COUNT(*) FROM Watchlist WHERE AccountId={id}) < {limit}
                    ON CONFLICT DO NOTHING
                    """, ct);
                if (inserted == 1 && account.Platform==SocialPlatform.YouTube) await SaveVideo(db,id,row,ct);
                return inserted == 1 ? Results.Ok(row) : Results.Conflict();
            }
            catch (HttpRequestException) { return Results.StatusCode(503); }
        }).AddEndpointFilter<CsrfValidationEndpointFilter>();
    }



    public static string SearchTerms(IEnumerable<string> titles)
    {
        var skip = "the and for with how this that from your you shorts short viral trending youtube video videos vlog new".Split(' ');
        return string.Join(" ", titles.SelectMany(title => Regex.Matches(title.ToLowerInvariant(), @"[\p{L}\p{M}]{3,}")
                .Select(m => m.Value).Where(w => w.Length <= 30 && !skip.Contains(w)).Distinct())
            .GroupBy(w => w).OrderByDescending(g => g.Count()).Take(3).Select(g => g.Key));
    }

    internal static async Task<Channel?> Lookup(HttpClient client, IConfiguration config, string filter, string value, CancellationToken ct)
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

    internal static async Task<JsonElement> PublicItems(HttpClient client,string key,string path,CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,"https://youtube.googleapis.com/youtube/v3/"+path);
        request.Headers.Add("X-Goog-Api-Key",key);
        using var response = await client.SendAsync(request,ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("items");
    }

    static Task<int> SaveVideo(CreatorPulseDbContext db,Guid id,Channel row,CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO CompetitorVideos SELECT {id},{row.ChannelId},{row.Title},{row.Published},{row.Views},{row.Likes},{row.Comments}
            WHERE EXISTS(SELECT 1 FROM Watchlist WHERE AccountId={id} AND ChannelId={row.ChannelId})
            ON CONFLICT(AccountId,ChannelId) DO UPDATE SET Title=excluded.Title, Published=excluded.Published,
                Views=excluded.Views, Likes=excluded.Likes, Comments=excluded.Comments
            """,ct);

    public static async Task Refresh(CreatorPulseDbContext db, Guid id, HttpClient client, IConfiguration config, CancellationToken ct, InstagramDiscovery? instagram=null)
    {
        var channels = await db.Database.SqlQuery<string>($"SELECT ChannelId AS \"Value\" FROM Watchlist WHERE AccountId={id}").ToListAsync(ct);
        if (channels.Count==0) return;
        var account=await db.SocialAccounts.SingleAsync(a=>a.Id==id,ct);
        var failures = 0;
        foreach (var channel in channels)
        {
            try
            {
                var row = instagram==null ? await Lookup(client,config,"id",channel,ct)
                    : await instagram.Lookup(account,channel,ct);
                if (row == null) { failures++; continue; }
                if(account.Platform==SocialPlatform.YouTube) await SaveVideo(db,id,row,ct);
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE Watchlist SET Name={row.Name},Image={row.Image},Subscribers={row.Subscribers},Posts={row.Posts},Updated={row.Updated} WHERE AccountId={id} AND ChannelId={channel}",ct);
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
