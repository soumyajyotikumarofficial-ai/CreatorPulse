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
using Microsoft.Extensions.Caching.Memory;

namespace CreatorPulse.API;

public static class ProviderEndpoints
{


    public static WebApplication MapProviderEndpoints(this WebApplication app)
    {
        var providers = app.MapGroup("/api/providers");
        var cache = app.Services.GetRequiredService<IMemoryCache>();
        string PendingKey(ClaimsPrincipal principal) => $"channel-choice:{GetUserId(principal)}";
        providers.MapGet("/youtube/choices", (ClaimsPrincipal principal) =>
            Results.Ok(cache.Get<Pending>(PendingKey(principal))?.Options ?? [])).RequireAuthorization();
        providers.MapPost("/youtube/choices/{choice:guid}", async (ClaimsPrincipal principal, Guid choice,
            CreatorPulseDbContext db, IDataProtectionProvider protection, CancellationToken ct) =>
        {
            var key = PendingKey(principal);
            var pending = cache.Get<Pending>(key);
            if (pending == null) return Results.NotFound();
            var option = pending.Options.SingleOrDefault(c => c.Choice == choice);
            if (option == null || Interlocked.Exchange(ref pending.Used,1) != 0) return Results.Conflict();
            cache.Remove(key);
            var protector = protection.CreateProtector("CreatorPulse.SocialCredentials.v1");
            try
            {
                await StoreAccountAsync(db,GetUserId(principal),SocialPlatform.YouTube,option.Id,option.Name,option.Handle,
                    protector.Unprotect(pending.Access), pending.Refresh == null ? null : protector.Unprotect(pending.Refresh),
                    pending.Expires, pending.Scopes,protector,ct,option.Followers,option.Image,true);
                return Results.NoContent();
            }
            catch (DbUpdateException) { return Results.Conflict(); }
        }).RequireAuthorization().AddEndpointFilter<CsrfValidationEndpointFilter>();

        providers.MapGet("/status", (IConfiguration configuration, HttpRequest request) =>
            Results.Ok(new ProviderStatusResponse(
                InstagramConfigured: HasMetaConfiguration(configuration),
                FacebookLoginRequired: FacebookLogin.Requested(configuration),
                InstagramHostMismatch: FacebookLogin.Enabled(configuration) && !FacebookLogin.MatchesHost(configuration,request),
                YouTubeConfigured: HasYouTubeConfiguration(configuration),
                GoogleSignInConfigured: false,
                GeminiConfigured: !string.IsNullOrWhiteSpace(configuration["Gemini:ApiKey"]) ||
                                  !string.IsNullOrWhiteSpace(configuration["GEMINI_API_KEY"]))))
            .AllowAnonymous();

        providers.MapGet("/{platform}/authorize", (
            string platform,
            HttpRequest request,
            ClaimsPrincipal principal,
            IConfiguration configuration,
            IDataProtectionProvider protectionProvider) =>
        {
            var normalized = NormalizePlatform(platform);
            if (normalized is null) return Results.NotFound();

            var ownerId = GetUserId(principal);
            if (ownerId == EfSocialDataRepository.DemoUserId)
                return Results.Conflict("The shared demo workspace cannot connect live social accounts.");

            var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
            var codeVerifier = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
                .TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var codeChallenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier)))
                .TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var state = protectionProvider.CreateProtector("CreatorPulse.ProviderOAuth.v1")
                .Protect(JsonSerializer.Serialize(new OAuthState(
                    ownerId, normalized.Value, nonce, DateTimeOffset.UtcNow, codeChallenge, codeVerifier)));

            if (normalized == SocialPlatform.Instagram)
            {
                if (!HasMetaConfiguration(configuration)) return Results.Problem("Instagram OAuth is not configured.", statusCode: 503);
                if (FacebookLogin.Requested(configuration))
                {
                    if (!FacebookLogin.MatchesHost(configuration,request))
                        return Results.Problem("Start Instagram sign-in on the registered HTTPS website.",statusCode:400);
                    return Results.Redirect(FacebookLogin.Dialog(configuration, state));
                }
                var redirectUri = configuration["Meta:InstagramRedirectUri"] ??
                                  "http://localhost:5078/api/providers/instagram/callback";
                var query = new Dictionary<string, string?>
                {
                    ["client_id"] = configuration["Meta:AppId"],
                    ["redirect_uri"] = redirectUri,
                    ["response_type"] = "code",
                    ["scope"] = string.Join(",", InstagramScopes(configuration)),
                    ["state"] = state
                };
                return Results.Redirect(QueryHelpers.AddQueryString(
                    "https://www.instagram.com/oauth/authorize", query));
            }

            if (!HasYouTubeConfiguration(configuration)) return Results.Problem("YouTube OAuth is not configured.", statusCode: 503);
            var youtubeRedirect = configuration["YouTube:RedirectUri"] ??
                                  "http://localhost:5078/api/providers/youtube/callback";
            var youtubeQuery = new Dictionary<string, string?>
            {
                ["client_id"] = configuration["YouTube:ClientId"],
                ["redirect_uri"] = youtubeRedirect,
                ["response_type"] = "code",
                ["scope"] = "https://www.googleapis.com/auth/yt-analytics.readonly https://www.googleapis.com/auth/youtube.readonly",
                ["state"] = state,
                ["access_type"] = "offline",
                ["prompt"] = "select_account consent",
                ["code_challenge"] = codeChallenge,
                ["code_challenge_method"] = "S256"
            };
            return Results.Redirect(QueryHelpers.AddQueryString(
                "https://accounts.google.com/o/oauth2/v2/auth", youtubeQuery));
        }).RequireAuthorization();

        providers.MapGet("/{platform}/callback", async (
            string platform,
            string? code,
            string? state,
            string? error,
            IConfiguration configuration,
            ClaimsPrincipal principal,
            IDataProtectionProvider protectionProvider,
            CreatorPulseDbContext db,
            IHttpClientFactory httpClientFactory,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            var frontend = configuration["Frontend:Origin"] ?? "http://localhost:4200";
            var facebook = NormalizePlatform(platform) == SocialPlatform.Instagram && FacebookLogin.Enabled(configuration);
            if (facebook) frontend = FacebookLogin.Redirect(configuration).TrimEnd('/');
            if (string.IsNullOrWhiteSpace(state) || string.IsNullOrWhiteSpace(code))
                return Results.Redirect($"{frontend}/?providerError=authorization-denied");

            OAuthState oauthState;
            try
            {
                var payload = protectionProvider.CreateProtector("CreatorPulse.ProviderOAuth.v1").Unprotect(state);
                oauthState = JsonSerializer.Deserialize<OAuthState>(payload)
                             ?? throw new InvalidOperationException("Invalid OAuth state.");
            }
            catch
            {
                return Results.Redirect($"{frontend}/?providerError=invalid-oauth-state");
            }

            var initiatedBy = Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var currentUserId)
                ? currentUserId
                : Guid.Empty;
            if (initiatedBy == Guid.Empty || initiatedBy != oauthState.OwnerId)
                return Results.Redirect($"{frontend}/?providerError=cross-user-oauth");
            if (DateTimeOffset.UtcNow - oauthState.IssuedAtUtc > TimeSpan.FromMinutes(10))
                return Results.Redirect($"{frontend}/?providerError=oauth-state-expired");
            await db.Database.ExecuteSqlRawAsync("DELETE FROM OAuthUses WHERE UsedAt < unixepoch()-1200", cancellationToken);
            if (await db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO OAuthUses VALUES ({oauthState.Nonce},unixepoch()) ON CONFLICT DO NOTHING", cancellationToken) != 1)
                return Results.Redirect($"{frontend}/?providerError=oauth-state-replayed");

            var normalized = NormalizePlatform(platform);
            if (normalized is null || normalized != oauthState.Platform)
                return Results.Redirect($"{frontend}/?providerError=invalid-provider");

            var stage = "exchange";
            try
            {
                using var client = facebook ? httpClientFactory.CreateClient("facebook-oauth") : httpClientFactory.CreateClient();
                if (facebook)
                {
                    var grant = await FacebookLogin.Exchange(client, configuration, code, false, cancellationToken);
                    stage = "extension";
                    var extended = await FacebookLogin.Exchange(client, configuration,
                        grant.GetProperty("access_token").GetString()!, true, cancellationToken);
                    var token = extended.GetProperty("access_token").GetString()!;
                    // Only the final token's lifetime applies. Unknown expiry still requires
                    // successful Graph permission, Page and profile reads before persistence.
                    var expires = FacebookLogin.Expiry(extended, DateTimeOffset.UtcNow);
                    stage = "permissions";
                    var scopes = await FacebookLogin.Permissions(client, configuration, token, cancellationToken);
                    if (FacebookLogin.MissingPermission(scopes) is { } missing)
                        return Results.Redirect($"{frontend}/?providerError={missing}");
                    stage = "assigned-accounts";
                    var ids = await FacebookLogin.Profiles(client, token, cancellationToken);
                    if (ids.Length == 0) return Results.Redirect($"{frontend}/?providerError=meta-no-account");
                    if (ids.Length != 1)
                        return Results.Redirect($"{frontend}/?providerError=select-one-instagram");
                    stage = "profile";
                    var profile = await ContentReader.Read(client, FacebookLogin.Graph + "/" +
                        Uri.EscapeDataString(ids[0]) + "?fields=id,username,name,profile_picture_url,followers_count",
                        token, cancellationToken);
                    var handle = profile.GetProperty("username").GetString()!;
                    stage = "storage";
                    await StoreAccountAsync(db, oauthState.OwnerId, SocialPlatform.Instagram, ids[0],
                        profile.TryGetProperty("name", out var label) ? label.GetString() ?? handle : handle,
                        handle, token, null, expires,
                        scopes, protectionProvider.CreateProtector("CreatorPulse.SocialCredentials.v1"), cancellationToken,
                        profile.TryGetProperty("followers_count", out var followers) && followers.TryGetInt64(out var total) ? total : null,
                        profile.TryGetProperty("profile_picture_url", out var photo) ? photo.GetString() : null, true);
                }
                else if (normalized == SocialPlatform.Instagram)
                {
                    var redirectUri = configuration["Meta:InstagramRedirectUri"] ??
                                      "http://localhost:5078/api/providers/instagram/callback";
                    var exchange = await client.PostAsync(
                        "https://api.instagram.com/oauth/access_token",
                        new FormUrlEncodedContent(new Dictionary<string, string>
                        {
                            ["client_id"] = configuration["Meta:AppId"]!,
                            ["client_secret"] = configuration["Meta:AppSecret"]!,
                            ["grant_type"] = "authorization_code",
                            ["redirect_uri"] = redirectUri,
                            ["code"] = code
                        }), cancellationToken);
                    var shortJson = await exchange.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
                    if (!exchange.IsSuccessStatusCode)
                        throw new InvalidOperationException("Instagram authorization-code exchange failed.");
                    var shortToken = shortJson.GetProperty("access_token").GetString()
                                     ?? throw new InvalidOperationException("Instagram returned no access token.");
                    var providerUserId = shortJson.TryGetProperty("user_id", out var idElement)
                        ? idElement.ToString()
                        : throw new InvalidOperationException("Missing Instagram profile identifier.");
                    var permissions = shortJson.TryGetProperty("permissions",out var grantedMeta)
                        ? grantedMeta.ValueKind == JsonValueKind.Array
                            ? grantedMeta.EnumerateArray().Select(x=>x.GetString()!).ToArray()
                            : grantedMeta.GetString()!.Split(',',StringSplitOptions.TrimEntries)
                        : new[] {"instagram_business_basic"};
                    if (!permissions.Contains("instagram_business_basic")) throw new InvalidOperationException("Missing profile access.");

                    var extensionUri = $"https://graph.instagram.com/access_token?grant_type=ig_exchange_token&client_secret={Uri.EscapeDataString(configuration["Meta:AppSecret"]!)}&access_token={Uri.EscapeDataString(shortToken)}";
                    using var extensionResponse = await client.GetAsync(extensionUri, cancellationToken);
                    var extensionJson = await extensionResponse.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
                    if (!extensionResponse.IsSuccessStatusCode)
                        throw new InvalidOperationException("Instagram token extension failed.");
                    var accessToken = extensionJson.GetProperty("access_token").GetString()!;
                    var expiresIn = extensionJson.TryGetProperty("expires_in", out var expiresElement)
                        ? expiresElement.GetInt64()
                        : 60 * 24 * 60 * 60L;

                    var profileUri = $"https://graph.instagram.com/me?fields=user_id,username,name,profile_picture_url,followers_count&access_token={Uri.EscapeDataString(accessToken)}";
                    using var profileResponse = await client.GetAsync(profileUri, cancellationToken);
                    var profile = await profileResponse.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
                    if (!profileResponse.IsSuccessStatusCode)
                        throw new InvalidOperationException("Instagram profile retrieval failed.");

                    await StoreAccountAsync(
                        db, oauthState.OwnerId, SocialPlatform.Instagram, providerUserId,
                        profile.TryGetProperty("name",out var name) && !string.IsNullOrEmpty(name.GetString()) ? name.GetString()! : profile.GetProperty("username").GetString()!,
                        profile.GetProperty("username").GetString(),
                        accessToken, null, DateTimeOffset.UtcNow.AddSeconds(expiresIn),
                        InstagramScopes(configuration).Intersect(permissions).ToArray(),
                        protectionProvider.CreateProtector("CreatorPulse.SocialCredentials.v1"),
                        cancellationToken,
                        profile.TryGetProperty("followers_count", out var count) && count.TryGetInt64(out var n) ? n : null,
                        profile.TryGetProperty("profile_picture_url", out var image) ? image.GetString() : null,
                        updateChannelMetadata: true);
                }
                else
                {
                    var youtubeRedirect = configuration["YouTube:RedirectUri"] ??
                                          "http://localhost:5078/api/providers/youtube/callback";
                    var exchange = await client.PostAsync(
                        "https://oauth2.googleapis.com/token",
                        new FormUrlEncodedContent(new Dictionary<string, string>
                        {
                            ["code"] = code,
                            ["client_id"] = configuration["YouTube:ClientId"]!,
                            ["client_secret"] = configuration["YouTube:ClientSecret"]!,
                            ["redirect_uri"] = youtubeRedirect,
                            ["grant_type"] = "authorization_code",
                            ["code_verifier"] = oauthState.CodeVerifier
                        }), cancellationToken);
                    var tokenJson = await exchange.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
                    if (!exchange.IsSuccessStatusCode)
                        throw new InvalidOperationException("YouTube authorization-code exchange failed.");
                    var accessToken = tokenJson.GetProperty("access_token").GetString()!;
                    var refreshToken = tokenJson.TryGetProperty("refresh_token", out var refreshElement)
                        ? refreshElement.GetString()
                        : null;
                    var expiresIn = tokenJson.TryGetProperty("expires_in", out var expiresElement)
                        ? expiresElement.GetInt64()
                        : 3600L;

                    var granted = tokenJson.GetProperty("scope").GetString()!.Split(' ');
                    if (!granted.Contains("https://www.googleapis.com/auth/youtube.readonly"))
                        throw new InvalidOperationException("Channel read permission missing.");
                    var choices = new List<ChannelChoice>();
                    string? pageToken = null;
                    do
                    {
                        var channelQuery = new Dictionary<string, string?>
                        {
                            ["part"] = "id,snippet,statistics",
                            ["mine"] = "true",
                            ["maxResults"] = "50"
                        };
                        if (!string.IsNullOrEmpty(pageToken))
                            channelQuery["pageToken"] = pageToken;
                        using var request = new HttpRequestMessage(HttpMethod.Get,
                            QueryHelpers.AddQueryString(
                                "https://youtube.googleapis.com/youtube/v3/channels", channelQuery));
                        request.Headers.Authorization =
                            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
                        using var channelResponse = await client.SendAsync(request, cancellationToken);
                        if (!channelResponse.IsSuccessStatusCode)
                            throw new InvalidOperationException("YouTube channel discovery failed.");
                        var channelJson = await channelResponse.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);

                        foreach (var channel in channelJson.GetProperty("items").EnumerateArray())
                        {
                            var providerChannelId = channel.GetProperty("id").GetString()!;
                            var snippet = channel.GetProperty("snippet");
                            var title = snippet.GetProperty("title").GetString()!;
                            long? subscribers = null;
                            if (channel.TryGetProperty("statistics", out var statistics) &&
                                !(statistics.TryGetProperty("hiddenSubscriberCount", out var hidden) && hidden.GetBoolean()) &&
                                statistics.TryGetProperty("subscriberCount", out var subscriberCount) &&
                                long.TryParse(subscriberCount.GetString(), NumberStyles.None,
                                    CultureInfo.InvariantCulture, out var parsedSubscribers))
                                subscribers = parsedSubscribers;

                            var thumbnail = GetYouTubeThumbnail(snippet);
                            choices.Add(new ChannelChoice(Guid.NewGuid(),providerChannelId,title,
                                snippet.TryGetProperty("customUrl",out var custom) ? custom.GetString() ?? title : title,
                                subscribers,thumbnail));
                        }

                        pageToken = channelJson.TryGetProperty("nextPageToken", out var nextPageToken)
                            ? nextPageToken.GetString()
                            : null;
                    } while (!string.IsNullOrEmpty(pageToken));

                    var discoveredChannels = choices.Count;
                    var scopes = granted.Where(x=>x.EndsWith(".readonly", StringComparison.Ordinal)).ToArray();
                    var protector = protectionProvider.CreateProtector("CreatorPulse.SocialCredentials.v1");
                    var expires = DateTimeOffset.UtcNow.AddSeconds(expiresIn);
                    cache.Remove(PendingKey(principal));
                    if (discoveredChannels > 1)
                    {
                        cache.Set(PendingKey(principal), new Pending(choices.ToArray(),protector.Protect(accessToken),
                            refreshToken == null ? null : protector.Protect(refreshToken),expires,scopes),TimeSpan.FromMinutes(5));
                        return Results.Redirect($"{frontend}/?selectChannel=1");
                    }
                    if (discoveredChannels == 1)
                    {
                        var option = choices[0];
                        await StoreAccountAsync(db,oauthState.OwnerId,SocialPlatform.YouTube,option.Id,option.Name,option.Handle,
                            accessToken,refreshToken,expires,scopes,protector,cancellationToken,option.Followers,option.Image,true);
                    }
                    var connectedRedirect = QueryHelpers.AddQueryString(
                        $"{frontend}/",
                        new Dictionary<string, string?>
                        {
                            ["providerConnected"] = "youtube",
                            ["channels"] = discoveredChannels.ToString(CultureInfo.InvariantCulture)
                        });
                    await db.SaveChangesAsync(cancellationToken);
                    return Results.Redirect(connectedRedirect);
                }

                await db.SaveChangesAsync(cancellationToken);
                return Results.Redirect($"{frontend}/?providerConnected={platform}");
            }
            catch (DbUpdateException ex) when (ex.InnerException?.Message.Contains("account_limit") == true)
            {
                return Results.Redirect($"{frontend}/?providerError=account-limit");
            }
            catch (Exception exception)
            {
                if (facebook)
                {
                    var number = exception is FacebookLogin.ExchangeFailure failure ? failure.Number : 0;
                    loggerFactory.CreateLogger("CreatorPulse.ProviderOAuth").LogWarning(
                        "Meta connection failed during {Stage}, provider code {Number}, type {Type}",
                        stage, number, exception.GetType().Name);
                    return Results.Redirect($"{frontend}/?providerError=meta-{stage}&metaCode={number}");
                }
                loggerFactory.CreateLogger("CreatorPulse.ProviderOAuth").LogError(
                    "Social provider authorization failed for owner {OwnerId}, platform {Platform} (error type {ErrorType}).",
                    oauthState.OwnerId, normalized, exception.GetType().Name);
                return Results.Redirect($"{frontend}/?providerError=provider-connection-failed");
            }
        }).RequireAuthorization();

        providers.MapDelete("/{platform}/{accountId}", async (
            string platform, bool? revoke, IDataProtectionProvider provider, IHttpClientFactory clients,
            Guid accountId,
            ClaimsPrincipal principal,
            CreatorPulseDbContext db,
            CancellationToken cancellationToken) =>
        {
            var normalized = NormalizePlatform(platform);
            if (normalized is null) return Results.NotFound();
            var ownerId = GetUserId(principal);
            var account = await db.SocialAccounts.FirstOrDefaultAsync(
                item => item.Id == accountId && item.UserId == ownerId && item.Platform == normalized,
                cancellationToken);
            if (account is null || account.Mode == "Demo") return Results.NotFound();

            var credential = await db.SocialAccountCredentials.FirstOrDefaultAsync(
                item => item.SocialAccountId == accountId, cancellationToken);
            if (revoke == true && credential != null && account.Platform == SocialPlatform.YouTube)
            {
                var protector = provider.CreateProtector("CreatorPulse.SocialCredentials.v1");
                using var client = clients.CreateClient();
                try
                {
                    using var result = await client.PostAsync("https://oauth2.googleapis.com/revoke",
                        new FormUrlEncodedContent(new Dictionary<string,string>
                        {
                            ["token"]=protector.Unprotect(credential.EncryptedRefreshToken ?? credential.EncryptedAccessToken)
                        }),cancellationToken);
                    if (!result.IsSuccessStatusCode) return Results.Problem("Remote revocation failed. Remove the grant in Google settings.",statusCode:502);
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested) { return Results.StatusCode(502); }
            }
            cache.Remove(PendingKey(principal));
            if (credential is not null) db.SocialAccountCredentials.Remove(credential);
            db.SocialAccounts.Remove(account);
            await db.SaveChangesAsync(cancellationToken);
            return Results.NoContent();
        }).RequireAuthorization().AddEndpointFilter<CsrfValidationEndpointFilter>();

        providers.MapPost("/{platform}/{accountId}/sync", async (AccountSync sync,
            string platform,
            Guid accountId,
            ClaimsPrincipal principal,
            IConfiguration configuration,
            CreatorPulseDbContext db,
            IHttpClientFactory httpClientFactory,
            IDataProtectionProvider protectionProvider,
            CancellationToken cancellationToken) =>
        {
            var normalized = NormalizePlatform(platform);
            if (normalized is null) return Results.NotFound();
            var ownerId = GetUserId(principal);
            var account = await db.SocialAccounts.FirstOrDefaultAsync(
                item => item.Id == accountId && item.UserId == ownerId && item.Platform == normalized,
                cancellationToken);
            if (account is null || account.Mode == "Demo") return Results.NotFound();

            return await sync.Run(account, cancellationToken);
        }).RequireAuthorization().AddEndpointFilter<CsrfValidationEndpointFilter>();

        return app;
    }

    private static Guid GetUserId(ClaimsPrincipal principal) =>
        Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
            ? id
            : throw new UnauthorizedAccessException();

    private static SocialPlatform? NormalizePlatform(string platform) =>
        platform.Equals("instagram", StringComparison.OrdinalIgnoreCase) ? SocialPlatform.Instagram
        : platform.Equals("youtube", StringComparison.OrdinalIgnoreCase) ? SocialPlatform.YouTube
        : null;

    private static string[] InstagramScopes(IConfiguration config)
    {
        var scopes = new List<string> { "instagram_business_basic" };
        if (config.GetValue("Meta:Insights",false)) scopes.Add("instagram_business_manage_insights");
        if (config.GetValue("Sync:Comments",false)) scopes.Add("instagram_business_manage_comments");
        return scopes.ToArray();
    }

    private static bool HasMetaConfiguration(IConfiguration configuration) =>
        IsConfigured(configuration["Meta:AppId"]) &&
        IsConfigured(configuration["Meta:AppSecret"]) &&
        (!FacebookLogin.Requested(configuration) || FacebookLogin.Enabled(configuration));

    private static bool HasYouTubeConfiguration(IConfiguration configuration) =>
        IsConfigured(configuration["YouTube:ClientId"]) &&
        IsConfigured(configuration["YouTube:ClientSecret"]);

    private static bool IsConfigured(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        !value.Contains("replace-me", StringComparison.OrdinalIgnoreCase) &&
        !value.Contains("placeholder", StringComparison.OrdinalIgnoreCase);

    private static string? GetYouTubeThumbnail(JsonElement snippet)
    {
        if (!snippet.TryGetProperty("thumbnails", out var thumbnails))
            return null;

        foreach (var size in new[] { "high", "medium", "default" })
        {
            if (thumbnails.TryGetProperty(size, out var thumbnail) &&
                thumbnail.TryGetProperty("url", out var url))
                return url.GetString();
        }

        return null;
    }

    private static async Task StoreAccountAsync(
        CreatorPulseDbContext db,
        Guid ownerId,
        SocialPlatform platform,
        string providerId,
        string name,
        string? handle,
        string accessToken,
        string? refreshToken,
        DateTimeOffset? expiresAt,
        string[] scopes,
        IDataProtector credentialProtector,
        CancellationToken cancellationToken,
        long? followers = null,
        string? profileImage = null,
        bool updateChannelMetadata = false)
    {
        var account = await db.SocialAccounts.FirstOrDefaultAsync(
            item => item.UserId == ownerId &&
                     item.Platform == platform &&
                     item.ExternalId == providerId,
            cancellationToken);
        if (account is null)
        {
            account = new ConnectedSocialAccount
            {
                Id = Guid.NewGuid(),
                UserId = ownerId,
                ExternalId = providerId,
                Platform = platform,
                Name = name,
                Handle = handle ?? name,
                Status = ConnectionStatus.Connected,
                Mode = "Live",
                GrantedScopes = scopes,
                TokenExpiresAtUtc = expiresAt,
                Followers = updateChannelMetadata ? followers : null,
                ProfileImage = updateChannelMetadata ? profileImage ?? string.Empty : string.Empty
            };
            db.SocialAccounts.Add(account);
        }
        else
        {
            account.LastSyncedAtUtc = null;
            account.Name = name;
            account.Handle = handle ?? name;
            account.Status = ConnectionStatus.Connected;
            account.Mode = "Live";
            account.GrantedScopes = scopes;
            account.TokenExpiresAtUtc = expiresAt;
        }
        if (updateChannelMetadata)
        {
            account.Followers = followers;
            account.ProfileImage = profileImage ?? string.Empty;
        }

        // Save the account and credential atomically after credential protection succeeds.
        var credential = await db.SocialAccountCredentials.FirstOrDefaultAsync(
            item => item.SocialAccountId == account.Id, cancellationToken);
        if (credential is null)
        {
            db.SocialAccountCredentials.Add(new SocialAccountCredential
            {
                Id = Guid.NewGuid(),
                SocialAccountId = account.Id,
                EncryptedAccessToken = credentialProtector.Protect(accessToken),
                EncryptedRefreshToken = refreshToken is null
                    ? null
                    : credentialProtector.Protect(refreshToken),
                ExpiresAtUtc = expiresAt
            });
        }
        else
        {
            credential.EncryptedAccessToken = credentialProtector.Protect(accessToken);
            if (refreshToken is not null)
                credential.EncryptedRefreshToken = credentialProtector.Protect(refreshToken);
            credential.ExpiresAtUtc = expiresAt;
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    private sealed record ChannelChoice(Guid Choice, string Id, string Name, string Handle, long? Followers, string? Image);
    private sealed class Pending(ChannelChoice[] options, string access, string? refresh, DateTimeOffset expires, string[] scopes)
    {
        public ChannelChoice[] Options => options;
        public string Access => access;
        public string? Refresh => refresh;
        public DateTimeOffset Expires => expires;
        public string[] Scopes => scopes;
        public int Used;
    }

    private sealed record OAuthState(
        Guid OwnerId,
        SocialPlatform Platform,
        string Nonce,
        DateTimeOffset IssuedAtUtc,
        string CodeChallenge,
        string CodeVerifier);
    public sealed record ProviderStatusResponse(
        bool InstagramConfigured,
        bool FacebookLoginRequired,
        bool InstagramHostMismatch,
        bool YouTubeConfigured,
        bool GoogleSignInConfigured,
        bool GeminiConfigured);
}
