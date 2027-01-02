using System.Text.Json;
using CreatorPulse.Domain;
using CreatorPulse.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace CreatorPulse.API;

public static class ContentReader
{
    const string Google = "https://youtube.googleapis.com/youtube/v3/";
    static string? Field(JsonElement row, string key) =>
        row.TryGetProperty(key, out var value) ? value.ToString() : null;
    static long? Count(JsonElement row, string key) =>
        long.TryParse(Field(row, key), out var value) ? value : null;

    internal static async Task<JsonElement> Read(HttpClient client, string url, string token, CancellationToken ct, Action? denied=null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new("Bearer", token);
        using var result = await client.SendAsync(request, ct);
        if (denied!=null && !result.IsSuccessStatusCode)
        {
            var body=await result.Content.ReadFromJsonAsync<JsonElement>(ct);
            if (body.TryGetProperty("error",out var error) && error.TryGetProperty("code",out var code)
                && code.TryGetInt32(out var number) && number==10) denied();
        }
        result.EnsureSuccessStatusCode();
        return await result.Content.ReadFromJsonAsync<JsonElement>(ct);
    }

    public static async Task YouTube(CreatorPulseDbContext db, ConnectedSocialAccount account,
        HttpClient client, string token, JsonElement channel, CancellationToken ct, int pages = 3)
    {
        var uploads = channel.GetProperty("contentDetails").GetProperty("relatedPlaylists").GetProperty("uploads").GetString()!;
        var cursor = "";
        for (var page = 0; page < pages; page++)
        {
            var list = await Read(client, Google + "playlistItems?part=contentDetails&maxResults=50&playlistId="
                + Uri.EscapeDataString(uploads) + cursor, token, ct);
            var ids = list.GetProperty("items").EnumerateArray()
                .Select(x => Field(x.GetProperty("contentDetails"), "videoId")).ToArray();
            if (ids.Length == 0) break;
            var videos = await Read(client, Google + "videos?part=snippet,statistics,status&id="
                + Uri.EscapeDataString(string.Join(",", ids)), token, ct);
            foreach (var video in videos.GetProperty("items").EnumerateArray())
            {
                var snippet = video.GetProperty("snippet");
                if (Field(snippet, "channelId") != account.ExternalId ||
                    Field(video.GetProperty("status"), "privacyStatus") != "public") continue;
                var stats = video.GetProperty("statistics");
                var image = snippet.TryGetProperty("thumbnails", out var images) && images.TryGetProperty("medium", out var medium)
                    ? Field(medium, "url") : null;
                await Store(db, account, Field(video, "id")!, Field(snippet, "title"), "Video", image,
                    snippet.GetProperty("publishedAt").GetDateTimeOffset(), Count(stats,"viewCount"),
                    Count(stats,"likeCount"), Count(stats,"commentCount"), ct);
            }
            if (Field(list, "nextPageToken") is not { Length: > 0 } next) break;
            cursor = "&pageToken=" + Uri.EscapeDataString(next);
        }
    }

    public static async Task Instagram(CreatorPulseDbContext db, ConnectedSocialAccount account,
        HttpClient client, string token, CancellationToken ct, int pages = 3)
    {
        var cursor = "";
        for (var page = 0; page < pages; page++)
        {
            var owner = account.GrantedScopes.Contains("instagram_basic") ? Uri.EscapeDataString(account.ExternalId) : "me";
            var list = await Read(client, $"{FacebookLogin.GraphFor(account)}/{owner}/media?limit=50&fields=id,caption,media_type,media_product_type,media_url,thumbnail_url,timestamp,like_count,comments_count" + cursor, token, ct);
            foreach (var item in list.GetProperty("data").EnumerateArray())
            {
                var type = Field(item,"media_type");
                await Store(db, account, Field(item,"id")!, Field(item,"caption"),
                    Field(item,"media_product_type") == "REELS" ? "Reel" : type ?? "Post",
                    Field(item,"thumbnail_url") ?? (type == "VIDEO" ? null : Field(item,"media_url")),
                    DateTimeOffset.Parse(Field(item,"timestamp")!), null, Count(item,"like_count"), Count(item,"comments_count"), ct);
            }
            if (!list.TryGetProperty("paging", out var paging) || !paging.TryGetProperty("next", out _) ||
                !paging.TryGetProperty("cursors", out var cursors) || Field(cursors,"after") is not {} next) break;
            cursor = "&after=" + Uri.EscapeDataString(next);
        }
    }

    static async Task Store(CreatorPulseDbContext db, ConnectedSocialAccount account, string id,
        string? title, string format, string? image, DateTimeOffset published, long? views, long? likes,
        long? comments, CancellationToken ct)
    {
        var row = db.SocialContent.Local.FirstOrDefault(x => x.SocialAccountId == account.Id && x.ExternalId == id)
            ?? await db.SocialContent.SingleOrDefaultAsync(x => x.SocialAccountId == account.Id && x.ExternalId == id, ct);
        if (row == null)
        {
            row = new SocialContent { SocialAccountId = account.Id, Platform = account.Platform, ExternalId = id,
                PublishedAtUtc = published };
            db.Add(row);
        }
        row.Title = title ?? "";
        row.Format = format;
        row.Thumbnail = image ?? "";
        db.Add(new MetricSnapshot { SocialContentId = row.Id, CapturedAtUtc = DateTimeOffset.UtcNow,
            Views = views, Likes = likes, Comments = comments });
    }
}
