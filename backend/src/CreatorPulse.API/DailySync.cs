using CreatorPulse.Infrastructure;
using CreatorPulse.Domain;
using Microsoft.EntityFrameworkCore;

namespace CreatorPulse.API;

public sealed class DailySync(IServiceScopeFactory scopes, IConfiguration config, ILogger<DailySync> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        DateOnly? lastCleanup = null;
        do
        {
            try
            {
                var zone = TimeZoneInfo.FindSystemTimeZoneById(config["Sync:Zone"] ?? "Asia/Kolkata");
                var now = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime;
                var due = now.Date.Add(TimeSpan.Parse(config["Sync:Time"] ?? "07:00"));
                if (now < due) due = due.AddDays(-1);
                using var lookup = scopes.CreateScope();
                var db = lookup.ServiceProvider.GetRequiredService<CreatorPulseDbContext>();
                if (lastCleanup != DateOnly.FromDateTime(now))
                {
                    await db.Database.ExecuteSqlRawAsync("""
                        DELETE FROM CreatorNotes WHERE Created < unixepoch()-7776000;
                        DELETE FROM Evidence WHERE Day<date('now','-6 days');
                        DELETE FROM DailyReports WHERE Day<date('now','-6 days');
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
                    using var scope = scopes.CreateScope();
                    var context = scope.ServiceProvider.GetRequiredService<CreatorPulseDbContext>();
                    var account = await context.SocialAccounts.FindAsync([id], ct);
                    if (account == null || account.LastSyncedAtUtc is {} last &&
                        TimeZoneInfo.ConvertTime(last, zone).DateTime >= due) continue;
                    var starts = await context.SynchronizationHistory.Where(x => x.SocialAccountId == id)
                        .Select(x => x.StartedAtUtc).ToListAsync(ct);
                    if (starts.Count(t => TimeZoneInfo.ConvertTime(t, zone).DateTime >= due) < 3)
                        await scope.ServiceProvider.GetRequiredService<AccountSync>().Run(account, ct);
                }
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("Daily sync interrupted ({Type})", e.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(ct));
    }
}
