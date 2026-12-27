using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CreatorPulse.Domain;
using CreatorPulse.Infrastructure;

namespace CreatorPulse.API;

public static class ProviderInsights
{
    public static async Task Collect(CreatorPulseDbContext db, ConnectedSocialAccount account,
        HttpClient client, string token, Observations facts, bool comments, CancellationToken ct)
    {
        var youtube = account.Platform == SocialPlatform.YouTube;
        var latest = db.SocialContent.Local.Where(x=>x.SocialAccountId==account.Id)
            .OrderByDescending(x=>x.PublishedAtUtc).Take(5).ToList();
        if (youtube && account.GrantedScopes.Any(s => s.EndsWith("yt-analytics.readonly")))
        {
            var end = DateTime.UtcNow.Date.AddDays(-1);
            var start = end.AddDays(-27);
            var url = "https://youtubeanalytics.googleapis.com/v2/reports?ids=channel%3D%3D" +
                Uri.EscapeDataString(account.ExternalId) + $"&startDate={start:yyyy-MM-dd}&endDate={end:yyyy-MM-dd}";
            facts.Period = $"{start:yyyy-MM-dd} to {end:yyyy-MM-dd} UTC dates";
            await Optional("Watch time",async () =>
            {
                var report = await ContentReader.Read(client,url+"&metrics=estimatedMinutesWatched",token,ct);
                var rows = report.GetProperty("rows");
                if (rows.GetArrayLength()>0) facts.WatchMinutes = rows[0][0].GetDouble();
            });
            await Optional("Geography", async () =>
            {
                var report = await ContentReader.Read(client,url+"&metrics=views&dimensions=country&sort=-views&maxResults=5",token,ct);
                foreach (var row in report.GetProperty("rows").EnumerateArray())
                    facts.Geography[row[0].GetString()!] = row[1].GetInt64();
            });
        }
        foreach (var item in latest)
        {
            var key = Uri.EscapeDataString(item.ExternalId);
            if (!youtube && account.GrantedScopes.Contains("instagram_business_manage_insights"))
                await Optional("Media insights", async () =>
                {
                    var report = await ContentReader.Read(client,$"https://graph.instagram.com/{key}/insights?metric=views,reach",token,ct);
                    var snapshot = db.MetricSnapshots.Local.Last(x=>x.SocialContentId==item.Id);
                    foreach (var metric in report.GetProperty("data").EnumerateArray())
                    {
                        var values = metric.GetProperty("values");
                        if (values.GetArrayLength()==0 || !values[0].GetProperty("value").TryGetInt64(out var n)) continue;
                        if (metric.GetProperty("name").GetString()=="reach") snapshot.Reach=n;
                        if (metric.GetProperty("name").GetString()=="views") snapshot.Views=n;
                    }
                });
            if (!comments || (!youtube && !account.GrantedScopes.Contains("instagram_business_manage_comments"))) continue;
            await Optional("Comments",async () =>
            {
                var endpoint = youtube
                    ? $"https://youtube.googleapis.com/youtube/v3/commentThreads?part=snippet&textFormat=plainText&maxResults=50&videoId={key}"
                    : $"https://graph.instagram.com/{key}/comments?fields=text,timestamp,from&limit=50";
                var report = await ContentReader.Read(client,endpoint,token,ct);
                foreach (var entry in report.GetProperty(youtube ? "items":"data").EnumerateArray().Take(50))
                {
                    var row = youtube ? entry.GetProperty("snippet").GetProperty("topLevelComment").GetProperty("snippet") : entry;
                    if (!row.TryGetProperty(youtube ? "textDisplay":"text",out var value) || value.GetString() is not {} text) continue;
                    string? participant = null;
                    if (row.TryGetProperty(youtube ? "authorChannelId":"from",out var author) &&
                        author.ValueKind == JsonValueKind.Object && author.TryGetProperty(youtube ? "value":"id",out var identifier))
                        participant = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(account.Id + "|" + identifier.ToString())));
                    facts.Comments.Add(new(item.Id.ToString(),text[..Math.Min(text.Length,500)],participant,
                        row.TryGetProperty(youtube ? "publishedAt":"timestamp",out var posted) ? posted.GetString() : null));
                }
            });
        }
        async Task Optional(string name, Func<Task> read)
        {
            if (facts.Missing.Contains("Provider quota")) return;
            try { await read(); }
            catch (HttpRequestException ex) when ((int?)ex.StatusCode == 429) { facts.Missing.Add("Provider quota"); }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                if (!facts.Missing.Contains(name)) facts.Missing.Add(name);
            }
        }
    }
}
