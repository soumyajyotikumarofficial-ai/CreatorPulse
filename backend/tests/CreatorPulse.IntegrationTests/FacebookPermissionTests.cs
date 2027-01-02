using CreatorPulse.API;
using Microsoft.Extensions.Configuration;
using Xunit;

public class FacebookPermissionTests
{
    [Theory]
    [InlineData("", "meta-missing-instagram")]
    [InlineData("instagram_basic", null)]
    [InlineData("instagram_manage_comments", "meta-missing-instagram")]
    [InlineData("instagram_basic,instagram_manage_comments", null)]
    public void Reports_missing_grants(string grants, string? expected) =>
        Assert.Equal(expected, FacebookLogin.MissingPermission(grants.Split(',')));

    [Fact]
    public void Business_login_requires_a_configuration_and_matching_callback_host()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
        Assert.False(FacebookLogin.Requested(config));
        config["Meta:LoginMode"]="Facebook";
        config["Meta:InstagramRedirectUri"]="https://studio.example/";
        Assert.True(FacebookLogin.Requested(config));
        Assert.False(FacebookLogin.Enabled(config));
        config["Meta:ConfigId"]="456";
        config["Meta:AppId"]="123";
        var request=new Microsoft.AspNetCore.Http.DefaultHttpContext().Request;
        request.Host=new Microsoft.AspNetCore.Http.HostString("localhost",4200);
        Assert.False(FacebookLogin.MatchesHost(config,request));
        request.Host=new Microsoft.AspNetCore.Http.HostString("studio.example");
        Assert.True(FacebookLogin.MatchesHost(config,request));
        var dialog=new Uri(FacebookLogin.Dialog(config,"fixture"));
        Assert.Equal("www.facebook.com",dialog.Host);
        Assert.Contains("config_id=456",dialog.Query);
        config["Meta:InstagramRedirectUri"]="https://studio.example/api/providers/instagram/callback";
        Assert.False(FacebookLogin.Enabled(config));
    }

    private sealed class Graph(bool valid) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("graph.facebook.com", request.RequestUri!.Host);
            Assert.EndsWith("/debug_token", request.RequestUri.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = System.Net.Http.Json.JsonContent.Create(new {data = new {
                    app_id = valid ? "123" : "999", is_valid = true,
                    scopes = new[]{"instagram_basic","instagram_manage_comments","irrelevant"}
                }})
            });
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Requires_matching_app(bool valid)
    {
        using var client = new HttpClient(new Graph(valid));
        var config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string,string?> { ["Meta:AppId"] = "123", ["Meta:AppSecret"] = "fixture" }).Build();
        Task<string[]> Read() => FacebookLogin.Permissions(client, config, "fixture", default);
        if (valid) Assert.Equal(new[]{"instagram_basic","instagram_manage_comments"}, await Read());
        else await Assert.ThrowsAsync<InvalidOperationException>(Read);
    }

    private sealed class AssignedAccounts : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("graph.facebook.com", request.RequestUri!.Host);
            Assert.EndsWith("/me/assigned_instagram_accounts", request.RequestUri.AbsolutePath);
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.DoesNotContain("access_token", request.RequestUri.Query);
            Assert.Contains("fields=id", request.RequestUri.Query);
            Calls++;
            if (Calls == 2) Assert.Contains("after=abc%2B", request.RequestUri.Query);
            var json = Calls == 1
                ? """{"data":[{"id":"123"}],"paging":{"next":"https://invalid.example","cursors":{"after":"abc+"}}}"""
                : """{"data":[{"id":"123"},{"id":"456"}]}""";
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
            });
        }
    }

    [Fact]
    public async Task Assigned_profiles_use_direct_ids_and_trusted_cursor_pagination()
    {
        var handler = new AssignedAccounts();
        using var client = new HttpClient(handler);
        var profiles = await FacebookLogin.Profiles(client, "fixture", default);
        Assert.Equal(new[] {"123", "456"}, profiles.OrderBy(id => id));
        Assert.Equal(2, handler.Calls);
    }
}
