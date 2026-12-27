using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using CreatorPulse.API;
using CreatorPulse.Application;
using CreatorPulse.Domain;
using CreatorPulse.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Xunit;

public sealed class ApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;
    public ApiTests(WebApplicationFactory<Program> factory) => _factory=factory;

    private async Task<HttpClient> CreateDemoClientAsync()
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        var csrfResponse = await client.GetAsync("/api/auth/csrf");
        csrfResponse.EnsureSuccessStatusCode();
        var csrf = await csrfResponse.Content.ReadFromJsonAsync<CsrfTokenResponse>();
        Assert.NotNull(csrf);

        using var demoRequest = new HttpRequestMessage(HttpMethod.Post, "/api/auth/demo");
        demoRequest.Headers.Add("X-CSRF-TOKEN", csrf.RequestToken);
        using var demoResponse = await client.SendAsync(demoRequest);
        Assert.True(demoResponse.IsSuccessStatusCode, await demoResponse.Content.ReadAsStringAsync());
        return client;
    }

    [Fact]
    public async Task Health_is_available() {
        using var client=_factory.CreateClient();
        var response=await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK,response.StatusCode);
    }

    [Fact]
    public async Task Protected_api_requires_a_signed_in_user()
    {
        using var client = _factory.CreateClient();
        var response = await client.GetAsync("/api/dashboard");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Demo_authentication_requires_csrf_token()
    {
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await client.GetAsync("/api/auth/csrf");
        var response = await client.PostAsync("/api/auth/demo", content: null);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Registration_creates_a_cookie_session_scoped_to_the_new_user()
    {
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        var csrfResponse = await client.GetAsync("/api/auth/csrf");
        var csrf = await csrfResponse.Content.ReadFromJsonAsync<CsrfTokenResponse>();
        Assert.NotNull(csrf);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/register")
        {
            Content = JsonContent.Create(new RegistrationRequest(
                $"creator-{Guid.NewGuid():N}@example.local",
                "GoodPass!12345",
                "New Creator", "GoodPass!12345"))
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf.RequestToken);
        using var registerResponse = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, registerResponse.StatusCode);

        var meResponse = await client.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, meResponse.StatusCode);
        var me = await meResponse.Content.ReadFromJsonAsync<AuthenticatedUserResponse>();
        Assert.NotNull(me);
        Assert.Equal("New Creator", me.DisplayName);

        var accountsResponse = await client.GetAsync("/api/accounts");
        Assert.Equal(HttpStatusCode.OK, accountsResponse.StatusCode);
        var accounts = await accountsResponse.Content.ReadFromJsonAsync<JsonElement[]>();
        Assert.NotNull(accounts);
        Assert.Empty(accounts);
    }

    [Fact]
    public async Task YouTube_authorization_allows_choosing_a_google_account()
    {
        using var configuredFactory = _factory.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["YouTube:ClientId"] = "test-client-id",
                    ["YouTube:ClientSecret"] = "test-client-secret"
                })));
        using var client = configuredFactory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                HandleCookies = true,
                AllowAutoRedirect = false
            });
        var csrfResponse = await client.GetAsync("/api/auth/csrf");
        var csrf = await csrfResponse.Content.ReadFromJsonAsync<CsrfTokenResponse>();
        Assert.NotNull(csrf);

        using var registrationRequest = new HttpRequestMessage(HttpMethod.Post, "/api/auth/register")
        {
            Content = JsonContent.Create(new RegistrationRequest(
                $"youtube-{Guid.NewGuid():N}@example.local",
                "GoodPass!12345",
                "YouTube Creator", "GoodPass!12345"))
        };
        registrationRequest.Headers.Add("X-CSRF-TOKEN", csrf.RequestToken);
        using var registrationResponse = await client.SendAsync(registrationRequest);
        Assert.Equal(HttpStatusCode.OK, registrationResponse.StatusCode);

        using var authorizationResponse = await client.GetAsync("/api/providers/youtube/authorize");
        Assert.Equal(HttpStatusCode.Redirect, authorizationResponse.StatusCode);
        Assert.NotNull(authorizationResponse.Headers.Location);
        var authorizationQuery = QueryHelpers.ParseQuery(authorizationResponse.Headers.Location.Query);
        Assert.Equal("select_account consent", authorizationQuery["prompt"].ToString());
        Assert.Contains("https://www.googleapis.com/auth/youtube.readonly",
            authorizationQuery["scope"].ToString());
        Assert.Contains("yt-analytics.readonly", authorizationQuery["scope"].ToString());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/auth/google")).StatusCode);
        Assert.Equal("S256", authorizationQuery["code_challenge_method"].ToString());
    }

    [Fact]
    public async Task Demo_data_persists_across_database_contexts()
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"creatorpulse-{Guid.NewGuid():N}.db");
        var options = new DbContextOptionsBuilder<CreatorPulseDbContext>()
            .UseSqlite($"Data Source={databasePath};Pooling=False")
            .Options;

        try
        {
            await using (var initialContext = new CreatorPulseDbContext(options))
            {
                await initialContext.Database.MigrateAsync();
                var repository = new EfSocialDataRepository(initialContext);
                await repository.SeedDemoDataAsync(CancellationToken.None);
                var otherUserId = Guid.NewGuid();
                initialContext.Users.Add(new CreatorPulseUser
                {
                    Id = otherUserId,
                    UserName = "other@creatorpulse.local",
                    NormalizedUserName = "OTHER@CREATORPULSE.LOCAL",
                    Email = "other@creatorpulse.local",
                    NormalizedEmail = "OTHER@CREATORPULSE.LOCAL",
                    DisplayName = "Other Creator"
                });
                initialContext.SocialAccounts.Add(new ConnectedSocialAccount
                {
                    Id = Guid.NewGuid(),
                    UserId = otherUserId,
                    ExternalId = "private-account",
                    Platform = SocialPlatform.Instagram,
                    Name = "Private Account",
                    Handle = "@private",
                    ProfileImage = ""
                });
                await initialContext.SaveChangesAsync();
            }

            await using var reopenedContext = new CreatorPulseDbContext(options);
            var reopenedRepository = new EfSocialDataRepository(reopenedContext);
            Assert.Equal(4, (await reopenedRepository.GetAccountsAsync(
                EfSocialDataRepository.DemoUserId, CancellationToken.None)).Count);
            Assert.Equal(6, (await reopenedRepository.GetContentAsync(
                EfSocialDataRepository.DemoUserId, null, null, null, null, CancellationToken.None)).Count);
            Assert.Null(await reopenedRepository.GetAccountAsync(
                EfSocialDataRepository.DemoUserId, "private-account", CancellationToken.None));
            Assert.Empty(await reopenedRepository.GetContentAsync(
                EfSocialDataRepository.DemoUserId, "private-account", null, null, null, CancellationToken.None));
        }
        finally
        {
            if (File.Exists(databasePath))
            {
                File.Delete(databasePath);
            }
        }
    }

    [Fact]
    public async Task Accounts_are_labeled_demo() {
        using var client=await CreateDemoClientAsync();
        var response=await client.GetAsync("/api/dashboard");
        Assert.True(response.IsSuccessStatusCode);
        var json=await response.Content.ReadAsStringAsync();
        Assert.Contains("\"demo\":true",json,StringComparison.OrdinalIgnoreCase);
        Assert.Contains("@arjun.creates",json);
        Assert.Contains("\"platform\":\"instagram\"",json,StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Individual_account_dashboard_is_available() {
        using var client=await CreateDemoClientAsync();
        var response=await client.GetAsync("/api/accounts/ig-arjun/dashboard");
        Assert.True(response.IsSuccessStatusCode);
        var json=await response.Content.ReadAsStringAsync();
        Assert.Contains("\"name\":\"Arjun Creates\"",json,StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"account\":",json,StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"followers\":128400",json,StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"subscribers\":null",json,StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task YouTube_dashboard_uses_subscribers_not_instagram_followers() {
        using var client=await CreateDemoClientAsync();
        var response=await client.GetAsync("/api/accounts/yt-tech/dashboard");
        Assert.True(response.IsSuccessStatusCode);
        var json=await response.Content.ReadAsStringAsync();
        Assert.Contains("\"followers\":null",json,StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"subscribers\":742000",json,StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Platform_content_endpoint_returns_full_filtered_content_set() {
        using var client=await CreateDemoClientAsync();
        var response=await client.GetAsync("/api/content?platform=YouTube");
        Assert.True(response.IsSuccessStatusCode);
        using var json=JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(3,json.RootElement.GetArrayLength());
        Assert.All(json.RootElement.EnumerateArray(),item =>
            Assert.Equal("youTube",item.GetProperty("platform").GetString()));
    }

    [Fact]
    public async Task Date_range_filters_content_and_metric_history() {
        using var client=await CreateDemoClientAsync();
        var response=await client.GetAsync("/api/content?accountId=ig-arjun&fromDate=2026-12-12&throughDate=2026-12-14");
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        using var contentJson=JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Single(contentJson.RootElement.EnumerateArray());
        Assert.True(Guid.TryParse(contentJson.RootElement[0].GetProperty("id").GetString(), out _));
        Assert.Equal("ig-1", contentJson.RootElement[0].GetProperty("externalId").GetString());

        var historyResponse=await client.GetAsync("/api/metrics/history?accountId=ig-arjun&fromDate=2026-12-12&throughDate=2026-12-14");
        using var historyJson=JsonDocument.Parse(await historyResponse.Content.ReadAsStringAsync());
        Assert.Single(historyJson.RootElement.GetProperty("points").EnumerateArray());
    }

    [Fact]
    public async Task Individual_report_uses_only_account_evidence() {
        using var client=await CreateDemoClientAsync();
        var response=await client.GetAsync("/api/reports/daily?accountId=ig-arjun");
        using var json=JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var summary=json.RootElement.GetProperty("summary").GetString();
        Assert.Contains("Arjun Creates",summary);
        Assert.DoesNotContain("audience-requested",summary,StringComparison.OrdinalIgnoreCase);
        Assert.Empty(json.RootElement.GetProperty("sentiment").EnumerateArray());
    }

    [Fact]
    public async Task Invalid_date_window_is_rejected() {
        using var client=await CreateDemoClientAsync();
        var response=await client.GetAsync("/api/content?fromDate=2026-12-20&throughDate=2026-12-10");
        Assert.Equal(HttpStatusCode.BadRequest,response.StatusCode);
    }

    [Fact]
    public async Task Unknown_report_account_is_not_found() {
        using var client=await CreateDemoClientAsync();
        var response=await client.GetAsync("/api/reports/daily?accountId=missing");
        Assert.Equal(HttpStatusCode.NotFound,response.StatusCode);
    }

    [Fact]
    public async Task Unknown_account_dashboard_is_not_found() {
        using var client=await CreateDemoClientAsync();
        var response=await client.GetAsync("/api/accounts/not-found/dashboard");
        Assert.Equal(HttpStatusCode.NotFound,response.StatusCode);
    }
}
