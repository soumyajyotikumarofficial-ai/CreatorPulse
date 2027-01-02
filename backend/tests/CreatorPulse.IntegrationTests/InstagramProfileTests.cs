using System.Text.Json;
using CreatorPulse.API;
using Xunit;

public class InstagramProfileTests
{
    [Fact]
    public void Shows_only_profile_totals_even_when_media_is_present()
    {
        var profile=JsonSerializer.SerializeToElement(new {
            followers_count=7200, media_count=42,
            media=new {data=new[]{new {like_count=999,caption="Private test fixture"}}}
        });
        var row=InstagramDiscovery.Normalize(profile,"creator");
        Assert.Equal(7200L,row.Subscribers);
        Assert.Equal(42L,row.Posts);
        Assert.Null(row.Title);
        Assert.Null(row.Likes);
        Assert.Null(row.Views);
        Assert.Null(row.Comments);
    }

    [Fact]
    public void Distinguishes_zero_posts_from_missing_data()
    {
        var row=InstagramDiscovery.Normalize(JsonSerializer.SerializeToElement(new {media_count=0}),"creator");
        Assert.Equal(0L,row.Posts);
        Assert.Null(row.Subscribers);
        Assert.Null(InstagramDiscovery.Normalize(JsonSerializer.SerializeToElement(new {}),"creator").Posts);
    }
}
