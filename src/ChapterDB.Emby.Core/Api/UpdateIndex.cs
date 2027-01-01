using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ChapterDB.Emby.Core.Json;

namespace ChapterDB.Emby.Core.Api
{
    /// <summary>A newer release of this plugin, from chapterdb.net's public release index.</summary>
    public sealed class UpdateInfo
    {
        public string Version { get; set; }

        public string Date { get; set; }

        public bool Prerelease { get; set; }

        public List<string> Notes { get; set; } = new List<string>();

        public string ReleaseUrl { get; set; }

        public Dictionary<string, object> ToJson() => new Dictionary<string, object>
        {
            ["version"] = Version,
            ["date"] = Date,
            ["prerelease"] = Prerelease,
            ["notes"] = new List<object>(Notes),
            ["url"] = ReleaseUrl,
        };

        public static UpdateInfo FromJson(object o)
        {
            string version = JsonGet.Str(o, "version");
            if (version == null || !System.Version.TryParse(version, out _))
            {
                return null;
            }

            return new UpdateInfo
            {
                Version = version,
                Date = UpdateIndex.DateOf(JsonGet.Str(o, "date")),
                Prerelease = JsonGet.Bool(o, "prerelease") ?? false,
                Notes = UpdateIndex.NotesOf(JsonGet.Arr(o, "notes")),
                ReleaseUrl = UpdateIndex.IsTrustedReleaseUrl(JsonGet.Str(o, "url")) ? JsonGet.Str(o, "url") : null,
            };
        }
    }

    /// <summary>
    /// Reads https://chapterdb.net/downloads/plugins.json, the public list of ChapterDB plugin releases. The plugin
    /// fetches it with a plain GET (no API key, no identifiers) and compares it with its own version here; nothing
    /// about the server is sent.
    /// </summary>
    public static class UpdateIndex
    {
        public const string IndexUrl = "https://chapterdb.net/downloads/plugins.json";
        public const string DownloadPage = "https://chapterdb.net/integrations/downloads#emby";
        public const string Line = "4.8";
        public const int MaxNotes = 8;

        /// <summary>
        /// The newest release with a build for this Emby line that is newer than <paramref name="current"/>. The Emby plugin
        /// is a public beta, so beta releases count too. Null when there is none or the index can't be read.
        /// </summary>
        public static UpdateInfo Parse(string body, Version current)
        {
            if (string.IsNullOrEmpty(body) || body.Length > 1024 * 1024 || current == null)
            {
                return null;
            }

            object root;
            try
            {
                root = JsonText.Parse(body);
            }
            catch (FormatException)
            {
                return null;
            }

            var releases = JsonGet.Arr(JsonGet.Obj(JsonGet.Obj(root, "plugins"), "emby"), "releases");
            if (releases == null)
            {
                return null;
            }

            Version best = null;
            UpdateInfo found = null;
            foreach (var release in releases)
            {
                string name = JsonGet.Str(release, "version");
                var builds = JsonGet.Arr(release, "builds");
                if (name == null || !System.Version.TryParse(name, out _) || builds == null)
                {
                    continue;
                }

                foreach (var b in builds)
                {
                    if (JsonGet.Str(b, "line") != Line || !(JsonGet.Str(b, "version") is string bv) || !System.Version.TryParse(bv, out var build))
                    {
                        continue;
                    }

                    build = Normalize(build);
                    if (build <= Normalize(current) || (best != null && build <= best))
                    {
                        continue;
                    }

                    best = build;
                    string url = JsonGet.Str(release, "url");
                    found = new UpdateInfo
                    {
                        Version = name,
                        Date = DateOf(JsonGet.Str(release, "date")),
                        Prerelease = JsonGet.Bool(release, "prerelease") ?? false,
                        Notes = NotesOf(JsonGet.Arr(release, "notes")),
                        ReleaseUrl = IsTrustedReleaseUrl(url) ? url : null,
                    };
                }
            }

            return found;
        }

        /// <summary>Whether the saved result says a newer release exists for <paramref name="current"/>.</summary>
        public static bool IsNewer(UpdateInfo update, Version current)
            => update != null && current != null && System.Version.TryParse(update.Version, out var v) && Normalize(v) > Normalize(current);

        /// <summary>A link to the release on GitHub (chapterdb's repositories) or on chapterdb.net; anything else is dropped.</summary>
        public static bool IsTrustedReleaseUrl(string url)
            => url != null && url.Length <= 300 && Uri.TryCreate(url, UriKind.Absolute, out var u)
                && u.Scheme == Uri.UriSchemeHttps && u.IsDefaultPort && string.IsNullOrEmpty(u.UserInfo)
                && ((string.Equals(u.Host, "github.com", StringComparison.OrdinalIgnoreCase) && u.AbsolutePath.StartsWith("/chapterdb/", StringComparison.OrdinalIgnoreCase))
                    || string.Equals(u.Host, "chapterdb.net", StringComparison.OrdinalIgnoreCase));

        internal static string DateOf(string value)
            => value != null && DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
                ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null;

        internal static List<string> NotesOf(List<object> list)
        {
            var notes = new List<string>();
            foreach (var n in list ?? new List<object>())
            {
                string text = UpgradeOffers.Clean(n as string);
                if (text.Length > 0 && notes.Count < MaxNotes)
                {
                    notes.Add(text);
                }
            }

            return notes;
        }

        /// <summary>0.2.1 and 0.2.1.0 are the same version.</summary>
        private static Version Normalize(Version v)
            => new Version(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));
    }

    /// <summary>When to look again: at most once a day from the scheduled sync, at most once an hour when the page opens.</summary>
    public sealed class UpdateState
    {
        public DateTimeOffset? CheckedAt { get; set; }

        public UpdateInfo Update { get; set; }

        /// <summary>The newer version already logged, so the log says it once, not every day.</summary>
        public string Logged { get; set; }

        public bool IsDue(DateTimeOffset now, TimeSpan maxAge) => CheckedAt == null || now - CheckedAt.Value >= maxAge || CheckedAt.Value > now;

        public string ToJson() => JsonText.Write(new Dictionary<string, object>
        {
            ["checkedAt"] = CheckedAt?.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture),
            ["update"] = Update?.ToJson(),
            ["logged"] = Logged,
        }, true);

        public static UpdateState FromJson(string text)
        {
            try
            {
                var o = JsonText.Parse(text);
                return new UpdateState
                {
                    CheckedAt = DateTimeOffset.TryParse(JsonGet.Str(o, "checkedAt"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) ? at : (DateTimeOffset?)null,
                    Update = JsonGet.Obj(o, "update") is IDictionary<string, object> u ? UpdateInfo.FromJson(u) : null,
                    Logged = JsonGet.Str(o, "logged"),
                };
            }
            catch (FormatException)
            {
                return new UpdateState();
            }
        }
    }

    /// <summary>
    /// Runs the update check and keeps its result in update.json. <paramref name="fetch"/> gets the index text or null
    /// (offline, HTTP error); a failure changes nothing except the time of the last attempt, so it's retried a day (or an
    /// hour, from the settings page) later. Never throws for network problems.
    /// </summary>
    public sealed class UpdateChecker
    {
        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);
        private readonly Func<CancellationToken, Task<string>> _fetch;
        private readonly string _path;
        private readonly Version _current;
        private readonly Action<string> _log;
        private readonly Func<DateTimeOffset> _now;

        public UpdateChecker(Func<CancellationToken, Task<string>> fetch, string path, Version current, Action<string> log, Func<DateTimeOffset> now = null)
        {
            _fetch = fetch;
            _path = path;
            _current = current;
            _log = log;
            _now = now ?? (() => DateTimeOffset.UtcNow);
        }

        /// <summary>A plain GET of the public index: no API key, no identifiers, no headers of its own.</summary>
        public static Func<CancellationToken, Task<string>> HttpFetch(HttpClient http) => async ct =>
        {
            try
            {
                using (var request = new HttpRequestMessage(HttpMethod.Get, UpdateIndex.IndexUrl))
                using (var response = await http.SendAsync(request, ct).ConfigureAwait(false))
                {
                    return response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync().ConfigureAwait(false) : null;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is IOException || ex is InvalidOperationException
                || (ex is OperationCanceledException && !ct.IsCancellationRequested))
            {
                return null;
            }
        };

        /// <summary>The saved state, without checking.</summary>
        public UpdateState Saved()
        {
            try
            {
                return File.Exists(_path) ? UpdateState.FromJson(File.ReadAllText(_path)) : new UpdateState();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return new UpdateState();
            }
        }

        /// <summary>The newer release, if any: from update.json when it's younger than <paramref name="maxAge"/>, otherwise
        /// after a fresh check.</summary>
        public async Task<UpdateInfo> GetAsync(TimeSpan maxAge, CancellationToken ct)
        {
            await Gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var state = Saved();
                var now = _now();
                if (state.IsDue(now, maxAge))
                {
                    state.CheckedAt = now; // also after a failure: at most one attempt per interval
                    string body;
                    try
                    {
                        body = await _fetch(ct).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
                    {
                        body = null; // any failure is silent and still counts as this interval's attempt
                    }

                    if (body != null)
                    {
                        state.Update = UpdateIndex.Parse(body, _current);
                    }

                    if (state.Update != null && state.Update.Version != state.Logged && UpdateIndex.IsNewer(state.Update, _current))
                    {
                        state.Logged = state.Update.Version;
                        _log?.Invoke("ChapterDB: plugin update available: " + state.Update.Version + (state.Update.Prerelease ? " (beta)" : string.Empty)
                            + " (this is " + _current.ToString(3) + "). Download it from " + UpdateIndex.DownloadPage
                            + (state.Update.ReleaseUrl != null ? "; what's new: " + state.Update.ReleaseUrl : string.Empty));
                    }

                    Save(state);
                }

                return UpdateIndex.IsNewer(state.Update, _current) ? state.Update : null;
            }
            finally
            {
                Gate.Release();
            }
        }

        private void Save(UpdateState state)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path));
                string tmp = _path + ".tmp";
                File.WriteAllText(tmp, state.ToJson());
                if (File.Exists(_path))
                {
                    File.Delete(_path);
                }

                File.Move(tmp, _path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // Not saved: the next check simply runs again.
            }
        }
    }
}
