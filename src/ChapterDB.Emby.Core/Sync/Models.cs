using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using ChapterDB.Emby.Core.Api;

namespace ChapterDB.Emby.Core.Sync
{
    /// <summary>Emby's MarkerType values (MediaBrowser.Model.Entities.MarkerType). Newer servers add
    /// more (CreditsEnd, commercials); the plugin preserves any value it doesn't manage untouched.</summary>
    public static class Marker
    {
        public const int Chapter = 0;
        public const int IntroStart = 1;
        public const int IntroEnd = 2;
        public const int CreditsStart = 3;

        public static bool IsIntro(int t) => t == IntroStart || t == IntroEnd;

        public static string Describe(int t)
        {
            switch (t)
            {
                case Chapter: return "Chapter";
                case IntroStart: return "Intro start";
                case IntroEnd: return "Intro end";
                case CreditsStart: return "Credits start";
                default: return "Marker " + t.ToString(CultureInfo.InvariantCulture);
            }
        }
    }

    /// <summary>One entry of an item's chapter list as Emby stores it (chapters and markers share the list).</summary>
    public sealed class ChapterEntry
    {
        public long StartTicks { get; set; }

        public string Name { get; set; }

        public int MarkerType { get; set; }

        /// <summary>Kept so restoring or merging never loses Emby's extracted chapter images.</summary>
        public string ImagePath { get; set; }

        public DateTimeOffset ImageDateModified { get; set; }

        public ChapterEntry Clone() => (ChapterEntry)MemberwiseClone();

        public Dictionary<string, object> ToJson() => new Dictionary<string, object>
        {
            ["t"] = StartTicks,
            ["n"] = Name,
            ["m"] = MarkerType,
            ["i"] = ImagePath,
            ["d"] = ImageDateModified == default ? null : ImageDateModified.ToString("o", CultureInfo.InvariantCulture),
        };

        public static ChapterEntry FromJson(object o)
        {
            var e = new ChapterEntry
            {
                StartTicks = Json.JsonGet.Long(o, "t") ?? 0,
                Name = Json.JsonGet.Str(o, "n"),
                MarkerType = (int)(Json.JsonGet.Long(o, "m") ?? 0),
                ImagePath = Json.JsonGet.Str(o, "i"),
            };
            if (DateTimeOffset.TryParse(Json.JsonGet.Str(o, "d"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d))
            {
                e.ImageDateModified = d;
            }

            return e;
        }
    }

    /// <summary>A movie or episode file as the plugin sees it. Path and Name stay on the server.</summary>
    public sealed class LibraryVideo
    {
        public long Id { get; set; }

        /// <summary>Display only, for the plugin's own pages. Never sent.</summary>
        public string DisplayName { get; set; }

        /// <summary>Read locally to compute the fingerprint. Never sent.</summary>
        public string Path { get; set; }

        public long Size { get; set; }

        public long DateModifiedTicks { get; set; }

        public long? RunTimeTicks { get; set; }

        public TitleIdentity Title { get; set; }

        public string LibraryName { get; set; }

        /// <summary>False for streams, shortcuts (.strm) and other items without a local file to fingerprint.</summary>
        public bool HasLocalFile { get; set; } = true;
    }

    public static class Digest
    {
        /// <summary>Stable fingerprint of the entries the plugin manages, to tell its own writes from later edits.</summary>
        public static string Of(IEnumerable<ChapterEntry> entries)
        {
            var sb = new StringBuilder();
            foreach (var e in entries.OrderBy(x => x.StartTicks).ThenBy(x => x.MarkerType))
            {
                sb.Append(e.MarkerType.ToString(CultureInfo.InvariantCulture)).Append(':')
                  .Append((e.StartTicks / TimeSpan.TicksPerMillisecond).ToString(CultureInfo.InvariantCulture)).Append(':')
                  .Append(e.MarkerType == Marker.Chapter ? (e.Name ?? string.Empty).Trim() : string.Empty).Append('\n');
            }

            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()));
                return BitConverter.ToString(hash, 0, 12).Replace("-", string.Empty).ToLowerInvariant();
            }
        }
    }
}
