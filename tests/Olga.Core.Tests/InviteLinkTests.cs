using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Olga.Core.Application;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace Olga.Core.Tests;

public sealed class InviteLinkTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private const string Fingerprint = "FA:C6:17:45:DC:09:03:78:6F:B9:ED:E6:2A:96:2B:39:9F:73:48:F0:BB:6F:89:9B:83:32:66:75:91:03:3B:9C";

    private static readonly Dictionary<string, string?> DevSettings = new()
    {
        ["InviteLinks:Scheme"] = "olgaapp-dev",
        ["InviteLinks:AndroidPackage"] = "com.olga.connect.dev",
        ["InviteLinks:Android:0:PackageName"] = "com.olga.connect.dev",
        ["InviteLinks:Android:0:Sha256Fingerprints:0"] = Fingerprint.ToLowerInvariant(),
        ["InviteLinks:AppleAppIds:0"] = "Y3X4KPFWM9.com.olga.dev.connect",
        ["InviteLinks:PlayStoreUrl"] = "https://play.google.com/store/apps/details?id=com.olga.connect.dev",
    };

    [Fact]
    public async Task Asset_links_lists_each_configured_android_app_as_json_without_a_redirect()
    {
        using var response = await GetAsync("/.well-known/assetlinks.json", DevSettings, forwardedProto: "https");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(
            $$$"""[{"relation":["delegate_permission/common.handle_all_urls"],"target":{"namespace":"android_app","package_name":"com.olga.connect.dev","sha256_cert_fingerprints":["{{{Fingerprint}}}"]}}]""",
            await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Apple_app_site_association_matches_the_invite_path_as_json_without_a_redirect()
    {
        using var response = await GetAsync("/.well-known/apple-app-site-association", DevSettings, forwardedProto: "https");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(
            """{"applinks":{"details":[{"appIDs":["Y3X4KPFWM9.com.olga.dev.connect"],"components":[{"/":"/i","#":"*"},{"/":"/i/*"},{"/":"/c/*"}]}]}}""",
            await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("/.well-known/assetlinks.json")]
    [InlineData("/.well-known/apple-app-site-association")]
    public async Task Well_known_files_are_404_when_no_apps_are_configured(string path)
    {
        using var response = await GetAsync(path, new());

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Invite_page_is_static_html_whatever_the_request_carries()
    {
        using var plain = await GetAsync("/i", DevSettings);
        using var noisy = await GetAsync("/i?token=" + new string('a', 64), DevSettings, forwardedProto: "https");
        var html = await plain.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, plain.StatusCode);
        Assert.Equal("text/html", plain.Content.Headers.ContentType?.MediaType);
        Assert.Equal(html, await noisy.Content.ReadAsStringAsync());
        Assert.Contains("data-scheme=\"olgaapp-dev\"", html);
        Assert.Contains("data-package=\"com.olga.connect.dev\"", html);
        Assert.Contains("href=\"https://play.google.com/store/apps/details?id=com.olga.connect.dev\"", html);
        Assert.DoesNotContain("App Store", html);
        Assert.DoesNotContain("<script src", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Invite_page_only_allows_its_own_inline_script_and_sends_no_referrer()
    {
        using var response = await GetAsync("/i", DevSettings);
        var html = await response.Content.ReadAsStringAsync();
        var csp = string.Join(";", response.Headers.GetValues("Content-Security-Policy"));
        var script = Regex.Match(html, "<script>(.*?)</script>", RegexOptions.Singleline).Groups[1].Value;

        Assert.Contains($"script-src 'sha256-{Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(script)))}'", csp);
        Assert.Contains("default-src 'none'", csp);
        Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task Invite_page_drops_a_scheme_or_package_that_is_not_a_plain_identifier()
    {
        var settings = new Dictionary<string, string?>(DevSettings)
        {
            ["InviteLinks:Scheme"] = "javascript:alert(1)",
            ["InviteLinks:AndroidPackage"] = "\"><script>",
        };

        var html = await (await GetAsync("/i", settings)).Content.ReadAsStringAsync();

        Assert.Contains("data-scheme=\"\"", html);
        Assert.Contains("data-package=\"\"", html);
    }

    [Fact]
    public async Task Check_in_page_is_static_html_that_opens_the_app_or_the_store()
    {
        using var one = await GetAsync("/c/evt_1", DevSettings);
        using var other = await GetAsync("/c/evt_2?token=abc", DevSettings, forwardedProto: "https");
        var html = await one.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, one.StatusCode);
        Assert.Equal("text/html", one.Content.Headers.ContentType?.MediaType);
        Assert.Equal(html, await other.Content.ReadAsStringAsync());
        Assert.DoesNotContain("evt_1", html);
        Assert.Contains("data-scheme=\"olgaapp-dev\"", html);
        Assert.Contains("data-play=\"https://play.google.com/store/apps/details?id=com.olga.connect.dev\"", html);
        Assert.Contains("S.browser_fallback_url", html);
        Assert.Contains("return to this page and tap Open Ol-ga", html);
        Assert.DoesNotContain("allow Ol-ga to recover", html);
        Assert.DoesNotContain("Preparing check-in", html);
        Assert.DoesNotContain("fetch(", html);
        Assert.Equal("no-referrer", one.Headers.GetValues("Referrer-Policy").Single());
        var script = Regex.Match(html, "<script>(.*?)</script>", RegexOptions.Singleline).Groups[1].Value;
        var hash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(script)));
        Assert.Contains($"script-src 'sha256-{hash}'", one.Headers.GetValues("Content-Security-Policy").Single());
    }

    [Fact]
    public async Task Install_handoff_recovers_from_secure_browser_cookie_and_only_resolves_the_event_id()
    {
        using var host = factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(DevSettings));
        });
        using var client = host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false, HandleCookies = false
        });
        var identity = host.Services.GetRequiredService<IIdentityProtector>();
        var venueToken = identity.EventCheckInToken("evt_1");
        using var issue = new HttpRequestMessage(HttpMethod.Post, "/v1/event-check-in-handoffs")
        {
            Content = JsonContent.Create(new { event_id = "evt_1", token = venueToken })
        };
        issue.Headers.Add("Idempotency-Key", "issue-test");
        using var issued = await client.SendAsync(issue);
        Assert.Equal(HttpStatusCode.OK, issued.StatusCode);
        var ticket = Assert.IsType<string>((await issued.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("ticket").GetString());
        var cookie = Assert.Single(issued.Headers.GetValues("Set-Cookie"));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);

        using var recover = new HttpRequestMessage(HttpMethod.Get, "/check-in-resume");
        recover.Headers.Add("Cookie", "__Secure-olga-event-handoff=" + ticket);
        using var resumed = await client.SendAsync(recover);
        Assert.Equal(HttpStatusCode.Redirect, resumed.StatusCode);
        Assert.Equal("olgaapp-dev://deferred-check-in#" + ticket, resumed.Headers.Location!.OriginalString);

        using var resolve = new HttpRequestMessage(HttpMethod.Post, "/v1/event-check-in-handoffs/resolve")
        {
            Content = JsonContent.Create(new { ticket })
        };
        resolve.Headers.Add("Idempotency-Key", "resolve-test");
        using var resolved = await client.SendAsync(resolve);
        Assert.Equal(HttpStatusCode.OK, resolved.StatusCode);
        var context = await resolved.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("evt_1", context.GetProperty("event_id").GetString());
        Assert.False(context.TryGetProperty("token", out _));
    }

    [Theory]
    [InlineData("https://api.example.com", "evt_1", "https://api.example.com/c/evt_1#TOKEN")]
    [InlineData("https://api.example.com/", "evt_1", "https://api.example.com/c/evt_1#TOKEN")]
    [InlineData("", "evt_1", "olga://fallback")]
    [InlineData("http://api.example.com", "evt_1", "olga://fallback")]
    [InlineData("https://api.example.com", "evt/1", "olga://fallback")]
    public void Check_in_QR_is_the_https_link_only_when_a_base_url_is_set(string baseUrl, string eventId, string expected)
    {
        Assert.Equal(expected, Olga.Core.Api.InviteLinks.CheckInQrPayload(new() { BaseUrl = baseUrl }, eventId, "TOKEN", "olga://fallback"));
    }

    private async Task<HttpResponseMessage> GetAsync(string path, Dictionary<string, string?> settings, string? forwardedProto = null)
    {
        var client = factory.WithWebHostBuilder(builder =>
        {
            // Non-Development, so appsettings.Development.json's dev apps don't leak into the "nothing configured" case.
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(settings));
        }).CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (forwardedProto is not null) request.Headers.Add("X-Forwarded-Proto", forwardedProto);
        return await client.SendAsync(request);
    }
}
