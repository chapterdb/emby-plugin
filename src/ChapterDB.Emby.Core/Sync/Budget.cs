using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ChapterDB.Emby.Core.Api;
using ChapterDB.Emby.Core.Json;

namespace ChapterDB.Emby.Core.Sync
{
    /// <summary>One change the plugin made to an item, kept so it can be undone.</summary>
    public sealed class HistoryEntry
    {
        public DateTimeOffset At { get; set; }

        /// <summary>Added, Corrected, Approved, Re-applied, Withdrawn, Undone, Restored.</summary>
        public string Action { get; set; }

        public long SetId { get; set; }

        public int Revision { get; set; }

        public string Summary { get; set; }

        /// <summary>The item's full list just before this change.</summary>
        public List<ChapterEntry> Before { get; set; } = new List<ChapterEntry>();

        /// <summary>What the plugin owned just before this change (so undo restores ownership too).</summary>
        public Dictionary<string, string> OwnedBefore { get; set; } = new Dictionary<string, string>();

        public long SetIdBefore { get; set; }

        public int RevisionBefore { get; set; }

        public MatchResult AppliedBefore { get; set; }

        /// <summary>The groups this change wrote or removed.</summary>
        public List<string> Groups { get; set; } = new List<string>();

        /// <summary>Digest per changed group of what the item had right after this change, so undo can tell whether it was edited since.</summary>
        public Dictionary<string, string> AfterDigests { get; set; } = new Dictionary<string, string>();

        /// <summary>Set once the change has been undone.</summary>
        public bool Reverted { get; set; }

        /// <summary>True for entries that wrote ChapterDB data.</summary>
        public bool IsWrite => Action == "Added" || Action == "Corrected" || Action == "Approved" || Action == "Re-applied";

        public Dictionary<string, object> ToJson()
        {
            var m = new Dictionary<string, object>
            {
                ["at"] = ItemRecord.Iso(At),
                ["action"] = Action,
                ["set"] = SetId,
                ["rev"] = Revision,
                ["summary"] = Summary,
                ["before"] = Before.Select(e => (object)e.ToJson()).ToList(),
                ["ownedBefore"] = OwnedBefore.ToDictionary(k => k.Key, k => (object)k.Value),
                ["setBefore"] = SetIdBefore,
                ["revBefore"] = RevisionBefore,
                ["groups"] = Groups.Select(g => (object)g).ToList(),
                ["reverted"] = Reverted,
                ["after"] = AfterDigests.ToDictionary(k => k.Key, k => (object)k.Value),
            };
            if (AppliedBefore != null)
            {
                m["appliedBefore"] = AppliedBefore.ToJson();
            }

            return m;
        }

        public static HistoryEntry FromJson(object o)
        {
            var h = new HistoryEntry
            {
                At = ItemRecord.Date(JsonGet.Str(o, "at")) ?? default,
                Action = JsonGet.Str(o, "action"),
                SetId = JsonGet.Long(o, "set") ?? 0,
                Revision = (int)(JsonGet.Long(o, "rev") ?? 0),
                Summary = JsonGet.Str(o, "summary"),
                SetIdBefore = JsonGet.Long(o, "setBefore") ?? 0,
                RevisionBefore = (int)(JsonGet.Long(o, "revBefore") ?? 0),
                Before = (JsonGet.Arr(o, "before") ?? new List<object>()).Select(ChapterEntry.FromJson).ToList(),
                Groups = (JsonGet.Arr(o, "groups") ?? new List<object>()).OfType<string>().ToList(),
                Reverted = JsonGet.Bool(o, "reverted") ?? false,
            };
            var owned = JsonGet.Obj(o, "ownedBefore");
            if (owned != null)
            {
                foreach (var kv in owned)
                {
                    if (kv.Value is string s)
                    {
                        h.OwnedBefore[kv.Key] = s;
                    }
                }
            }

            var after = JsonGet.Obj(o, "after");
            if (after != null)
            {
                foreach (var kv in after)
                {
                    if (kv.Value is string s)
                    {
                        h.AfterDigests[kv.Key] = s;
                    }
                }
            }

            var applied = JsonGet.Obj(o, "appliedBefore");
            if (applied != null)
            {
                h.AppliedBefore = MatchResult.FromJson(applied);
            }

            return h;
        }
    }

    /// <summary>A ChapterDB answer kept on disk so the same file (another copy, or an item Emby re-created)
    /// doesn't cost another lookup before the answer is due for a re-check.</summary>
    public sealed class CachedAnswer
    {
        public MatchOutcomeKind Kind { get; set; }

        public MatchResult Result { get; set; }

        public long? NextCheckSeconds { get; set; }

        public string Reason { get; set; }

        public DateTimeOffset FetchedAt { get; set; }

        public DateTimeOffset Expires { get; set; }

        public MatchOutcome ToOutcome() => new MatchOutcome { Kind = Kind, Result = Result, NextCheckSeconds = NextCheckSeconds, Reason = Reason };

        public Dictionary<string, object> ToJson()
        {
            var m = new Dictionary<string, object>
            {
                ["kind"] = Kind.ToString(),
                ["next"] = NextCheckSeconds,
                ["reason"] = Reason,
                ["fetched"] = ItemRecord.Iso(FetchedAt),
                ["expires"] = ItemRecord.Iso(Expires),
            };
            if (Result != null)
            {
                m["result"] = Result.ToJson();
            }

            return m;
        }

        public static CachedAnswer FromJson(object o)
        {
            var c = new CachedAnswer
            {
                NextCheckSeconds = JsonGet.Long(o, "next"),
                Reason = JsonGet.Str(o, "reason"),
                FetchedAt = ItemRecord.Date(JsonGet.Str(o, "fetched")) ?? default,
                Expires = ItemRecord.Date(JsonGet.Str(o, "expires")) ?? default,
            };
            if (Enum.TryParse(JsonGet.Str(o, "kind"), out MatchOutcomeKind kind))
            {
                c.Kind = kind;
            }

            var result = JsonGet.Obj(o, "result");
            if (result != null)
            {
                c.Result = MatchResult.FromJson(result);
            }

            return c;
        }
    }

    /// <summary>How much of the allowance this server has used in the current billing window and today.</summary>
    public sealed class BudgetState
    {
        /// <summary>The window's reset time (ISO); a new value starts a new window.</summary>
        public string Window { get; set; }

        public int UsedThisWindow { get; set; }

        /// <summary>UTC date (yyyy-MM-dd) of <see cref="UsedToday"/>.</summary>
        public string Day { get; set; }

        public int UsedToday { get; set; }

        /// <summary>Today's share, fixed at the day's first run so it doesn't shrink as it is used.</summary>
        public int? DayShare { get; set; }

        public Dictionary<string, object> ToJson() => new Dictionary<string, object>
        {
            ["window"] = Window,
            ["usedWindow"] = UsedThisWindow,
            ["day"] = Day,
            ["usedToday"] = UsedToday,
            ["dayShare"] = DayShare,
        };

        public static BudgetState FromJson(object o)
        {
            if (o == null)
            {
                return new BudgetState();
            }

            var share = JsonGet.Long(o, "dayShare");
            return new BudgetState
            {
                Window = JsonGet.Str(o, "window"),
                UsedThisWindow = (int)(JsonGet.Long(o, "usedWindow") ?? 0),
                Day = JsonGet.Str(o, "day"),
                UsedToday = (int)(JsonGet.Long(o, "usedToday") ?? 0),
                DayShare = share.HasValue ? (int?)share.Value : null,
            };
        }
    }

    /// <summary>The lookups one run may make, and why.</summary>
    public sealed class RunBudget
    {
        /// <summary>Null = no known limit other than the per-run cap.</summary>
        public int? Lookups { get; set; }

        public string LimitedBy { get; set; }

        public DateTimeOffset ResetsAt { get; set; }

        public long? AccountRemaining { get; set; }
    }

    public static class Pacing
    {
        /// <summary>What pacing assumes when ChapterDB reports no allowance: the Free plan's monthly lookups.</summary>
        public const int UnknownAllowance = 500;

        /// <summary>
        /// Works out how many lookups this run may make. The account's remaining allowance (as ChapterDB last
        /// reported it) minus the reserve, capped by this server's own monthly budget, and, when spreading is on,
        /// by today's even share of what's left until the reset. Manual "sync now, ignore pacing" skips only the
        /// daily share; the monthly budget, the reserve and ChapterDB's own limits always apply.
        /// <paramref name="demand"/> is how many items wait for a lookup in this run.
        /// </summary>
        public static RunBudget Compute(BudgetState b, SyncOptions o, UsageSnapshot usage, DateTimeOffset now, bool ignorePacing, int demand = int.MaxValue)
        {
            // The window ChapterDB reported; without a fresh report, the window already on record while it lasts.
            var resets = usage?.ResetsAt is DateTimeOffset r && r > now ? r
                : DateTimeOffset.TryParseExact(b.Window, "yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var known) && known > now ? known
                : NextMonthUtc(now);
            string window = resets.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture);
            if (b.Window != window)
            {
                b.Window = window;
                b.UsedThisWindow = 0;
                b.DayShare = null;
            }

            string day = now.ToUniversalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (b.Day != day)
            {
                b.Day = day;
                b.UsedToday = 0;
                b.DayShare = null;
            }

            var budget = new RunBudget { ResetsAt = resets };
            long? available = null;
            string limitedBy = null;

            // Only trust the reported remaining allowance if it belongs to the current window.
            if (usage?.Remaining is long remaining && (usage.ResetsAt == null || usage.ResetsAt > now))
            {
                // Lookups this server made since ChapterDB last reported the figure are already in it only
                // if they happened before the report, so nothing else to subtract here.
                available = remaining - Math.Max(0, o.AllowanceReserve);
                budget.AccountRemaining = remaining;
                limitedBy = o.AllowanceReserve > 0 ? "your remaining ChapterDB allowance minus the reserve you set" : "your remaining ChapterDB allowance";
            }

            if (o.MonthlyBudget > 0)
            {
                long own = o.MonthlyBudget - b.UsedThisWindow;
                if (available == null || own < available)
                {
                    available = own;
                    limitedBy = "this server's monthly budget of " + o.MonthlyBudget + " lookups";
                }
            }

            if (available == null)
            {
                // ChapterDB didn't report the allowance (or the report is stale): pace as if on the smallest plan
                // rather than spend freely. ChapterDB's own limits still apply on top.
                available = UnknownAllowance - b.UsedThisWindow;
                limitedBy = "an assumed allowance of " + UnknownAllowance + " lookups a month (ChapterDB didn't report yours)";
            }

            if (available <= 0)
            {
                budget.Lookups = 0;
                budget.LimitedBy = limitedBy;
                return budget;
            }

            if (o.SpreadEvenly && !ignorePacing)
            {
                if (b.DayShare == null)
                {
                    double days = Math.Max(1, Math.Ceiling((resets - now).TotalDays));
                    b.DayShare = (int)Math.Min(int.MaxValue, Math.Ceiling(available.Value / days));
                }

                long today = Math.Max(0, b.DayShare.Value - b.UsedToday);
                if (demand <= today || (long)demand + b.UsedToday <= (available.Value + b.UsedToday) / BurstDivisor)
                {
                    // Everything waiting fits in a fifth of what was left this morning: no reason to make a small
                    // library or a few new files wait days. Counted per day, so frequent runs can't drain it either.
                    budget.Lookups = demand;
                    budget.LimitedBy = limitedBy;
                    return budget;
                }

                if (today < available)
                {
                    budget.Lookups = (int)today;
                    budget.LimitedBy = "today's share (" + b.DayShare + " a day, spread until the reset on " + resets.ToUniversalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ")";
                    return budget;
                }
            }

            budget.Lookups = (int)Math.Min(int.MaxValue, available.Value);
            budget.LimitedBy = limitedBy;
            return budget;
        }

        /// <summary>A run may take everything it needs at once if that is at most 1/5 of what's left.</summary>
        public const int BurstDivisor = 5;

        public static void Record(BudgetState b)
        {
            b.UsedThisWindow++;
            b.UsedToday++;
        }

        /// <summary>ChapterDB's monthly windows reset at the start of the calendar month (UTC).</summary>
        public static DateTimeOffset NextMonthUtc(DateTimeOffset now)
        {
            var u = now.ToUniversalTime();
            return new DateTimeOffset(u.Year, u.Month, 1, 0, 0, 0, TimeSpan.Zero).AddMonths(1);
        }
    }
}
