using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

public sealed class ApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;
    public ApiTests(WebApplicationFactory<Program> factory) => _factory=factory;

    [Fact]
    public async Task Health_is_available() {
        using var client=_factory.CreateClient();
        var response=await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK,response.StatusCode);
    }

    [Fact]
    public async Task Accounts_are_labeled_demo() {
        using var client=_factory.CreateClient();
        var response=await client.GetAsync("/api/dashboard");
        Assert.True(response.IsSuccessStatusCode);
        var json=await response.Content.ReadAsStringAsync();
        Assert.Contains("\"demo\":true",json,StringComparison.OrdinalIgnoreCase);
        Assert.Contains("@arjun.creates",json);
    }

    [Fact]
    public async Task Individual_account_dashboard_is_available() {
        using var client=_factory.CreateClient();
        var response=await client.GetAsync("/api/accounts/ig-arjun/dashboard");
        Assert.True(response.IsSuccessStatusCode);
        var json=await response.Content.ReadAsStringAsync();
        Assert.Contains("\"name\":\"Arjun Creates\"",json,StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"account\":",json,StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Unknown_account_dashboard_is_not_found() {
        using var client=_factory.CreateClient();
        var response=await client.GetAsync("/api/accounts/not-found/dashboard");
        Assert.Equal(HttpStatusCode.NotFound,response.StatusCode);
    }
}
