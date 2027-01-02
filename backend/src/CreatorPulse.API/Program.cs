using System.Text.Json;
using System.Text.Json.Serialization;
using CreatorPulse.Application;
using CreatorPulse.API;
using CreatorPulse.Domain;
using CreatorPulse.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using Serilog;

Log.Logger = new LoggerConfiguration().MinimumLevel.Override("Microsoft.AspNetCore.Hosting", Serilog.Events.LogEventLevel.Warning).MinimumLevel.Override("System.Net.Http", Serilog.Events.LogEventLevel.Warning).WriteTo.Console().CreateLogger();
var builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog();
builder.Services.AddControllers();
builder.Services.AddMemoryCache();
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
});
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddHealthChecks();
var frontendOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
    ?? ["http://localhost:4200", "http://127.0.0.1:4200"];
builder.Services.AddCors(options => options.AddDefaultPolicy(policy => policy
    .WithOrigins(frontendOrigins)
    .AllowAnyHeader()
    .AllowAnyMethod()
    .AllowCredentials()));
var connection = builder.Configuration.GetConnectionString("DefaultConnection") ?? "Data Source=creatorpulse.db";
builder.Services.AddDbContext<CreatorPulseDbContext>(options =>
{
    if (connection.TrimStart().StartsWith("Host=", StringComparison.OrdinalIgnoreCase))
        options.UseNpgsql(connection);
    else
        options.UseSqlite(connection);
});
builder.Services.AddDataProtection()
    .SetApplicationName("CreatorPulse");
var dataProtectionKeysPath = builder.Configuration["DataProtection:KeysPath"];
if (!string.IsNullOrWhiteSpace(dataProtectionKeysPath))
{
    builder.Services.AddDataProtection()
        .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeysPath));
}
builder.Services
    .AddIdentityCore<CreatorPulseUser>(options =>
    {
        options.User.RequireUniqueEmail = true;
        options.Password.RequiredLength = 12;
        options.Password.RequireDigit = true;
        options.Password.RequireLowercase = true;
        options.Password.RequireUppercase = true;
        options.Password.RequireNonAlphanumeric = true;
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        options.Lockout.AllowedForNewUsers = true;
    })
    .AddEntityFrameworkStores<CreatorPulseDbContext>()
    .AddSignInManager()
    .AddDefaultTokenProviders();
builder.Services.AddAuthentication(options =>
    {
        options.DefaultAuthenticateScheme = IdentityConstants.ApplicationScheme;
        options.DefaultChallengeScheme = IdentityConstants.ApplicationScheme;
        options.DefaultSignInScheme = IdentityConstants.ApplicationScheme;
    })
    .AddIdentityCookies();
builder.Services.Configure<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme, options =>
{
    options.Cookie.Name = builder.Environment.IsDevelopment() ? "CreatorPulse" : "__Host-CreatorPulse";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
        ? CookieSecurePolicy.SameAsRequest
        : CookieSecurePolicy.Always;
    options.ExpireTimeSpan = TimeSpan.FromHours(8);
    options.SlidingExpiration = true;
    options.Events.OnRedirectToLogin = context =>
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return Task.CompletedTask;
    };
    options.Events.OnRedirectToAccessDenied = context =>
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    };
});
builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
});
builder.Services.AddAntiforgery(options =>
{
    options.HeaderName = "X-CSRF-TOKEN";
    options.Cookie.Name = builder.Environment.IsDevelopment()
        ? "CreatorPulse-CSRF"
        : "__Host-CreatorPulse-CSRF";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
        ? CookieSecurePolicy.SameAsRequest
        : CookieSecurePolicy.Always;
});
builder.Services.AddScoped<CsrfValidationEndpointFilter>();
builder.Services.AddScoped<ISocialDataRepository, EfSocialDataRepository>();
builder.Services.AddSingleton<ISocialAccountProvider, SimulatedInstagramProvider>();
builder.Services.AddSingleton<ISocialAccountProvider, SimulatedYouTubeProvider>();
builder.Services.AddHttpClient("facebook-oauth", client => client.Timeout = TimeSpan.FromSeconds(30))
    .RemoveAllLoggers()
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
builder.Services.AddHttpClient("ai", client =>
{
    client.BaseAddress = new Uri(builder.Configuration["AI_SERVICE_URL"] ?? "http://localhost:8000");
    client.Timeout = TimeSpan.FromSeconds(120);
    var internalToken = builder.Configuration["AI_SERVICE_AUTH_TOKEN"];
    if (!string.IsNullOrWhiteSpace(internalToken))
        client.DefaultRequestHeaders.Add("X-CreatorPulse-Internal-Token", internalToken);
});

builder.Services.AddHostedService<DailySync>();
if (builder.Environment.IsDevelopment() && builder.Configuration.GetValue<bool>("StudioPreview"))
{
    // Serve the compiled Angular client for the isolated Playwright harness only.
    var assets = Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath,
        "../../../frontend/creatorpulse-web/dist/creatorpulse-web/browser"));
    if (!File.Exists(Path.Combine(assets,"index.html"))) throw new InvalidOperationException("Build Angular first.");
    builder.Services.AddSingleton(new Microsoft.Extensions.FileProviders.PhysicalFileProvider(assets));
}
builder.Services.AddScoped<AccountSync>();
builder.Services.AddScoped<InstagramDiscovery>();
var app = builder.Build();
await using (var scope = app.Services.CreateAsyncScope())
{
    var dbContext = scope.ServiceProvider.GetRequiredService<CreatorPulseDbContext>();
    if (dbContext.Database.IsNpgsql())
        await PostgresSchema.Initialize(dbContext);
    else
        await dbContext.Database.MigrateAsync();
    if (args.Contains("--check-schema"))
    {
        Console.WriteLine($"Accounts: {await dbContext.SocialAccounts.CountAsync()}, snapshots: {await dbContext.MetricSnapshots.CountAsync()}");
        return;
    }
    if (args.Length == 2 && args[0] == "--recover-user")
    {
        await LocalRecovery.Run(scope.ServiceProvider.GetRequiredService<UserManager<CreatorPulseUser>>(), args[1]);
        return;
    }
    await scope.ServiceProvider.GetRequiredService<ISocialDataRepository>()
        .SeedDemoDataAsync(CancellationToken.None);
}

// Route the registered Meta website root before the Angular default document.
if (FacebookLogin.Enabled(app.Configuration))
{
    var callback = new Uri(FacebookLogin.Redirect(app.Configuration));
    app.Use(async (context, next) =>
    {
        var request = context.Request;
        if (HttpMethods.IsGet(request.Method) && request.Path == "/" &&
            string.Equals(request.Host.Value, callback.Authority, StringComparison.OrdinalIgnoreCase) &&
            request.Query.ContainsKey("state") &&
            (request.Query.ContainsKey("code") || request.Query.ContainsKey("error")))
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            request.Path = "/api/providers/instagram/callback";
        }
        await next();
    });
    app.UseRouting();
}

if (app.Services.GetService<Microsoft.Extensions.FileProviders.PhysicalFileProvider>() is {} studio)
{
    app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = studio });
    app.UseStaticFiles(new StaticFileOptions { FileProvider = studio });
}
app.UseCors();
app.UseAuthentication();
app.UseAuthorization();
app.UseSerilogRequestLogging();
app.MapHealthChecks("/health").AllowAnonymous();
app.MapAuthEndpoints();
app.MapProviderEndpoints();
app.MapWatchlist();
app.MapEvidence();
app.MapGet("/api/accounts/{id:guid}/briefing", async (Guid id, ClaimsPrincipal user, CreatorPulseDbContext db) =>
{
    var owner = CurrentUserId(user);
    var reports = await db.Database.SqlQuery<string>($"""
        SELECT Body AS "Value" FROM DailyReports JOIN SocialAccounts ON AccountId=Id
        WHERE AccountId={id} AND UserId={owner} AND Day=date(LastSyncedAtUtc) AND EXISTS(SELECT 1 FROM BriefingJobs b WHERE b.AccountId=Id AND b.Status='Succeeded')
        """).ToListAsync();
    return reports.Count == 0 ? Results.NoContent() : Results.Content(reports[0], "application/json");
});

Guid CurrentUserId(ClaimsPrincipal principal) =>
    Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)
        ? userId
        : throw new UnauthorizedAccessException("The authenticated user identity is invalid.");

bool ValidDateRange(DateOnly? fromDate, DateOnly? throughDate) =>
    fromDate is null || throughDate is null || fromDate <= throughDate;

app.MapGet("/api/accounts", async (
    ClaimsPrincipal principal,
    ISocialDataRepository repository,
    CancellationToken cancellationToken) =>
    Results.Ok(await repository.GetAccountsAsync(CurrentUserId(principal), cancellationToken)));
app.MapGet("/api/accounts/{id}", async (
    string id,
    ClaimsPrincipal principal,
    ISocialDataRepository repository,
    CancellationToken cancellationToken) =>
{
    var account = await repository.GetAccountAsync(CurrentUserId(principal), id, cancellationToken);
    return account is null ? Results.NotFound() : Results.Ok(account);
});
app.MapGet("/api/accounts/{id}/content", async (
    string id,
    DateOnly? fromDate,
    DateOnly? throughDate,
    ClaimsPrincipal principal,
    ISocialDataRepository repository,
    CancellationToken cancellationToken) =>
{
    if (!ValidDateRange(fromDate, throughDate))
    {
        return Results.BadRequest("fromDate must not be later than throughDate.");
    }

    var userId = CurrentUserId(principal);
    if (await repository.GetAccountAsync(userId, id, cancellationToken) is null)
    {
        return Results.NotFound();
    }

    return Results.Ok(await repository.GetContentAsync(
        userId, id, null, fromDate, throughDate, cancellationToken));
});
app.MapGet("/api/accounts/{id}/dashboard", async (
    string id,
    DateOnly? fromDate,
    DateOnly? throughDate,
    ClaimsPrincipal principal,
    ISocialDataRepository repository,
    CancellationToken cancellationToken) =>
{
    if (!ValidDateRange(fromDate, throughDate))
    {
        return Results.BadRequest("fromDate must not be later than throughDate.");
    }

    var userId = CurrentUserId(principal);
    var account = await repository.GetAccountAsync(userId, id, cancellationToken);
    if (account is null)
    {
        return Results.NotFound();
    }

    var accountContent = await repository.GetContentAsync(
        userId, id, null, fromDate, throughDate, cancellationToken);
    var engagement = accountContent.Where(item => item.EngagementRate.HasValue)
        .Select(item => item.EngagementRate!.Value).ToArray();
    var reach = accountContent.Where(item => item.Reach.HasValue)
        .Select(item => item.Reach!.Value).ToArray();
    return Results.Ok(new
    {
        Demo = account.Mode == "Demo",
        Account = account,
        Followers = account.Platform == SocialPlatform.Instagram ? account.Followers : null,
        Subscribers = account.Platform == SocialPlatform.YouTube ? account.Followers : null,
        AverageEngagement = engagement.Length > 0 ? engagement.Average() : (double?)null,
        MonthlyReach = reach.Length > 0 ? reach.Sum() : (double?)null,
        Content = accountContent
    });
});
app.MapGet("/api/content/{id}", async (
    string id,
    ClaimsPrincipal principal,
    ISocialDataRepository repository,
    CancellationToken cancellationToken) =>
{
    var item = await repository.GetContentItemAsync(CurrentUserId(principal), id, cancellationToken);
    return item is null ? Results.NotFound() : Results.Ok(item);
});
app.MapGet("/api/content", async (
    string? accountId,
    SocialPlatform? platform,
    DateOnly? fromDate,
    DateOnly? throughDate,
    ClaimsPrincipal principal,
    ISocialDataRepository repository,
    CancellationToken cancellationToken) =>
{
    if (!ValidDateRange(fromDate, throughDate))
    {
        return Results.BadRequest("fromDate must not be later than throughDate.");
    }

    var userId = CurrentUserId(principal);
    if (accountId is not null &&
        await repository.GetAccountAsync(userId, accountId, cancellationToken) is null)
    {
        return Results.NotFound();
    }

    return Results.Ok(await repository.GetContentAsync(
        userId, accountId, platform, fromDate, throughDate, cancellationToken));
});
app.MapGet("/api/metrics/history", async (
    string? accountId,
    SocialPlatform? platform,
    DateOnly? fromDate,
    DateOnly? throughDate,
    ClaimsPrincipal principal,
    ISocialDataRepository repository,
    CancellationToken cancellationToken) =>
{
    if (!ValidDateRange(fromDate, throughDate))
    {
        return Results.BadRequest("fromDate must not be later than throughDate.");
    }

    var content = await repository.GetContentAsync(
        CurrentUserId(principal), accountId, platform, fromDate, throughDate, cancellationToken);
    var points = content.Where(item => item.Reach.HasValue)
        .GroupBy(item => item.PublishedAt)
        .OrderBy(group => group.Key)
        .Select(group => new { Date = group.Key.ToString("MMM d"), Value = group.Sum(item => item.Reach!.Value) });
    return Results.Ok(new { Metric = "Published content reach", Points = points });
});
app.MapGet("/api/dashboard", async (
    string? accountId,
    SocialPlatform? platform,
    DateOnly? fromDate,
    DateOnly? throughDate,
    ClaimsPrincipal principal,
    ISocialDataRepository repository,
    CancellationToken cancellationToken) =>
{
    if (!ValidDateRange(fromDate, throughDate))
    {
        return Results.BadRequest("fromDate must not be later than throughDate.");
    }

    var userId = CurrentUserId(principal);
    var accounts = await repository.GetAccountsAsync(userId, cancellationToken);
    if (accountId is not null && accounts.All(account => account.Id != accountId))
    {
        return Results.NotFound();
    }

    var visibleAccounts = accounts.Where(account => platform is null || account.Platform == platform)
        .Where(account => accountId is null || account.Id == accountId).ToArray();
    var content = await repository.GetContentAsync(
        userId, accountId, platform, fromDate, throughDate, cancellationToken);
    var instagramFollowers = visibleAccounts.Where(account => account.Platform == SocialPlatform.Instagram)
        .Select(account => account.Followers).Where(value => value.HasValue).Select(value => value!.Value).ToArray();
    var youtubeSubscribers = visibleAccounts.Where(account => account.Platform == SocialPlatform.YouTube)
        .Select(account => account.Followers).Where(value => value.HasValue).Select(value => value!.Value).ToArray();
    var engagement = content.Where(item => item.EngagementRate.HasValue)
        .Select(item => item.EngagementRate!.Value).ToArray();
    var reach = content.Where(item => item.Reach.HasValue).Select(item => item.Reach!.Value).ToArray();

    return Results.Ok(new
    {
        Demo = visibleAccounts.Any() && visibleAccounts.All(account => account.Mode == "Demo"),
        TotalInstagramFollowers = instagramFollowers.Length > 0 ? instagramFollowers.Sum() : (long?)null,
        TotalYouTubeSubscribers = youtubeSubscribers.Length > 0 ? youtubeSubscribers.Sum() : (long?)null,
        Followers = accountId is null || visibleAccounts.First().Platform != SocialPlatform.Instagram
            ? (long?)null
            : visibleAccounts.First().Followers,
        Subscribers = accountId is null || visibleAccounts.First().Platform != SocialPlatform.YouTube
            ? (long?)null
            : visibleAccounts.First().Followers,
        AverageEngagement = engagement.Length > 0 ? engagement.Average() : (double?)null,
        MonthlyReach = reach.Length > 0 ? reach.Sum() : (double?)null,
        Accounts = visibleAccounts,
        TopContent = content.OrderByDescending(item => item.EngagementRate).Take(4)
    });
});
app.MapGet("/api/reports/daily", async (
    string? accountId,
    SocialPlatform? platform,
    DateOnly? fromDate,
    DateOnly? throughDate,
    ClaimsPrincipal principal,
    ISocialDataRepository repository,
    CancellationToken cancellationToken) =>
{
    if (!ValidDateRange(fromDate, throughDate))
    {
        return Results.BadRequest("fromDate must not be later than throughDate.");
    }

    var account = accountId is null
        ? null
        : await repository.GetAccountAsync(CurrentUserId(principal), accountId, cancellationToken);
    if (accountId is not null && account is null)
    {
        return Results.NotFound();
    }

    var items = await repository.GetContentAsync(
        CurrentUserId(principal), accountId, platform, fromDate, throughDate, cancellationToken);
    var measured = items.Where(item => item.EngagementRate.HasValue).ToArray();
    var topics = items.SelectMany(item => item.Topics).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    if (items.Count == 0)
    {
        var format = (account?.Platform ?? platform) switch
        {
            SocialPlatform.YouTube => "YouTube Short",
            SocialPlatform.Instagram => "Reel",
            _ => "short demonstration"
        };
        return Results.Ok(new DailyBriefing(
            "No posts were synced for this date range. Check the range or use this plan to get started.",
            [new Recommendation($"Plan a {format}", "Show one finished result, explain the hardest step and ask what viewers want to see next.",
                "No post performance is available in this selection.", "Exploratory")], [], topics));
    }
    if (measured.Length < 2 || items.Count < 3)
    {
        var latest = items.MaxBy(x => x.PublishedAt)!;
        var views = latest.Views?.ToString() ?? "unavailable";
        var likes = latest.Likes?.ToString() ?? "unavailable";
        var rate = latest.EngagementRate is {} value ? $"{value:0.0}%" : "unavailable";
        return Results.Ok(new DailyBriefing(
            $"For {account?.Name ?? platform?.ToString() ?? "all accounts"}, {measured.Length} of {items.Count} posts in range have engagement data. Compare similar posts before drawing conclusions.",
            [new Recommendation($"Build on {latest.Title}", $"Try another {latest.Format} with a different opening. Compare both after the same amount of time.",
                $"Latest post • views {views}, likes {likes}, engagement {rate}.", "Exploratory")], [], topics));
    }

    var topItem = measured.MaxBy(item => item.EngagementRate)!;
    var scope = account?.Name ?? platform?.ToString() ?? "all accounts";
    return Results.Ok(new DailyBriefing(
        $"For {scope}, {measured.Length} of {items.Count} content items have engagement data. The highest measured engagement was {topItem.EngagementRate:0.0}% for “{topItem.Title}” ({topItem.Format}). This is a descriptive sample, not a forecast.",
        [
            new Recommendation(
                $"Review “{topItem.Title}”",
                "Compare its topic and format with a future post before repeating the approach",
                $"Highest engagement in this result set: {topItem.EngagementRate:0.0}% from {topItem.Title}",
                "Informational")
        ],
        [],
        topics));
});
app.MapPost("/api/feedback", (object feedback) =>
    Results.Accepted($"/api/feedback/{Guid.NewGuid():N}", new { Received = true }))
    .AddEndpointFilter<CsrfValidationEndpointFilter>();
app.MapGet("/api/analysis-progress/{requestId:guid}", (Guid requestId, ClaimsPrincipal principal,
    Microsoft.Extensions.Caching.Memory.IMemoryCache cache) =>
    Results.Ok(cache.TryGetValue((CurrentUserId(principal),requestId),out var completed) ? completed : 0))
    .RequireAuthorization();
app.MapPost("/api/accounts/{id}/intelligence", async (
    Guid? requestId, Microsoft.Extensions.Caching.Memory.IMemoryCache cache,
    string id,
    CreatorPulseDbContext db,
    DateOnly? fromDate,
    DateOnly? throughDate,
    ClaimsPrincipal principal,
    ISocialDataRepository repository,
    IHttpClientFactory httpClientFactory,
    CancellationToken cancellationToken) =>
{
    if (!ValidDateRange(fromDate, throughDate))
        return Results.BadRequest("fromDate must not be later than throughDate.");
    var userId = CurrentUserId(principal);
    var account = await repository.GetAccountAsync(userId, id, cancellationToken);
    if (account is null)
    {
        return Results.NotFound();
    }

    var accountContent = await repository.GetContentAsync(
        userId, id, null, fromDate, throughDate, cancellationToken);
    if (account.Mode == "Live")
    {
        var accountKey = Guid.Parse(account.Id);
        if (await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO AnalysisLimits VALUES({accountKey},unixepoch()) ON CONFLICT(AccountId)
            DO UPDATE SET Started=excluded.Started WHERE AnalysisLimits.Started < unixepoch()-600
            """,cancellationToken) != 1) return Results.StatusCode(429);
    }
    var payload = await EvidenceStore.Prepare(db, account, accountContent, cancellationToken);

    using var client = httpClientFactory.CreateClient("ai");
    using var message = new HttpRequestMessage(HttpMethod.Post,requestId.HasValue ? "/workflow-progress" : "/workflow")
        { Content=JsonContent.Create(payload) };
    using var response = await client.SendAsync(message,HttpCompletionOption.ResponseHeadersRead,cancellationToken);
    if (!response.IsSuccessStatusCode)
    {
        return Results.Problem(
            "The internal AI service is unavailable.",
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    JsonElement result = default;
    if (requestId is Guid key)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(120));
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(deadline.Token));
        while (await reader.ReadLineAsync(deadline.Token) is string line)
        {
            var item=JsonSerializer.Deserialize<JsonElement>(line);
            if (item.TryGetProperty("completed",out var step))
                Microsoft.Extensions.Caching.Memory.CacheExtensions.Set(cache,(userId,key),step.GetInt32(),TimeSpan.FromMinutes(3));
            if (item.TryGetProperty("result",out result)) break;
        }
        if (result.ValueKind!=JsonValueKind.Object) return Results.StatusCode(503);
    }
    else result = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
    using var document = JsonDocument.Parse(result.GetRawText());
    var objectElement = document.RootElement;
    if (account.Mode == "Live")
        await IdeaTracker.Remember(db,Guid.Parse(account.Id),objectElement,cancellationToken);
    var responseObject = new Dictionary<string, JsonElement>
    {
        ["provider"] = objectElement.GetProperty("provider").Clone(),
        ["summary"] = objectElement.GetProperty("summary").Clone(),
        ["recommendations"] = objectElement.GetProperty("recommendations").Clone(),
        ["limitations"] = objectElement.GetProperty("limitations").Clone()
    };
    return Results.Ok(new
    {
        provider = responseObject["provider"].GetString(),
        summary = responseObject["summary"].GetString(),
        recommendations = responseObject["recommendations"],
        limitations = responseObject["limitations"].EnumerateArray().Select(item => item.GetString()).Where(item => item is not null).Cast<string>().ToArray(),
        audience = objectElement.TryGetProperty("audience",out var audience) ? audience.Clone() : (JsonElement?)null,
        per_item = objectElement.TryGetProperty("per_item",out var reactions) ? reactions.Clone() : (JsonElement?)null,
        dataSampleSize = accountContent.Count,
        analysisTimestampUtc = DateTimeOffset.UtcNow
    });
}).AddEndpointFilter<CsrfValidationEndpointFilter>();
app.Run();

public partial class Program { }
