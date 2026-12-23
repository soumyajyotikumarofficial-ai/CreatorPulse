using CreatorPulse.Domain;
using CreatorPulse.Application;
using CreatorPulse.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Serilog;

Log.Logger = new LoggerConfiguration().WriteTo.Console().CreateLogger();
var builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog();
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddHealthChecks();
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .WithOrigins("http://localhost:4200", "http://127.0.0.1:4200")
    .AllowAnyHeader()
    .AllowAnyMethod()));
builder.Services.AddDbContext<CreatorPulseDbContext>(options =>
    options.UseSqlite(builder.Configuration.GetConnectionString("DefaultConnection") ?? "Data Source=creatorpulse.db"));
builder.Services.AddSingleton<ISocialAccountProvider, SimulatedInstagramProvider>();
builder.Services.AddSingleton<ISocialAccountProvider, SimulatedYouTubeProvider>();
builder.Services.AddHttpClient("ai", client =>
{
    client.BaseAddress = new Uri(builder.Configuration["AI_SERVICE_URL"] ?? "http://localhost:8000");
    client.Timeout = TimeSpan.FromSeconds(20);
});

var app = builder.Build();
app.UseCors();
app.UseSerilogRequestLogging();
app.MapHealthChecks("/health");

var accounts = new[] {
    new SocialAccount("ig-arjun", SocialPlatform.Instagram, "Arjun Creates", "@arjun.creates", "https://images.unsplash.com/photo-1500648767791-00dcc994a43e?w=200", ConnectionStatus.Connected, 128400, "Demo"),
    new SocialAccount("ig-food", SocialPlatform.Instagram, "Spice Story", "@spicestory", "https://images.unsplash.com/photo-1494790108377-be9c29b29330?w=200", ConnectionStatus.Connected, 86500, "Demo"),
    new SocialAccount("yt-tech", SocialPlatform.YouTube, "Arjun Tech Lab", "@ArjunTechLab", "https://images.unsplash.com/photo-1506794778202-cad84cf45f1d?w=200", ConnectionStatus.Connected, 742000, "Demo"),
    new SocialAccount("yt-travel", SocialPlatform.YouTube, "Bengal on Wheels", "@BengalOnWheels", "https://images.unsplash.com/photo-1500530855697-b586d89ba3ee?w=200", ConnectionStatus.Connected, 219000, "Demo")
};

var content = new[] {
    new ContentItem("ig-1","ig-arjun",SocialPlatform.Instagram,"A cinematic 30-day creator reset","Reel","https://images.unsplash.com/photo-1516035069371-29a1b244cc32?w=800",new DateOnly(2026,12,12),28400,6200,486,84200,7.8,["creator workflow","consistency"]),
    new ContentItem("ig-2","ig-arjun",SocialPlatform.Instagram,"My first minimalist workspace","Carousel","https://images.unsplash.com/photo-1497366754035-f200968a6e72?w=800",new DateOnly(2026,12,8),19200,4100,312,61800,6.9,["workspace","minimalism"]),
    new ContentItem("ig-3","ig-food",SocialPlatform.Instagram,"5-minute Bengali mustard fish","Reel","https://images.unsplash.com/photo-1565299624946-b28f40a0ae38?w=800",new DateOnly(2026,12,14),42100,9100,782,126000,9.1,["Bengali food","quick recipes"]),
    new ContentItem("yt-1","yt-tech",SocialPlatform.YouTube,"I Built a $500 AI Creator Desk","Video","https://images.unsplash.com/photo-1498050108023-c5249f4df085?w=800",new DateOnly(2026,12,10),412000,18400,1248,0,4.6,["AI setup","budget tech"]),
    new ContentItem("yt-2","yt-tech",SocialPlatform.YouTube,"Stop Buying These Gadgets","Short","https://images.unsplash.com/photo-1518770660439-4636190af475?w=800",new DateOnly(2026,12,15),186000,9900,681,0,5.7,["gadgets","buying guide"]),
    new ContentItem("yt-3","yt-travel",SocialPlatform.YouTube,"A Rainy Sunday in Kolkata","Video","https://images.unsplash.com/photo-1564507592333-c60657eea523?w=800",new DateOnly(2026,12,11),298000,15200,928,0,5.4,["Kolkata","travel"])
};

app.MapGet("/api/accounts", () => accounts);
app.MapGet("/api/accounts/{id}", (string id) => accounts.FirstOrDefault(a => a.Id == id) is { } account ? Results.Ok(account) : Results.NotFound());
app.MapGet("/api/accounts/{id}/content", (string id) => content.Where(c => c.AccountId == id));
app.MapGet("/api/accounts/{id}/dashboard", (string id) =>
{
    var account = accounts.FirstOrDefault(a => a.Id == id);
    if (account is null)
    {
        return Results.NotFound();
    }

    var accountContent = content.Where(c => c.AccountId == id).ToArray();
    var engagementValues = accountContent.Where(c => c.EngagementRate.HasValue).Select(c => c.EngagementRate!.Value).ToArray();
    var reachValues = accountContent.Where(c => c.Reach.HasValue).Select(c => c.Reach!.Value).ToArray();

    return Results.Ok(new
    {
        Demo = account.Mode == "Demo",
        Account = account,
        Followers = account.Followers,
        AverageEngagement = engagementValues.Length > 0 ? engagementValues.Average() : (double?)null,
        MonthlyReach = reachValues.Length > 0 ? reachValues.Sum() : (double?)null,
        Content = accountContent
    });
});
app.MapGet("/api/content/{id}", (string id) => content.FirstOrDefault(c => c.Id == id) is { } item ? Results.Ok(item) : Results.NotFound());
app.MapGet("/api/dashboard", () => new {
    Demo = true,
    TotalInstagramFollowers = accounts.Where(a => a.Platform == SocialPlatform.Instagram).Sum(a => a.Followers),
    TotalYouTubeSubscribers = accounts.Where(a => a.Platform == SocialPlatform.YouTube).Sum(a => a.Followers),
    AverageEngagement = content.Where(c => c.EngagementRate.HasValue).Select(c => c.EngagementRate!.Value).Average(),
    MonthlyReach = (double?)null,
    Accounts = accounts,
    TopContent = content.OrderByDescending(c => c.EngagementRate).Take(4),
    Growth = Enumerable.Range(0,30).Select(i => new MetricPoint(DateOnly.FromDateTime(DateTime.UtcNow.AddDays(i-29)).ToString("MMM d"), 1000 + i * 37 + (i % 7) * 26)),
    Reach = Enumerable.Range(0,30).Select(i => new MetricPoint(DateOnly.FromDateTime(DateTime.UtcNow.AddDays(i-29)).ToString("MMM d"), 18000 + i * 520 + (i % 5) * 1900))
});
app.MapGet("/api/reports/daily", (string? accountId) => new DailyBriefing(
    "Short-form educational content is currently outperforming general lifestyle posts. Reels and Shorts with a clear promise in the first three seconds earned the strongest sample engagement.",
    [
      new Recommendation("Publish the audience-requested follow-up","Create a tutorial answering 'How do you plan a creator week?'","4 related comments and 1.8× higher saves on two similar posts","High"),
      new Recommendation("Reuse one YouTube idea as a 45-second Reel","Turn the highest-retention segment into a vertical cut with native captions","Strongest cross-format topic: practical AI setup","Medium"),
      new Recommendation("Post within your observed morning window","Validate a 08:30–09:30 local-time slot over two weeks","Evidence is limited to 12 posts; do not treat this as a guarantee","Medium")
    ],
    [new CommentInsight("Positive","positive",42),new CommentInsight("Neutral","neutral",27),new CommentInsight("Negative","negative",9)],
    ["AI creator workflow","Budget tech setup","Regional quick recipes","Rainy-day travel"]));
app.MapPost("/api/feedback", (object feedback) => Results.Accepted($"/api/feedback/{Guid.NewGuid():N}", new { Received = true }));
app.MapPost("/api/accounts/{id}/intelligence", async (
    string id,
    IHttpClientFactory httpClientFactory,
    CancellationToken cancellationToken) =>
{
    if (accounts.FirstOrDefault(account => account.Id == id) is not { } account)
    {
        return Results.NotFound();
    }

    var accountContent = content.Where(item => item.AccountId == id).ToArray();
    var payload = new
    {
        account_id = id,
        platform = account.Platform.ToString(),
        content = accountContent.Select(item => new
        {
            item.Title,
            item.Format,
            item.EngagementRate
        }),
        comments = Array.Empty<object>()
    };

    using var client = httpClientFactory.CreateClient("ai");
    using var response = await client.PostAsJsonAsync("/intelligence", payload, cancellationToken);
    if (!response.IsSuccessStatusCode)
    {
        return Results.Problem(
            "The internal AI service is unavailable.",
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    var result = await response.Content.ReadFromJsonAsync<object>(cancellationToken);
    return Results.Ok(result);
});
app.Run();

public partial class Program { }
