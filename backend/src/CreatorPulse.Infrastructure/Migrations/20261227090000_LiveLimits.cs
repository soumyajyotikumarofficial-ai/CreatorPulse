using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CreatorPulse.Infrastructure.Migrations;

[DbContext(typeof(CreatorPulseDbContext))]
[Migration("20261227090000_LiveLimits")]
public class LiveLimits : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TRIGGER LimitLiveAccounts BEFORE INSERT ON SocialAccounts
        WHEN NEW.Mode = 'Live' AND (
            (SELECT count(*) FROM SocialAccounts WHERE UserId=NEW.UserId AND Mode='Live' AND Platform=NEW.Platform)>=2
            OR (SELECT count(*) FROM SocialAccounts WHERE UserId=NEW.UserId AND Mode='Live')>=4)
        BEGIN SELECT RAISE(ABORT,'account_limit'); END;

        CREATE TABLE Watchlist (
            AccountId TEXT NOT NULL REFERENCES SocialAccounts(Id) ON DELETE CASCADE,
            ChannelId TEXT NOT NULL, Name TEXT NOT NULL, Image TEXT,
            Subscribers INTEGER, Updated TEXT NOT NULL, PRIMARY KEY(AccountId,ChannelId));
        CREATE TABLE DailyReports (
            AccountId TEXT NOT NULL REFERENCES SocialAccounts(Id) ON DELETE CASCADE,
            Day TEXT NOT NULL, Body TEXT NOT NULL, PRIMARY KEY(AccountId,Day));
        CREATE TABLE OAuthUses (Nonce TEXT PRIMARY KEY, UsedAt INTEGER NOT NULL);
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP TRIGGER LimitLiveAccounts; DROP TABLE OAuthUses; DROP TABLE Watchlist; DROP TABLE DailyReports;");
}
