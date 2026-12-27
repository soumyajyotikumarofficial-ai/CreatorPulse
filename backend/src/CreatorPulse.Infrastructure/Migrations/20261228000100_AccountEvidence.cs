using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CreatorPulse.Infrastructure.Migrations;

[DbContext(typeof(CreatorPulseDbContext))]
[Migration("20261228000100_AccountEvidence")]
public class AccountEvidence : Migration
{
    protected override void Up(MigrationBuilder builder) => builder.Sql("""
        CREATE TABLE Evidence (
            AccountId TEXT NOT NULL REFERENCES SocialAccounts(Id) ON DELETE CASCADE,
            Day TEXT NOT NULL, Body TEXT NOT NULL, PRIMARY KEY(AccountId, Day));
        CREATE TABLE CreatorNotes (
            Id TEXT PRIMARY KEY, AccountId TEXT NOT NULL REFERENCES SocialAccounts(Id) ON DELETE CASCADE,
            Text TEXT NOT NULL, Embedding TEXT NOT NULL, Created INTEGER NOT NULL);
        CREATE INDEX IX_Notes_Account ON CreatorNotes(AccountId, Created);
        CREATE TABLE SyncLeases (
            AccountId TEXT PRIMARY KEY REFERENCES SocialAccounts(Id) ON DELETE CASCADE,
            Started INTEGER NOT NULL);
        CREATE TABLE AnalysisLimits (
            AccountId TEXT PRIMARY KEY REFERENCES SocialAccounts(Id) ON DELETE CASCADE,
            Started INTEGER NOT NULL);
        CREATE TABLE CompetitorVideos (
            AccountId TEXT NOT NULL, ChannelId TEXT NOT NULL, Title TEXT, Published TEXT,
            Views INTEGER, Likes INTEGER, Comments INTEGER, PRIMARY KEY(AccountId, ChannelId),
            FOREIGN KEY(AccountId, ChannelId) REFERENCES Watchlist(AccountId, ChannelId) ON DELETE CASCADE);
        CREATE TABLE ContentRefresh (
            ContentId TEXT PRIMARY KEY REFERENCES SocialContent(Id) ON DELETE CASCADE, Seen INTEGER NOT NULL);
        """);

    protected override void Down(MigrationBuilder builder) => builder.Sql("""
        DROP TABLE ContentRefresh;
        DROP TABLE CompetitorVideos;
        DROP TABLE AnalysisLimits;
        DROP TABLE SyncLeases;
        DROP TABLE CreatorNotes;
        DROP TABLE Evidence;
        """);
}
