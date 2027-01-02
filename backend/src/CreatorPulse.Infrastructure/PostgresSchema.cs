using Microsoft.EntityFrameworkCore;

namespace CreatorPulse.Infrastructure;

public static class PostgresSchema
{
    public static async Task Initialize(CreatorPulseDbContext db)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(43120001)");
        await db.Database.ExecuteSqlRawAsync("CREATE TABLE IF NOT EXISTS cp_schema(version integer primary key)");
        if (!await db.Database.SqlQuery<int>($"""SELECT version AS "Value" FROM cp_schema WHERE version=1""").AnyAsync())
        {
            await db.Database.ExecuteSqlRawAsync(db.Database.GenerateCreateScript());
            await db.Database.ExecuteSqlRawAsync(Baseline);
        }
        if (!await db.Database.SqlQuery<int>($"""SELECT version AS "Value" FROM cp_schema WHERE version=2""").AnyAsync())
        {
            await db.Database.ExecuteSqlRawAsync(Migrations.IdeaHistory.Sql.Replace("Id TEXT", "Id uuid"));
            await db.Database.ExecuteSqlRawAsync("INSERT INTO cp_schema VALUES (2)");
        }
        if (!await db.Database.SqlQuery<int>($"""SELECT version AS "Value" FROM cp_schema WHERE version=3""").AnyAsync())
        {
            await db.Database.ExecuteSqlRawAsync(Migrations.ProfileTotals.Sql);
            await db.Database.ExecuteSqlRawAsync("INSERT INTO cp_schema VALUES (3)");
        }
        await tx.CommitAsync();
    }

    const string Baseline = """
        CREATE TABLE Watchlist (
            AccountId uuid REFERENCES SocialAccounts ON DELETE CASCADE,
            ChannelId text, Name text NOT NULL, Image text, Subscribers bigint,
            Updated text NOT NULL, PRIMARY KEY(AccountId,ChannelId));
        CREATE TABLE CompetitorVideos (
            AccountId uuid, ChannelId text, Title text, Published text,
            Views bigint, Likes bigint, Comments bigint, PRIMARY KEY(AccountId,ChannelId),
            FOREIGN KEY(AccountId,ChannelId) REFERENCES Watchlist ON DELETE CASCADE);
        CREATE TABLE DailyReports (
            AccountId uuid REFERENCES SocialAccounts ON DELETE CASCADE,
            Day date, Body text NOT NULL, PRIMARY KEY(AccountId,Day));
        CREATE TABLE Evidence (
            AccountId uuid REFERENCES SocialAccounts ON DELETE CASCADE,
            Day date, Body text NOT NULL, PRIMARY KEY(AccountId,Day));
        CREATE TABLE OAuthUses (Nonce text PRIMARY KEY, UsedAt bigint NOT NULL);
        CREATE TABLE CreatorNotes (
            Id uuid PRIMARY KEY, AccountId uuid NOT NULL REFERENCES SocialAccounts ON DELETE CASCADE,
            Text text NOT NULL, Embedding text NOT NULL, Created bigint NOT NULL);
        CREATE INDEX ix_notes_account ON CreatorNotes(AccountId,Created);
        CREATE TABLE SyncLeases (
            AccountId uuid PRIMARY KEY REFERENCES SocialAccounts ON DELETE CASCADE, Started bigint NOT NULL);
        CREATE TABLE AnalysisLimits (
            AccountId uuid PRIMARY KEY REFERENCES SocialAccounts ON DELETE CASCADE, Started bigint NOT NULL);
        CREATE TABLE ContentRefresh (
            ContentId uuid PRIMARY KEY REFERENCES SocialContent ON DELETE CASCADE, Seen bigint NOT NULL);
        CREATE TABLE BriefingJobs (
            AccountId uuid PRIMARY KEY REFERENCES SocialAccounts ON DELETE CASCADE,
            Synced timestamptz NOT NULL, Status text NOT NULL, Attempts integer NOT NULL,
            NextAttempt bigint NOT NULL);

        CREATE FUNCTION unixepoch() RETURNS bigint LANGUAGE sql STABLE AS
            'SELECT floor(extract(epoch FROM statement_timestamp()))::bigint';
        CREATE FUNCTION julianday(timestamptz) RETURNS double precision LANGUAGE sql STABLE AS
            'SELECT extract(epoch FROM $1)/86400.0+2440587.5';
        CREATE FUNCTION julianday(text) RETURNS double precision LANGUAGE sql STABLE AS
            'SELECT julianday($1::timestamptz)';
        CREATE FUNCTION julianday(text,text) RETURNS double precision LANGUAGE sql STABLE AS
            'SELECT julianday($1::timestamptz+$2::interval)';
        CREATE FUNCTION json_extract(text,text) RETURNS text LANGUAGE sql IMMUTABLE AS
            'SELECT $1::jsonb #>> string_to_array(substr($2,3),''.'')';

        CREATE FUNCTION enforce_account_limit() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            PERFORM 1 FROM users WHERE id=NEW.userid FOR UPDATE;
            IF (SELECT count(*) FROM socialaccounts WHERE userid=NEW.userid AND mode='Live'
                AND platform=NEW.platform)>=2 OR
               (SELECT count(*) FROM socialaccounts WHERE userid=NEW.userid AND mode='Live')>=4 THEN
                RAISE EXCEPTION 'account_limit' USING ERRCODE='23514';
            END IF;
            RETURN NEW;
        END $$;
        CREATE TRIGGER limitliveaccounts BEFORE INSERT ON socialaccounts
            FOR EACH ROW WHEN (NEW.mode='Live') EXECUTE FUNCTION enforce_account_limit();
        INSERT INTO cp_schema VALUES (1);
        """;
}
