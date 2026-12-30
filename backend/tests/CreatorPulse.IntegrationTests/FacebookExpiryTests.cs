using CreatorPulse.API;
using System.Text.Json;
using Xunit;

public class FacebookExpiryTests
{
    [Theory]
    [InlineData("{}")]
    [InlineData("""{"expires_in":null}""")]
    [InlineData("""{"expires_in":0}""")]
    [InlineData("""{"expires_in":"0"}""")]
    public void Unknown_expiry_stays_unknown(string json)
    {
        using var grant = JsonDocument.Parse(json);
        Assert.Null(FacebookLogin.Expiry(grant.RootElement, DateTimeOffset.UnixEpoch));
    }

    [Theory]
    [InlineData("""{"expires_in":3600}""")]
    [InlineData("""{"expires_in":"3600"}""")]
    public void Uses_final_grant_lifetime(string json)
    {
        using var grant = JsonDocument.Parse(json);
        var start = DateTimeOffset.UnixEpoch;
        Assert.Equal(start.AddHours(1), FacebookLogin.Expiry(grant.RootElement, start));
    }

    [Fact]
    public void Negative_lifetime_is_invalid()
    {
        using var grant = JsonDocument.Parse("""{"expires_in":-1}""");
        Assert.Throws<InvalidOperationException>(() =>
            FacebookLogin.Expiry(grant.RootElement, DateTimeOffset.UnixEpoch));
    }
}
