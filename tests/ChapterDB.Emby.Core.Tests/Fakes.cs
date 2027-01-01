using System.Net;
using ChapterDB.Emby.Core.Api;
using ChapterDB.Emby.Core.Sync;

namespace ChapterDB.Emby.Core.Tests;

internal sealed class FakeLibrary : ILibraryAccess
{
    public Dictionary<long, LibraryVideo> Videos { get; } = new();

    public Dictionary<long, List<ChapterEntry>> Chapters { get; } = new();

    public int Saves { get; private set; }

    public IEnumerable<LibraryVideo> GetVideos(SyncOptions options) => Videos.Values.OrderBy(v => v.Id).ToList();

    public LibraryVideo? GetVideo(long id) => Videos.TryGetValue(id, out var v) ? v : null;

    public List<ChapterEntry> GetChapters(long id) => Chapters.TryGetValue(id, out var c) ? c.Select(e => e.Clone()).ToList() : new List<ChapterEntry>();

    public Action<long>? OnSave { get; set; }

    public void SaveChapters(long id, List<ChapterEntry> entries)
    {
        OnSave?.Invoke(id);
        Saves++;
        Chapters[id] = entries.Select(e => e.Clone()).ToList();
    }

    public LibraryVideo Add(long id, string kind = "movie", long runtimeMs = 7_200_000, int tmdb = 100)
    {
        var v = new LibraryVideo
        {
            Id = id,
            DisplayName = "Synthetic " + id,
            Path = "synthetic-" + id + ".mkv",
            Size = 1_000_000 + id,
            DateModifiedTicks = 638000000000000000 + id,
            RunTimeTicks = runtimeMs * TimeSpan.TicksPerMillisecond,
            Title = kind == "movie"
                ? new TitleIdentity { MediaType = "movie", TmdbId = tmdb }
                : new TitleIdentity { MediaType = "episode", TvdbId = tmdb, Season = 1, Episode = (int)id },
        };
        Videos[id] = v;
        return v;
    }
}

internal sealed class FakeApi : IMatchApi
{
    public Func<MatchRequest, MatchOutcome>? Responder { get; set; }

    public List<MatchRequest> Requests { get; } = new();

    public Exception? Throw { get; set; }

    public int RequestsSent => Requests.Count;

    public UsageSnapshot? LastUsage { get; set; }

    public Task<MatchOutcome> MatchAsync(MatchRequest request, CancellationToken ct)
    {
        Requests.Add(request);
        if (Throw != null)
        {
            throw Throw;
        }

        return Task.FromResult(Responder!(request));
    }

    public int Probes { get; private set; }

    public Exception? ProbeThrow { get; set; }

    public Task<UsageSnapshot?> RefreshUsageAsync(CancellationToken ct)
    {
        Probes++;
        if (ProbeThrow != null)
        {
            throw ProbeThrow;
        }

        return Task.FromResult(LastUsage);
    }
}

internal sealed class ListLog : ISyncLog
{
    public List<string> Lines { get; } = new();

    public void Info(string message) => Lines.Add(message);

    public void Warn(string message) => Lines.Add("WARN " + message);
}

internal static class Sets
{
    public static MatchResult Named(string confidence = "exact", long setId = 7, int rev = 1, bool intro = false, bool credits = false, bool recap = false)
    {
        var r = new MatchResult { Match = confidence == "exact" ? "exact" : "runtime", Confidence = confidence, ChapterSetId = setId, SourceRevision = rev, Content = "descriptive", SetStatus = "verified" };
        r.Chapters.Add(new MatchedChapter { StartMs = 0, Name = "Opening", Kind = "chapter" });
        r.Chapters.Add(new MatchedChapter { StartMs = 600_000, Name = "The Heist", Kind = "chapter" });
        r.Chapters.Add(new MatchedChapter { StartMs = 3_000_000, Name = "Finale", Kind = "chapter" });
        if (intro)
        {
            r.Chapters.Add(new MatchedChapter { StartMs = 30_000, EndMs = 90_000, Name = "Intro", Kind = "intro" });
        }

        if (credits)
        {
            r.Chapters.Add(new MatchedChapter { StartMs = 6_900_000, Name = "Credits", Kind = "credits" });
        }

        if (recap)
        {
            r.Chapters.Add(new MatchedChapter { StartMs = 0, EndMs = 20_000, Name = "Recap", Kind = "recap" });
        }

        return r;
    }

    public static MatchOutcome Found(MatchResult r) => new() { Kind = MatchOutcomeKind.Found, Result = r };

    public static MatchOutcome Miss(long? next = null, string? reason = null) => new() { Kind = MatchOutcomeKind.NoMatch, NextCheckSeconds = next, Reason = reason };
}

/// <summary>An HTTP handler scripted per request, for the client tests.</summary>
internal sealed class ScriptedHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> _steps = new();

    public List<(HttpRequestMessage Request, string? Body)> Seen { get; } = new();

    public ScriptedHandler Then(Func<HttpRequestMessage, HttpResponseMessage> step)
    {
        _steps.Enqueue(step);
        return this;
    }

    public ScriptedHandler Then(HttpStatusCode code, string body = "{}", params (string, string)[] headers)
        => Then(_ =>
        {
            var r = new HttpResponseMessage(code) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
            foreach (var (k, v) in headers)
            {
                r.Headers.TryAddWithoutValidation(k, v);
            }

            return r;
        });

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string? body = request.Content == null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        Seen.Add((request, body));
        if (_steps.Count == 0)
        {
            throw new InvalidOperationException("Unexpected request " + request.RequestUri);
        }

        return _steps.Dequeue()(request);
    }
}
