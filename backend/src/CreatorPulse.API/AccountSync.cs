using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Globalization;
using System.Collections.Concurrent;
using CreatorPulse.Domain;
using CreatorPulse.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace CreatorPulse.API;

public sealed class AccountSync(CreatorPulseDbContext db, IConfiguration configuration,
    IHttpClientFactory httpClientFactory, IDataProtectionProvider protectionProvider, InstagramDiscovery? discovery = null)
{
    private static readonly ConcurrentDictionary<Guid, byte> Running = new();

    public async Task RetryReport(ConnectedSocialAccount account, CancellationToken ct)
    {
        if (!Running.TryAdd(account.Id, 0)) return;
        try { await GenerateReport(account, ct); }
        finally { Running.TryRemove(account.Id, out _); }
    }

    private async Task GenerateReport(ConnectedSocialAccount account, CancellationToken cancellationToken)
    {
        var synced = account.LastSyncedAtUtc;
        var claimed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE BriefingJobs SET Attempts=Attempts+1,Status='Generating',NextAttempt=unixepoch()+900
            WHERE AccountId={account.Id} AND Synced={synced} AND Status IN ('Pending','Generating')
            AND NextAttempt<=unixepoch() AND Attempts < 4
            """,cancellationToken);
        if (claimed == 0) return;
        try
        {
            await RequestReport(account,cancellationToken);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE BriefingJobs SET Status=CASE WHEN Attempts>=4 THEN 'Failed' ELSE 'Pending' END,
                NextAttempt=unixepoch()+300*(1 << (Attempts-1)) WHERE AccountId={account.Id} AND Synced={synced}
                """, cancellationToken);
        }
    }

    private async Task RequestReport(ConnectedSocialAccount account, CancellationToken cancellationToken)
    {
        var repository = new EfSocialDataRepository(db);
        var profile = await repository.GetAccountAsync(account.UserId, account.Id.ToString(), cancellationToken);
        var items = await repository.GetContentAsync(account.UserId,
            account.Id.ToString(), null, null, null, cancellationToken);
        using var ai = httpClientFactory.CreateClient("ai");
        using var report = await ai.PostAsJsonAsync("/workflow", await EvidenceStore.Prepare(db,profile!,items,cancellationToken), cancellationToken);
        report.EnsureSuccessStatusCode();
        var body = await report.Content.ReadAsStringAsync(cancellationToken);
        using var json = JsonDocument.Parse(body);
        var data = json.RootElement;
        if (string.IsNullOrWhiteSpace(data.GetProperty("provider").GetString()) ||
            string.IsNullOrWhiteSpace(data.GetProperty("summary").GetString()) ||
            data.GetProperty("recommendations").EnumerateArray().Any(r => string.IsNullOrWhiteSpace(r.GetProperty("evidence").GetString())))
            throw new InvalidDataException("Invalid report");
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var current = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE BriefingJobs SET Status='Succeeded' WHERE AccountId={account.Id} AND Synced={account.LastSyncedAtUtc} AND Status='Generating'
            """,cancellationToken);
        if (current == 1)
        {
            await IdeaTracker.Remember(db,account.Id,data,cancellationToken);
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO DailyReports VALUES ({account.Id},date({account.LastSyncedAtUtc}),{body}) ON CONFLICT(AccountId,Day) DO UPDATE SET Body=excluded.Body", cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
    }

    private int PageLimit => Math.Clamp(configuration.GetValue("Sync:Pages", 3), 1, 10);

    public static bool ShouldSampleComments(IConfiguration config, ConnectedSocialAccount account) =>
        (config.GetValue("Sync:SampleAuthorizedComments", false) || config.GetValue("Sync:Comments", false)) &&
        (account.Platform == SocialPlatform.YouTube ||
         account.GrantedScopes.Any(scope => scope is "instagram_business_manage_comments" or "instagram_manage_comments"));

    public async Task<IResult> Run(ConnectedSocialAccount account, CancellationToken cancellationToken)
    {
        if (!Running.TryAdd(account.Id, 0)) return Results.Conflict();
        try
        {
            var attempts = await db.SynchronizationHistory.Where(x => x.SocialAccountId == account.Id)
                .Select(x => x.StartedAtUtc).ToListAsync(cancellationToken);
            if (attempts.Any(t => t > DateTimeOffset.UtcNow.AddMinutes(-15)))
                return Results.StatusCode(429);
            var lease = await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO SyncLeases VALUES({account.Id},unixepoch()) ON CONFLICT(AccountId)
                DO UPDATE SET Started=excluded.Started WHERE SyncLeases.Started < unixepoch()-900
                """, cancellationToken);
            if (lease != 1) return Results.StatusCode(429);
            var history = new SynchronizationHistory
            {
                Id = Guid.NewGuid(),
                SocialAccountId = account.Id,
                StartedAtUtc = DateTimeOffset.UtcNow,
                Status = "Running"
            };
            db.SynchronizationHistory.Add(history);
            await db.SaveChangesAsync(cancellationToken);

            try
            {
                var credential = await db.SocialAccountCredentials.FirstAsync(
                    item => item.SocialAccountId == account.Id, cancellationToken);
                var protector = protectionProvider.CreateProtector("CreatorPulse.SocialCredentials.v1");
                using var client = httpClientFactory.CreateClient();

                var facts = new Observations();
                var readComments = ShouldSampleComments(configuration, account);
                if (account.Platform == SocialPlatform.YouTube)
                {
                    var accessToken = await GetYouTubeAccessTokenAsync(
                        credential, account, configuration, protector, client, db, cancellationToken);
                    using var request = new HttpRequestMessage(HttpMethod.Get,
                        $"https://youtube.googleapis.com/youtube/v3/channels?part=snippet,statistics,contentDetails&id={Uri.EscapeDataString(account.ExternalId)}");
                    request.Headers.Authorization =
                        new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
                    using var response = await client.SendAsync(request, cancellationToken);
                    response.EnsureSuccessStatusCode();
                    var json = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
                    if (!response.IsSuccessStatusCode)
                        throw new InvalidOperationException("YouTube synchronization failed.");
                    var channel = json.GetProperty("items").EnumerateArray().FirstOrDefault();
                    if (channel.ValueKind == JsonValueKind.Undefined)
                        throw new HttpRequestException("Channel access lost",null,System.Net.HttpStatusCode.Unauthorized);
                    if (channel.GetProperty("id").GetString() != account.ExternalId) throw new InvalidDataException();
                    {
                        await ContentReader.YouTube(db, account, client, accessToken, channel, cancellationToken, PageLimit);
                        var stats = channel.GetProperty("statistics");
                        facts.Publications = stats.TryGetProperty("videoCount",out var videos) && long.TryParse(videos.GetString(),out var v) ? v : null;
                        facts.TotalViews = stats.TryGetProperty("viewCount",out var views) && long.TryParse(views.GetString(),out var n) ? n : null;
                        await ProviderInsights.Collect(db,account,client,accessToken,facts,readComments,cancellationToken,configuration["YouTube:ApiKey"]);
                        account.Followers =
                            !(stats.TryGetProperty("hiddenSubscriberCount", out var hidden) && hidden.GetBoolean()) &&
                            stats.TryGetProperty("subscriberCount", out var subscribers) &&
                            long.TryParse(subscribers.GetString(), NumberStyles.None,
                                CultureInfo.InvariantCulture, out var followerCount)
                                ? followerCount
                                : null;
                    }
                }
                else
                {
                    var accessToken = protector.Unprotect(credential.EncryptedAccessToken);
                    if (!account.GrantedScopes.Contains("instagram_basic") && credential.ExpiresAtUtc < DateTimeOffset.UtcNow.AddDays(7))
                    {
                        using var renewal = await client.GetAsync("https://graph.instagram.com/refresh_access_token?grant_type=ig_refresh_token&access_token="
                            + Uri.EscapeDataString(accessToken), cancellationToken);
                        renewal.EnsureSuccessStatusCode();
                        var renewed = await renewal.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
                        accessToken = renewed.GetProperty("access_token").GetString()!;
                        credential.EncryptedAccessToken = protector.Protect(accessToken);
                        credential.ExpiresAtUtc = DateTimeOffset.UtcNow.AddSeconds(renewed.GetProperty("expires_in").GetInt64());
                        account.TokenExpiresAtUtc = credential.ExpiresAtUtc;
                        await db.SaveChangesAsync(cancellationToken);
                    }
                    var profileUri = $"{FacebookLogin.GraphFor(account)}/{Uri.EscapeDataString(account.ExternalId)}?fields=username,name,followers_count,media_count,profile_picture_url";
                    var json = await ContentReader.Read(client, profileUri, accessToken, cancellationToken);
                    await ContentReader.Instagram(db, account, client, accessToken, cancellationToken, PageLimit);
                    facts.Publications = json.TryGetProperty("media_count",out var media) && media.TryGetInt64(out var m) ? m : null;
                    account.ProfileImage = json.TryGetProperty("profile_picture_url",out var image) ? image.GetString() ?? "" : "";
                    account.Followers = null;
                    await ProviderInsights.Collect(db,account,client,accessToken,facts,readComments,cancellationToken);
                    if (json.TryGetProperty("followers_count", out var followers) &&
                        followers.TryGetInt64(out var followerCount))
                        account.Followers = followerCount;
                }

                {
                    var instagram=account.Platform==SocialPlatform.Instagram ?
                        discovery : null;
                    try { await Watchlist.Refresh(db, account.Id, client, configuration, cancellationToken,instagram); }
                    catch (Exception) when (!cancellationToken.IsCancellationRequested)
                    {
                        history.Error = "Competitor refresh unavailable.";
                    }
                }
                account.Status = ConnectionStatus.Connected;
                account.LastSyncedAtUtc = DateTimeOffset.UtcNow;
                history.CompletedAtUtc = DateTimeOffset.UtcNow;
                history.Status = facts.Missing.Count == 0 && history.Error == null ? "Succeeded" : "Partial";
                await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
                {
                    await db.SaveChangesAsync(cancellationToken);
                    await EvidenceStore.Save(db,account,facts,cancellationToken);
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO ContentRefresh SELECT DISTINCT SocialContentId,unixepoch()
                        FROM MetricSnapshots WHERE CapturedAtUtc >= {history.StartedAtUtc}
                        AND SocialContentId IN (SELECT Id FROM SocialContent WHERE SocialAccountId={account.Id})
                        ON CONFLICT(ContentId) DO UPDATE SET Seen=excluded.Seen
                        """, cancellationToken);
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO BriefingJobs VALUES ({account.Id},{account.LastSyncedAtUtc},'Pending',0,0)
                        ON CONFLICT(AccountId) DO UPDATE SET Synced=excluded.Synced, Status='Pending', Attempts=0, NextAttempt=0
                        """,cancellationToken);
                    await transaction.CommitAsync(cancellationToken);
                }
                try { await GenerateReport(account,cancellationToken); }
                catch (Exception) when (!cancellationToken.IsCancellationRequested)
                {
                    // The committed job survives even if its claim temporarily fails.
                    return Results.Ok(new { accountId=account.Id, account.Status, account.LastSyncedAtUtc, briefing="Pending" });
                }
                return Results.Ok(new { accountId = account.Id, account.Status, account.LastSyncedAtUtc });
            }
            catch (Exception failure)
            {
                db.ChangeTracker.Clear();
                db.Attach(history);
                if (failure is HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized })
                {
                    db.Attach(account);
                    account.Status = ConnectionStatus.ReauthorizationRequired;
                    db.Entry(account).Property(x => x.Status).IsModified = true;
                }
                history.CompletedAtUtc = DateTimeOffset.UtcNow;
                history.Status = "Failed";
                history.Error = "Provider synchronization failed. Check permissions and quota.";
                await db.SaveChangesAsync(cancellationToken);
                return Results.Problem(
                    "Provider synchronization failed. Check permissions and quota.",
                    statusCode: StatusCodes.Status502BadGateway);
            }
        }
        finally { Running.TryRemove(account.Id, out _); }
    }

    private static async Task<string> GetYouTubeAccessTokenAsync(
        SocialAccountCredential credential,
        ConnectedSocialAccount account,
        IConfiguration configuration,
        IDataProtector credentialProtector,
        HttpClient client,
        CreatorPulseDbContext db,
        CancellationToken cancellationToken)
    {
        if (credential.ExpiresAtUtc is null ||
            credential.ExpiresAtUtc > DateTimeOffset.UtcNow.AddMinutes(2))
            return credentialProtector.Unprotect(credential.EncryptedAccessToken);

        if (string.IsNullOrWhiteSpace(credential.EncryptedRefreshToken))
            throw new InvalidOperationException("YouTube authorization has expired and no refresh token is available.");

        var refreshToken = credentialProtector.Unprotect(credential.EncryptedRefreshToken);
        using var response = await client.PostAsync(
            "https://oauth2.googleapis.com/token",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = configuration["YouTube:ClientId"]!,
                ["client_secret"] = configuration["YouTube:ClientSecret"]!,
                ["refresh_token"] = refreshToken,
                ["grant_type"] = "refresh_token"
            }), cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException("Refresh failed",null,response.StatusCode == System.Net.HttpStatusCode.BadRequest ? System.Net.HttpStatusCode.Unauthorized : response.StatusCode);

        var tokenJson = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
        var accessToken = tokenJson.GetProperty("access_token").GetString()
                          ?? throw new InvalidOperationException("Google returned no refreshed access token.");
        var expiresIn = tokenJson.TryGetProperty("expires_in", out var expiresElement)
            ? expiresElement.GetInt64()
            : 3600L;
        var expiresAt = DateTimeOffset.UtcNow.AddSeconds(expiresIn);
        credential.EncryptedAccessToken = credentialProtector.Protect(accessToken);
        credential.ExpiresAtUtc = expiresAt;
        if (tokenJson.TryGetProperty("refresh_token", out var newRefreshToken) &&
            !string.IsNullOrWhiteSpace(newRefreshToken.GetString()))
            credential.EncryptedRefreshToken = credentialProtector.Protect(newRefreshToken.GetString()!);
        account.TokenExpiresAtUtc = expiresAt;
        await db.SaveChangesAsync(cancellationToken);
        return accessToken;
    }

}
