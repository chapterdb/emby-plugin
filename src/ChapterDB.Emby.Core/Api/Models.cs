using System;
using System.Collections.Generic;
using ChapterDB.Emby.Core.Json;

namespace ChapterDB.Emby.Core.Api
{
    /// <summary>The identifiers the plugin may send for a title. No names, paths or years.</summary>
    public sealed class TitleIdentity
    {
        public string MediaType { get; set; } // "movie" or "episode"

        public int? TmdbId { get; set; }

        public int? TvdbId { get; set; }

        public int? AnilistId { get; set; }

        public string ImdbId { get; set; }

        public int? Season { get; set; }

        public int? Episode { get; set; }

        public int? EpisodeTvdbId { get; set; }

        public int? EpisodeTmdbId { get; set; }

        public string EpisodeImdbId { get; set; }

        /// <summary>ChapterDB needs at least one series or movie identifier, and an episode number for episodes.</summary>
        public bool IsUsable =>
            (TmdbId != null || TvdbId != null || AnilistId != null || ImdbId != null)
            && (MediaType == "movie" || (MediaType == "episode" && Episode != null));

        internal Dictionary<string, object> ToJson()
        {
            var m = new Dictionary<string, object> { ["media_type"] = MediaType };
            Put(m, "tmdb_id", TmdbId);
            Put(m, "tvdb_id", TvdbId);
            Put(m, "anilist_id", AnilistId);
            if (IsImdb(ImdbId))
            {
                m["imdb_id"] = ImdbId;
            }

            if (MediaType == "episode")
            {
                Put(m, "season", Season);
                Put(m, "episode", Episode);
                Put(m, "episode_tvdb_id", EpisodeTvdbId);
                Put(m, "episode_tmdb_id", EpisodeTmdbId);
                if (IsImdb(EpisodeImdbId))
                {
                    m["episode_imdb_id"] = EpisodeImdbId;
                }
            }

            return m;
        }

        internal static bool IsImdb(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length < 7 || id.Length > 12 || !id.StartsWith("tt", StringComparison.Ordinal))
            {
                return false;
            }

            for (int i = 2; i < id.Length; i++)
            {
                if (id[i] < '0' || id[i] > '9')
                {
                    return false;
                }
            }

            return true;
        }

        private static void Put(Dictionary<string, object> m, string key, int? value)
        {
            if (value != null && value.Value > 0)
            {
                m[key] = value.Value;
            }
            else if (value == 0 && (key == "season" || key == "episode"))
            {
                m[key] = 0;
            }
        }
    }

    public sealed class MatchRequest
    {
        public string FileHash { get; set; }

        public long FileSize { get; set; }

        public long DurationMs { get; set; }

        public TitleIdentity Title { get; set; }

        public bool IncludePending { get; set; }

        public bool AllowApproximate { get; set; }

        /// <summary>BCP 47 chapter-name language, or "und" for names as submitted.</summary>
        public string Language { get; set; } = "und";

        /// <summary>The exact body sent to POST /v1/match.</summary>
        public string ToJson()
        {
            var m = new Dictionary<string, object>
            {
                ["hash_algo"] = "oshash",
                ["file_hash"] = FileHash,
                ["duration_ms"] = DurationMs,
                ["include_pending"] = IncludePending,
                ["allow_approximate"] = AllowApproximate,
            };
            if (FileSize > 0)
            {
                m["file_size"] = FileSize;
            }

            if (Title != null && Title.IsUsable)
            {
                m["title"] = Title.ToJson();
            }

            if (!string.IsNullOrWhiteSpace(Language) && Language != "und")
            {
                m["language"] = Language.Trim(); // names fall back to the original when no translation exists
            }

            return JsonText.Write(m);
        }

        /// <summary>Requests that would get the same answer share one lookup in a run.</summary>
        public string DedupeKey => string.Join("|", FileHash, FileSize, DurationMs / 1000, Title?.IsUsable == true ? JsonText.Write(Title.ToJson()) : "-", IncludePending, AllowApproximate, Language);
    }

    public sealed class MatchedChapter
    {
        public long StartMs { get; set; }

        public long? EndMs { get; set; }

        public string Name { get; set; }

        /// <summary>chapter, intro, recap, credits or preview.</summary>
        public string Kind { get; set; } = "chapter";

        public Dictionary<string, object> ToJson()
        {
            var m = new Dictionary<string, object> { ["start_ms"] = StartMs, ["name"] = Name, ["kind"] = Kind };
            if (EndMs != null)
            {
                m["end_ms"] = EndMs.Value;
            }

            return m;
        }

        public static MatchedChapter FromJson(object o)
        {
            var start = JsonGet.Long(o, "start_ms");
            if (start == null || start < 0)
            {
                return null;
            }

            return new MatchedChapter
            {
                StartMs = start.Value,
                EndMs = JsonGet.Long(o, "end_ms"),
                Name = JsonGet.Str(o, "name"),
                Kind = string.IsNullOrEmpty(JsonGet.Str(o, "kind")) ? "chapter" : JsonGet.Str(o, "kind"),
            };
        }
    }

    public sealed class MatchResult
    {
        /// <summary>exact, runtime, scaled, ... as reported by the server.</summary>
        public string Match { get; set; }

        /// <summary>exact, confirmed_compatible, high_confidence or possible. Absent on older servers.</summary>
        public string Confidence { get; set; }

        /// <summary>descriptive, structural, placeholder, markers_only or too_few_chapters.</summary>
        public string Content { get; set; }

        public string TargetCompatibility { get; set; }

        public double Scale { get; set; } = 1.0;

        public long ChapterSetId { get; set; }

        public int SourceRevision { get; set; }

        public string SetStatus { get; set; }

        public List<MatchedChapter> Chapters { get; set; } = new List<MatchedChapter>();

        /// <summary>Safe to apply without asking: the same file, or a file the catalogue has confirmed as compatible.</summary>
        public bool IsExactOrConfirmed =>
            Confidence == "exact" || Confidence == "confirmed_compatible"
            || (Confidence == null && Match == "exact")
            || (Confidence == null && TargetCompatibility == "confirmed");

        public static MatchResult FromJson(object root)
        {
            var r = new MatchResult
            {
                Match = JsonGet.Str(root, "match") ?? string.Empty,
                Confidence = JsonGet.Str(root, "confidence"),
                Content = JsonGet.Str(root, "content"),
                TargetCompatibility = JsonGet.Str(root, "target_compatibility"),
                Scale = JsonGet.Double(root, "scale") ?? 1.0,
                SourceRevision = (int)(JsonGet.Long(root, "source_revision") ?? 0),
            };
            var set = JsonGet.Obj(root, "chapter_set");
            r.ChapterSetId = JsonGet.Long(set, "id") ?? 0;
            r.SetStatus = JsonGet.Str(set, "status");
            foreach (var c in JsonGet.Arr(root, "chapters") ?? new List<object>())
            {
                var ch = MatchedChapter.FromJson(c);
                if (ch != null)
                {
                    r.Chapters.Add(ch);
                }
            }

            return r;
        }

        public Dictionary<string, object> ToJson()
        {
            var list = new List<object>();
            foreach (var c in Chapters)
            {
                list.Add(c.ToJson());
            }

            return new Dictionary<string, object>
            {
                ["match"] = Match,
                ["confidence"] = Confidence,
                ["content"] = Content,
                ["target_compatibility"] = TargetCompatibility,
                ["scale"] = Scale,
                ["source_revision"] = SourceRevision,
                ["chapter_set"] = new Dictionary<string, object> { ["id"] = ChapterSetId, ["status"] = SetStatus },
                ["chapters"] = list,
            };
        }
    }

    public enum MatchOutcomeKind
    {
        Found,
        NoMatch,
        Conflict,
        Rejected,
    }

    public sealed class MatchOutcome
    {
        public MatchOutcomeKind Kind { get; set; }

        public MatchResult Result { get; set; }

        /// <summary>X-ChapterDB-Next-Check: seconds the server suggests waiting before asking again about an unchanged file.</summary>
        public long? NextCheckSeconds { get; set; }

        /// <summary>ChapterDB's reason code for a miss (X-ChapterDB-Match-Reason), when it sends one.</summary>
        public string Reason { get; set; }
    }

    /// <summary>The account's allowance as last reported by X-RateLimit-* headers.</summary>
    public sealed class UsageSnapshot
    {
        public long? Limit { get; set; }

        public long? Remaining { get; set; }

        public DateTimeOffset? ResetsAt { get; set; }

        /// <summary>day or month.</summary>
        public string Window { get; set; }

        public DateTimeOffset ObservedAt { get; set; }
    }

    public sealed class KeyInfo
    {
        public string Username { get; set; }

        public string KeyName { get; set; }

        public List<string> Scopes { get; set; } = new List<string>();
    }
}
