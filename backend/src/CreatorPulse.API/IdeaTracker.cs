using System.Text.Json;
using CreatorPulse.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace CreatorPulse.API;

public sealed record IdeaLink(Guid? PostId);
public sealed record SavedIdea(Guid Id, long Created, string Title, string Action, string Evidence, Guid? PostId);
public sealed record IdeaResult(Guid Id, DateTimeOffset Created, string Title, string Action, string Evidence,
    Guid? PostId, string? PostTitle, long? Views, double? Median, int Peers, string Status);

public static class IdeaTracker
{
    public static async Task Remember(CreatorPulseDbContext db, Guid id, JsonElement report, CancellationToken ct)
    {
        var first = report.GetProperty("recommendations").EnumerateArray().FirstOrDefault();
        if (first.ValueKind != JsonValueKind.Object || !first.TryGetProperty("track",out var flag)
            || flag.ValueKind != JsonValueKind.True) return;
        var title = first.GetProperty("title").GetString()?.Trim();
        var action = first.GetProperty("action").GetString()?.Trim();
        var evidence = first.GetProperty("evidence").GetString()?.Trim();
        if (title is not {Length: >0 and <=240} || action is not {Length: >0 and <=700}
            || evidence is not {Length: >0 and <=900}) throw new InvalidDataException("Invalid idea");
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO TrackedIdeas(Id,AccountId,Created,Title,Action,Evidence)
            VALUES ({Guid.NewGuid()},{id},unixepoch(),{title},{action},{evidence})
            ON CONFLICT(AccountId,Title) DO NOTHING
            """,ct);
    }

    static Task<List<SavedIdea>> Saved(CreatorPulseDbContext db, Guid id, CancellationToken ct) =>
        db.Database.SqlQuery<SavedIdea>($"""
            SELECT Id,Created,Title,Action,Evidence,PostId FROM TrackedIdeas
            WHERE AccountId={id} AND Created>=unixepoch()-2419200
            ORDER BY Created DESC,Id
            """).ToListAsync(ct);

    public static async Task<IResult> Link(Guid id, Guid idea, IdeaLink input, CreatorPulseDbContext db, CancellationToken ct)
    {
        var saved = (await Saved(db,id,ct)).SingleOrDefault(x=>x.Id==idea);
        if (saved == null) return Results.NotFound();
        if (input.PostId is Guid post)
        {
            var item = await db.SocialContent.AsNoTracking()
                .SingleOrDefaultAsync(x=>x.Id==post && x.SocialAccountId==id,ct);
            if (item == null || item.PublishedAtUtc.ToUnixTimeSeconds() <= saved.Created)
                return Results.BadRequest();
        }
        try
        {
            var updated = await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE TrackedIdeas SET PostId={input.PostId} WHERE Id={idea} AND AccountId={id}
                """,ct);
            return updated==1 ? Results.NoContent() : Results.NotFound();
        }
        catch (Npgsql.PostgresException ex) when (ex.SqlState=="23505") { return Results.Conflict(); }
        catch (Microsoft.Data.Sqlite.SqliteException ex) when (ex.SqliteExtendedErrorCode==2067) { return Results.Conflict(); }
    }

    public static async Task<List<IdeaResult>> Read(CreatorPulseDbContext db, Guid id, CancellationToken ct)
    {
        var saved = await Saved(db,id,ct);
        if (saved.Count==0) return [];
        var posts = await db.SocialContent.AsNoTracking().Where(p=>p.SocialAccountId==id)
            .Select(p=>new {p.Id,p.Title,p.Format,p.PublishedAtUtc}).ToListAsync(ct);
        var rows = await (from s in db.MetricSnapshots join p in db.SocialContent on s.SocialContentId equals p.Id
            where p.SocialAccountId==id && s.Views!=null
            select new {p.Id,p.Format,p.PublishedAtUtc,s.CapturedAtUtc,s.Views}).ToListAsync(ct);
        var windows = rows.Select(r=>new {r.Id,r.Format,r.PublishedAtUtc,r.Views,
            Hours=(r.CapturedAtUtc-r.PublishedAtUtc).TotalHours})
            .Where(r=>r.Hours is >=48 and <72).ToList();
        return saved.Select(idea=>{
            var post = posts.SingleOrDefault(p=>p.Id==idea.PostId);
            var target = windows.Where(w=>w.Id==idea.PostId).MinBy(w=>w.Hours);
            var peers = target==null ? Array.Empty<long>() : windows
                .Where(w=>w.Format==target.Format && w.PublishedAtUtc<target.PublishedAtUtc &&
                    Math.Abs(w.Hours-target.Hours)<=6)
                .GroupBy(w=>w.Id).Select(g=>g.MinBy(w=>Math.Abs(w.Hours-target.Hours))!)
                .OrderByDescending(w=>w.PublishedAtUtc).Take(10)
                .Select(w=>w.Views!.Value).Order().ToArray();
            int n = peers.Length;
            double? median = n<3 ? null : peers.Skip((n-1)/2).Take(n%2==0?2:1).Average();
            var status = post==null ? "Unlinked" : target==null ?
                (DateTimeOffset.UtcNow-post.PublishedAtUtc<TimeSpan.FromHours(72) ? "Awaiting snapshot" : "Views unavailable")
                : median==null ? "Too few comparisons" : target.Views>median ? "Above median"
                : target.Views<median ? "Below median" : "At median";
            return new IdeaResult(idea.Id,DateTimeOffset.FromUnixTimeSeconds(idea.Created),idea.Title,
                idea.Action,idea.Evidence,post?.Id,post?.Title,target?.Views,median,n,status);
        }).ToList();
    }
}
