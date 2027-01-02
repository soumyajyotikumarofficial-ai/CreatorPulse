using System.Security.Claims;
using System.Text.Json;
using CreatorPulse.Domain;
using CreatorPulse.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace CreatorPulse.API;

public static class Discovery
{
    public record Region(string Code,string Name);
    public record Video(string Id,string Title,string Creator,string? Image,string? Published,
                        long? Views,long? Likes,long? Comments);
    public record Chart(DateTimeOffset Updated,Video[] Videos);
    static string? Text(JsonElement item,string key) =>
        item.ValueKind==JsonValueKind.Object && item.TryGetProperty(key,out var value) &&
        value.ValueKind==JsonValueKind.String ? value.GetString() : null;

    public static Video Normalize(JsonElement item)
    {
        var snippet=item.GetProperty("snippet");
        item.TryGetProperty("statistics",out var stats);
        long? Count(string key)=>long.TryParse(Text(stats,key),out var v) && v>=0 ? v : null;
        var image=snippet.TryGetProperty("thumbnails",out var sizes) && sizes.TryGetProperty("medium",out var medium)
            ? Text(medium,"url") : null;
        return new Video(Text(item,"id")!,Text(snippet,"title")??"Untitled",Text(snippet,"channelTitle")??"",
            image,Text(snippet,"publishedAt"),Count("viewCount"),Count("likeCount"),Count("commentCount"));
    }

    static bool ProviderFailure(Exception e) => e is HttpRequestException or TaskCanceledException or
        JsonException or KeyNotFoundException or InvalidOperationException;

    public static async Task<IResult> Trending(Guid? accountId,string? country,ClaimsPrincipal user,
        CreatorPulseDbContext db,IConfiguration config,IHttpClientFactory clients,IMemoryCache cache,CancellationToken ct)
    {
        var owner=Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
        if (owner==EfSocialDataRepository.DemoUserId) return Results.Forbid();
        var key=config["YouTube:ApiKey"];
        if (string.IsNullOrWhiteSpace(key)) return Results.StatusCode(503);
        var own=await db.SocialAccounts.AsNoTracking().Where(a=>a.UserId==owner && a.Mode=="Live" &&
            (accountId==null || a.Id==accountId)).OrderByDescending(a=>a.Platform==SocialPlatform.YouTube)
            .ThenBy(a=>a.Id).FirstOrDefaultAsync(ct);
        if (own==null) return Results.NotFound();
        using var client=clients.CreateClient();
        client.Timeout=TimeSpan.FromSeconds(15);
        try
        {
            var regions=await cache.GetOrCreateAsync("youtube-regions",async entry=>{
                entry.AbsoluteExpirationRelativeToNow=TimeSpan.FromDays(1);
                var items=await Watchlist.PublicItems(client,key,"i18nRegions?part=snippet&hl=en",ct);
                return items.EnumerateArray().Select(i=>i.GetProperty("snippet"))
                    .Select(r=>new Region(Text(r,"gl")!,Text(r,"name")!))
                    .Where(r=>r.Code?.Length==2 && r.Name!=null).OrderBy(r=>r.Name).ToArray();
            });
            if (regions is not {Length:>0}) return Results.StatusCode(503);
            var code=country?.ToUpperInvariant();
            if (code==null && own.Platform==SocialPlatform.YouTube)
            {
                try
                {
                    code=await cache.GetOrCreateAsync(("country",owner,own.Id),async entry=>{
                        entry.AbsoluteExpirationRelativeToNow=TimeSpan.FromHours(6);
                        var data=await Watchlist.PublicItems(client,key,"channels?part=snippet&id="+Uri.EscapeDataString(own.ExternalId),ct);
                        return data.GetArrayLength()>0 ? Text(data[0].GetProperty("snippet"),"country") : null;
                    });
                }
                catch(Exception e) when (!ct.IsCancellationRequested && ProviderFailure(e)) { code=null; }
            }
            if (!regions.Any(r=>r.Code==code))
            {
                if (country!=null) return Results.BadRequest();
                code=null;
            }
            Chart? chart=null;
            if (code!=null)
            {
                try
                {
                    chart=await cache.GetOrCreateAsync(("youtube-chart",code),async entry=>{
                        entry.AbsoluteExpirationRelativeToNow=TimeSpan.FromMinutes(30);
                        var items=await Watchlist.PublicItems(client,key,
                            "videos?part=snippet,statistics&chart=mostPopular&maxResults=12&regionCode="+code,ct);
                        return new Chart(DateTimeOffset.UtcNow,items.EnumerateArray().Select(Normalize)
                            .Where(v=>!string.IsNullOrEmpty(v.Id)).ToArray());
                    });
                }
                catch(Exception e) when (!ct.IsCancellationRequested && ProviderFailure(e)) { chart=null; }
            }
            return Results.Ok(new {regions,code,chart});
        }
        catch(Exception e) when (!ct.IsCancellationRequested && ProviderFailure(e)) {return Results.StatusCode(503);}
    }

    public static async Task<IResult> Peers(Guid id,InstagramDiscovery instagram,ClaimsPrincipal user,CreatorPulseDbContext db,
        IConfiguration config,IHttpClientFactory clients,IMemoryCache cache,CancellationToken ct)
    {
        var owner=Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var ig=await db.SocialAccounts.FirstOrDefaultAsync(a=>a.Id==id && a.UserId==owner &&
            a.Platform==SocialPlatform.Instagram && a.Mode=="Live",ct);
        if (ig!=null) return await instagram.Peers(ig,ct);
        var own=await db.SocialAccounts.Where(a=>a.UserId==owner && a.Platform==SocialPlatform.YouTube &&
            a.Mode=="Live").Select(a=>new {a.Id,a.ExternalId}).ToListAsync(ct);
        if (!own.Any(a=>a.Id==id)) return Results.NotFound();
        var key=config["YouTube:ApiKey"];
        if (string.IsNullOrWhiteSpace(key)) return Results.StatusCode(503);
        var titles=await db.SocialContent.Where(x=>x.SocialAccountId==id)
            .Select(x=>new {x.Title,x.PublishedAtUtc}).ToListAsync(ct);
        var topic=Watchlist.SearchTerms(titles.OrderByDescending(t=>t.PublishedAtUtc).Take(12).Select(t=>t.Title));

        try
        {
            var rows=await cache.GetOrCreateAsync(("matches",owner,id,topic),async entry=>{
                entry.AbsoluteExpirationRelativeToNow=TimeSpan.FromHours(12);
                using var client=clients.CreateClient();
                client.Timeout=TimeSpan.FromSeconds(15);
                var results=topic.Length==0 ? JsonSerializer.SerializeToElement(Array.Empty<object>()) : await Watchlist.PublicItems(client,key,
                    "search?part=snippet&type=video&maxResults=50&q="+Uri.EscapeDataString(topic),ct);
                var ids=results.EnumerateArray().Select(v=>Text(v.GetProperty("snippet"),"channelId"))
                    .OfType<string>().Where(c=>c.Length>0 && own.All(a=>a.ExternalId!=c)).Distinct().Take(10);
                var channels=await Task.WhenAll(ids.Select(async channel=>{
                    try { return await Watchlist.Lookup(client,config,"id",channel,ct); }
                    catch(Exception e) when (!ct.IsCancellationRequested && ProviderFailure(e)) {return null;}
                }));
                var found=channels.OfType<Channel>().ToList();
                if (found.Count<5)
                {
                    foreach (var handle in new[]{"TED","NatGeo","veritasium","mkbhd","NASA","Kurzgesagt","CrashCourse","SciShow"})
                    {
                        try
                        {
                            var extra=await Watchlist.Lookup(client,config,"forHandle",handle,ct);
                            if (extra!=null && own.All(a=>a.ExternalId!=extra.ChannelId) && found.All(c=>c.ChannelId!=extra.ChannelId))
                                found.Add(extra);
                            if (found.Count>=5) break;
                        }
                        catch(HttpRequestException) {break;}
                    }
                }
                return found.ToArray();
            });
            return Results.Ok(new {topic=topic.Length==0 ? "Curated YouTube channels" : "Title search · "+topic+" · Curated channels fill gaps",channels=rows});
        }
        catch(Exception e) when (!ct.IsCancellationRequested && ProviderFailure(e)) {return Results.StatusCode(503);}
    }
}
