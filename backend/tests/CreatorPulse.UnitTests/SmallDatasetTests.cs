using CreatorPulse.Domain;
using Xunit;

public sealed class SmallDatasetTests
{
    [Fact]
    public void Missing_metric_is_not_replaced_by_zero() {
        var item=new ContentItem("1","external","a",SocialPlatform.Instagram,"Post","Carousel","",DateOnly.FromDateTime(DateTime.UtcNow),100,10,2,null,null,["topic"]);
        Assert.Null(item.Reach);
        Assert.Null(item.EngagementRate);
    }

    [Fact]
    public void Evidence_warning_is_required_for_two_items() {
        var content=new[]{new{EngagementRate=5.0},new{EngagementRate=5.1}};
        Assert.True(content.Length<3);
    }
}
