using CreatorPulse.Domain;
using Microsoft.EntityFrameworkCore;

namespace CreatorPulse.Infrastructure;

public sealed class CreatorPulseDbContext(DbContextOptions<CreatorPulseDbContext> options) : DbContext(options)
{
    public DbSet<ApplicationUser> Users => Set<ApplicationUser>();
    public DbSet<ConnectedSocialAccount> SocialAccounts => Set<ConnectedSocialAccount>();
    public DbSet<SocialAccountCredential> SocialAccountCredentials => Set<SocialAccountCredential>();
    public DbSet<SocialContent> SocialContent => Set<SocialContent>();
    public DbSet<MetricSnapshot> MetricSnapshots => Set<MetricSnapshot>();
    public DbSet<SynchronizationHistory> SynchronizationHistory => Set<SynchronizationHistory>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ApplicationUser>()
            .HasKey(user => user.Id);
        modelBuilder.Entity<ApplicationUser>()
            .HasIndex(user => user.Email)
            .IsUnique();

        modelBuilder.Entity<ConnectedSocialAccount>()
            .HasIndex(account => new { account.UserId, account.Platform, account.ExternalId })
            .IsUnique();
        modelBuilder.Entity<ConnectedSocialAccount>()
            .Property(account => account.GrantedScopes)
            .HasConversion(
                scopes => string.Join(',', scopes),
                scopes => scopes.Length == 0 ? Array.Empty<string>() : scopes.Split(',', StringSplitOptions.RemoveEmptyEntries));

        modelBuilder.Entity<SocialAccountCredential>()
            .HasIndex(credential => credential.SocialAccountId)
            .IsUnique();
        modelBuilder.Entity<SocialContent>()
            .HasIndex(content => new { content.SocialAccountId, content.ExternalId })
            .IsUnique();
        modelBuilder.Entity<SocialContent>()
            .Property(content => content.Topics)
            .HasConversion(
                topics => string.Join(',', topics),
                topics => topics.Length == 0 ? Array.Empty<string>() : topics.Split(',', StringSplitOptions.RemoveEmptyEntries));
        modelBuilder.Entity<MetricSnapshot>()
            .HasIndex(snapshot => new { snapshot.SocialContentId, snapshot.CapturedAtUtc });
        modelBuilder.Entity<SynchronizationHistory>()
            .HasIndex(history => new { history.SocialAccountId, history.StartedAtUtc });
    }
}
