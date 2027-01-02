using System.Text.Json;
using CreatorPulse.Domain;
using Microsoft.AspNetCore.WebUtilities;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("CreatorPulse.IntegrationTests")]

namespace CreatorPulse.API;

internal static class FacebookLogin
{
    internal sealed class ExchangeFailure(int number) : Exception
    {
        internal int Number => number;
    }

    internal const string Graph = "https://graph.facebook.com/v23.0";
    internal static bool Requested(IConfiguration config) =>
        string.Equals(config["Meta:LoginMode"],"Facebook",StringComparison.OrdinalIgnoreCase)
        || !string.IsNullOrWhiteSpace(config["Meta:ConfigId"]);

    internal static bool Enabled(IConfiguration config) =>
        Requested(config) && config["Meta:ConfigId"] is {Length: >0} id && id.All(char.IsAsciiDigit)
        && Uri.TryCreate(config["Meta:InstagramRedirectUri"],UriKind.Absolute,out var root)
        && root.Scheme=="https" && root.PathAndQuery=="/" && root.Fragment=="" && root.UserInfo=="";

    internal static bool MatchesHost(IConfiguration config, HttpRequest request) =>
        Enabled(config) && string.Equals(request.Host.Value,new Uri(Redirect(config)).Authority,
            StringComparison.OrdinalIgnoreCase);

    internal static string GraphFor(ConnectedSocialAccount account) =>
        account.GrantedScopes.Contains("instagram_basic") ? Graph : "https://graph.instagram.com";

    internal static string Redirect(IConfiguration config)
    {
        var uri = new Uri(config["Meta:InstagramRedirectUri"]!, UriKind.Absolute);
        if (uri.Scheme != "https" || uri.PathAndQuery != "/" || uri.Fragment != "" || uri.UserInfo != "")
            throw new InvalidOperationException("Configure an HTTPS website root for Meta.");
        return uri.AbsoluteUri;
    }

    internal static string Dialog(IConfiguration config, string state) =>
        QueryHelpers.AddQueryString("https://www.facebook.com/dialog/oauth", new Dictionary<string,string?>
        {
            ["client_id"] = config["Meta:AppId"], ["config_id"] = config["Meta:ConfigId"],
            ["display"] = "popup", ["override_default_response_type"] = "true",
            ["redirect_uri"] = Redirect(config), ["response_type"] = "code",
            ["state"] = state, ["prompt"] = "login"
        });

    internal static async Task<JsonElement> Exchange(HttpClient client, IConfiguration config,
        string value, bool extend, CancellationToken ct)
    {
        var fields = new Dictionary<string,string>
        {
            ["client_id"] = config["Meta:AppId"]!, ["client_secret"] = config["Meta:AppSecret"]!
        };
        if (extend)
        {
            fields["grant_type"] = "fb_exchange_token";
            fields["fb_exchange_token"] = value;
        }
        else
        {
            fields["redirect_uri"] = Redirect(config);
            fields["code"] = value;
        }
        // Meta documents GET here. Never follow redirects or log this request URI.
        using var encoded = new FormUrlEncodedContent(fields);
        var query = await encoded.ReadAsStringAsync(ct);
        using var response = await client.GetAsync(Graph + "/oauth/access_token?" + query, ct);
        var result = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        if (!response.IsSuccessStatusCode || !result.TryGetProperty("access_token", out _))
        {
            var number = result.TryGetProperty("error", out var error) &&
                error.TryGetProperty("code", out var code) && code.TryGetInt32(out var n) ? n : 0;
            throw new ExchangeFailure(number);
        }
        return result;
    }

    internal static DateTimeOffset? Expiry(JsonElement grant, DateTimeOffset issued)
    {
        if (!grant.TryGetProperty("expires_in", out var field) ||
            field.ValueKind == JsonValueKind.Null) return null;
        if (!long.TryParse(field.ToString(), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var seconds))
            throw new InvalidOperationException("Invalid Facebook expiry.");
        return seconds == 0 ? null : issued.AddSeconds(seconds);
    }

    private static string[] ReadScopes(IEnumerable<string?> values) => values.OfType<string>()
        .Where(x => x is "instagram_basic"
            or "instagram_manage_insights" or "instagram_manage_comments")
        .Distinct().ToArray();

    internal static string? MissingPermission(string[] scopes) =>
        scopes.Contains("instagram_basic") ? null : "meta-missing-instagram";

    internal static async Task<string[]> Permissions(HttpClient client, IConfiguration config,
        string token, CancellationToken ct)
    {
        // Inspect the final grant with the issuing app. Only accept valid matching grants.
        using var request = new HttpRequestMessage(HttpMethod.Get,
            Graph + "/debug_token?input_token=" + Uri.EscapeDataString(token));
        request.Headers.Authorization = new("Bearer", config["Meta:AppId"] + "|" + config["Meta:AppSecret"]);
        using var response = await client.SendAsync(request, ct);
        if (response.IsSuccessStatusCode)
        {
            var metadata = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            var data = metadata.GetProperty("data");
            if (!data.GetProperty("is_valid").GetBoolean() ||
                data.GetProperty("app_id").ToString() != config["Meta:AppId"])
                throw new InvalidOperationException("Facebook grant validation failed.");
            if (data.TryGetProperty("scopes", out var scopes) && scopes.ValueKind == JsonValueKind.Array)
                return ReadScopes(scopes.EnumerateArray().Select(x => x.GetString()));
        }

        using var lookup = new HttpRequestMessage(HttpMethod.Get, Graph + "/me/permissions?limit=100");
        lookup.Headers.Authorization = new("Bearer", token);
        using var permissions = await client.SendAsync(lookup, ct);
        var result = await permissions.Content.ReadFromJsonAsync<JsonElement>(ct);
        if (!permissions.IsSuccessStatusCode && result.TryGetProperty("error", out var error) &&
            error.TryGetProperty("code", out var code) && code.TryGetInt32(out var number))
            throw new ExchangeFailure(number);
        permissions.EnsureSuccessStatusCode();
        return ReadScopes(result.GetProperty("data").EnumerateArray()
            .Where(x => x.GetProperty("status").GetString() == "granted")
            .Select(x => x.GetProperty("permission").GetString()));
    }

    internal static async Task<string[]> Profiles(HttpClient client, string token, CancellationToken ct)
    {
        var ids = new HashSet<string>();
        var cursor = "";
        for (var page = 0; page < 10; page++)
        {
            // Unified Login assigns Instagram accounts directly to the integration.
            var data = await ContentReader.Read(client, Graph +
                "/me/assigned_instagram_accounts?fields=id&limit=50" + cursor, token, ct);
            foreach (var row in data.GetProperty("data").EnumerateArray())
                if (row.TryGetProperty("id", out var key) && key.ValueKind == JsonValueKind.String &&
                    key.GetString() is { Length: > 0 } id && id.All(char.IsAsciiDigit))
                    ids.Add(id);
            if (ids.Count > 1 || !data.TryGetProperty("paging", out var paging) ||
                !paging.TryGetProperty("next", out _)) return ids.ToArray();
            cursor = "&after=" + Uri.EscapeDataString(paging.GetProperty("cursors").GetProperty("after").GetString()!);
        }
        throw new InvalidOperationException("Choose one assigned Instagram account.");
    }
}
