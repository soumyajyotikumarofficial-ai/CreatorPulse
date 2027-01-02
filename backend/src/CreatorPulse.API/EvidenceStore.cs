using System.Security.Claims;
using System.Text.Json;
using CreatorPulse.Domain;
using CreatorPulse.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace CreatorPulse.API;

public sealed record NoteInput(string Text);
public sealed record Note(Guid Id, string Text, string Embedding);
public sealed record Sample(string Item, string Text, string? Participant, string? Published);
public sealed class Observations
{
    public long? Followers { get; set; }
    public long? Publications { get; set; }
    public long? TotalViews { get; set; }
    public double? WatchMinutes { get; set; }
    public string? Period { get; set; }
    public Dictionary<string,long> Geography { get; } = [];
    public string? CommentSelection { get; set; }
    public List<Sample> Comments { get; } = [];
    public List<string> Missing { get; } = [];
}

public static class EvidenceStore
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static async Task<List<Note>> Notes(CreatorPulseDbContext db, Guid id, CancellationToken ct) =>
        await db.Database.SqlQuery<Note>($"""
            SELECT Id,Text,Embedding FROM CreatorNotes WHERE AccountId={id}
            AND Created>unixepoch()-7776000 ORDER BY Created DESC LIMIT 50
            """).ToListAsync(ct);

    public static async Task<List<JsonElement>> History(CreatorPulseDbContext db, Guid id, CancellationToken ct, int limit=2)
    {
        var facts = await db.Database.SqlQuery<string>($"""
            SELECT Body AS "Value" FROM Evidence WHERE AccountId={id} AND Day>={DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-6))}
            ORDER BY Day DESC LIMIT {limit}
            """).ToListAsync(ct);
        return facts.Select(f => JsonSerializer.Deserialize<JsonElement>(f)).ToList();
    }

    public static async Task Save(CreatorPulseDbContext db, ConnectedSocialAccount account, Observations facts, CancellationToken ct)
    {
        facts.Followers = account.Followers;
        var data = JsonSerializer.Serialize(new { at = DateTimeOffset.UtcNow, facts }, Json);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO Evidence VALUES ({account.Id},CURRENT_DATE,{data}) ON CONFLICT(AccountId,Day) DO UPDATE SET Body=excluded.Body",ct);
    }

    public static async Task<object> Prepare(CreatorPulseDbContext db, SocialAccount account,
        IReadOnlyList<ContentItem> items, CancellationToken ct)
    {
        var id = Guid.Parse(account.Id);
        var history = await History(db,id,ct);
        var rivals = await db.Database.SqlQuery<string>($"""
            SELECT Title AS "Value" FROM CompetitorVideos WHERE AccountId={id} AND Title IS NOT NULL LIMIT 20
            """).ToListAsync(ct);
        var prior = await db.Database.SqlQuery<string>($"""
            SELECT Body AS "Value" FROM DailyReports WHERE AccountId={id} AND Day<CURRENT_DATE
            ORDER BY Day DESC LIMIT 1
            """).ToListAsync(ct);
        return new
        {
            account_id = account.Id, platform = account.Platform.ToString(), demo = account.Mode == "Demo",
            content = items.Take(150).Select(x => new { x.Id, x.Title, x.Format, x.PublishedAt, x.Views, x.Likes, x.Comments, x.EngagementRate }),
            comments = history.Count == 0 ? Array.Empty<JsonElement>() :
                history[0].GetProperty("facts").GetProperty("comments").EnumerateArray().ToArray(),
            notes = await Notes(db,id,ct), competitors = rivals,
            experiments = account.Mode == "Live" ? await IdeaTracker.Read(db,id,ct) : [],
            previous = prior.Count == 0 ? (JsonElement?)null : JsonSerializer.Deserialize<JsonElement>(prior[0])
        };
    }

    public static void MapEvidence(this WebApplication app)
    {
        var group = app.MapGroup("/api/accounts/{id:guid}/evidence").RequireAuthorization();
        group.AddEndpointFilter(async (context,next) =>
        {
            var user = Guid.Parse(context.HttpContext.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
            var id = Guid.Parse(context.HttpContext.Request.RouteValues["id"]!.ToString()!);
            var db = context.HttpContext.RequestServices.GetRequiredService<CreatorPulseDbContext>();
            if (!await db.SocialAccounts.AnyAsync(x => x.UserId == user && x.Id == id))
                return Results.NotFound();
            if (user == EfSocialDataRepository.DemoUserId && context.HttpContext.Request.Method != "GET")
                return Results.Forbid();
            return await next(context);
        });
        group.MapGet("", async (Guid id, CreatorPulseDbContext db, CancellationToken ct) =>
        {
            var history = await History(db,id,ct,limit:7);
            var notes = await Notes(db,id,ct);
            var briefing = await db.Database.SqlQuery<string>(
                $"SELECT Status AS \"Value\" FROM BriefingJobs WHERE AccountId={id}").SingleOrDefaultAsync(ct);
            var runs = await db.SynchronizationHistory.Where(x => x.SocialAccountId == id)
                .Select(x => new { x.StartedAtUtc, x.Status, x.Error }).ToListAsync(ct);
            var rows = await (from s in db.MetricSnapshots join p in db.SocialContent on s.SocialContentId equals p.Id
                where p.SocialAccountId == id && s.Views != null
                select new { p.Title,p.Id,p.PublishedAtUtc,s.Views,s.CapturedAtUtc }).ToListAsync(ct);
            var renewed = rows.Where(x => x.PublishedAtUtc < DateTimeOffset.UtcNow.AddDays(-30))
                .GroupBy(x => x.Id).Select(g => g.OrderByDescending(x => x.CapturedAtUtc).Take(3).ToArray())
                .Where(g => g.Length == 3 && g[0].CapturedAtUtc - g[1].CapturedAtUtc >= TimeSpan.FromHours(12)
                    && g[1].CapturedAtUtc - g[2].CapturedAtUtc >= TimeSpan.FromHours(12)
                    && g[0].Views > g[1].Views && g[1].Views >= g[2].Views
                    && (g[0].Views-g[1].Views)/(g[0].CapturedAtUtc-g[1].CapturedAtUtc).TotalHours >
                        2*(g[1].Views-g[2].Views)/(g[1].CapturedAtUtc-g[2].CapturedAtUtc).TotalHours)
                .Select(g => new { g[0].Title, gain=g[0].Views-g[1].Views, since=g[1].CapturedAtUtc, until=g[0].CapturedAtUtc })
                .OrderByDescending(x => x.gain).FirstOrDefault();
            return Results.Ok(new { briefing, review = await WeeklyReview.Build(db,id,ct), experiments = await IdeaTracker.Read(db,id,ct), history = history.Select(h => new {at=h.GetProperty("at"),
                facts = h.GetProperty("facts").EnumerateObject().Where(x=>x.Name!="comments")
                    .ToDictionary(x=>x.Name,x=>x.Value) }), renewed, notes = notes.Select(n => new { n.Id,n.Text }),
                runs = runs.OrderByDescending(x=>x.StartedAtUtc).Take(5) });
        });
        group.MapPost("/ideas/{idea:guid}", IdeaTracker.Link).AddEndpointFilter<CsrfValidationEndpointFilter>();
        group.MapPost("/notes", async (Guid id, NoteInput input, CreatorPulseDbContext db,
            IHttpClientFactory clients, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(input.Text) || input.Text.Length > 1000) return Results.BadRequest();
            using var client = clients.CreateClient("ai");
            using var result = await client.PostAsJsonAsync("/embed",input,ct);
            if (!result.IsSuccessStatusCode) return Results.StatusCode(503);
            var embedding = await result.Content.ReadAsStringAsync(ct);
            var written = await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO CreatorNotes SELECT {Guid.NewGuid()},{id},{input.Text.Trim()},{embedding},unixepoch()
                WHERE (SELECT count(*) FROM CreatorNotes WHERE AccountId={id}) < 50
                """,ct);
            return written == 1 ? Results.NoContent() : Results.Conflict();
        }).AddEndpointFilter<CsrfValidationEndpointFilter>();
        group.MapDelete("/notes/{note:guid}", async (Guid id, Guid note, CreatorPulseDbContext db, CancellationToken ct) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM CreatorNotes WHERE AccountId={id} AND Id={note}",ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM DailyReports WHERE AccountId={id}",ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE BriefingJobs SET Status='Pending', Attempts=0, NextAttempt=0 WHERE AccountId={id}",ct);
            await tx.CommitAsync(ct);
            return Results.NoContent();
        }).AddEndpointFilter<CsrfValidationEndpointFilter>();
    }
}
