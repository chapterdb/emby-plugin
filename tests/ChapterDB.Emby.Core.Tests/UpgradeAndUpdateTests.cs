using System.Net;
using ChapterDB.Emby.Core.Api;
using ChapterDB.Emby.Core.Sync;
using Xunit;

namespace ChapterDB.Emby.Core.Tests;

/// <summary>The upgrade offer in 429 bodies, the plans line, and the update check against a synthetic release index.</summary>
public sealed class UpgradeAndUpdateTests : IDisposable
{
    private const string Checkout = "https://chapterdb.net/account/membership?choose=supporter#checkout";
    private const string Expected = "ChapterDB monthly allowance used (500/500). Supporter gives 25,000/month for $4.99/month: " + Checkout;
    private static readonly Uri Server = new("http://192.168.1.5:8000/");
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cdb-emby-update-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    private static string Body(string? message = "default", string next = "default", string url = Checkout)
    {
        string nextJson = next == "default"
            ? "{\"tier\": \"supporter\", \"name\": \"Supporter\", \"monthly\": 25000, \"price\": \"$4.99/month\", \"url\": \"" + url + "\"}"
            : next;
        string messageJson = message == "default" ? "\"" + Expected + "\"" : message is null ? "null" : System.Text.Json.JsonSerializer.Serialize(message);
        return "{\"detail\": \"Monthly API allowance used up\", \"upgrade\": {\"scope\": \"month\", \"tier\": \"member\", \"used\": 500, \"allowance\": 500, \"next\": "
            + nextJson + ", \"url\": \"" + url + "\", \"plans_url\": \"https://chapterdb.net/account/membership\", \"message\": " + messageJson + "}}";
    }

    [Fact]
    public void UsesTheServerMessageAndLink() => Assert.Equal(new UpgradeOffer(Expected, Checkout), UpgradeOffers.Parse(Body(), Server));

    [Fact]
    public void BuildsTheMessageFromTheFieldsWithoutOne()
    {
        Assert.Equal(new UpgradeOffer(Expected, Checkout), UpgradeOffers.Parse(Body(message: ""), Server));
        Assert.Equal(new UpgradeOffer(Expected, Checkout), UpgradeOffers.Parse(Body(message: null), Server));
        const string plans = "https://chapterdb.net/account/membership";
        Assert.Equal(new UpgradeOffer("ChapterDB monthly allowance used (500/500). Compare plans: " + plans, plans),
            UpgradeOffers.Parse(Body(message: null, next: "null", url: plans), Server));
    }

    [Fact]
    public void AnUntrustedNextLinkGivesWayToATrustedOneAndIsNeverWritten()
    {
        string body = Body(message: null, next: "{\"name\": \"Supporter\", \"monthly\": 25000, \"url\": \"https://evil.example/buy\"}", url: Checkout);
        var offer = UpgradeOffers.Parse(body, Server);
        Assert.Equal(Checkout, offer!.Url);
        Assert.DoesNotContain("evil.example", offer.Message);
        var none = UpgradeOffers.Parse(Body(message: null, next: "null", url: "https://evil.example/x").Replace("https://chapterdb.net/account/membership", "https://evil.example/y"), Server);
        Assert.Null(none); // no plan name and no trusted link: nothing to offer
    }

    [Fact]
    public async Task AFetchThatThrowsIsSilentAndCountsAsTheAttempt()
    {
        var now = new DateTimeOffset(2027, 1, 10, 3, 0, 0, TimeSpan.Zero);
        int fetches = 0;
        var checker = new UpdateChecker(_ => { fetches++; throw new FormatException("synthetic"); }, Path.Combine(_dir, "update.json"), Current, null, () => now);
        Assert.Null(await checker.GetAsync(TimeSpan.FromHours(1), default));
        Assert.Null(await checker.GetAsync(TimeSpan.FromHours(1), default));
        Assert.Equal(1, fetches);
    }

    [Fact]
    public void ServerMessageIsTextAndCapped()
    {
        var offer = UpgradeOffers.Parse(Body(message: "line\r\n\u001b[31m<b>red</b> " + new string('x', 500)), Server);
        Assert.NotNull(offer);
        Assert.StartsWith("line [31m<b>red</b> x", offer!.Message);
        Assert.Equal(UpgradeOffers.MaxLength, offer.Message.Length);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("<html>Too many requests</html>")]
    [InlineData("""{"detail": "Monthly API allowance used up"}""")]
    [InlineData("""{"detail": "x", "upgrade": null}""")]
    [InlineData("""{"detail": "x", "upgrade": "buy now"}""")]
    [InlineData("""{"detail": "x", "upgrade": {"message": 42, "next": "nope", "used": "lots"}}""")]
    [InlineData("""["not", "an", "object"]""")]
    [InlineData("""{"upgrade": {"message": "trunc""")]
    public void AbsentOrMalformedOfferIsNone(string? body) => Assert.Null(UpgradeOffers.Parse(body!, Server));

    [Theory]
    [InlineData("https://chapterdb.net/account/membership", true)]
    [InlineData("http://192.168.1.5:8000/account/membership", true)]
    [InlineData("http://chapterdb.net/account/membership", false)]
    [InlineData("https://chapterdb.net.evil.example/x", false)]
    [InlineData("https://user@chapterdb.net/x", false)]
    [InlineData("https://chapterdb.net:8443/x", false)]
    [InlineData("http://192.168.1.5:9000/x", false)]
    [InlineData("javascript:alert(1)", false)]
    public void OnlyTrustedLinksAreKept(string url, bool trusted)
    {
        Assert.Equal(trusted, UpgradeOffers.IsTrusted(url, Server));
        if (url.StartsWith("http", StringComparison.Ordinal))
        {
            // An untrusted link gives way to the next trusted one (here plans_url).
            Assert.Equal(trusted ? url : "https://chapterdb.net/account/membership", UpgradeOffers.Parse(Body(url: url), Server)?.Url);
        }
    }

    [Fact]
    public async Task TheLimitCarriesTheOfferWithoutFurtherRequests()
    {
        var h = new ScriptedHandler().Then(HttpStatusCode.TooManyRequests, Body(), ("Retry-After", "3600"), ("X-RateLimit-Scope", "month"));
        var client = new ChapterDbClient(new HttpClient(h), "http://192.168.1.5:8000", "cdb_test_key", "0.2.1", TimeSpan.Zero, (_, _) => Task.CompletedTask);
        var ex = await Assert.ThrowsAsync<ChapterDbAllowanceException>(() => client.MatchAsync(new MatchRequest { FileHash = "0123456789abcdef", FileSize = 1, DurationMs = 1 }, default));
        Assert.Equal(new UpgradeOffer(Expected, Checkout), ex.Upgrade);
        Assert.Single(h.Seen);
    }

    [Fact]
    public void TheOfferSurvivesTheSavedRunSummary()
    {
        var run = new RunSummary { StoppedReason = "used up", Upgrade = new UpgradeOffer(Expected, Checkout) };
        var back = RunSummary.FromJson(ChapterDB.Emby.Core.Json.JsonText.Parse(ChapterDB.Emby.Core.Json.JsonText.Write(run.ToJson())));
        Assert.Equal(run.Upgrade, back!.Upgrade);
        var own = new RunSummary { Upgrade = new UpgradeOffer("m", "http://192.168.1.5:8000/account/membership") }; // the configured server's link
        Assert.Equal(own.Upgrade, RunSummary.FromJson(ChapterDB.Emby.Core.Json.JsonText.Parse(ChapterDB.Emby.Core.Json.JsonText.Write(own.ToJson())))!.Upgrade);
        var odd = RunSummary.FromJson(ChapterDB.Emby.Core.Json.JsonText.Parse("""{"upgrade": {"message": "m", "url": "javascript:alert(1)"}}"""));
        Assert.Equal(new UpgradeOffer("m", null), odd!.Upgrade);
        Assert.Null(RunSummary.FromJson(ChapterDB.Emby.Core.Json.JsonText.Parse("""{"stopped": "x"}"""))!.Upgrade);
    }

    [Fact]
    public void PlansComeFromTheServerCheapestFirst()
    {
        var plans = MembershipPlans.Parse("""
            {"enabled": true, "prices": {"supporter": 499, "patron": 1999},
             "tiers": {"patron": {"monthly": 250000}, "member": {"monthly": 500}, "supporter": {"monthly": 25000}, "broken": {"monthly": "lots"}}}
            """);
        Assert.Equal(new[] { "member", "supporter", "patron" }, plans!.Select(p => p.Tier));
        Assert.Equal(new long?[] { null, 499, 1999 }, plans.Select(p => p.PriceCents));
        Assert.Equal("Free: 500 API units/month · Supporter 25,000 · Patron 250,000", MembershipPlans.Describe(plans));
        Assert.Null(MembershipPlans.Parse("<html></html>"));
        Assert.Null(MembershipPlans.Parse("""{"tiers": {}}"""));
    }

    // ---- update check

    private static readonly Version Current = new(0, 2, 1, 0);

    private static string Index(params string[] releases) => """
        {"schema": 1, "plugins": {
          "jellyfin": {"releases": [{"version": "9.0.0", "builds": [{"line": "10.10", "version": "9.0.0.10"}]}]},
          "emby": {"name": "ChapterDB for Emby", "releases": [
        """ + string.Join(",", releases) + "]}}}";

    private static string Release(string version, bool prerelease = true, string line = "4.8", string notes = """["Update notice", "A fix"]""",
        string url = "https://github.com/chapterdb/emby-plugin/releases/tag/v")
        => "{\"version\": \"" + version + "\", \"date\": \"2027-02-01\", \"prerelease\": " + (prerelease ? "true" : "false") + ", \"notes\": " + notes
            + ", \"url\": \"" + url + version + "\", \"builds\": [{\"line\": \"" + line + "\", \"version\": \"" + version + "\"}]}";

    /// <summary>The exact output of chapterdb.net's /downloads/plugins.json route (synthetic files).</summary>
    [Fact]
    public void ReadsTheSiteIndex()
    {
        string body = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "site-plugins.json"));
        var u = UpdateIndex.Parse(body, new Version(0, 2, 0, 0));
        Assert.Equal("0.2.1", u!.Version);
        Assert.True(u.Prerelease);
        Assert.Equal("https://github.com/chapterdb/emby-plugin/releases/tag/v0.2.1", u.ReleaseUrl);
        Assert.NotEmpty(u.Notes);
        Assert.Null(UpdateIndex.Parse(body, Current));
    }

    [Fact]
    public void FindsTheNewestReleaseForEmbyIncludingBetas()
    {
        var u = UpdateIndex.Parse(Index(Release("0.2.0"), Release("0.3.0"), Release("0.2.2", prerelease: false)), Current);
        Assert.Equal("0.3.0", u!.Version);
        Assert.True(u.Prerelease);
        Assert.Equal("2027-02-01", u.Date);
        Assert.Equal(new[] { "Update notice", "A fix" }, u.Notes);
        Assert.Equal("https://github.com/chapterdb/emby-plugin/releases/tag/v0.3.0", u.ReleaseUrl);
    }

    [Fact]
    public void NothingNewerOrNoEmbyBuildIsNoUpdate()
    {
        Assert.Null(UpdateIndex.Parse(Index(Release("0.2.0"), Release("0.2.1")), Current));
        Assert.Null(UpdateIndex.Parse(Index(Release("0.3.0", line: "5.0")), Current));
        Assert.False(UpdateIndex.IsNewer(new UpdateInfo { Version = "0.2.1" }, Current));
        Assert.True(UpdateIndex.IsNewer(new UpdateInfo { Version = "0.2.2" }, Current));
    }

    [Fact]
    public void NotesAreTextAndCappedAndUntrustedLinksDropped()
    {
        string notes = "[\"<b>x</b>\", 42, \"\", " + string.Join(",", Enumerable.Range(0, 20).Select(i => $"\"n{i}\"")) + "]";
        var u = UpdateIndex.Parse(Index(Release("0.3.0", notes: notes, url: "https://evil.example/")), Current);
        Assert.Equal("<b>x</b>", u!.Notes[0]);
        Assert.Equal(UpdateIndex.MaxNotes, u.Notes.Count);
        Assert.Null(u.ReleaseUrl);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("<html>Bad gateway</html>")]
    [InlineData("[]")]
    [InlineData("""{"plugins": {"emby": {"releases": "soon"}}}""")]
    [InlineData("""{"plugins": {"emby": {"releases": [7, {"version": "x", "builds": []}, {"version": "0.3.0", "builds": [{"line": "4.8", "version": "nope"}]}]}}}""")]
    [InlineData("""{"plugins": {"emby": {"releases": [{"version": "0.3.0", "builds": [{"line": "4.8", "version": "0.3.0"}""")]
    public void AnUnreadableIndexIsNoUpdate(string? body) => Assert.Null(UpdateIndex.Parse(body!, Current));

    [Fact]
    public async Task OnceADayLoggedOnceAndSilentWhenOffline()
    {
        var now = new DateTimeOffset(2027, 1, 10, 3, 0, 0, TimeSpan.Zero);
        int fetches = 0;
        string? body = Index(Release("0.3.0"));
        var log = new List<string>();
        UpdateChecker Checker(Version v) => new(_ => { fetches++; return Task.FromResult(body); }, Path.Combine(_dir, "update.json"), v, log.Add, () => now);

        Assert.Equal("0.3.0", (await Checker(Current).GetAsync(TimeSpan.FromHours(24), default))!.Version);
        Assert.Equal(1, fetches);
        Assert.Single(log);
        Assert.Contains("update available: 0.3.0 (beta)", log[0]);
        Assert.Contains(UpdateIndex.DownloadPage, log[0]);

        now = now.AddHours(23);
        Assert.Equal("0.3.0", (await Checker(Current).GetAsync(TimeSpan.FromHours(24), default))!.Version);
        Assert.Equal(1, fetches); // saved in update.json

        now = now.AddHours(2);
        body = null; // offline
        Assert.Equal("0.3.0", (await Checker(Current).GetAsync(TimeSpan.FromHours(24), default))!.Version);
        Assert.Equal(2, fetches);
        Assert.Single(log); // the same version isn't logged again, and failures aren't logged

        Assert.Null(await Checker(new Version(0, 3, 0, 0)).GetAsync(TimeSpan.FromHours(24), default)); // after updating
    }

    [Fact]
    public async Task HttpFetchIsAPlainGetAndFailsSilently()
    {
        var h = new ScriptedHandler().Then(HttpStatusCode.OK, "{}").Then(HttpStatusCode.BadGateway, "bad");
        var fetch = UpdateChecker.HttpFetch(new HttpClient(h));
        Assert.Equal("{}", await fetch(default));
        Assert.Null(await fetch(default));
        var (req, _) = h.Seen.First();
        Assert.Equal(HttpMethod.Get, req.Method);
        Assert.Equal(UpdateIndex.IndexUrl, req.RequestUri!.ToString());
        Assert.Empty(req.Headers);
        Assert.Null(await UpdateChecker.HttpFetch(new HttpClient(new ThrowingHandler()))(default));
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new HttpRequestException("synthetic: no network");
    }
}
