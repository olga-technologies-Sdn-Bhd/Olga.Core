using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using Olga.Core.Application;

namespace Olga.Core.Api;

// Verified HTTPS invite links: https://<link-host>/i#<token>. The token sits in the URL fragment,
// which browsers never send, so no route here ever sees, stores or logs it.
public sealed class InviteLinkOptions
{
    public const string SectionName = "InviteLinks";
    // Custom URL scheme the app registers (olgaapp-dev / olgaapp).
    public string Scheme { get; set; } = "";
    // Android package the fallback page's intent:// link targets.
    public string AndroidPackage { get; set; } = "";
    public List<AndroidAppLink> Android { get; set; } = [];
    // TeamID.BundleID values for apple-app-site-association.
    public List<string> AppleAppIds { get; set; } = [];
    public string PlayStoreUrl { get; set; } = "";
    public string AppStoreUrl { get; set; } = "";
    // This API's public https address (no trailing slash). Set: venue check-in QR codes are
    // https://<BaseUrl>/c/<eventId>#<token>, which a phone camera opens in the app, or in the
    // check-in page when Ol-ga isn't installed. Not set: the older olga://check-in code.
    public string BaseUrl { get; set; } = "";
}

public sealed record DeferredCheckInRequest(string? EventId, string? Token);
public sealed record DeferredCheckInTicketRequest(string? Ticket);

public sealed class AndroidAppLink
{
    public string PackageName { get; set; } = "";
    public List<string> Sha256Fingerprints { get; set; } = [];
}

public static partial class InviteLinks
{
    public const string PagePath = "/i";
    public const string CheckInPath = "/c";
    private const string JsonContentType = "application/json";

    // Static script: reads the token from the fragment and builds the app link from the body's data attributes.
    // Hashed for the page's Content-Security-Policy, so no other script can run.
    private const string Script = """
        (function () {
          var d = document.body.dataset, t = location.hash.slice(1), open = document.getElementById("open");
          if (!/^[0-9a-fA-F]{64}$/.test(t) || !d.scheme) {
            document.getElementById("invalid").hidden = false; open.hidden = true; return;
          }
          t = t.toLowerCase();
          open.href = /Android/i.test(navigator.userAgent) && d.package
            ? "intent://invitations/" + t + "#Intent;scheme=" + d.scheme + ";package=" + d.package + ";end"
            : d.scheme + "://invitations/" + t;
        })();
        """;

    // Check-in page: /c/<eventId>#<token>. Builds the app's check-in link from the path and fragment;
    // on Android a missing app falls back to the Play Store link.
    private const string CheckInScript = """
        (function () {
          var d = document.body.dataset, open = document.getElementById("open");
          var e = (location.pathname.split("/")[2] || ""), t = location.hash.slice(1);
          if (!/^[A-Za-z0-9_-]{1,64}$/.test(e) || !/^[A-Za-z0-9_-]{16,64}$/.test(t) || !d.scheme) {
            document.getElementById("invalid").hidden = false; open.hidden = true; return;
          }
          var q = "check-in?event_id=" + e + "&token=" + t;
          var android = /Android/i.test(navigator.userAgent), play = document.getElementById("play"), apple = document.getElementById("apple");
          function setOpen(store) {
            open.href = android && d.package
              ? "intent://" + q + "#Intent;scheme=" + d.scheme + ";package=" + d.package + (store ? ";S.browser_fallback_url=" + encodeURIComponent(store) : "") + ";end"
              : d.scheme + "://" + q;
          }
          setOpen(d.play);
          if (!play && !apple) return;
          var ready = false;
          if (android && play) {
            open.setAttribute("aria-disabled", "true");
            open.textContent = "Preparing check-in…";
          }
          var handoff = fetch("/v1/event-check-in-handoffs", {
            method: "POST", credentials: "same-origin", headers: {
              "Content-Type": "application/json", "Idempotency-Key": Array.from(crypto.getRandomValues(new Uint8Array(16)), function (n) { return n.toString(16).padStart(2, "0"); }).join("")
            }, body: JSON.stringify({event_id: e, token: t})
          }).then(function (r) { if (!r.ok) throw Error(); return r.json(); })
            .then(function (r) {
              if (!/^[A-Za-z0-9_-]{40,256}$/.test(r.ticket)) throw Error();
              if (play) {
                var store = new URL(d.play);
                store.searchParams.set("referrer", "olga_check_in=" + r.ticket);
                play.href = store.href; setOpen(store.href);
              }
              ready = true;
              open.removeAttribute("aria-disabled"); open.textContent = "Open Ol-ga to check in";
              return true;
            }).catch(function () {
              setOpen("");
              open.removeAttribute("aria-disabled"); open.textContent = "Open Ol-ga to check in";
              document.getElementById("handoff-error").hidden = false;
              return false;
            });
          if (android && play) open.addEventListener("click", function (event) {
            if (open.hasAttribute("aria-disabled")) event.preventDefault();
          });
          [play, apple].filter(Boolean).forEach(function (link) {
            link.addEventListener("click", function (event) {
              if (ready) return;
              event.preventDefault();
              handoff.then(function (ok) {
                if (ok) location.href = link.href;
                else document.getElementById("handoff-error").hidden = false;
              });
            });
          });
        })();
        """;

    private const string Style = """
        body{margin:0;font-family:system-ui,-apple-system,sans-serif;background:#fff;color:#111;display:flex;min-height:100vh;align-items:center;justify-content:center}
        main{max-width:420px;padding:24px 16px;text-align:center}
        h1{font-size:22px;margin:0 0 8px}p{color:#555;line-height:1.5}
        a.btn{display:block;margin:12px 0;padding:14px;border-radius:10px;background:#111;color:#fff;text-decoration:none;font-weight:600}
        a.alt{background:#f1f1f1;color:#111}
        @media (prefers-color-scheme:dark){body{background:#111;color:#eee}p{color:#aaa}a.btn{background:#eee;color:#111}a.alt{background:#2a2a2a;color:#eee}}
        """;

    private static readonly string ContentSecurityPolicy = Csp(Script);
    private static readonly string CheckInContentSecurityPolicy = Csp(CheckInScript) + "; connect-src 'self'";
    private const string HandoffCookie = "__Secure-olga-event-handoff";

    private static string Csp(string script) =>
        $"default-src 'none'; script-src '{Sha256(script)}'; style-src '{Sha256(Style)}'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

    public static void MapInviteLinks(this WebApplication app)
    {
        app.MapGet("/.well-known/assetlinks.json", (IOptions<InviteLinkOptions> options) =>
            AssetLinksJson(options.Value) is { } json ? Results.Text(json, JsonContentType) : Results.NotFound())
            .ExcludeFromDescription();
        app.MapGet("/.well-known/apple-app-site-association", (IOptions<InviteLinkOptions> options) =>
            AppleAppSiteAssociationJson(options.Value) is { } json ? Results.Text(json, JsonContentType) : Results.NotFound())
            .ExcludeFromDescription();
        app.MapGet(PagePath, (HttpContext context, IOptions<InviteLinkOptions> options) =>
        {
            PageHeaders(context, ContentSecurityPolicy);
            return Results.Text(Page(options.Value), "text/html", Encoding.UTF8);
        }).ExcludeFromDescription();
        // A first-party browser session retains the encrypted ticket for iOS.
        app.MapPost("/v1/event-check-in-handoffs", (HttpContext context, DeferredCheckInRequest request, IIdentityProtector identity) =>
        {
            PageHeaders(context, CheckInContentSecurityPolicy);
            var ticket = identity.CreateDeferredCheckInTicket(request.EventId ?? "", request.Token ?? "");
            if (ticket is null) return Results.BadRequest();
            context.Response.Cookies.Append(HandoffCookie, ticket, new CookieOptions
            {
                HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax,
                Path = "/check-in-resume", MaxAge = EventCheckIn.DeferredTicketLifetime
            });
            return Results.Ok(new { ticket });
        }).AllowAnonymous().ExcludeFromDescription();
        app.MapPost("/v1/event-check-in-handoffs/resolve", (HttpContext context, DeferredCheckInTicketRequest request, IIdentityProtector identity) =>
        {
            PageHeaders(context, CheckInContentSecurityPolicy);
            return identity.ResolveDeferredCheckInEventId(request.Ticket) is { } eventId ? Results.Ok(new { event_id = eventId }) : Results.NotFound();
        }).AllowAnonymous().ExcludeFromDescription();
        app.MapGet("/check-in-resume", (HttpContext context, IOptions<InviteLinkOptions> options, IIdentityProtector identity) =>
        {
            PageHeaders(context, CheckInContentSecurityPolicy);
            var scheme = options.Value.Scheme;
            if (!SchemePattern().IsMatch(scheme)) return Results.NotFound();
            var ticket = context.Request.Cookies[HandoffCookie];
            var valid = identity.ResolveDeferredCheckInEventId(ticket) is not null;
            return Results.Redirect($"{scheme}://deferred-check-in#{(valid ? ticket : "")}");
        }).AllowAnonymous().ExcludeFromDescription();

        // The event id is read by the page's script; the response never depends on it.
        app.MapGet($"{CheckInPath}/{{eventId}}", (HttpContext context, IOptions<InviteLinkOptions> options) =>
        {
            PageHeaders(context, CheckInContentSecurityPolicy);
            return Results.Text(CheckInPage(options.Value), "text/html", Encoding.UTF8);
        }).ExcludeFromDescription();
    }

    private static void PageHeaders(HttpContext context, string csp)
    {
        var headers = context.Response.Headers;
        headers.ContentSecurityPolicy = csp;
        headers["Referrer-Policy"] = "no-referrer";
        headers.CacheControl = "no-store";
        headers.XContentTypeOptions = "nosniff";
    }

    // What a venue's check-in QR holds: the https check-in link when BaseUrl is set, else the older app-only code.
    public static string CheckInQrPayload(InviteLinkOptions options, string eventId, string token, string fallback) =>
        IsHttps(options.BaseUrl) && EventIdPattern().IsMatch(eventId)
            ? $"{options.BaseUrl.TrimEnd('/')}{CheckInPath}/{eventId}#{token}"
            : fallback;

    public static string? AssetLinksJson(InviteLinkOptions options)
    {
        var apps = options.Android.Where(x => !string.IsNullOrWhiteSpace(x.PackageName) && x.Sha256Fingerprints.Count > 0).ToArray();
        if (apps.Length == 0) return null;
        var statements = new JsonArray();
        foreach (var item in apps)
            statements.Add(new JsonObject
            {
                ["relation"] = new JsonArray("delegate_permission/common.handle_all_urls"),
                ["target"] = new JsonObject
                {
                    ["namespace"] = "android_app",
                    ["package_name"] = item.PackageName,
                    ["sha256_cert_fingerprints"] = new JsonArray(item.Sha256Fingerprints.Select(x => (JsonNode)x.ToUpperInvariant()).ToArray()),
                },
            });
        return statements.ToJsonString();
    }

    public static string? AppleAppSiteAssociationJson(InviteLinkOptions options)
    {
        var appIds = options.AppleAppIds.Where(x => !string.IsNullOrWhiteSpace(x)).ToArray();
        if (appIds.Length == 0) return null;
        return new JsonObject
        {
            ["applinks"] = new JsonObject
            {
                ["details"] = new JsonArray(new JsonObject
                {
                    ["appIDs"] = new JsonArray(appIds.Select(x => (JsonNode)x).ToArray()),
                    ["components"] = new JsonArray(
                        new JsonObject { ["/"] = PagePath, ["#"] = "*" },
                        new JsonObject { ["/"] = $"{PagePath}/*" },
                        new JsonObject { ["/"] = $"{CheckInPath}/*" }),
                }),
            },
        }.ToJsonString();
    }

    // The page depends only on configuration, never on the request.
    public static string Page(InviteLinkOptions options)
    {
        var scheme = SchemePattern().IsMatch(options.Scheme) ? options.Scheme : "";
        var package = PackagePattern().IsMatch(options.AndroidPackage) ? options.AndroidPackage : "";
        var stores = new StringBuilder();
        if (IsHttps(options.PlayStoreUrl)) stores.Append($"""<a class="btn alt" href="{Html(options.PlayStoreUrl)}">Get Ol-ga on Google Play</a>""");
        if (IsHttps(options.AppStoreUrl)) stores.Append($"""<a class="btn alt" href="{Html(options.AppStoreUrl)}">Get Ol-ga on the App Store</a>""");
        return $"""
            <!doctype html>
            <html lang="en">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <meta name="robots" content="noindex">
            <title>Ol-ga invitation</title>
            <style>{Style}</style>
            </head>
            <body data-scheme="{Html(scheme)}" data-package="{Html(package)}">
            <main>
            <h1>You've been invited to Ol-ga</h1>
            <p id="invalid" hidden>This invitation link isn't valid.</p>
            <a id="open" class="btn" href="#">Open in Ol-ga</a>
            {stores}
            <p>Already invited? Sign in with the email or phone the invite was sent to, and you'll find it in the app.</p>
            </main>
            <script>{Script}</script>
            </body>
            </html>
            """;
    }

    public static string CheckInPage(InviteLinkOptions options)
    {
        var scheme = SchemePattern().IsMatch(options.Scheme) ? options.Scheme : "";
        var package = PackagePattern().IsMatch(options.AndroidPackage) ? options.AndroidPackage : "";
        var play = IsHttps(options.PlayStoreUrl) ? options.PlayStoreUrl : "";
        var stores = new StringBuilder();
        if (play.Length > 0) stores.Append($"""<a id="play" class="btn alt" href="{Html(play)}">Get Ol-ga on Google Play</a>""");
        if (IsHttps(options.AppStoreUrl)) stores.Append($"""<a id="apple" class="btn alt" href="{Html(options.AppStoreUrl)}">Get Ol-ga on the App Store</a>""");
        return $"""
            <!doctype html>
            <html lang="en">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <meta name="robots" content="noindex">
            <title>Check in with Ol-ga</title>
            <style>{Style}</style>
            </head>
            <body data-scheme="{Html(scheme)}" data-package="{Html(package)}" data-play="{Html(play)}">
            <main>
            <h1>Check in with Ol-ga</h1>
            <p>Open Ol-ga to check in, then Go Live to meet the right people here.</p>
            <p id="invalid" hidden>This check-in code isn't complete. Scan the code at the venue again.</p>
            <a id="open" class="btn" href="#">Open Ol-ga to check in</a>
            {stores}
            <p id="handoff-error" hidden>Could not save your check-in. Reload this page and try again.</p>
            <p>New to Ol-ga? Install the app and sign up. Your check-in will resume after sign-in. On iPhone, allow Ol-ga to recover your check-in when prompted. If you decline, return to this page and tap Open Ol-ga.</p>
            </main>
            <script>{CheckInScript}</script>
            </body>
            </html>
            """;
    }

    private static bool IsHttps(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;
    private static string Html(string value) => WebUtility.HtmlEncode(value);
    private static string Sha256(string value) => $"sha256-{Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(value)))}";

    [GeneratedRegex("^[a-z][a-z0-9+.-]{0,31}$")]
    private static partial Regex SchemePattern();
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]*(\\.[A-Za-z][A-Za-z0-9_]*)+$")]
    private static partial Regex PackagePattern();
    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex EventIdPattern();
}
