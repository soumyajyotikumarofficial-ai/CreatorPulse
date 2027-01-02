using System.Text.Json;
using CreatorPulse.API;
using CreatorPulse.Domain;
using CreatorPulse.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

public class IdeaTests
{
    [Fact]
    public async Task Only_confirmed_later_posts_use_age_matched_account_peers()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new CreatorPulseDbContext(new DbContextOptionsBuilder<CreatorPulseDbContext>()
            .UseSqlite(connection).Options);
        await db.Database.MigrateAsync();
        var user = new CreatorPulseUser { Id=Guid.NewGuid() };
        db.Users.Add(user);
        var a = new ConnectedSocialAccount { UserId=user.Id, Mode="Live", ExternalId="a" };
        var b = new ConnectedSocialAccount { UserId=user.Id, Mode="Live", ExternalId="b" };
        db.AddRange(a,b);
        var now=DateTimeOffset.UtcNow;
        SocialContent Post(Guid account,int days,long views,int hours=50,string format="Video")
        {
            var post = new SocialContent {SocialAccountId=account,PublishedAtUtc=now.AddDays(-days),
                Format=format,ExternalId=Guid.NewGuid().ToString()};
            db.Add(post);
            db.Add(new MetricSnapshot {SocialContentId=post.Id,CapturedAtUtc=post.PublishedAtUtc.AddHours(hours),Views=views});
            return post;
        }
        var earlier=Post(a.Id,10,0);
        Post(a.Id,9,10);
        Post(a.Id,8,50);
        Post(a.Id,8,5000,69);
        Post(a.Id,8,5000,50,"Short");
        var foreign=Post(b.Id,4,999);
        var linked=Post(a.Id,4,20);
        await db.SaveChangesAsync();
        var report=JsonSerializer.SerializeToElement(new {recommendations=new[]{new {track=true,title="Idea",action="Compare",evidence="Data"}}});
        await IdeaTracker.Remember(db,a.Id,report,default);
        await IdeaTracker.Remember(db,a.Id,report,default);
        await db.Database.ExecuteSqlRawAsync("UPDATE TrackedIdeas SET Created=unixepoch()-518400");
        var idea=Assert.Single(await IdeaTracker.Read(db,a.Id,default));
        Assert.Empty(await IdeaTracker.Read(db,b.Id,default));
        Assert.Equal("Unlinked",idea.Status);
        await IdeaTracker.Link(a.Id,idea.Id,new(foreign.Id),db,default);
        await IdeaTracker.Link(a.Id,idea.Id,new(earlier.Id),db,default);
        Assert.Null(Assert.Single(await IdeaTracker.Read(db,a.Id,default)).PostId);
        await IdeaTracker.Link(a.Id,idea.Id,new(linked.Id),db,default);
        var outcome=Assert.Single(await IdeaTracker.Read(db,a.Id,default));
        Assert.Equal("Above median",outcome.Status);
        Assert.Equal(10d,outcome.Median);
        Assert.Equal(3,outcome.Peers);
        await IdeaTracker.Link(a.Id,idea.Id,new(null),db,default);
        Assert.Null(Assert.Single(await IdeaTracker.Read(db,a.Id,default)).PostId);
    }
}
