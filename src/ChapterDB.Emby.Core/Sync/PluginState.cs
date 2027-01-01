using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using ChapterDB.Emby.Core.Api;
using ChapterDB.Emby.Core.Json;

namespace ChapterDB.Emby.Core.Sync
{
    public enum ItemStatus
    {
        New,
        Applied,
        Review,
        NoMatch,
        HasOwnData,
        NotIdentifiable,
        Error,
        Restored,
        Dismissed,
    }

    /// <summary>What the plugin knows and did for one library item. Stored only on the Emby server.</summary>
    public sealed class ItemRecord
    {
        public long Id { get; set; }

        public string DisplayName { get; set; }

        public string Hash { get; set; }

        public long Size { get; set; }

        public long ModifiedTicks { get; set; }

        public DateTimeOffset? LastChecked { get; set; }

        public DateTimeOffset? NextCheck { get; set; }

        public ItemStatus Status { get; set; } = ItemStatus.New;

        public int Misses { get; set; }

        public long ChapterSetId { get; set; }

        public int Revision { get; set; }

        public string Confidence { get; set; }

        public string Message { get; set; }

        public DateTimeOffset? AppliedAt { get; set; }

        /// <summary>Digest per managed group ("chapters", "intro", "credits") of what the plugin wrote.
        /// If the item's current entries still have that digest, the plugin owns them and may update them.</summary>
        public Dictionary<string, string> Owned { get; set; } = new Dictionary<string, string>();

        /// <summary>The item's complete list before the plugin's first write. Used for restore.</summary>
        public List<ChapterEntry> Original { get; set; }

        /// <summary>The answer the plugin last applied, so it can put its entries back without a new lookup
        /// when an Emby metadata refresh wipes them.</summary>
        public MatchResult AppliedResult { get; set; }

        /// <summary>A match waiting for the administrator (review list).</summary>
        public MatchResult Suggestion { get; set; }

        /// <summary>Set id and revision the administrator dismissed, so it isn't offered again.</summary>
        public string DismissedKey { get; set; }

        /// <summary>The plugin's changes to this item, oldest first (at most <see cref="MaxHistory"/>).</summary>
        public List<HistoryEntry> History { get; set; } = new List<HistoryEntry>();

        public const int MaxHistory = 10;

        public void AddHistory(HistoryEntry e)
        {
            History.Add(e);
            while (History.Count > MaxHistory)
            {
                History.RemoveAt(0); // the pre-plugin list stays in Original regardless
            }
        }

        /// <summary>
        /// Set while a chapter write is in flight: the record as it was before, and what the changed groups should
        /// hold after. If the process dies between journaling and Emby's save, the next look at the item compares
        /// Emby's list with <see cref="PendingAfter"/> and, if the save never happened, goes back to this.
        /// </summary>
        public ItemRecord PendingBefore { get; set; }

        public Dictionary<string, string> PendingAfter { get; set; }

        /// <summary>What the changed groups held before the in-flight write (only if Emby still has this, it never saved).</summary>
        public Dictionary<string, string> PendingFrom { get; set; }

        /// <summary>Copies every stored field from <paramref name="other"/> (used to undo an interrupted write).</summary>
        public void CopyFrom(ItemRecord other)
        {
            foreach (var p in typeof(ItemRecord).GetProperties())
            {
                if (p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0)
                {
                    p.SetValue(this, p.GetValue(other));
                }
            }
        }

        public Dictionary<string, object> ToJson()
        {
            var m = new Dictionary<string, object>
            {
                ["id"] = Id,
                ["name"] = DisplayName,
                ["hash"] = Hash,
                ["size"] = Size,
                ["mod"] = ModifiedTicks,
                ["checked"] = Iso(LastChecked),
                ["next"] = Iso(NextCheck),
                ["status"] = Status.ToString(),
                ["misses"] = Misses,
                ["set"] = ChapterSetId,
                ["rev"] = Revision,
                ["conf"] = Confidence,
                ["msg"] = Message,
                ["applied"] = Iso(AppliedAt),
                ["owned"] = Owned.ToDictionary(k => k.Key, k => (object)k.Value),
                ["dismissed"] = DismissedKey,
            };
            if (Original != null)
            {
                m["original"] = Original.Select(e => (object)e.ToJson()).ToList();
            }

            if (Suggestion != null)
            {
                m["suggestion"] = Suggestion.ToJson();
            }

            if (AppliedResult != null)
            {
                m["appliedResult"] = AppliedResult.ToJson();
            }

            if (History.Count > 0)
            {
                m["history"] = History.Select(h => (object)h.ToJson()).ToList();
            }

            if (PendingBefore != null)
            {
                m["pending"] = new Dictionary<string, object>
                {
                    ["before"] = PendingBefore.ToJson(),
                    ["after"] = (PendingAfter ?? new Dictionary<string, string>()).ToDictionary(k => k.Key, k => (object)k.Value),
                    ["from"] = (PendingFrom ?? new Dictionary<string, string>()).ToDictionary(k => k.Key, k => (object)k.Value),
                };
            }

            return m;
        }

        public static ItemRecord FromJson(object o)
        {
            var r = new ItemRecord
            {
                Id = JsonGet.Long(o, "id") ?? 0,
                DisplayName = JsonGet.Str(o, "name"),
                Hash = JsonGet.Str(o, "hash"),
                Size = JsonGet.Long(o, "size") ?? 0,
                ModifiedTicks = JsonGet.Long(o, "mod") ?? 0,
                LastChecked = Date(JsonGet.Str(o, "checked")),
                NextCheck = Date(JsonGet.Str(o, "next")),
                Misses = (int)(JsonGet.Long(o, "misses") ?? 0),
                ChapterSetId = JsonGet.Long(o, "set") ?? 0,
                Revision = (int)(JsonGet.Long(o, "rev") ?? 0),
                Confidence = JsonGet.Str(o, "conf"),
                Message = JsonGet.Str(o, "msg"),
                AppliedAt = Date(JsonGet.Str(o, "applied")),
                DismissedKey = JsonGet.Str(o, "dismissed"),
            };
            if (Enum.TryParse(JsonGet.Str(o, "status"), out ItemStatus status))
            {
                r.Status = status;
            }

            var owned = JsonGet.Obj(o, "owned");
            if (owned != null)
            {
                foreach (var kv in owned)
                {
                    if (kv.Value is string s)
                    {
                        r.Owned[kv.Key] = s;
                    }
                }
            }

            var pending = JsonGet.Obj(o, "pending");
            if (pending != null && JsonGet.Obj(pending, "before") is IDictionary<string, object> pb)
            {
                r.PendingBefore = FromJson(pb);
                r.PendingAfter = (JsonGet.Obj(pending, "after") ?? new Dictionary<string, object>())
                    .Where(kv => kv.Value is string).ToDictionary(kv => kv.Key, kv => (string)kv.Value);
                r.PendingFrom = (JsonGet.Obj(pending, "from") ?? new Dictionary<string, object>())
                    .Where(kv => kv.Value is string).ToDictionary(kv => kv.Key, kv => (string)kv.Value);
            }

            var original = JsonGet.Arr(o, "original");
            if (original != null)
            {
                r.Original = original.Select(ChapterEntry.FromJson).ToList();
            }

            var suggestion = JsonGet.Obj(o, "suggestion");
            if (suggestion != null)
            {
                r.Suggestion = MatchResult.FromJson(suggestion);
            }

            var applied = JsonGet.Obj(o, "appliedResult");
            if (applied != null)
            {
                r.AppliedResult = MatchResult.FromJson(applied);
            }

            foreach (var h in JsonGet.Arr(o, "history") ?? new List<object>())
            {
                r.History.Add(HistoryEntry.FromJson(h));
            }

            return r;
        }

        internal static string Iso(DateTimeOffset? d) => d?.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);

        internal static DateTimeOffset? Date(string s)
            => DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d : (DateTimeOffset?)null;
    }

    /// <summary>Outcome of one sync run, shown on the plugin page.</summary>
    public sealed class RunSummary
    {
        public DateTimeOffset StartedAt { get; set; }

        public DateTimeOffset? FinishedAt { get; set; }

        public int Considered { get; set; }

        public int Lookups { get; set; }

        public int Requests { get; set; }

        public int Applied { get; set; }

        public int Updated { get; set; }

        public int QueuedForReview { get; set; }

        public int NoMatch { get; set; }

        public int SkippedHasOwnData { get; set; }

        public int SkippedNotDue { get; set; }

        public int SkippedNotIdentifiable { get; set; }

        public int Restored { get; set; }

        public int Reapplied { get; set; }

        public int Errors { get; set; }

        public int Deferred { get; set; }

        /// <summary>Why the run stopped early, in words for the administrator; null when it finished.</summary>
        public string StoppedReason { get; set; }

        public bool DryRun { get; set; }

        /// <summary>Items answered from the plugin's saved answers instead of a new lookup.</summary>
        public int CacheHits { get; set; }

        /// <summary>Lookups this run was allowed (null = no known limit), and what set that limit.</summary>
        public int? LookupBudget { get; set; }

        public string BudgetLimitedBy { get; set; }

        public bool IgnoredPacing { get; set; }

        /// <summary>The server's upgrade offer when this run stopped at the allowance (newer servers only).</summary>
        public UpgradeOffer Upgrade { get; set; }

        public Dictionary<string, object> ToJson() => new Dictionary<string, object>
        {
            ["upgrade"] = Upgrade?.ToJson(),
            ["cacheHits"] = CacheHits,
            ["budget"] = LookupBudget,
            ["budgetBy"] = BudgetLimitedBy,
            ["ignoredPacing"] = IgnoredPacing,
            ["started"] = ItemRecord.Iso(StartedAt),
            ["finished"] = ItemRecord.Iso(FinishedAt),
            ["considered"] = Considered,
            ["lookups"] = Lookups,
            ["requests"] = Requests,
            ["applied"] = Applied,
            ["updated"] = Updated,
            ["review"] = QueuedForReview,
            ["nomatch"] = NoMatch,
            ["own"] = SkippedHasOwnData,
            ["notdue"] = SkippedNotDue,
            ["unidentifiable"] = SkippedNotIdentifiable,
            ["restored"] = Restored,
            ["reapplied"] = Reapplied,
            ["errors"] = Errors,
            ["deferred"] = Deferred,
            ["stopped"] = StoppedReason,
            ["dry"] = DryRun,
        };

        public static RunSummary FromJson(object o)
        {
            if (o == null)
            {
                return null;
            }

            return new RunSummary
            {
                StartedAt = ItemRecord.Date(JsonGet.Str(o, "started")) ?? default,
                FinishedAt = ItemRecord.Date(JsonGet.Str(o, "finished")),
                Considered = I(o, "considered"),
                Lookups = I(o, "lookups"),
                Requests = I(o, "requests"),
                Applied = I(o, "applied"),
                Updated = I(o, "updated"),
                QueuedForReview = I(o, "review"),
                NoMatch = I(o, "nomatch"),
                SkippedHasOwnData = I(o, "own"),
                SkippedNotDue = I(o, "notdue"),
                SkippedNotIdentifiable = I(o, "unidentifiable"),
                Restored = I(o, "restored"),
                Reapplied = I(o, "reapplied"),
                Errors = I(o, "errors"),
                Deferred = I(o, "deferred"),
                StoppedReason = JsonGet.Str(o, "stopped"),
                DryRun = JsonGet.Bool(o, "dry") ?? false,
                CacheHits = I(o, "cacheHits"),
                LookupBudget = JsonGet.Long(o, "budget") is long lb ? (int?)lb : null,
                BudgetLimitedBy = JsonGet.Str(o, "budgetBy"),
                IgnoredPacing = JsonGet.Bool(o, "ignoredPacing") ?? false,
                Upgrade = JsonGet.Obj(o, "upgrade") is IDictionary<string, object> up ? UpgradeOffer.FromJson(up) : null,
            };
        }

        private static int I(object o, string k) => (int)(JsonGet.Long(o, k) ?? 0);
    }

    public sealed class PluginState
    {
        public Dictionary<long, ItemRecord> Items { get; } = new Dictionary<long, ItemRecord>();

        public RunSummary LastRun { get; set; }

        public UsageSnapshot Usage { get; set; }

        /// <summary>A run stopped by an exhausted allowance doesn't retry before this.</summary>
        public DateTimeOffset? PausedUntil { get; set; }

        public string PausedReason { get; set; }

        public int LifetimeRequests { get; set; }

        /// <summary>Answers by request key (fingerprint, size, runtime, IDs, options); see <see cref="CachedAnswer"/>.</summary>
        public Dictionary<string, CachedAnswer> Cache { get; } = new Dictionary<string, CachedAnswer>();

        /// <summary>Fingerprints by "path|size|modified", so a re-created Emby item doesn't re-read its file.</summary>
        public Dictionary<string, string> FileHashes { get; } = new Dictionary<string, string>();

        public BudgetState Budget { get; set; } = new BudgetState();

        public void PruneCache(DateTimeOffset now)
        {
            foreach (var k in Cache.Where(kv => kv.Value.Expires <= now).Select(kv => kv.Key).ToList())
            {
                Cache.Remove(k);
            }
        }

        public string ToJson()
        {
            var m = new Dictionary<string, object>
            {
                ["version"] = 1,
                ["lastRun"] = LastRun?.ToJson(),
                ["pausedUntil"] = ItemRecord.Iso(PausedUntil),
                ["pausedReason"] = PausedReason,
                ["lifetimeRequests"] = LifetimeRequests,
                ["items"] = Items.Values.OrderBy(i => i.Id).Select(i => (object)i.ToJson()).ToList(),
                ["cache"] = Cache.ToDictionary(k => k.Key, k => (object)k.Value.ToJson()),
                ["fileHashes"] = FileHashes.ToDictionary(k => k.Key, k => (object)k.Value),
                ["budget"] = Budget.ToJson(),
            };
            if (Usage != null)
            {
                m["usage"] = new Dictionary<string, object>
                {
                    ["limit"] = Usage.Limit,
                    ["remaining"] = Usage.Remaining,
                    ["resets"] = ItemRecord.Iso(Usage.ResetsAt),
                    ["window"] = Usage.Window,
                    ["observed"] = ItemRecord.Iso(Usage.ObservedAt),
                };
            }

            return JsonText.Write(m, indent: false);
        }

        public static PluginState FromJson(string json)
        {
            var root = JsonText.Parse(json);
            var s = new PluginState
            {
                LastRun = RunSummary.FromJson(JsonGet.Obj(root, "lastRun")),
                PausedUntil = ItemRecord.Date(JsonGet.Str(root, "pausedUntil")),
                PausedReason = JsonGet.Str(root, "pausedReason"),
                LifetimeRequests = (int)(JsonGet.Long(root, "lifetimeRequests") ?? 0),
            };
            foreach (var o in JsonGet.Arr(root, "items") ?? new List<object>())
            {
                var r = ItemRecord.FromJson(o);
                if (r.Id != 0)
                {
                    s.Items[r.Id] = r;
                }
            }

            foreach (var kv in JsonGet.Obj(root, "cache") ?? new Dictionary<string, object>())
            {
                s.Cache[kv.Key] = CachedAnswer.FromJson(kv.Value);
            }

            foreach (var kv in JsonGet.Obj(root, "fileHashes") ?? new Dictionary<string, object>())
            {
                if (kv.Value is string h)
                {
                    s.FileHashes[kv.Key] = h;
                }
            }

            s.Budget = BudgetState.FromJson(JsonGet.Obj(root, "budget"));
            var u = JsonGet.Obj(root, "usage");
            if (u != null)
            {
                s.Usage = new UsageSnapshot
                {
                    Limit = JsonGet.Long(u, "limit"),
                    Remaining = JsonGet.Long(u, "remaining"),
                    ResetsAt = ItemRecord.Date(JsonGet.Str(u, "resets")),
                    Window = JsonGet.Str(u, "window"),
                    ObservedAt = ItemRecord.Date(JsonGet.Str(u, "observed")) ?? default,
                };
            }

            return s;
        }
    }

    /// <summary>Loads and saves <see cref="PluginState"/> atomically (temp file + replace), keeping the previous copy as .bak.</summary>
    public sealed class StateStore
    {
        private readonly string _path;
        private readonly object _lock = new object();
        private bool _mainCorrupt;

        public StateStore(string path)
        {
            _path = path;
        }

        public string Path => _path;

        public PluginState Load()
        {
            lock (_lock)
            {
                PluginState state = null;
                _mainCorrupt = false;
                foreach (var candidate in new[] { _path, _path + ".bak" })
                {
                    try
                    {
                        if (File.Exists(candidate))
                        {
                            state = PluginState.FromJson(File.ReadAllText(candidate));
                            break;
                        }
                    }
                    catch (FormatException)
                    {
                        // corrupt (for example a torn write): fall through to the backup copy
                        _mainCorrupt = candidate == _path;
                    }

                    // Other errors (file locked, permission denied) are thrown: carrying on with an empty
                    // state would be saved over the real one and lose every restore backup.
                }

                state = state ?? new PluginState();
                ReplayJournal(state);
                return state;
            }
        }

        private string JournalPath => _path + ".journal";

        /// <summary>
        /// Appends an item record about to be applied. Records in the journal are newer than the state
        /// file (a full save empties the journal), so loading replays them over the saved state.
        /// </summary>
        /// <summary>Appends only the lookup counters, before a paid lookup is sent.</summary>
        public void JournalBudget(BudgetState budget)
        {
            Append(new Dictionary<string, object> { ["_budget"] = budget.ToJson() });
        }

        public void Journal(ItemRecord record, BudgetState budget = null)
        {
            var line = record.ToJson();
            if (budget != null)
            {
                line["_budget"] = budget.ToJson();
            }

            Append(line);
        }

        private void Append(Dictionary<string, object> line)
        {
            lock (_lock)
            {
                var dir = System.IO.Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                using (var f = new FileStream(JournalPath, FileMode.Append, FileAccess.Write, FileShare.Read))
                using (var w = new StreamWriter(f))
                {
                    w.WriteLine(JsonText.Write(line));
                    w.Flush();
                    f.Flush(true);
                }
            }
        }

        private void ReplayJournal(PluginState state)
        {
            if (!File.Exists(JournalPath))
            {
                return;
            }

            foreach (var line in File.ReadAllLines(JournalPath))
            {
                try
                {
                    var parsed = JsonText.Parse(line);
                    var r = ItemRecord.FromJson(parsed);
                    if (r != null && r.Id != 0)
                    {
                        state.Items[r.Id] = r; // journaled records are newer than the state file
                    }

                    if (JsonGet.Obj(parsed, "_budget") is IDictionary<string, object> b)
                    {
                        state.Budget = BudgetState.FromJson(b); // lookups spent since the last save
                    }
                }
                catch (FormatException)
                {
                    // a torn last line from a crash mid-append: skip it
                }
            }
        }

        public void Save(PluginState state)
        {
            lock (_lock)
            {
                var dir = System.IO.Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                var tmp = _path + ".tmp";
                File.WriteAllText(tmp, state.ToJson());
                if (!File.Exists(_path))
                {
                    File.Move(tmp, _path);
                }
                else if (_mainCorrupt)
                {
                    // Keep the good .bak; set the corrupt file aside for inspection.
                    File.Copy(_path, _path + ".corrupt", overwrite: true);
                    File.Replace(tmp, _path, null);
                    _mainCorrupt = false;
                }
                else
                {
                    File.Replace(tmp, _path, _path + ".bak"); // atomic swap; the previous state becomes .bak
                }

                if (File.Exists(JournalPath))
                {
                    File.Delete(JournalPath);
                }
            }
        }
    }
}
