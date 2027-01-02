using System.Text.Json;
using CreatorPulse.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace CreatorPulse.API;

public static class WeeklyReview
{
    public static async Task<object?> Build(CreatorPulseDbContext db,Guid id,CancellationToken ct)
    {
        var syncs=await db.SynchronizationHistory.AsNoTracking().Where(h=>h.SocialAccountId==id &&
            (h.Status=="Succeeded" || h.Status=="Partial") && h.CompletedAtUtc!=null)
            .Select(h=>new {h.StartedAtUtc,h.CompletedAtUtc}).ToListAsync(ct);
        var runs=syncs.OrderByDescending(h=>h.StartedAtUtc).ToList();
        if (runs.Count==0) return null;
        var latest=runs[0];
        var until=latest.CompletedAtUtc!.Value;
        var since=until.AddDays(-7);
        var posts=await db.SocialContent.AsNoTracking().Where(p=>p.SocialAccountId==id)
            .Select(p=>new {p.Id,p.Title,p.PublishedAtUtc}).ToListAsync(ct);
        var measurements=await (from m in db.MetricSnapshots.AsNoTracking()
            join p in db.SocialContent on m.SocialContentId equals p.Id where p.SocialAccountId==id
            select new {p.Id,m.Views,m.CapturedAtUtc}).ToListAsync(ct);
        Dictionary<Guid,long> Sample(int index)=>measurements
            .Where(m=>m.CapturedAtUtc>=runs[index].StartedAtUtc && m.CapturedAtUtc<=runs[index].CompletedAtUtc && m.Views!=null)
            .GroupBy(m=>m.Id).ToDictionary(g=>g.Key,g=>g.MaxBy(m=>m.CapturedAtUtc)!.Views!.Value);
        var now=Sample(0);
        var history=await EvidenceStore.History(db,id,ct);
        var json=new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var comments=history.SelectMany(h=>h.GetProperty("facts").GetProperty("comments").EnumerateArray())
            .Select(c=>c.Deserialize<Sample>(json))
            .OfType<Sample>().ToArray();
        string[] Questions(DateTimeOffset start)=>comments.Where(c=>DateTimeOffset.TryParse(c.Published,out var time)
                && time>start && time<=until && c.Text.Contains('?'))
            .Select(c=>c.Text.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var questions=Questions(since);
        object? Change(int index)
        {
            if (index<1) return null;
            var before=Sample(index);
            var matched=now.Keys.Intersect(before.Keys).ToList();
            var start=runs[index].CompletedAtUtc!.Value;
            var count=Questions(start).Length;
            return new {start,questions=count>0?(int?)count:null,matched=matched.Count,views=matched.Count==0 ? (long?)null :
                matched.Sum(k=>now[k]-before[k]),newPosts=posts.Count(p=>p.PublishedAtUtc>start && p.PublishedAtUtc<=until)};
        }
        var baseline=runs.FindIndex(1,r=>Math.Abs((r.CompletedAtUtc!.Value-since).TotalHours)<=12);
        var recent=posts.Where(p=>p.PublishedAtUtc>since && p.PublishedAtUtc<=until).ToList();
        var best=recent.Where(p=>now.ContainsKey(p.Id)).MaxBy(p=>now[p.Id]);
        return new {since,until,previous=runs.Count<2 ? null : Change(1),week=Change(baseline),
            uploads=recent.Count,best=best==null ? null : new {best.Title,views=now[best.Id]},
            questions=questions.Length>0 ? (int?)questions.Length : null};
    }
}
