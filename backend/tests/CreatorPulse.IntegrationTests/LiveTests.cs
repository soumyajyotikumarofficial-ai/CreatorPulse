using System.Net;
using System.Text.Json;
using CreatorPulse.API;
using CreatorPulse.Domain;
using CreatorPulse.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using System.Net.Http.Json;

public class LiveTests
{
    private class MediaHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("graph.instagram.com", request.RequestUri!.Host);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
                """{"data":[{"id":"1","timestamp":"2026-12-01T10:00:00Z","like_count":0,"media_type":"IMAGE"}]}""",
                System.Text.Encoding.UTF8,"application/json") });
        }
    }

    [Fact]
    public async Task Media_sync_keeps_zero_distinct_from_unknown_and_reuses_content()
    {
        await using var db = new CreatorPulseDbContext(new DbContextOptionsBuilder<CreatorPulseDbContext>()
            .UseSqlite("Data Source=:memory:").Options);
        await db.Database.OpenConnectionAsync();
        await db.Database.MigrateAsync();
        var owner = Guid.NewGuid();
        db.Users.Add(new CreatorPulseUser {Id=owner, UserName="owner"});
        var account = new ConnectedSocialAccount {UserId=owner, Mode="Live", ExternalId="one"};
        db.Add(account);
        await db.SaveChangesAsync();
        using var client = new HttpClient(new MediaHandler());
        for (int i=0; i<2; i++)
        {
            await ContentReader.Instagram(db,account,client,"mock",default);
            await db.SaveChangesAsync();
        }
        Assert.Single(await db.SocialContent.ToArrayAsync());
        Assert.Equal(2, await db.MetricSnapshots.CountAsync());
        Assert.All(await db.MetricSnapshots.ToArrayAsync(), x => {Assert.Null(x.Comments); Assert.Equal(0L,x.Likes);});
        db.Add(new ConnectedSocialAccount {UserId=owner, Mode="Live", ExternalId="two"});
        await db.SaveChangesAsync();
        db.Add(new ConnectedSocialAccount {UserId=owner, Mode="Live", ExternalId="three"});
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Contains("account_limit",error.InnerException!.Message);
    }

    private sealed class FixtureProvider : HttpMessageHandler, IHttpClientFactory
    {
        public int Refreshes;
        public int Reports;
        public bool FailFirst;
        public HttpClient CreateClient(string name) => new(this,false) { BaseAddress = new Uri("http://localhost:8000") };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/token")
            {
                Refreshes++;
                Assert.Equal(HttpMethod.Post,request.Method);
                return JsonResponse(new {access_token="temporary-test-value",expires_in=3600});
            }
            if (path == "/workflow")
            {
                Reports++;
                if (FailFirst && Reports==1) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                var body = await request.Content!.ReadAsStringAsync(ct);
                Assert.DoesNotContain("temporary-test-value",body);
                Assert.DoesNotContain("author-id",body);
                var sample = JsonSerializer.Deserialize<JsonElement>(body);
                Assert.Single(sample.GetProperty("comments").EnumerateArray());
                Assert.Equal("First upload",sample.GetProperty("content")[0].GetProperty("title").GetString());
                return JsonResponse(new {provider="deterministic-langgraph", summary="Fixture", recommendations=Array.Empty<object>(), limitations=Array.Empty<string>()});
            }
            Assert.Equal(HttpMethod.Get,request.Method);
            Assert.Equal("Bearer",request.Headers.Authorization?.Scheme);
            return path switch
            {
                "/youtube/v3/channels" => JsonResponse(new {items=new[]{new {id="mine", statistics=new {hiddenSubscriberCount=true,subscriberCount="999",videoCount="1",viewCount="34"},
                    contentDetails=new {relatedPlaylists=new {uploads="playlist"}}}}}),
                "/youtube/v3/playlistItems" => JsonResponse(new {items=new[]{new {contentDetails=new {videoId="v"}}}}),
                "/youtube/v3/videos" => JsonResponse(new {items=new[]{new {id="v",status=new {privacyStatus="public"},
                    snippet=new {channelId="mine",publishedAt="2026-10-15T08:00:00Z",title="First upload"},statistics=new {viewCount="34",likeCount="0"}}}}),
                "/youtube/v3/commentThreads" => JsonResponse(new {items=new[]{new {snippet=new {topLevelComment=new {snippet=new {textDisplay="Great tutorial!",
                    authorChannelId=new {value="author-id"},publishedAt="2026-10-16T08:00:00Z"}}}}}}),
                "/v2/reports" when request.RequestUri.Query.Contains("country") => JsonResponse(new {rows=new[]{new object[]{"IN",21}}}),
                "/v2/reports" => JsonResponse(new {rows=new[]{new[]{123}}}),
                _ => throw new InvalidOperationException("Unexpected provider path")
            };
        }
        static HttpResponseMessage JsonResponse(object body) => new(HttpStatusCode.OK) {Content=JsonContent.Create(body)};
    }

    [Fact]
    public void Daily_windows_catch_up_after_a_restart()
    {
        var start = new DateTime(2026,12,28,7,0,0);
        var time = new TimeOnly(7,0);
        Assert.Equal(start.AddDays(-1),DailySync.WindowStart(start.AddMinutes(-1),time));
        Assert.Equal(start,DailySync.WindowStart(start,time));
        Assert.Equal(start,DailySync.WindowStart(start.AddHours(12),time));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Sync_refreshes_credentials_persists_evidence_limits_retries_and_cascades(bool failFirst)
    {
        await using var db = new CreatorPulseDbContext(new DbContextOptionsBuilder<CreatorPulseDbContext>()
            .UseSqlite("Data Source=:memory:").Options);
        await db.Database.OpenConnectionAsync();
        await db.Database.MigrateAsync();
        var owner = Guid.NewGuid();
        db.Users.Add(new CreatorPulseUser {Id=owner, UserName="live-test"});
        var channel = new ConnectedSocialAccount {UserId=owner,Mode="Live",ExternalId="mine",Platform=SocialPlatform.YouTube,
            GrantedScopes=["yt-analytics.readonly"]};
        db.Add(channel);
        var provider = new EphemeralDataProtectionProvider();
        var protector = provider.CreateProtector("CreatorPulse.SocialCredentials.v1");
        var credential = new SocialAccountCredential {SocialAccountId=channel.Id,
            EncryptedAccessToken=protector.Protect("expired"), EncryptedRefreshToken=protector.Protect("refresh-fixture"),
            ExpiresAtUtc=DateTimeOffset.UtcNow.AddHours(-2)};
        db.Add(credential);
        await db.SaveChangesAsync();
        using var fake = new FixtureProvider { FailFirst=failFirst };
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
            {["Sync:Comments"]="true",["YouTube:ClientId"]="fixture",["YouTube:ClientSecret"]="fixture"}).Build();
        var sync = new AccountSync(db,config,fake,provider);
        await sync.Run(channel,default);
        await sync.Run(channel,default);
        Assert.Equal(1,fake.Refreshes);
        if (failFirst)
        {
            await sync.RetryReport(channel,default);
            Assert.Equal(1,fake.Reports);
            await db.Database.ExecuteSqlRawAsync("UPDATE BriefingJobs SET NextAttempt=0");
            var restarted = new AccountSync(db,config,fake,provider);
            await restarted.RetryReport(channel,default);
        }
        await sync.RetryReport(channel,default);
        Assert.Equal(failFirst ? 2 : 1,fake.Reports);
        Assert.Equal(1,fake.Refreshes);
        Assert.NotEqual("temporary-test-value",credential.EncryptedAccessToken);
        Assert.Equal("temporary-test-value",protector.Unprotect(credential.EncryptedAccessToken));
        Assert.Null(channel.Followers);
        Assert.Equal("Succeeded",(await db.SynchronizationHistory.SingleAsync()).Status);
        var facts = (await EvidenceStore.History(db,channel.Id,default)).Single().GetProperty("facts");
        Assert.Equal(123,facts.GetProperty("watchMinutes").GetDouble());
        Assert.Equal(21,facts.GetProperty("geography").GetProperty("IN").GetInt32());
        Assert.Equal(1,await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM DailyReports").SingleAsync());
        db.Remove(channel);
        await db.SaveChangesAsync();
        Assert.Empty(await EvidenceStore.History(db,channel.Id,default));
        Assert.Empty(await db.SocialAccountCredentials.ToArrayAsync());
        Assert.Empty(await db.MetricSnapshots.ToArrayAsync());
        Assert.Equal(0,await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM DailyReports").SingleAsync());
    }
}
