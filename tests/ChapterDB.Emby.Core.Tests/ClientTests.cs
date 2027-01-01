using System.Net;
using ChapterDB.Emby.Core.Api;
using ChapterDB.Emby.Core.Hashing;
using ChapterDB.Emby.Core.Json;
using Xunit;

namespace ChapterDB.Emby.Core.Tests;

public class ClientTests
{
    private readonly List<TimeSpan> _waits = new();

    private ChapterDbClient Client(ScriptedHandler h, string key = "cdb_test_key", int minMs = 0)
        => new(new HttpClient(h), "https://chapterdb.test", key, "0.2.0", TimeSpan.FromMilliseconds(minMs),
            (d, _) => { _waits.Add(d); return Task.CompletedTask; }, () => new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero));

    private static MatchRequest Req() => new()
    {
        FileHash = "0123456789abcdef", FileSize = 123, DurationMs = 5000,
        Title = new TitleIdentity { MediaType = "movie", TmdbId = 603 }, IncludePending = true, AllowApproximate = true,
    };

    private const string Found = """
        {"match":"exact","confidence":"exact","content":"descriptive","scale":1.0,"source_revision":3,
         "chapter_set":{"id":42,"status":"verified"},
         "chapters":[{"start_ms":0,"name":"A","kind":"chapter","end_ms":null},{"start_ms":1000,"name":"B","kind":"chapter"},
                     {"start_ms":200,"end_ms":900,"name":"Intro","kind":"intro"}]}
        """;

    [Fact]
    public async Task SendsTheDocumentedRequestAndHeaders()
    {
        var h = new ScriptedHandler().Then(HttpStatusCode.OK, Found, ("X-RateLimit-Limit", "1000"), ("X-RateLimit-Remaining", "998"), ("X-RateLimit-Reset", "1801526400"), ("X-RateLimit-Window", "month"));
        var c = Client(h);
        var outcome = await c.MatchAsync(Req(), default);

        var (req, body) = h.Seen.Single();
        Assert.Equal("https://chapterdb.test/v1/match", req.RequestUri!.ToString());
        Assert.Equal("cdb_test_key", req.Headers.GetValues("X-API-Key").Single());
        Assert.StartsWith("chapterdb-emby/0.2.0", req.Headers.UserAgent.ToString());
        Assert.Contains("match-confidence", req.Headers.GetValues("X-ChapterDB-Capabilities").Single());
        var parsed = (IDictionary<string, object>)JsonText.Parse(body!);
        Assert.Equal(new[] { "hash_algo", "file_hash", "duration_ms", "include_pending", "allow_approximate", "file_size", "title" }.OrderBy(x => x), parsed.Keys.OrderBy(x => x));
        Assert.Equal(new[] { "media_type", "tmdb_id" }, ((IDictionary<string, object>)parsed["title"]).Keys);

        Assert.Equal(MatchOutcomeKind.Found, outcome.Kind);
        Assert.Equal(42, outcome.Result!.ChapterSetId);
        Assert.Equal(3, outcome.Result.SourceRevision);
        Assert.Equal(3, outcome.Result.Chapters.Count);
        Assert.Equal(900, outcome.Result.Chapters[2].EndMs);
        Assert.True(outcome.Result.IsExactOrConfirmed);
        Assert.Equal(998, c.LastUsage!.Remaining);
        Assert.Equal("month", c.LastUsage.Window);
    }

    [Fact]
    public async Task UsageProbeReadsTheRateHeadersOfTheFreeKeyCheck()
    {
        var h = new ScriptedHandler().Then(HttpStatusCode.OK, """{"username":"u","key_name":"k","scopes":["read"]}""",
            ("X-RateLimit-Limit", "500"), ("X-RateLimit-Remaining", "321"), ("X-RateLimit-Reset", "1801526400"), ("X-RateLimit-Window", "month"));
        var u = await Client(h).RefreshUsageAsync(default);

        var (req, body) = h.Seen.Single();
        Assert.Equal(HttpMethod.Get, req.Method);
        Assert.Equal("https://chapterdb.test/v1/keys/current", req.RequestUri!.ToString());
        Assert.Null(body);
        Assert.Equal(321, u!.Remaining);
        Assert.Equal(500, u.Limit);
        Assert.Equal("month", u.Window);
    }

    [Fact]
    public async Task OversizedResponseIsRefused()
    {
        var h = new ScriptedHandler().Then(HttpStatusCode.OK, "{\"x\":\"" + new string('a', ChapterDbClient.MaxResponseBytes) + "\"}");
        var ex = await Assert.ThrowsAsync<ChapterDbException>(() => Client(h).MatchAsync(Req(), default));
        Assert.Contains("unexpectedly large", ex.Message);
    }

    [Fact]
    public async Task NoChaptersIsAMissWithTheServerHint()
    {
        var h = new ScriptedHandler().Then(HttpStatusCode.NotFound, """{"detail":"No chapters for this file"}""", ("X-ChapterDB-Next-Check", "604800"));
        var o = await Client(h).MatchAsync(Req(), default);
        Assert.Equal(MatchOutcomeKind.NoMatch, o.Kind);
        Assert.Equal(604800, o.NextCheckSeconds);
    }

    [Fact]
    public async Task OtherNotFoundMeansTheWrongAddress()
    {
        var h = new ScriptedHandler().Then(HttpStatusCode.NotFound, "<html>nope</html>");
        var ex = await Assert.ThrowsAsync<ChapterDbException>(() => Client(h).MatchAsync(Req(), default));
        Assert.Contains("Check the ChapterDB address", ex.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task RejectedKeyIsReportedWithoutRetry(HttpStatusCode code)
    {
        var h = new ScriptedHandler().Then(code, """{"detail":"Invalid API key"}""");
        var ex = await Assert.ThrowsAsync<ChapterDbAuthException>(() => Client(h).MatchAsync(Req(), default));
        Assert.Contains("Invalid API key", ex.Message);
        Assert.Single(h.Seen);
    }

    [Fact]
    public async Task MissingKeySendsNothing()
    {
        var h = new ScriptedHandler();
        await Assert.ThrowsAsync<ChapterDbAuthException>(() => Client(h, key: " ").MatchAsync(Req(), default));
        Assert.Empty(h.Seen);
    }

    [Theory]
    [InlineData("month")]
    [InlineData("day")]
    [InlineData("file-miss")]
    public async Task ExhaustedAllowanceStopsImmediately(string scope)
    {
        var h = new ScriptedHandler().Then(HttpStatusCode.TooManyRequests, """{"detail":"used up"}""", ("Retry-After", "3600"), ("X-RateLimit-Scope", scope), ("X-RateLimit-Reset", "1801526400"));
        var ex = await Assert.ThrowsAsync<ChapterDbAllowanceException>(() => Client(h).MatchAsync(Req(), default));
        Assert.Equal(scope, ex.Scope);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1801526400), ex.ResetsAt);
        Assert.Contains("chapterdb.net/account/usage", ex.Message);
        Assert.Single(h.Seen);
    }

    [Fact]
    public async Task ShortRateLimitIsWaitedOutAndRetried()
    {
        var h = new ScriptedHandler()
            .Then(HttpStatusCode.TooManyRequests, "{}", ("Retry-After", "2"), ("X-RateLimit-Scope", "minute"))
            .Then(HttpStatusCode.OK, Found);
        var o = await Client(h).MatchAsync(Req(), default);
        Assert.Equal(MatchOutcomeKind.Found, o.Kind);
        Assert.Contains(TimeSpan.FromSeconds(2), _waits);
    }

    [Fact]
    public async Task ServerErrorsBackOffExponentiallyThenGiveUp()
    {
        var h = new ScriptedHandler();
        for (int i = 0; i < 4; i++)
        {
            h.Then(HttpStatusCode.BadGateway);
        }

        await Assert.ThrowsAsync<ChapterDbUnavailableException>(() => Client(h).MatchAsync(Req(), default));
        Assert.Equal(4, h.Seen.Count);
        Assert.Equal(3, _waits.Count);
        Assert.True(_waits[0] >= TimeSpan.FromSeconds(2) && _waits[0] < TimeSpan.FromSeconds(2.5));
        Assert.True(_waits[1] >= TimeSpan.FromSeconds(4) && _waits[1] < TimeSpan.FromSeconds(5));
        Assert.True(_waits[2] >= TimeSpan.FromSeconds(8) && _waits[2] < TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task NetworkFailureRecovers()
    {
        var h = new ScriptedHandler().Then(_ => throw new HttpRequestException("connection refused")).Then(HttpStatusCode.OK, Found);
        var o = await Client(h).MatchAsync(Req(), default);
        Assert.Equal(MatchOutcomeKind.Found, o.Kind);
    }

    [Fact]
    public async Task RedirectIsNotFollowed()
    {
        var h = new ScriptedHandler().Then(_ =>
        {
            var r = new HttpResponseMessage(HttpStatusCode.MovedPermanently);
            r.Headers.Location = new Uri("https://elsewhere.test/v1/match");
            return r;
        });
        var ex = await Assert.ThrowsAsync<ChapterDbException>(() => Client(h).MatchAsync(Req(), default));
        Assert.Contains("redirects", ex.Message);
        Assert.Single(h.Seen);
    }

    [Fact]
    public async Task RequestsAreSpacedByTheMinimumInterval()
    {
        var h = new ScriptedHandler().Then(HttpStatusCode.OK, Found).Then(HttpStatusCode.OK, Found);
        var c = Client(h, minMs: 250);
        await c.MatchAsync(Req(), default);
        await c.MatchAsync(Req(), default);
        Assert.Contains(TimeSpan.FromMilliseconds(250), _waits); // the fixed clock makes the full interval due
    }

    [Fact]
    public async Task KeyCheckReturnsAccountAndScopes()
    {
        var h = new ScriptedHandler().Then(HttpStatusCode.OK, """{"username":"tester","key_name":"Emby","scopes":["read"]}""");
        var info = await Client(h).CheckKeyAsync(default);
        Assert.Equal("tester", info.Username);
        Assert.Equal(new[] { "read" }, info.Scopes);
        Assert.Equal(HttpMethod.Get, h.Seen[0].Request.Method);
        Assert.EndsWith("/v1/keys/current", h.Seen[0].Request.RequestUri!.AbsolutePath);
    }

    [Theory]
    [InlineData("chapterdb.net", "https://chapterdb.net/")]
    [InlineData("http://localhost:8000/", "http://localhost:8000/")]
    [InlineData(" https://chapterdb.net/api ", "https://chapterdb.net/api/")]
    [InlineData("http://mock:8000", "http://mock:8000/")]
    [InlineData("http://192.168.1.20:8000", "http://192.168.1.20:8000/")]
    [InlineData("http://nas.local", "http://nas.local/")]
    public void NormalizesAddresses(string input, string expected)
        => Assert.Equal(expected, ChapterDbClient.NormalizeBaseUrl(input).ToString());

    [Theory]
    [InlineData("ftp://x")]
    [InlineData("http://chapterdb.net")]
    [InlineData("http://8.8.8.8")]
    [InlineData("http://172.32.0.1")]
    [InlineData("https://user:pw@chapterdb.net")]
    [InlineData("")]
    public void RejectsUnsafeAddresses(string input)
        => Assert.Throws<ChapterDbException>(() => ChapterDbClient.NormalizeBaseUrl(input));

    [Fact]
    public void EpisodeIdentityIncludesNumbersAndDropsBadImdb()
    {
        var t = new TitleIdentity { MediaType = "episode", TvdbId = 81189, Season = 0, Episode = 3, ImdbId = "nm123", EpisodeImdbId = "tt0959621" };
        var json = new MatchRequest { FileHash = "0123456789abcdef", DurationMs = 1, Title = t }.ToJson();
        Assert.Contains("\"season\":0", json);
        Assert.Contains("\"episode\":3", json);
        Assert.Contains("\"episode_imdb_id\":\"tt0959621\"", json);
        Assert.DoesNotContain("nm123", json);
    }

    [Fact]
    public void TitleWithoutIdsIsLeftOut()
    {
        var json = new MatchRequest { FileHash = "0123456789abcdef", DurationMs = 1, Title = new TitleIdentity { MediaType = "movie" } }.ToJson();
        Assert.DoesNotContain("title", json);
    }
}

public class OsHashTests
{
    // The same vectors ChapterDB Connect and the Jellyfin plugin assert.
    public static IEnumerable<object[]> Vectors()
    {
        yield return new object[] { Enumerable.Range(0, 300_001).Select(i => (byte)((i * 7 + 13) % 256)).ToArray(), "bfff3f7fc004b3e1" };
        yield return new object[] { "abc"u8.ToArray(), "0000000000c6c4c5" };
        yield return new object[] { Enumerable.Repeat((byte)0xFF, 200_000).ToArray(), "000000000002cd40" };
        yield return new object[] { Enumerable.Range(0, 65_536).Select(i => (byte)(i % 251)).ToArray(), "d48b4000b76d0d86" };
    }

    [Theory]
    [MemberData(nameof(Vectors))]
    public void MatchesConnect(byte[] data, string expected)
    {
        using var ms = new MemoryStream(data);
        Assert.Equal(expected, OsHash.Compute(ms));
    }
}

public class JsonTests
{
    [Fact]
    public void RoundTripsEscapesAndNesting()
    {
        var value = new Dictionary<string, object> { ["a"] = "quote\" back\\ nl\n tab\t é ☃", ["n"] = 12L, ["f"] = 1.5, ["b"] = true, ["z"] = null!, ["l"] = new List<object> { 1L, "x" } };
        var parsed = (IDictionary<string, object>)JsonText.Parse(JsonText.Write(value));
        Assert.Equal(value["a"], parsed["a"]);
        Assert.Equal(12L, parsed["n"]);
        Assert.Null(parsed["z"]);
        Assert.Equal(2, ((List<object>)parsed["l"]).Count);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("{\"a\":}")]
    [InlineData("[1,]")]
    [InlineData("nul")]
    [InlineData("{} x")]
    public void RejectsMalformedJson(string text) => Assert.Throws<FormatException>(() => JsonText.Parse(text));

    [Fact]
    public void RejectsVeryDeepNesting() => Assert.Throws<FormatException>(() => JsonText.Parse(new string('[', 100) + new string(']', 100)));

    [Fact]
    public void ParsesUnicodeEscapes() => Assert.Equal("é", JsonText.Parse("\"\\u00e9\""));
}
