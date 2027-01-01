using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ChapterDB.Emby.Core.Json;

namespace ChapterDB.Emby.Core.Api
{
    public class ChapterDbException : Exception
    {
        public ChapterDbException(string message)
            : base(message)
        {
        }
    }

    /// <summary>The key was missing, wrong, revoked or lacks the scope. Stops the run.</summary>
    public sealed class ChapterDbAuthException : ChapterDbException
    {
        public ChapterDbAuthException(string message)
            : base(message)
        {
        }
    }

    /// <summary>The account's daily or monthly allowance is used up. Stops the run until it resets.</summary>
    public sealed class ChapterDbAllowanceException : ChapterDbException
    {
        public ChapterDbAllowanceException(string scope, DateTimeOffset? resetsAt, string detail, UpgradeOffer upgrade = null)
            : base(Describe(scope, resetsAt, detail))
        {
            Scope = scope;
            ResetsAt = resetsAt;
            Upgrade = upgrade;
        }

        public string Scope { get; }

        /// <summary>The server's upgrade offer for this limit (newer servers only).</summary>
        public UpgradeOffer Upgrade { get; }

        public DateTimeOffset? ResetsAt { get; }

        private static string Describe(string scope, DateTimeOffset? resetsAt, string detail)
        {
            string what;
            switch (scope)
            {
                case "month": what = "Your ChapterDB monthly API allowance is used up."; break;
                case "day": what = "Your ChapterDB daily API allowance is used up."; break;
                case "file-miss": what = "Your daily allowance for lookups of files ChapterDB doesn't know yet is used up."; break;
                default: what = "ChapterDB is limiting requests from this key right now."; break;
            }

            string when = resetsAt != null
                ? " It resets " + resetsAt.Value.ToUniversalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " UTC."
                : string.Empty;
            return what + when + " The plugin paused and will continue from where it stopped on a later run. See your usage at chapterdb.net/account/usage."
                + (string.IsNullOrEmpty(detail) ? string.Empty : " (Server said: " + detail + ")");
        }
    }

    /// <summary>ChapterDB could not be reached or kept failing after retries. Stops the run.</summary>
    public sealed class ChapterDbUnavailableException : ChapterDbException
    {
        public ChapterDbUnavailableException(string message)
            : base(message)
        {
        }
    }

    /// <summary>
    /// Talks to the ChapterDB API. Every request: the API key only in X-API-Key, no redirects followed
    /// (a redirect could carry the key elsewhere), a minimum spacing between requests, Retry-After
    /// honoured for short rate limits, exponential backoff for server and network errors, and the
    /// allowance read from X-RateLimit-* headers.
    /// </summary>
    public sealed class ChapterDbClient : Sync.IMatchApi
    {
        public const string UserAgentProduct = "chapterdb-emby";

        private static readonly string[] AllowanceScopes = { "day", "month", "file-miss" };
        private readonly HttpClient _http;
        private readonly Uri _root;
        private readonly string _apiKey;
        private readonly string _version;
        private readonly Func<TimeSpan, CancellationToken, Task> _delay;
        private readonly Func<DateTimeOffset> _now;
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private DateTimeOffset _lastRequest = DateTimeOffset.MinValue;

        public ChapterDbClient(HttpClient http, string baseUrl, string apiKey, string version,
            TimeSpan minInterval, Func<TimeSpan, CancellationToken, Task> delay = null, Func<DateTimeOffset> now = null)
        {
            _http = http ?? throw new ArgumentNullException(nameof(http));
            _root = NormalizeBaseUrl(baseUrl);
            _apiKey = (apiKey ?? string.Empty).Trim();
            _version = version;
            MinInterval = minInterval;
            _delay = delay ?? Task.Delay;
            _now = now ?? (() => DateTimeOffset.UtcNow);
        }

        public TimeSpan MinInterval { get; }

        /// <summary>Requests actually sent, including retries.</summary>
        public int RequestsSent { get; private set; }

        /// <summary>The allowance from the most recent response that carried one.</summary>
        public UsageSnapshot LastUsage { get; private set; }

        public Uri Root => _root;

        /// <summary>A handler that never follows redirects, for the HttpClient passed in.</summary>
        public static HttpMessageHandler CreateHandler()
            => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate };

        public static Uri NormalizeBaseUrl(string baseUrl)
        {
            string url = (baseUrl ?? string.Empty).Trim();
            if (url.Length == 0)
            {
                throw new ChapterDbException("Enter the ChapterDB address, for example https://chapterdb.net.");
            }

            if (!url.Contains("://"))
            {
                url = "https://" + url;
            }

            if (!Uri.TryCreate(url.TrimEnd('/') + "/", UriKind.Absolute, out var root)
                || (root.Scheme != Uri.UriSchemeHttps && root.Scheme != Uri.UriSchemeHttp)
                || !string.IsNullOrEmpty(root.UserInfo) || !string.IsNullOrEmpty(root.Query))
            {
                throw new ChapterDbException("The ChapterDB address must be a plain http(s) URL such as https://chapterdb.net.");
            }

            if (root.Scheme == Uri.UriSchemeHttp && !IsLocalHost(root.Host))
            {
                // The API key travels in a header: only allow plain HTTP where it can't cross the internet.
                throw new ChapterDbException("Use an https:// address. Plain http:// is only allowed for a ChapterDB server on this machine or your local network.");
            }

            return root;
        }

        /// <summary>Loopback, private-range IPs, single-label names and .local/.lan/.internal/.home.arpa names.</summary>
        internal static bool IsLocalHost(string host)
        {
            host = (host ?? string.Empty).Trim('[', ']').ToLowerInvariant();
            if (host == "localhost" || host.EndsWith(".localhost", StringComparison.Ordinal))
            {
                return true;
            }

            if (IPAddress.TryParse(host, out var ip))
            {
                if (IPAddress.IsLoopback(ip))
                {
                    return true;
                }

                if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
                {
                    return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || (ip.GetAddressBytes()[0] & 0xFE) == 0xFC; // fc00::/7
                }

                var b = ip.GetAddressBytes();
                return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
            }

            return !host.Contains(".") || host.EndsWith(".local", StringComparison.Ordinal) || host.EndsWith(".lan", StringComparison.Ordinal)
                || host.EndsWith(".internal", StringComparison.Ordinal) || host.EndsWith(".home.arpa", StringComparison.Ordinal);
        }

        /// <summary>Reads the allowance from the rate headers of GET /v1/keys/current, which costs nothing.</summary>
        public async Task<UsageSnapshot> RefreshUsageAsync(CancellationToken ct)
        {
            RequireKey();
            var (status, _, _) = await SendAsync(HttpMethod.Get, "v1/keys/current", null, ct).ConfigureAwait(false);
            EnsureOk(status);
            return LastUsage;
        }

        /// <summary>GET /v1/keys/current: who the key belongs to and its scopes. Used by "Test connection".</summary>
        public async Task<KeyInfo> CheckKeyAsync(CancellationToken ct)
        {
            RequireKey();
            var (status, body, _) = await SendAsync(HttpMethod.Get, "v1/keys/current", null, ct).ConfigureAwait(false);
            if (status == HttpStatusCode.NotFound)
            {
                throw new ChapterDbException("This address doesn't look like a ChapterDB API (GET /v1/keys/current returned 404). Check the ChapterDB address.");
            }

            EnsureOk(status);
            var root = ParseOrThrow(body);
            var info = new KeyInfo { Username = JsonGet.Str(root, "username"), KeyName = JsonGet.Str(root, "key_name") };
            foreach (var s in JsonGet.Arr(root, "scopes") ?? new List<object>())
            {
                if (s is string str)
                {
                    info.Scopes.Add(str);
                }
            }

            return info;
        }

        /// <summary>POST /v1/match: chapters for one file, timed to that file.</summary>
        public async Task<MatchOutcome> MatchAsync(MatchRequest request, CancellationToken ct)
        {
            RequireKey();
            var (status, body, headers) = await SendAsync(HttpMethod.Post, "v1/match", request.ToJson(), ct).ConfigureAwait(false);
            long? nextCheck = null;
            if (headers.TryGetValue("x-chapterdb-next-check", out var nc)
                && long.TryParse(nc, NumberStyles.Integer, CultureInfo.InvariantCulture, out var secs) && secs > 0)
            {
                nextCheck = secs;
            }

            switch (status)
            {
                case HttpStatusCode.NotFound:
                    object err = TryParse(body);
                    string detail = JsonGet.Str(err, "detail");
                    if (detail == "No chapters for this file" || headers.ContainsKey("x-chapterdb-match-reason"))
                    {
                        headers.TryGetValue("x-chapterdb-match-reason", out var reason);
                        return new MatchOutcome { Kind = MatchOutcomeKind.NoMatch, NextCheckSeconds = nextCheck, Reason = reason };
                    }

                    throw new ChapterDbException("This address doesn't look like a ChapterDB API (POST /v1/match returned 404). Check the ChapterDB address.");
                case HttpStatusCode.Conflict:
                    return new MatchOutcome { Kind = MatchOutcomeKind.Conflict, NextCheckSeconds = nextCheck };
                case (HttpStatusCode)422:
                    return new MatchOutcome { Kind = MatchOutcomeKind.Rejected, NextCheckSeconds = nextCheck };
            }

            EnsureOk(status);
            var result = MatchResult.FromJson(ParseOrThrow(body));
            return new MatchOutcome { Kind = MatchOutcomeKind.Found, Result = result, NextCheckSeconds = nextCheck };
        }

        private void RequireKey()
        {
            if (string.IsNullOrEmpty(_apiKey))
            {
                throw new ChapterDbAuthException("No ChapterDB API key is set. Create one at chapterdb.net/account and paste it in the plugin settings.");
            }
        }

        private static void EnsureOk(HttpStatusCode status)
        {
            int code = (int)status;
            if (code >= 300 && code < 400)
            {
                throw new ChapterDbException("The ChapterDB address redirects (HTTP " + code + "). For your key's safety redirects aren't followed: enter the final https address.");
            }

            if (code < 200 || code >= 300)
            {
                throw new ChapterDbException("ChapterDB returned HTTP " + code + ".");
            }
        }

        private static object TryParse(string body)
        {
            try
            {
                return string.IsNullOrEmpty(body) ? null : JsonText.Parse(body);
            }
            catch (FormatException)
            {
                return null;
            }
        }

        private static object ParseOrThrow(string body)
        {
            var parsed = TryParse(body);
            if (!(parsed is IDictionary<string, object>))
            {
                throw new ChapterDbException("ChapterDB returned a response the plugin couldn't read.");
            }

            return parsed;
        }

        private async Task<(HttpStatusCode Status, string Body, Dictionary<string, string> Headers)> SendAsync(
            HttpMethod method, string path, string json, CancellationToken ct)
        {
            var uri = new Uri(_root, path);
            int serverFailures = 0;
            int throttles = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                await WaitTurnAsync(ct).ConfigureAwait(false);
                HttpResponseMessage response;
                try
                {
                    using (var message = new HttpRequestMessage(method, uri))
                    {
                        if (json != null)
                        {
                            message.Content = new StringContent(json, Encoding.UTF8, "application/json");
                        }

                        message.Headers.TryAddWithoutValidation("X-API-Key", _apiKey);
                        message.Headers.TryAddWithoutValidation("User-Agent", UserAgentProduct + "/" + _version);
                        message.Headers.TryAddWithoutValidation("Accept", "application/json");
                        // Reads `confidence`: applies only exact and confirmed matches without asking and offers
                        // lower-confidence candidates for the administrator to review one by one.
                        message.Headers.TryAddWithoutValidation("X-ChapterDB-Capabilities", "match-confidence, match-candidates");
                        RequestsSent++;
                        response = await _http.SendAsync(message, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
                    }
                }
                catch (HttpRequestException ex)
                {
                    serverFailures++;
                    if (serverFailures >= 4)
                    {
                        throw new ChapterDbUnavailableException("ChapterDB can't be reached (" + ex.Message + "). The plugin will try again on its next run.");
                    }

                    await _delay(Backoff(serverFailures), ct).ConfigureAwait(false);
                    continue;
                }
                catch (TaskCanceledException) when (!ct.IsCancellationRequested)
                {
                    serverFailures++;
                    if (serverFailures >= 4)
                    {
                        throw new ChapterDbUnavailableException("ChapterDB didn't answer in time. The plugin will try again on its next run.");
                    }

                    await _delay(Backoff(serverFailures), ct).ConfigureAwait(false);
                    continue;
                }

                using (response)
                {
                    var headers = ReadHeaders(response);
                    RecordUsage(headers);
                    string body = await ReadBodyAsync(response, ct).ConfigureAwait(false);
                    int code = (int)response.StatusCode;

                    if (code == 401 || code == 403)
                    {
                        string detail = JsonGet.Str(TryParse(body), "detail");
                        throw new ChapterDbAuthException("ChapterDB refused the API key" + (string.IsNullOrEmpty(detail) ? string.Empty : " (" + detail + ")")
                            + ". Check that the key is correct, not revoked, and has the 'read' scope.");
                    }

                    if (code == 429)
                    {
                        headers.TryGetValue("x-ratelimit-scope", out var scope);
                        var wait = RetryAfter(headers) ?? TimeSpan.FromSeconds(5);
                        if (AllowanceScopes.Contains(scope) || wait > TimeSpan.FromSeconds(60) || ++throttles >= 5)
                        {
                            throw new ChapterDbAllowanceException(scope, ResetTime(headers, wait), JsonGet.Str(TryParse(body), "detail"), UpgradeOffers.Parse(body, _root));
                        }

                        await _delay(wait > TimeSpan.Zero ? wait : TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
                        continue;
                    }

                    if (code >= 500)
                    {
                        serverFailures++;
                        if (serverFailures >= 4)
                        {
                            throw new ChapterDbUnavailableException("ChapterDB is having problems (HTTP " + code + "). The plugin will try again on its next run.");
                        }

                        var hinted = RetryAfter(headers);
                        var backoff = Backoff(serverFailures);
                        await _delay(hinted is TimeSpan h && h > backoff && h <= TimeSpan.FromSeconds(60) ? h : backoff, ct).ConfigureAwait(false);
                        continue;
                    }

                    return (response.StatusCode, body, headers);
                }
            }
        }

        /// <summary>2s, 4s, 8s, ... capped at 60s, with up to 20% jitter so many servers don't retry in step.</summary>
        internal static TimeSpan Backoff(int failures)
        {
            double seconds = Math.Min(60, 2 * Math.Pow(2, Math.Max(0, failures - 1)));
            double jitter = seconds * 0.2 * ThreadSafeRandom();
            return TimeSpan.FromSeconds(seconds + jitter);
        }

        private static double ThreadSafeRandom()
        {
            lock (RandomLock)
            {
                return Random.NextDouble();
            }
        }

        private static readonly object RandomLock = new object();
        private static readonly Random Random = new Random();

        private async Task WaitTurnAsync(CancellationToken ct)
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var due = _lastRequest + MinInterval;
                var now = _now();
                if (due > now)
                {
                    await _delay(due - now, ct).ConfigureAwait(false);
                }

                _lastRequest = _now();
            }
            finally
            {
                _gate.Release();
            }
        }

        private TimeSpan? RetryAfter(Dictionary<string, string> headers)
        {
            if (headers.TryGetValue("retry-after", out var ra))
            {
                if (int.TryParse(ra, NumberStyles.Integer, CultureInfo.InvariantCulture, out var s))
                {
                    return TimeSpan.FromSeconds(Math.Max(0, s));
                }

                if (DateTimeOffset.TryParse(ra, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date))
                {
                    var d = date - _now();
                    return d > TimeSpan.Zero ? d : TimeSpan.Zero;
                }
            }

            return null;
        }

        private DateTimeOffset? ResetTime(Dictionary<string, string> headers, TimeSpan retryAfter)
        {
            if (headers.TryGetValue("x-ratelimit-reset", out var r)
                && long.TryParse(r, NumberStyles.Integer, CultureInfo.InvariantCulture, out var epoch) && epoch > 0)
            {
                return DateTimeOffset.FromUnixTimeSeconds(epoch);
            }

            return headers.ContainsKey("retry-after") ? _now() + retryAfter : (DateTimeOffset?)null;
        }

        internal const int MaxResponseBytes = 4 * 1024 * 1024;

        /// <summary>Reads the body as UTF-8, refusing anything larger than <see cref="MaxResponseBytes"/>.</summary>
        private static async Task<string> ReadBodyAsync(HttpResponseMessage response, CancellationToken ct)
        {
            if (response.Content == null)
            {
                return string.Empty;
            }

            if (response.Content.Headers.ContentLength > MaxResponseBytes)
            {
                throw new ChapterDbException("ChapterDB sent an unexpectedly large response, so it was ignored.");
            }

            using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
            using (var buffer = new System.IO.MemoryStream())
            {
                var chunk = new byte[81920];
                int read;
                while ((read = await stream.ReadAsync(chunk, 0, chunk.Length, ct).ConfigureAwait(false)) > 0)
                {
                    if (buffer.Length + read > MaxResponseBytes)
                    {
                        throw new ChapterDbException("ChapterDB sent an unexpectedly large response, so it was ignored.");
                    }

                    buffer.Write(chunk, 0, read);
                }

                return System.Text.Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
            }
        }

        private void RecordUsage(Dictionary<string, string> headers)
        {
            if (!headers.TryGetValue("x-ratelimit-limit", out var limit) || !headers.TryGetValue("x-ratelimit-remaining", out var remaining))
            {
                return;
            }

            var u = new UsageSnapshot { ObservedAt = _now() };
            if (long.TryParse(limit, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l))
            {
                u.Limit = l;
            }

            if (long.TryParse(remaining, NumberStyles.Integer, CultureInfo.InvariantCulture, out var rem))
            {
                u.Remaining = rem;
            }

            if (headers.TryGetValue("x-ratelimit-reset", out var reset) && long.TryParse(reset, NumberStyles.Integer, CultureInfo.InvariantCulture, out var epoch) && epoch > 0)
            {
                u.ResetsAt = DateTimeOffset.FromUnixTimeSeconds(epoch);
            }

            headers.TryGetValue("x-ratelimit-window", out var window);
            u.Window = window;
            LastUsage = u;
        }

        private static Dictionary<string, string> ReadHeaders(HttpResponseMessage response)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var h in response.Headers)
            {
                d[h.Key.ToLowerInvariant()] = h.Value.FirstOrDefault();
            }

            if (response.Content != null)
            {
                foreach (var h in response.Content.Headers)
                {
                    d[h.Key.ToLowerInvariant()] = h.Value.FirstOrDefault();
                }
            }

            return d;
        }
    }
}
