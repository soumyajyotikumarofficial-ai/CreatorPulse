using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CreatorPulse.Infrastructure.Migrations;

[DbContext(typeof(CreatorPulseDbContext))]
[Migration("20261228100000_BriefingJobs")]
public class BriefingJobs : Migration
{
    protected override void Up(MigrationBuilder builder) => builder.Sql("""
        CREATE TABLE BriefingJobs (
            AccountId TEXT PRIMARY KEY REFERENCES SocialAccounts(Id) ON DELETE CASCADE,
            Synced TEXT NOT NULL, Status TEXT NOT NULL, Attempts INTEGER NOT NULL,
            NextAttempt INTEGER NOT NULL);
        INSERT INTO BriefingJobs SELECT Id,LastSyncedAtUtc,
            CASE WHEN EXISTS(SELECT 1 FROM DailyReports WHERE AccountId=Id AND Day=date(LastSyncedAtUtc))
              THEN 'Succeeded' ELSE 'Pending' END,0,0
            FROM SocialAccounts WHERE Mode='Live' AND LastSyncedAtUtc IS NOT NULL;
        """);
    protected override void Down(MigrationBuilder builder) => builder.Sql("DROP TABLE BriefingJobs;");
}
