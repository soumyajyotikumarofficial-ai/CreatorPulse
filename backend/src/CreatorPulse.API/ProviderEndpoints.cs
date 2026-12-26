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

public static class ProviderEndpoints
{
    private static readonly ConcurrentDictionary<string, DateTimeOffset> UsedOAuthStates = new();

    public static WebApplication MapProviderEndpoints(this WebApplication app)
    {
        var providers = app.MapGroup("/api/providers");

        providers.MapGet("/status", (IConfiguration configuration) =>
            Results.Ok(new ProviderStatusResponse(
                InstagramConfigured: HasMetaConfiguration(configuration),
                YouTubeConfigured: HasYouTubeConfiguration(configuration),
                GoogleSignInConfigured: HasYouTubeConfiguration(configuration),
                GeminiConfigured: !string.IsNullOrWhiteSpace(configuration["Gemini:ApiKey"]) ||
                                  !string.IsNullOrWhiteSpace(configuration["GEMINI_API_KEY"]))))
            .AllowAnonymous();

        providers.MapGet("/{platform}/authorize", (
            string platform,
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
                var redirectUri = configuration["Meta:InstagramRedirectUri"] ??
                                  "http://localhost:5078/api/providers/instagram/callback";
                var query = new Dictionary<string, string?>
                {
                    ["client_id"] = configuration["Meta:AppId"],
                    ["redirect_uri"] = redirectUri,
                    ["response_type"] = "code",
                    ["scope"] = "instagram_business_basic,instagram_business_manage_comments",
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
                ["client_id"] = configuration["Authentication:Google:ClientId"],
                ["redirect_uri"] = youtubeRedirect,
                ["response_type"] = "code",
                ["scope"] = "openid email https://www.googleapis.com/auth/youtube.readonly",
                ["state"] = state,
                ["access_type"] = "offline",
                ["prompt"] = "select_account consent",
                ["include_granted_scopes"] = "true",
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
            if (!UsedOAuthStates.TryAdd(oauthState.Nonce, DateTimeOffset.UtcNow))
                return Results.Redirect($"{frontend}/?providerError=oauth-state-replayed");

            var normalized = NormalizePlatform(platform);
            if (normalized is null || normalized != oauthState.Platform)
                return Results.Redirect($"{frontend}/?providerError=invalid-provider");

            try
            {
                using var client = httpClientFactory.CreateClient();
                if (normalized == SocialPlatform.Instagram)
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
                        : "unknown";

                    var extensionUri = $"https://graph.instagram.com/access_token?grant_type=ig_exchange_token&client_secret={Uri.EscapeDataString(configuration["Meta:AppSecret"]!)}&access_token={Uri.EscapeDataString(shortToken)}";
                    using var extensionResponse = await client.GetAsync(extensionUri, cancellationToken);
                    var extensionJson = await extensionResponse.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
                    if (!extensionResponse.IsSuccessStatusCode)
                        throw new InvalidOperationException("Instagram token extension failed.");
                    var accessToken = extensionJson.GetProperty("access_token").GetString()!;
                    var expiresIn = extensionJson.TryGetProperty("expires_in", out var expiresElement)
                        ? expiresElement.GetInt64()
                        : 60 * 24 * 60 * 60L;

                    var profileUri = $"https://graph.instagram.com/me?fields=user_id,username,name&access_token={Uri.EscapeDataString(accessToken)}";
                    using var profileResponse = await client.GetAsync(profileUri, cancellationToken);
                    var profile = await profileResponse.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
                    if (!profileResponse.IsSuccessStatusCode)
                        throw new InvalidOperationException("Instagram profile retrieval failed.");

                    await StoreAccountAsync(
                        db, oauthState.OwnerId, SocialPlatform.Instagram, providerUserId,
                        (profile.TryGetProperty("username", out var username) ? username.GetString() : null) ?? providerUserId,
                        profile.TryGetProperty("name", out var name) ? name.GetString()
                            : (profile.TryGetProperty("username", out var fallbackUsername) ? fallbackUsername.GetString() : providerUserId),
                        accessToken, null, DateTimeOffset.UtcNow.AddSeconds(expiresIn),
                        ["instagram_business_basic", "instagram_business_manage_comments"],
                        protectionProvider.CreateProtector("CreatorPulse.SocialCredentials.v1"),
                        cancellationToken);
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
                            ["client_id"] = configuration["Authentication:Google:ClientId"]!,
                            ["client_secret"] = configuration["Authentication:Google:ClientSecret"]!,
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

                    var discoveredChannels = 0;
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
                                statistics.TryGetProperty("subscriberCount", out var subscriberCount) &&
                                long.TryParse(subscriberCount.GetString(), NumberStyles.None,
                                    CultureInfo.InvariantCulture, out var parsedSubscribers))
                                subscribers = parsedSubscribers;

                            var thumbnail = GetYouTubeThumbnail(snippet);
                            await StoreAccountAsync(
                                db, oauthState.OwnerId, SocialPlatform.YouTube, providerChannelId, title,
                                snippet.TryGetProperty("customUrl", out var customUrl)
                                    ? customUrl.GetString()
                                    : title,
                                accessToken, refreshToken, DateTimeOffset.UtcNow.AddSeconds(expiresIn),
                                ["youtube.readonly"],
                                protectionProvider.CreateProtector("CreatorPulse.SocialCredentials.v1"),
                                cancellationToken,
                                subscribers,
                                thumbnail,
                                updateChannelMetadata: true);
                            discoveredChannels++;
                        }

                        pageToken = channelJson.TryGetProperty("nextPageToken", out var nextPageToken)
                            ? nextPageToken.GetString()
                            : null;
                    } while (!string.IsNullOrEmpty(pageToken));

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
            catch (Exception exception)
            {
                loggerFactory.CreateLogger("CreatorPulse.ProviderOAuth").LogError(
                    "Social provider authorization failed for owner {OwnerId}, platform {Platform} (error type {ErrorType}).",
                    oauthState.OwnerId, normalized, exception.GetType().Name);
                return Results.Redirect($"{frontend}/?providerError=provider-connection-failed");
            }
        }).RequireAuthorization();

        providers.MapDelete("/{platform}/{accountId}", async (
            string platform,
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
            if (account is null) return Results.NotFound();

            var credential = await db.SocialAccountCredentials.FirstOrDefaultAsync(
                item => item.SocialAccountId == accountId, cancellationToken);
            if (credential is not null) db.SocialAccountCredentials.Remove(credential);
            db.SocialAccounts.Remove(account);
            await db.SaveChangesAsync(cancellationToken);
            return Results.NoContent();
        }).RequireAuthorization().AddEndpointFilter<CsrfValidationEndpointFilter>();

        providers.MapPost("/{platform}/{accountId}/sync", async (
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
            if (account is null) return Results.NotFound();
            if (account.Mode == "Demo")
                return Results.Conflict("Demo accounts cannot be synchronized with a live provider.");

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

                if (normalized == SocialPlatform.YouTube)
                {
                    var accessToken = await GetYouTubeAccessTokenAsync(
                        credential, account, configuration, protector, client, db, cancellationToken);
                    using var request = new HttpRequestMessage(HttpMethod.Get,
                        $"https://youtube.googleapis.com/youtube/v3/channels?part=snippet,statistics&id={Uri.EscapeDataString(account.ExternalId)}");
                    request.Headers.Authorization =
                        new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
                    using var response = await client.SendAsync(request, cancellationToken);
                    var json = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
                    if (!response.IsSuccessStatusCode)
                        throw new InvalidOperationException("YouTube synchronization failed.");
                    var channel = json.GetProperty("items").EnumerateArray().FirstOrDefault();
                    if (channel.ValueKind != JsonValueKind.Undefined)
                    {
                        var stats = channel.GetProperty("statistics");
                        account.Followers =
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
                    var profileUri = $"https://graph.instagram.com/{Uri.EscapeDataString(account.ExternalId)}?fields=username,name,followers_count&access_token={Uri.EscapeDataString(accessToken)}";
                    using var response = await client.GetAsync(profileUri, cancellationToken);
                    var json = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
                    if (!response.IsSuccessStatusCode)
                        throw new InvalidOperationException("Instagram synchronization failed.");
                    if (json.TryGetProperty("followers_count", out var followers) &&
                        followers.TryGetInt64(out var followerCount))
                        account.Followers = followerCount;
                }

                account.Status = ConnectionStatus.Connected;
                account.LastSyncedAtUtc = DateTimeOffset.UtcNow;
                history.CompletedAtUtc = DateTimeOffset.UtcNow;
                history.Status = "Succeeded";
                await db.SaveChangesAsync(cancellationToken);
                return Results.Ok(new { accountId = account.Id, account.Status, account.LastSyncedAtUtc });
            }
            catch
            {
                account.Status = ConnectionStatus.ReauthorizationRequired;
                history.CompletedAtUtc = DateTimeOffset.UtcNow;
                history.Status = "Failed";
                history.Error = "Provider synchronization failed. Reauthorize the account.";
                await db.SaveChangesAsync(cancellationToken);
                return Results.Problem(
                    "Provider synchronization failed. Reauthorize the account.",
                    statusCode: StatusCodes.Status502BadGateway);
            }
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

    private static bool HasMetaConfiguration(IConfiguration configuration) =>
        IsConfigured(configuration["Meta:AppId"]) &&
        IsConfigured(configuration["Meta:AppSecret"]);

    private static bool HasYouTubeConfiguration(IConfiguration configuration) =>
        IsConfigured(configuration["Authentication:Google:ClientId"]) &&
        IsConfigured(configuration["Authentication:Google:ClientSecret"]);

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
                ["client_id"] = configuration["Authentication:Google:ClientId"]!,
                ["client_secret"] = configuration["Authentication:Google:ClientSecret"]!,
                ["refresh_token"] = refreshToken,
                ["grant_type"] = "refresh_token"
            }), cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException("YouTube access-token refresh failed.");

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

    private static async Task StoreAccountAsync(
        CreatorPulseDbContext db,
        Guid ownerId,
        SocialPlatform platform,
        string providerId,
        string name,
        string? handle,
        string accessToken,
        string? refreshToken,
        DateTimeOffset expiresAt,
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

    private sealed record OAuthState(
        Guid OwnerId,
        SocialPlatform Platform,
        string Nonce,
        DateTimeOffset IssuedAtUtc,
        string CodeChallenge,
        string CodeVerifier);
    public sealed record ProviderStatusResponse(
        bool InstagramConfigured,
        bool YouTubeConfigured,
        bool GoogleSignInConfigured,
        bool GeminiConfigured);
}
