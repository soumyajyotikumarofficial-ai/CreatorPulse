using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CreatorPulse.Infrastructure.Migrations;

[DbContext(typeof(CreatorPulseDbContext))]
[Migration("20270101000000_ProfileTotals")]
public sealed class ProfileTotals : Migration
{
    internal const string Sql = "ALTER TABLE Watchlist ADD COLUMN Posts BIGINT NULL";
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(Sql);
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("ALTER TABLE Watchlist DROP COLUMN Posts");
}
