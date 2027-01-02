using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CreatorPulse.Infrastructure.Migrations;

[DbContext(typeof(CreatorPulseDbContext))]
[Migration("20261231000000_IdeaHistory")]
public sealed class IdeaHistory : Migration
{
    internal const string Sql = """
        CREATE TABLE TrackedIdeas (
            Id TEXT PRIMARY KEY NOT NULL,
            AccountId TEXT NOT NULL REFERENCES SocialAccounts(Id) ON DELETE CASCADE,
            Created BIGINT NOT NULL,
            Title TEXT NOT NULL, Action TEXT NOT NULL, Evidence TEXT NOT NULL,
            PostId TEXT REFERENCES SocialContent(Id) ON DELETE SET NULL,
            UNIQUE(AccountId,Title), UNIQUE(AccountId,PostId));
        CREATE INDEX IX_Ideas_Account ON TrackedIdeas(AccountId,Created);
        """;
    protected override void Up(MigrationBuilder builder) => builder.Sql(Sql);
    protected override void Down(MigrationBuilder builder) => builder.Sql("DROP TABLE TrackedIdeas");
}
