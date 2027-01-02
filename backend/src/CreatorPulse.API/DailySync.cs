using CreatorPulse.Infrastructure;
using CreatorPulse.Domain;
using Microsoft.EntityFrameworkCore;

namespace CreatorPulse.API;

public sealed class DailySync(IServiceScopeFactory scopes, IConfiguration config, ILogger<DailySync> log) : BackgroundService
{
    public static DateTime WindowStart(DateTime local,TimeOnly schedule)
    {
        var start = local.Date.Add(schedule.ToTimeSpan());
        return local < start ? start.AddDays(-1) : start;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        DateOnly? lastCleanup = null;
        // An explicit local launch request uses the same sync lease and cooldown as Sync all.
        var refreshRequested = Environment.GetCommandLineArgs().Contains("--refresh-comments");
        do
        {
            try
            {
                var zone = TimeZoneInfo.FindSystemTimeZoneById(config["Sync:Zone"] ?? "Asia/Kolkata");
                var now = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime;
                var due = WindowStart(now, TimeOnly.Parse(config["Sync:Time"] ?? "07:00"));
                using var lookup = scopes.CreateScope();
                var db = lookup.ServiceProvider.GetRequiredService<CreatorPulseDbContext>();
                if (lastCleanup != DateOnly.FromDateTime(now))
                {
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        DELETE FROM CreatorNotes WHERE Created < unixepoch()-7776000;
                        DELETE FROM TrackedIdeas WHERE Created < unixepoch()-2419200;
                        DELETE FROM Evidence WHERE Day<{DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-6))};
                        DELETE FROM DailyReports WHERE Day<{DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-6))};
                        DELETE FROM Watchlist WHERE julianday(Updated)<julianday('now','-28 days');
                        DELETE FROM MetricSnapshots WHERE julianday(CapturedAtUtc)<julianday('now','-28 days')
                          AND SocialContentId IN (SELECT p.Id FROM SocialContent p JOIN SocialAccounts a ON a.Id=p.SocialAccountId WHERE a.Mode='Live');
                        DELETE FROM SocialContent WHERE Id IN (SELECT ContentId FROM ContentRefresh WHERE Seen<unixepoch()-2419200);
                        DELETE FROM SynchronizationHistory WHERE julianday(StartedAtUtc)<julianday('now','-90 days');
                        DELETE FROM SocialAccounts WHERE Mode='Live' AND julianday(LastSyncedAtUtc)<julianday('now','-28 days');
                        """,ct);
                    lastCleanup = DateOnly.FromDateTime(now);
                }
                var ids = await db.SocialAccounts.Where(x => x.Mode == "Live" && x.Status == ConnectionStatus.Connected)
                    .Select(x => x.Id).ToListAsync(ct);
                foreach (var id in ids)
                {
                    try
                    {
                        using var scope = scopes.CreateScope();
                        var context = scope.ServiceProvider.GetRequiredService<CreatorPulseDbContext>();
                        var account = await context.SocialAccounts.FindAsync([id], ct);
                        if (account == null) continue;
                        // Backfill once when sampling is enabled after today's sync, within normal retry limits.
                        var needsSample = AccountSync.ShouldSampleComments(config, account) &&
                            account.LastSyncedAtUtc is {} synced && synced < DateTimeOffset.UtcNow.AddMinutes(-15) &&
                            await context.Database.SqlQuery<int>($"""
                                SELECT CASE WHEN json_extract(Body,'$.facts.commentSelection')='most-commented' THEN 1 ELSE 0 END AS "Value"
                                FROM Evidence WHERE AccountId={id} ORDER BY Day DESC LIMIT 1
                                """).FirstOrDefaultAsync(ct) == 0;
                        if (!needsSample && account.LastSyncedAtUtc is {} last && TimeZoneInfo.ConvertTime(last, zone).DateTime >= due)
                        {
                            if (await context.Database.SqlQuery<int>($"""
                                SELECT CAST(COUNT(*) AS INTEGER) AS "Value" FROM BriefingJobs WHERE AccountId={id}
                                AND Status IN ('Pending','Generating') AND NextAttempt<=unixepoch() AND Attempts<4
                                """).SingleAsync(ct) > 0)
                                await scope.ServiceProvider.GetRequiredService<AccountSync>().RetryReport(account, ct);
                            continue;
                        }
                        var starts = await context.SynchronizationHistory.Where(x => x.SocialAccountId == id)
                            .Select(x => x.StartedAtUtc).ToListAsync(ct);
                        if ((refreshRequested && needsSample) ||
                            starts.Count(t => TimeZoneInfo.ConvertTime(t, zone).DateTime >= due) < 3)
                            await scope.ServiceProvider.GetRequiredService<AccountSync>().Run(account, ct);
                    }
                    catch (Exception failure) when (!ct.IsCancellationRequested)
                    {
                        log.LogWarning("Account job interrupted ({Failure})",failure.GetType().Name);
                    }
                }
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("Daily sync interrupted ({Type})", e.GetType().Name);
            }
            refreshRequested = false;
        } while (await timer.WaitForNextTickAsync(ct));
    }
}
