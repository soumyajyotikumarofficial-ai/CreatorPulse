using CreatorPulse.Domain;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore;

namespace CreatorPulse.Infrastructure;

public sealed class CreatorPulseDbContext(DbContextOptions<CreatorPulseDbContext> options)
    : IdentityDbContext<CreatorPulseUser, IdentityRole<Guid>, Guid>(options)
{
    private static readonly ValueComparer<string[]> StringArrayComparer = new(
        (left, right) => left!.SequenceEqual(right!),
        value => value!.Aggregate(0, (hash, item) => HashCode.Combine(hash, item.GetHashCode())),
        value => value!.ToArray());

    public DbSet<ConnectedSocialAccount> SocialAccounts => Set<ConnectedSocialAccount>();
    public DbSet<SocialAccountCredential> SocialAccountCredentials => Set<SocialAccountCredential>();
    public DbSet<SocialContent> SocialContent => Set<SocialContent>();
    public DbSet<MetricSnapshot> MetricSnapshots => Set<MetricSnapshot>();
    public DbSet<SynchronizationHistory> SynchronizationHistory => Set<SynchronizationHistory>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<CreatorPulseUser>().ToTable("Users");
        modelBuilder.Entity<CreatorPulseUser>()
            .HasIndex(user => user.NormalizedEmail)
            .HasDatabaseName("EmailIndex")
            .IsUnique();

        modelBuilder.Entity<ConnectedSocialAccount>()
            .HasIndex(account => new { account.UserId, account.Platform, account.ExternalId })
            .IsUnique();
        modelBuilder.Entity<ConnectedSocialAccount>()
            .HasOne<CreatorPulseUser>()
            .WithMany()
            .HasForeignKey(account => account.UserId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<ConnectedSocialAccount>()
            .Property(account => account.GrantedScopes)
            .HasConversion(
                scopes => string.Join(',', scopes),
                scopes => scopes.Length == 0 ? Array.Empty<string>() : scopes.Split(',', StringSplitOptions.RemoveEmptyEntries))
            .Metadata.SetValueComparer(StringArrayComparer);

        modelBuilder.Entity<SocialAccountCredential>()
            .HasIndex(credential => credential.SocialAccountId)
            .IsUnique();
        modelBuilder.Entity<SocialContent>()
            .HasIndex(content => new { content.SocialAccountId, content.ExternalId })
            .IsUnique();
        modelBuilder.Entity<SocialContent>()
            .HasOne<ConnectedSocialAccount>()
            .WithMany()
            .HasForeignKey(content => content.SocialAccountId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<SocialContent>()
            .Property(content => content.Topics)
            .HasConversion(
                topics => string.Join(',', topics),
                topics => topics.Length == 0 ? Array.Empty<string>() : topics.Split(',', StringSplitOptions.RemoveEmptyEntries))
            .Metadata.SetValueComparer(StringArrayComparer);
        modelBuilder.Entity<MetricSnapshot>()
            .HasIndex(snapshot => new { snapshot.SocialContentId, snapshot.CapturedAtUtc });
        modelBuilder.Entity<MetricSnapshot>()
            .HasOne<SocialContent>()
            .WithMany()
            .HasForeignKey(snapshot => snapshot.SocialContentId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<SynchronizationHistory>()
            .HasIndex(history => new { history.SocialAccountId, history.StartedAtUtc });
        modelBuilder.Entity<SynchronizationHistory>()
            .HasOne<ConnectedSocialAccount>()
            .WithMany()
            .HasForeignKey(history => history.SocialAccountId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<SocialAccountCredential>()
            .HasOne<ConnectedSocialAccount>()
            .WithOne()
            .HasForeignKey<SocialAccountCredential>(credential => credential.SocialAccountId)
            .OnDelete(DeleteBehavior.Cascade);
        if (Database.IsNpgsql())
        {
            // Match the unquoted identifiers used in the reporting queries.
            foreach (var entity in modelBuilder.Model.GetEntityTypes())
            {
                entity.SetTableName(entity.GetTableName()!.ToLowerInvariant());
                foreach (var property in entity.GetProperties())
                    property.SetColumnName(property.Name.ToLowerInvariant());
            }
        }
    }
}
