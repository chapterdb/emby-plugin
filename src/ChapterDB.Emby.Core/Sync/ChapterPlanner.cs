using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ChapterDB.Emby.Core.Api;

namespace ChapterDB.Emby.Core.Sync
{
    /// <summary>The three kinds of data the plugin manages. Anything else in an item's list is never touched.</summary>
    public static class Group
    {
        public const string Chapters = "chapters";
        public const string Intro = "intro";
        public const string Credits = "credits";

        public static readonly string[] All = { Chapters, Intro, Credits };

        public static string Of(int markerType)
        {
            switch (markerType)
            {
                case Marker.Chapter: return Chapters;
                case Marker.IntroStart:
                case Marker.IntroEnd: return Intro;
                case Marker.CreditsStart: return Credits;
                default: return null;
            }
        }

        public static string Label(string g) => g == Chapters ? "chapters" : g == Intro ? "intro markers" : "credits marker";
    }

    public enum GroupState
    {
        /// <summary>The item has none: filling it changes nothing that exists.</summary>
        Empty,

        /// <summary>The item still has exactly what the plugin wrote: the plugin may update it.</summary>
        Owned,

        /// <summary>The item has its own entries (from the file, Emby's intro detection, another plugin or a person).</summary>
        Foreign,
    }

    public sealed class GroupChange
    {
        public string Group { get; set; }

        public GroupState Before { get; set; }

        public List<ChapterEntry> Existing { get; set; } = new List<ChapterEntry>();

        public List<ChapterEntry> Proposed { get; set; } = new List<ChapterEntry>();

        public bool Unchanged => Digest.Of(Existing) == Digest.Of(Proposed);
    }

    public sealed class Plan
    {
        public List<GroupChange> Changes { get; } = new List<GroupChange>();

        /// <summary>recap and preview segments: Emby has no marker type for them.</summary>
        public int UnsupportedSegments { get; set; }

        /// <summary>Points ChapterDB sent that were dropped as invalid (out of runtime, out of order, duplicated).</summary>
        public int DroppedPoints { get; set; }

        public bool HasForeign => Changes.Any(c => c.Before == GroupState.Foreign && !c.Unchanged);

        public bool HasEffect => Changes.Any(c => !c.Unchanged);

        /// <summary>A one-line preview for the review list.</summary>
        public string Summary()
        {
            var parts = new List<string>();
            foreach (var c in Changes.Where(c => !c.Unchanged))
            {
                int n = c.Group == Group.Chapters ? c.Proposed.Count : c.Group == Group.Intro ? c.Proposed.Count / 2 : c.Proposed.Count;
                string what = c.Group == Group.Chapters ? n + " named chapters" : c.Group == Group.Intro ? "intro" : "credits";
                string how = c.Before == GroupState.Foreign ? " (replaces " + c.Existing.Count + " existing)" : c.Before == GroupState.Owned ? " (update)" : string.Empty;
                parts.Add(what + how);
            }

            return parts.Count == 0 ? "No change" : string.Join(", ", parts);
        }
    }

    /// <summary>
    /// Decides what an item's chapter list would become. It never removes or edits an entry it
    /// doesn't manage, and the caller only writes Foreign groups with the administrator's explicit
    /// approval (review list), always after keeping a backup.
    /// </summary>
    public static class ChapterPlanner
    {
        public static GroupState StateOf(string group, IList<ChapterEntry> current, ItemRecord record)
        {
            var existing = current.Where(e => Group.Of(e.MarkerType) == group).ToList();
            if (existing.Count == 0)
            {
                return GroupState.Empty;
            }

            if (record != null && record.Owned.TryGetValue(group, out var digest) && digest == Digest.Of(existing))
            {
                return GroupState.Owned;
            }

            return GroupState.Foreign;
        }

        /// <summary>Groups the plugin could write without asking (enabled, and Empty or Owned).</summary>
        public static bool AnyWritableWithoutAsking(IList<ChapterEntry> current, ItemRecord record, SyncOptions o)
            => EnabledGroups(o).Any(g => StateOf(g, current, record) != GroupState.Foreign);

        public static IEnumerable<string> EnabledGroups(SyncOptions o)
        {
            if (o.WriteChapters)
            {
                yield return Group.Chapters;
            }

            if (o.WriteIntroMarkers)
            {
                yield return Group.Intro;
            }

            if (o.WriteCreditsMarkers)
            {
                yield return Group.Credits;
            }
        }

        /// <summary>Converts ChapterDB's answer into Emby entries per group, validated against the runtime.</summary>
        public static Dictionary<string, List<ChapterEntry>> Convert(MatchResult result, long? runTimeTicks, out int unsupported, out int dropped)
        {
            unsupported = 0;
            dropped = 0;
            var groups = Group.All.ToDictionary(g => g, g => new List<ChapterEntry>());
            long runtimeMs = runTimeTicks.HasValue && runTimeTicks.Value > 0 ? runTimeTicks.Value / TimeSpan.TicksPerMillisecond : long.MaxValue;
            bool InRange(long ms) => ms >= 0 && ms < runtimeMs;

            var chapters = result.Chapters.Where(c => c.Kind == "chapter").OrderBy(c => c.StartMs).ToList();
            long last = -1;
            foreach (var c in chapters)
            {
                if (!InRange(c.StartMs) || c.StartMs <= last)
                {
                    dropped++;
                    continue;
                }

                last = c.StartMs;
                groups[Group.Chapters].Add(new ChapterEntry
                {
                    StartTicks = c.StartMs * TimeSpan.TicksPerMillisecond,
                    Name = CleanName(c.Name, groups[Group.Chapters].Count + 1),
                    MarkerType = Marker.Chapter,
                });
            }

            // Emby needs at least two points for a usable chapter list (as ChapterDB's other clients require).
            if (groups[Group.Chapters].Count < 2)
            {
                dropped += groups[Group.Chapters].Count;
                groups[Group.Chapters].Clear();
            }

            var intro = result.Chapters.Where(c => c.Kind == "intro").OrderBy(c => c.StartMs).FirstOrDefault();
            if (intro != null)
            {
                if (intro.EndMs is long end && end > intro.StartMs && InRange(intro.StartMs) && end <= runtimeMs)
                {
                    groups[Group.Intro].Add(new ChapterEntry { StartTicks = intro.StartMs * TimeSpan.TicksPerMillisecond, Name = "Intro", MarkerType = Marker.IntroStart });
                    groups[Group.Intro].Add(new ChapterEntry { StartTicks = end * TimeSpan.TicksPerMillisecond, Name = "Intro End", MarkerType = Marker.IntroEnd });
                }
                else
                {
                    dropped++;
                }
            }

            var credits = result.Chapters.Where(c => c.Kind == "credits").OrderBy(c => c.StartMs).FirstOrDefault();
            if (credits != null)
            {
                if (InRange(credits.StartMs))
                {
                    groups[Group.Credits].Add(new ChapterEntry { StartTicks = credits.StartMs * TimeSpan.TicksPerMillisecond, Name = "Credits", MarkerType = Marker.CreditsStart });
                }
                else
                {
                    dropped++;
                }
            }

            unsupported = result.Chapters.Count(c => c.Kind == "recap" || c.Kind == "preview");
            return groups;
        }

        /// <summary>
        /// Plans the change for the enabled groups. With <paramref name="includeForeign"/> false, groups the
        /// item already has from elsewhere are left out (kept as they are), except those named in
        /// <paramref name="foreignGroups"/>. With <paramref name="includeOwned"/> false, the plugin's own earlier
        /// entries are left out too (so a correction can wait for review).
        /// </summary>
        public static Plan BuildPlan(IList<ChapterEntry> current, ItemRecord record, MatchResult result, long? runTimeTicks,
            SyncOptions o, bool includeForeign, bool includeOwned = true, ICollection<string> foreignGroups = null)
        {
            var converted = Convert(result, runTimeTicks, out int unsupported, out int dropped);
            var plan = new Plan { UnsupportedSegments = unsupported, DroppedPoints = dropped };
            foreach (var g in EnabledGroups(o))
            {
                var proposed = converted[g];
                if (proposed.Count == 0)
                {
                    continue; // ChapterDB has nothing of this kind: keep whatever the item has
                }

                var state = StateOf(g, current, record);
                if (state == GroupState.Foreign && !includeForeign && (foreignGroups == null || !foreignGroups.Contains(g)))
                {
                    continue;
                }

                if (state == GroupState.Owned && !includeOwned)
                {
                    continue;
                }

                plan.Changes.Add(new GroupChange
                {
                    Group = g,
                    Before = state,
                    Existing = current.Where(e => Group.Of(e.MarkerType) == g).Select(e => e.Clone()).ToList(),
                    Proposed = proposed,
                });
            }

            return plan;
        }

        /// <summary>The full list to save: every entry of groups not being changed, plus the proposed ones.</summary>
        public static List<ChapterEntry> Merge(IList<ChapterEntry> current, Plan plan)
        {
            var changing = new HashSet<string>(plan.Changes.Where(c => !c.Unchanged).Select(c => c.Group));
            var merged = current.Where(e => !changing.Contains(Group.Of(e.MarkerType) ?? "\0")).Select(e => e.Clone()).ToList();
            foreach (var c in plan.Changes.Where(c => !c.Unchanged))
            {
                // Keep an existing chapter image when a proposed chapter lands on the same point.
                foreach (var p in c.Proposed)
                {
                    var same = c.Existing.FirstOrDefault(e => e.MarkerType == p.MarkerType && Math.Abs(e.StartTicks - p.StartTicks) < TimeSpan.TicksPerSecond);
                    if (same != null && p.MarkerType == Marker.Chapter)
                    {
                        p.ImagePath = same.ImagePath;
                        p.ImageDateModified = same.ImageDateModified;
                    }
                }

                merged.AddRange(c.Proposed.Select(p => p.Clone()));
            }

            return Sort(merged);
        }

        /// <summary>Puts back the original entries of the given groups and keeps everything else as it is now.</summary>
        public static List<ChapterEntry> RestoreGroups(IList<ChapterEntry> current, IList<ChapterEntry> original, ICollection<string> groups)
        {
            var kept = current.Where(e => !groups.Contains(Group.Of(e.MarkerType) ?? "\0")).Select(e => e.Clone());
            var back = (original ?? new List<ChapterEntry>()).Where(e => groups.Contains(Group.Of(e.MarkerType) ?? "\0")).Select(e => e.Clone());
            return Sort(kept.Concat(back).ToList());
        }

        /// <summary>Groups the plugin wrote that someone changed since (the item's entries no longer match what it wrote).</summary>
        public static List<string> EditedGroups(IList<ChapterEntry> current, ItemRecord record)
            => record.Owned.Keys.Where(g => StateOf(g, current, record) == GroupState.Foreign).ToList();

        public static List<ChapterEntry> Sort(List<ChapterEntry> list)
            => list.OrderBy(e => e.StartTicks).ThenBy(e => e.MarkerType == Marker.Chapter ? 0 : 1).ThenBy(e => e.MarkerType).ToList();

        private static string CleanName(string name, int index)
        {
            var n = (name ?? string.Empty).Trim();
            if (n.Length == 0)
            {
                return "Chapter " + index.ToString(CultureInfo.InvariantCulture);
            }

            return n.Length > 250 ? n.Substring(0, 250) : n;
        }
    }
}
