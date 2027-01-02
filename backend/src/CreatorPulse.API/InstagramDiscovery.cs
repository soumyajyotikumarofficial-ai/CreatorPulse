using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using CreatorPulse.Domain;
using CreatorPulse.Infrastructure;

namespace CreatorPulse.API;

public sealed class InstagramDiscovery(CreatorPulseDbContext db, IDataProtectionProvider protection,
    IHttpClientFactory clients, IMemoryCache cache)
{
    public sealed record Media(string Title,string Url,long? Likes,long? Comments);
    private static string? Field(JsonElement obj,string name) =>
        obj.ValueKind==JsonValueKind.Object && obj.TryGetProperty(name,out var val) && val.ValueKind==JsonValueKind.String
            ? val.GetString() : null;
    private static long? Count(JsonElement obj,string name) =>
        obj.ValueKind==JsonValueKind.Object && obj.TryGetProperty(name,out var val) &&
        val.ValueKind==JsonValueKind.Number && val.TryGetInt64(out var n) && n>=0 ? n : null;

    public static Channel Normalize(JsonElement profile,string handle)
    {
        return new Channel(handle,"@"+handle,null,Count(profile,"followers_count"),
            DateTimeOffset.UtcNow.ToString("O"),Posts:Count(profile,"media_count"));
    }

    async Task<JsonElement> Read(ConnectedSocialAccount account,string path,CancellationToken ct)
    {
        if (!account.GrantedScopes.Contains("instagram_basic")) throw new HttpRequestException();
        var encrypted=await db.SocialAccountCredentials.Where(x=>x.SocialAccountId==account.Id)
            .Select(x=>x.EncryptedAccessToken).SingleOrDefaultAsync(ct);
        if (encrypted==null) throw new HttpRequestException();
        using var client=clients.CreateClient("facebook-oauth");
        return await ContentReader.Read(client,FacebookLogin.Graph+"/"+path,
            protection.CreateProtector("CreatorPulse.SocialCredentials.v1").Unprotect(encrypted),ct, path.Contains("business_discovery") ? ()=>cache.Set(("ig-denied",account.Id),true,TimeSpan.FromMinutes(5)) : null);
    }

    static bool Unavailable(Exception e)=>e is HttpRequestException or TaskCanceledException or
        System.Security.Cryptography.CryptographicException or JsonException or KeyNotFoundException or InvalidOperationException;

    internal async Task<Channel?> Lookup(ConnectedSocialAccount account,string handle,CancellationToken ct)
    {
        if (cache.TryGetValue(("ig-denied",account.Id),out _) || !Regex.IsMatch(handle,"^[a-z0-9_.]{1,30}$") || handle==account.Handle.TrimStart('@').ToLowerInvariant()) return null;
        return await cache.GetOrCreateAsync(("ig-peer",account.Id,handle),async entry=>{
            entry.AbsoluteExpirationRelativeToNow=TimeSpan.FromMinutes(15);
            try
            {
                var fields="business_discovery.username("+handle+"){username,followers_count,media_count}";
                var result=await Read(account,Uri.EscapeDataString(account.ExternalId)+"?fields="+Uri.EscapeDataString(fields),ct);
                var profile=result.GetProperty("business_discovery");
                if (!handle.Equals(Field(profile,"username"),StringComparison.OrdinalIgnoreCase)) return null;
                entry.AbsoluteExpirationRelativeToNow=TimeSpan.FromHours(6);
                return Normalize(profile,handle);
            }
            catch(Exception e) when (!ct.IsCancellationRequested && Unavailable(e)) {return null;}
        });
    }

    public async Task<IResult> Peers(ConnectedSocialAccount account,CancellationToken ct)
    {
        var titles=await db.SocialContent.Where(x=>x.SocialAccountId==account.Id).Select(x=>x.Title).Take(30).ToListAsync(ct);
        var text=string.Join(" ",titles).ToLowerInvariant();
        string[] handles = Regex.IsMatch(text,"code|programming|software|interview|developer")
            ? ["freecodecamp","codingwithmosh","thecodinglove","github","thepracticaldev","codeorg"]
            : Regex.IsMatch(text,"food|recipe|cook|kitchen")
            ? ["buzzfeedtasty","bonappetitmag","foodnetwork","jamieoliver","gordonramsay","bbcgoodfood"]
            : ["natgeo","beautifuldestinations","petermckinnon","nasa","gopro","adobe","canva","instagram","discovery","unsplash"];
        var list=new List<Channel>();
        foreach(var handle in handles.Where(h=>h!=account.Handle.TrimStart('@').ToLowerInvariant()))
        {
            list.Add(await Lookup(account,handle,ct) ?? new Channel(handle,"@"+handle,null,null,""));
        }
        return Results.Ok(new {topic=cache.TryGetValue(("ig-denied",account.Id),out _) ? "Curated profiles · Meta denied access to public profile counts." : "Curated Instagram profiles",channels=list});
    }

    internal async Task<IResult> Original(Guid id,Guid post,ClaimsPrincipal user,CancellationToken ct)
    {
        var uid=Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var account=await db.SocialAccounts.FirstOrDefaultAsync(a=>a.Id==id && a.UserId==uid &&
            a.Mode=="Live" && a.Platform==SocialPlatform.Instagram,ct);
        if (account==null) return Results.NotFound();
        var media=await db.SocialContent.FirstOrDefaultAsync(p=>p.Id==post && p.SocialAccountId==id,ct);
        if (media==null) return Results.NotFound();
        try
        {
            var encrypted=await db.SocialAccountCredentials.Where(x=>x.SocialAccountId==id)
                .Select(x=>x.EncryptedAccessToken).SingleAsync(ct);
            using var client=clients.CreateClient("facebook-oauth");
            var result=await ContentReader.Read(client,FacebookLogin.GraphFor(account)+"/"+
                Uri.EscapeDataString(media.ExternalId)+"?fields=permalink",
                protection.CreateProtector("CreatorPulse.SocialCredentials.v1").Unprotect(encrypted),ct);
            if (Uri.TryCreate(Field(result,"permalink"),UriKind.Absolute,out var link) &&
                link.Scheme=="https" && link.Host is "www.instagram.com" or "instagram.com")
                return Results.Redirect(link.AbsoluteUri);
        }
        catch(Exception e) when (!ct.IsCancellationRequested && Unavailable(e)) {}
        return Results.Text("Original post unavailable.",statusCode:404);
    }

    internal async Task<IResult> Hashtag(Guid id,string tag,ClaimsPrincipal user,CancellationToken ct)
    {
        var uid=Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var account=await db.SocialAccounts.FirstOrDefaultAsync(a=>a.Id==id && a.UserId==uid &&
            a.Mode=="Live" && a.Platform==SocialPlatform.Instagram,ct);
        if (account==null) return Results.NotFound();
        if (!Regex.IsMatch(tag,@"^[\p{L}\p{N}_]{1,45}$")) return Results.BadRequest();
        try
        {
            var rows=await cache.GetOrCreateAsync(("ig-tag",id,tag.ToLowerInvariant()),async entry=>{
                entry.AbsoluteExpirationRelativeToNow=TimeSpan.FromHours(2);
                var query="user_id="+Uri.EscapeDataString(account.ExternalId);
                var found=await Read(account,"ig_hashtag_search?"+query+"&q="+Uri.EscapeDataString(tag),ct);
                var data=found.GetProperty("data");
                if (data.GetArrayLength()==0) return Array.Empty<Media>();
                var key=Field(data[0],"id")!;
                var result=await Read(account,Uri.EscapeDataString(key)+"/top_media?"+query+
                    "&fields=caption,permalink,like_count,comments_count&limit=12",ct);
                return result.GetProperty("data").EnumerateArray()
                    .Where(x=>Uri.TryCreate(Field(x,"permalink"),UriKind.Absolute,out var link) &&
                        link.Scheme=="https" && link.Host is "www.instagram.com" or "instagram.com")
                    .Select(x=>new Media(Field(x,"caption")??"Instagram post",Field(x,"permalink")!,
                        Count(x,"like_count"),Count(x,"comments_count"))).ToArray();
            });
            return Results.Ok(rows);
        }
        catch(Exception e) when (!ct.IsCancellationRequested && Unavailable(e)) {return Results.StatusCode(503);}
    }
}
