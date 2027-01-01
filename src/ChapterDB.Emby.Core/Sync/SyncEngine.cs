using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ChapterDB.Emby.Core.Api;
using ChapterDB.Emby.Core.Hashing;
using ChapterDB.Emby.Core.Json;

namespace ChapterDB.Emby.Core.Sync
{
    /// <summary>What the engine needs from the media server.</summary>
    public interface ILibraryAccess
    {
        IEnumerable<LibraryVideo> GetVideos(SyncOptions options);

        LibraryVideo GetVideo(long id);

        List<ChapterEntry> GetChapters(long id);

        void SaveChapters(long id, List<ChapterEntry> entries);
    }

    public interface IMatchApi
    {
        int RequestsSent { get; }

        UsageSnapshot LastUsage { get; }

        Task<MatchOutcome> MatchAsync(MatchRequest request, CancellationToken ct);
    }

    public interface ISyncLog
    {
        void Info(string message);

        void Warn(string message);
    }

    /// <summary>
    /// One pass over the library. Every change goes through <see cref="ChapterPlanner"/>: items only get
    /// entries of kinds they don't have yet (or the plugin's own, updated), unless the administrator
    /// approves a replacement in the review list. Before the first write the item's full list is kept for restore.
    /// </summary>
    public sealed class SyncEngine
    {
        private readonly ILibraryAccess _library;
        private readonly IMatchApi _api;
        private readonly StateStore _store;
        private readonly ISyncLog _log;
        private readonly Func<DateTimeOffset> _now;
        private readonly Func<string, string> _hash;
        private static readonly SemaphoreSlim RunLock = new SemaphoreSlim(1, 1);

        public SyncEngine(ILibraryAccess library, IMatchApi api, StateStore store, ISyncLog log,
            Func<DateTimeOffset> now = null, Func<string, string> hash = null)
        {
            _library = library;
            _api = api;
            _store = store;
            _log = log;
            _now = now ?? (() => DateTimeOffset.UtcNow);
            _hash = hash ?? OsHash.Compute;
        }

        /// <summary>Runs a scan. <paramref name="onlyIds"/> limits it to some items and ignores their schedule ("Check now").</summary>
        public async Task<RunSummary> RunAsync(SyncOptions o, IProgress<double> progress, CancellationToken ct, ICollection<long> onlyIds = null)
        {
            if (!await RunLock.WaitAsync(0, ct).ConfigureAwait(false))
            {
                return new RunSummary { StartedAt = _now(), FinishedAt = _now(), StoppedReason = "Another ChapterDB scan is already running." };
            }

            try
            {
                return await RunCoreAsync(o, progress, ct, onlyIds).ConfigureAwait(false);
            }
            finally
            {
                RunLock.Release();
            }
        }

        private async Task<RunSummary> RunCoreAsync(SyncOptions o, IProgress<double> progress, CancellationToken ct, ICollection<long> onlyIds)
        {
            var state = _store.Load();
            var now = _now();
            var summary = new RunSummary { StartedAt = now, DryRun = o.Mode == ApplyMode.ReviewEverything };
            int requestsBefore = _api?.RequestsSent ?? 0;

            if (state.PausedUntil is DateTimeOffset until && until > now && onlyIds == null)
            {
                summary.StoppedReason = state.PausedReason ?? "Paused until the ChapterDB allowance resets.";
                summary.FinishedAt = _now();
                return summary; // not recorded as the last run: the paused reason is already on the page
            }

            state.PausedUntil = null;
            state.PausedReason = null;

            var videos = onlyIds == null
                ? _library.GetVideos(o).ToList()
                : onlyIds.Select(_library.GetVideo).Where(v => v != null).ToList();
            var answers = new Dictionary<string, MatchOutcome>();
            bool lookupsCapped = false;
            bool finished = false;
            try
            {
                for (int index = 0; index < videos.Count; index++)
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Report(videos.Count == 0 ? 100 : 100.0 * index / videos.Count);
                    var video = videos[index];
                    summary.Considered++;

                    if (!state.Items.TryGetValue(video.Id, out var record))
                    {
                        record = new ItemRecord { Id = video.Id };
                        state.Items[video.Id] = record;
                    }

                    record.DisplayName = video.DisplayName;

                    if (!video.HasLocalFile || !(video.RunTimeTicks > 0) || video.Size <= 0)
                    {
                        record.Status = ItemStatus.NotIdentifiable;
                        record.Message = !video.HasLocalFile ? "No local file to fingerprint (stream or shortcut)." : "Emby hasn't read this file's runtime or size yet; it will be checked after the next library scan.";
                        summary.SkippedNotIdentifiable++;
                        continue;
                    }

                    bool fileChanged = record.Size != video.Size || record.ModifiedTicks != video.DateModifiedTicks;
                    if (fileChanged)
                    {
                        record.Hash = null;
                        record.NextCheck = null;
                        record.Size = video.Size;
                        record.ModifiedTicks = video.DateModifiedTicks;
                        record.DismissedKey = null;
                    }

                    List<ChapterEntry> current;
                    try
                    {
                        current = _library.GetChapters(video.Id) ?? new List<ChapterEntry>();
                    }
                    catch (Exception ex)
                    {
                        Fail(record, summary, "Couldn't read the item's chapters: " + ex.Message);
                        continue;
                    }

                    // Emby's "Refresh metadata" can wipe markers and chapters. If what the plugin applied is gone and
                    // nothing replaced it, put it back from the stored answer: no lookup needed.
                    if (!fileChanged && record.AppliedResult != null && o.Mode != ApplyMode.ReviewEverything
                        && record.Owned.Keys.Any(g => ChapterPlanner.StateOf(g, current, record) == GroupState.Empty))
                    {
                        var replan = ChapterPlanner.BuildPlan(current, record, record.AppliedResult, video.RunTimeTicks, o, includeForeign: false);
                        if (replan.HasEffect)
                        {
                            if (Write(video, record, current, replan, record.AppliedResult))
                            {
                                summary.Reapplied++;
                                record.Message = "Re-applied after Emby removed it (" + replan.Summary() + ").";
                                current = _library.GetChapters(video.Id) ?? new List<ChapterEntry>();
                            }
                            else
                            {
                                summary.Errors++;
                            }
                        }
                    }

                    bool due = fileChanged || onlyIds != null || record.NextCheck == null || record.NextCheck <= now;
                    if (!due)
                    {
                        summary.SkippedNotDue++;
                        continue;
                    }

                    if (!o.OfferReplacements && record.Owned.Count == 0 && !ChapterPlanner.AnyWritableWithoutAsking(current, record, o))
                    {
                        // Everything this plugin could write already exists from another source: no lookup, no cost.
                        record.Status = ItemStatus.HasOwnData;
                        record.Message = "Already has its own " + string.Join(" and ", ChapterPlanner.EnabledGroups(o).Select(Group.Label)) + "; left as is.";
                        summary.SkippedHasOwnData++;
                        continue;
                    }

                    if (o.MaxLookupsPerRun > 0 && summary.Lookups >= o.MaxLookupsPerRun)
                    {
                        lookupsCapped = true;
                        summary.Deferred++;
                        continue;
                    }

                    if (o.AllowanceReserve > 0 && _api.LastUsage?.Remaining is long left && left <= o.AllowanceReserve)
                    {
                        summary.StoppedReason = "Stopped to keep " + o.AllowanceReserve + " requests of your ChapterDB allowance in reserve (set in the plugin's advanced settings).";
                        summary.Deferred += videos.Count - index;
                        break;
                    }

                    if (record.Hash == null)
                    {
                        try
                        {
                            record.Hash = _hash(video.Path);
                        }
                        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                        {
                            Fail(record, summary, "Couldn't read the file to fingerprint it: " + ex.Message);
                            record.NextCheck = now.AddDays(1);
                            continue;
                        }
                    }

                    var request = new MatchRequest
                    {
                        FileHash = record.Hash,
                        FileSize = video.Size,
                        DurationMs = video.RunTimeTicks.Value / TimeSpan.TicksPerMillisecond,
                        Title = video.Title,
                        IncludePending = o.IncludePending,
                        AllowApproximate = o.AllowApproximate,
                        Language = o.Language,
                    };

                    MatchOutcome outcome;
                    if (!answers.TryGetValue(request.DedupeKey, out outcome))
                    {
                        try
                        {
                            summary.Lookups++;
                            outcome = await _api.MatchAsync(request, ct).ConfigureAwait(false);
                            answers[request.DedupeKey] = outcome;
                        }
                        catch (ChapterDbAllowanceException ex)
                        {
                            summary.StoppedReason = ex.Message;
                            state.PausedUntil = ex.ResetsAt;
                            state.PausedReason = ex.Message;
                            summary.Deferred += videos.Count - index;
                            break;
                        }
                        catch (ChapterDbException ex)
                        {
                            // Wrong key, wrong address or ChapterDB down: every other item would fail the same way.
                            summary.StoppedReason = ex.Message;
                            summary.Errors++;
                            summary.Deferred += videos.Count - index - 1;
                            record.Message = ex.Message;
                            break;
                        }
                    }

                    record.LastChecked = now;
                    try
                    {
                        Handle(video, record, current, outcome, o, summary, now);
                    }
                    catch (Exception ex)
                    {
                        Fail(record, summary, "Couldn't update this item: " + ex.Message);
                        record.NextCheck = now.AddDays(1);
                    }

                    if (index % 25 == 24)
                    {
                        SaveProgress(state, summary, requestsBefore);
                    }
                }

                finished = true;
            }
            finally
            {
                if (!finished)
                {
                    // Cancelled or an unexpected error: keep what this run already did.
                    summary.StoppedReason = summary.StoppedReason ?? "The sync was cancelled or failed before it finished.";
                    summary.FinishedAt = _now();
                    try
                    {
                        SaveProgress(state, summary, requestsBefore);
                    }
                    catch (Exception ex)
                    {
                        _log?.Warn("Couldn't save the ChapterDB state: " + ex.Message);
                    }
                }
            }

            if (lookupsCapped && summary.StoppedReason == null)
            {
                summary.StoppedReason = "Reached the limit of " + o.MaxLookupsPerRun + " lookups for one run; " + summary.Deferred + " items continue on the next run.";
            }

            summary.FinishedAt = _now();
            SaveProgress(state, summary, requestsBefore);
            progress?.Report(100);
            _log?.Info(string.Format(CultureInfo.InvariantCulture,
                "Scan: {0} items, {1} lookups ({2} requests), {3} applied, {4} updated, {5} re-applied, {6} for review, {7} no match, {8} restored, {9} errors{10}",
                summary.Considered, summary.Lookups, summary.Requests, summary.Applied, summary.Updated, summary.Reapplied, summary.QueuedForReview,
                summary.NoMatch, summary.Restored, summary.Errors, summary.StoppedReason == null ? string.Empty : ". Stopped: " + summary.StoppedReason));
            return summary;
        }

        private void SaveProgress(PluginState state, RunSummary summary, int requestsBefore)
        {
            if (_api != null)
            {
                summary.Requests = _api.RequestsSent - requestsBefore;
                state.Usage = _api.LastUsage ?? state.Usage;
            }

            state.LastRun = summary;
            _store.Save(state);
        }

        private void Handle(LibraryVideo video, ItemRecord record, List<ChapterEntry> current, MatchOutcome outcome, SyncOptions o, RunSummary summary, DateTimeOffset now)
        {
            switch (outcome.Kind)
            {
                case MatchOutcomeKind.Conflict:
                    record.Status = ItemStatus.Error;
                    record.Message = "ChapterDB found conflicting identifiers for this title. Check the item's TMDB/TVDB/IMDb IDs in Emby.";
                    record.NextCheck = now.AddDays(o.ReviewRecheckDays);
                    summary.Errors++;
                    return;
                case MatchOutcomeKind.Rejected:
                    record.Status = ItemStatus.Error;
                    record.Message = "ChapterDB couldn't use this item's identifiers or runtime.";
                    record.NextCheck = now.AddDays(o.ReviewRecheckDays);
                    summary.Errors++;
                    return;
                case MatchOutcomeKind.NoMatch:
                    HandleNoMatch(video, record, current, outcome, o, summary, now);
                    return;
            }

            var result = outcome.Result;
            record.Misses = 0;
            string setKey = result.ChapterSetId + ":" + result.SourceRevision;
            if (record.DismissedKey == setKey)
            {
                record.Status = ItemStatus.Dismissed;
                record.Suggestion = null;
                record.Message = "You dismissed this ChapterDB match; a new revision will be offered again.";
                record.NextCheck = now.AddDays(o.ReviewRecheckDays);
                return;
            }

            bool auto = o.Mode == ApplyMode.FillEmptyExact && result.IsExactOrConfirmed;
            var safePlan = ChapterPlanner.BuildPlan(current, record, result, video.RunTimeTicks, o, includeForeign: false);
            bool applied = false;
            if (auto && safePlan.HasEffect)
            {
                bool update = safePlan.Changes.Any(c => c.Before == GroupState.Owned && !c.Unchanged);
                if (!Write(video, record, current, safePlan, result))
                {
                    summary.Errors++;
                    record.NextCheck = now.AddDays(1);
                    return;
                }

                applied = true;
                if (update)
                {
                    summary.Updated++;
                }
                else
                {
                    summary.Applied++;
                }

                record.Message = (update ? "Updated: " : "Added: ") + safePlan.Summary() + Notes(safePlan) + ".";
                current = _library.GetChapters(video.Id) ?? new List<ChapterEntry>();
            }

            // What's left needs the administrator: lower-confidence matches, or (when offered) replacements.
            var reviewPlan = ChapterPlanner.BuildPlan(current, record, result, video.RunTimeTicks, o, includeForeign: o.OfferReplacements);
            bool needsReview = reviewPlan.HasEffect && (!auto || reviewPlan.HasForeign);
            if (needsReview)
            {
                record.Suggestion = result;
                record.Status = ItemStatus.Review;
                record.Confidence = result.Confidence;
                record.Message = (applied ? record.Message + " " : string.Empty) + "Waiting for review: " + reviewPlan.Summary()
                    + " (" + ConfidenceLabel(result) + ")" + Notes(reviewPlan) + ".";
                record.NextCheck = now.AddDays(o.ReviewRecheckDays);
                summary.QueuedForReview++;
                return;
            }

            record.Suggestion = null;
            if (applied || record.Owned.Count > 0)
            {
                record.Status = ItemStatus.Applied;
                if (!applied)
                {
                    record.Message = "Up to date with ChapterDB.";
                }

                record.NextCheck = now.AddDays(o.AppliedRecheckDays);
                return;
            }

            record.Status = ItemStatus.HasOwnData;
            record.Message = "ChapterDB's set adds nothing this plugin is set to write" + Notes(safePlan) + ".";
            record.NextCheck = now.AddDays(o.AppliedRecheckDays);
        }

        private void HandleNoMatch(LibraryVideo video, ItemRecord record, List<ChapterEntry> current, MatchOutcome outcome, SyncOptions o, RunSummary summary, DateTimeOffset now)
        {
            record.Misses++;
            record.Suggestion = null;
            var schedule = o.MissScheduleDays != null && o.MissScheduleDays.Length > 0 ? o.MissScheduleDays : new[] { 7 };
            record.NextCheck = outcome.NextCheckSeconds is long secs
                ? now.AddSeconds(Math.Min(secs, 90L * 86400))
                : now.AddDays(schedule[Math.Min(record.Misses - 1, schedule.Length - 1)]);
            summary.NoMatch++;

            var ownedNow = record.Owned.Keys.Where(g => ChapterPlanner.StateOf(g, current, record) == GroupState.Owned).ToList();
            if (ownedNow.Count > 0 && o.RestoreOnRetraction && o.Mode != ApplyMode.ReviewEverything && record.Original != null && IsWithdrawal(outcome.Reason))
            {
                // ChapterDB withdrew what the plugin applied and nobody edited it since: put back what was there.
                _library.SaveChapters(video.Id, ChapterPlanner.RestoreGroups(current, record.Original, ownedNow));
                _log?.Info("ChapterDB withdrew the set for item " + video.Id + "; restored its previous chapters.");
                record.Owned.Clear();
                record.AppliedResult = null;
                record.Status = ItemStatus.Restored;
                record.Message = "ChapterDB withdrew the chapters applied earlier; the previous chapters were restored.";
                summary.Restored++;
                return;
            }

            if (record.Owned.Count == 0)
            {
                record.Status = ItemStatus.NoMatch;
                record.Message = "ChapterDB has no chapters for this file yet. Next check " + record.NextCheck.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".";
            }
        }

        /// <summary>
        /// Misses that mean the set is gone. Other reasons (unverified sets excluded by a setting, approximate
        /// matching off, a new conflicting release) say nothing about the chapters already applied, so they stay.
        /// Servers that send no reason only answer a miss when nothing matches at all.
        /// </summary>
        internal static bool IsWithdrawal(string reason)
            => string.IsNullOrEmpty(reason) || reason == "NO_CHAPTER_DATA" || reason == "RELEASE_NOT_FOUND"
               || reason == "TITLE_NOT_FOUND" || reason == "EPISODE_NOT_FOUND";

        private bool Write(LibraryVideo video, ItemRecord record, List<ChapterEntry> current, Plan plan, MatchResult result)
        {
            var merged = ChapterPlanner.Merge(current, plan);
            var before = ItemRecord.FromJson(JsonText.Parse(JsonText.Write(record.ToJson())));
            if (record.Original == null || plan.HasForeign)
            {
                // Backup before the first write, and again before an approved replacement of entries the
                // plugin didn't write (someone's edits), so restore brings back exactly what was replaced.
                record.Original = current.Select(e => e.Clone()).ToList();
            }

            foreach (var c in plan.Changes.Where(c => !c.Unchanged))
            {
                record.Owned[c.Group] = Digest.Of(c.Proposed);
            }

            record.AppliedResult = result;
            record.ChapterSetId = result.ChapterSetId;
            record.Revision = result.SourceRevision;
            record.Confidence = result.Confidence;
            record.AppliedAt = _now();
            record.Status = ItemStatus.Applied;

            try
            {
                // The backup and ownership reach disk before Emby's chapters change, so a crash in
                // between can't leave a changed item without its restore copy.
                _store.Journal(record);
                _library.SaveChapters(video.Id, merged);
            }
            catch (Exception ex)
            {
                record.Owned = before.Owned;
                record.AppliedResult = before.AppliedResult;
                record.ChapterSetId = before.ChapterSetId;
                record.Revision = before.Revision;
                record.Confidence = before.Confidence;
                record.AppliedAt = before.AppliedAt;
                record.Status = ItemStatus.Error;
                record.Message = "Emby refused to save chapters: " + ex.Message;
                _log?.Warn("Saving chapters for item " + video.Id + " failed: " + ex.Message);
                try
                {
                    _store.Journal(record); // a later line wins on replay, so a crash now can't resurrect the failed write
                }
                catch (Exception journalEx)
                {
                    _log?.Warn("Couldn't record the failed save for item " + video.Id + ": " + journalEx.Message);
                }

                return false;
            }

            return true;
        }

        private static void Fail(ItemRecord record, RunSummary summary, string message)
        {
            record.Status = ItemStatus.Error;
            record.Message = message;
            summary.Errors++;
        }

        private static string Notes(Plan plan)
        {
            var notes = new List<string>();
            if (plan.UnsupportedSegments > 0)
            {
                notes.Add(plan.UnsupportedSegments + " recap/preview segment(s) skipped (Emby has no marker for them)");
            }

            if (plan.DroppedPoints > 0)
            {
                notes.Add(plan.DroppedPoints + " invalid point(s) ignored");
            }

            return notes.Count == 0 ? string.Empty : "; " + string.Join("; ", notes);
        }

        public static string ConfidenceLabel(MatchResult r)
        {
            switch (r.Confidence)
            {
                case "exact": return "exact file match";
                case "confirmed_compatible": return "confirmed compatible release";
                case "high_confidence": return "likely match: same runtime";
                case "possible": return "possible match: similar runtime";
                default: return string.IsNullOrEmpty(r.Match) ? "match" : r.Match + " match";
            }
        }

        // ---------------- Administrator actions (review list, restore) ----------------

        public sealed class ActionResult
        {
            public bool Ok { get; set; }

            public string Message { get; set; }
        }

        /// <summary>Applies a waiting suggestion, including replacing the item's own entries: the administrator asked for it.</summary>
        public ActionResult ApplySuggestion(long id, SyncOptions o)
        {
            return WithState(state =>
            {
                if (!state.Items.TryGetValue(id, out var record) || record.Suggestion == null)
                {
                    return Result(false, "Nothing is waiting for review on this item.");
                }

                var video = _library.GetVideo(id);
                if (video == null)
                {
                    return Result(false, "The item is no longer in the library.");
                }

                var current = _library.GetChapters(id) ?? new List<ChapterEntry>();
                var plan = ChapterPlanner.BuildPlan(current, record, record.Suggestion, video.RunTimeTicks, o, includeForeign: true);
                if (!plan.HasEffect)
                {
                    record.Suggestion = null;
                    return Result(true, "Nothing to change.");
                }

                if (!Write(video, record, current, plan, record.Suggestion))
                {
                    return Result(false, record.Message);
                }

                record.Suggestion = null;
                record.Message = "Applied after review: " + plan.Summary() + ". The previous list is kept for restore.";
                record.NextCheck = _now().AddDays(o.AppliedRecheckDays);
                return Result(true, record.Message);
            });
        }

        public ActionResult Dismiss(long id)
        {
            return WithState(state =>
            {
                if (!state.Items.TryGetValue(id, out var record) || record.Suggestion == null)
                {
                    return Result(false, "Nothing is waiting for review on this item.");
                }

                record.DismissedKey = record.Suggestion.ChapterSetId + ":" + record.Suggestion.SourceRevision;
                record.Suggestion = null;
                record.Status = record.Owned.Count > 0 ? ItemStatus.Applied : ItemStatus.Dismissed;
                record.Message = "Dismissed; this match won't be offered again unless ChapterDB revises it.";
                return Result(true, record.Message);
            });
        }

        /// <summary>
        /// Puts back what the item had before the plugin wrote to it. Without <paramref name="force"/>, groups that
        /// were changed since the plugin wrote them are left alone (someone else edited them).
        /// </summary>
        public ActionResult Restore(long id, bool force)
        {
            return WithState(state => state.Items.TryGetValue(id, out var record) ? RestoreOne(record, force) : Result(false, "The plugin hasn't changed this item."));
        }

        public ActionResult RestoreAll(bool force)
        {
            return WithState(state =>
            {
                int restored = 0, skipped = 0;
                foreach (var record in state.Items.Values.Where(r => r.Owned.Count > 0).ToList())
                {
                    var r = RestoreOne(record, force);
                    if (r.Ok)
                    {
                        restored++;
                    }
                    else
                    {
                        skipped++;
                    }
                }

                return Result(true, "Restored " + restored + " item(s)" + (skipped > 0 ? "; " + skipped + " left as is because they were edited after the plugin wrote to them" : string.Empty) + ".");
            });
        }

        private ActionResult RestoreOne(ItemRecord record, bool force)
        {
            if (record.Owned.Count == 0 || record.Original == null)
            {
                return Result(false, "The plugin hasn't changed this item.");
            }

            var current = _library.GetChapters(record.Id);
            if (current == null)
            {
                return Result(false, "The item is no longer in the library.");
            }

            var groups = record.Owned.Keys.Where(g => force || ChapterPlanner.StateOf(g, current, record) == GroupState.Owned).ToList();
            if (groups.Count == 0)
            {
                return Result(false, "Changed since the plugin wrote to it; left as is (use a forced restore to put the original back anyway).");
            }

            _library.SaveChapters(record.Id, ChapterPlanner.RestoreGroups(current, record.Original, groups));
            foreach (var g in groups)
            {
                record.Owned.Remove(g);
            }

            if (record.Owned.Count == 0)
            {
                // Don't re-apply the same set on the next scan: the administrator chose to remove it.
                record.DismissedKey = record.ChapterSetId + ":" + record.Revision;
                record.AppliedResult = null;
                record.Original = null;
                record.Status = ItemStatus.Restored;
            }

            record.Message = "Restored the previous " + string.Join(" and ", groups.Select(Group.Label)) + ".";
            return Result(true, record.Message);
        }

        /// <summary>A text preview of what applying the waiting suggestion would do, for the review dialog.</summary>
        public string Preview(long id, SyncOptions o)
        {
            var state = _store.Load();
            if (!state.Items.TryGetValue(id, out var record) || record.Suggestion == null)
            {
                return "Nothing is waiting for review on this item.";
            }

            var video = _library.GetVideo(id);
            var current = _library.GetChapters(id) ?? new List<ChapterEntry>();
            var plan = ChapterPlanner.BuildPlan(current, record, record.Suggestion, video?.RunTimeTicks, o, includeForeign: true);
            var lines = new List<string>
            {
                (record.DisplayName ?? ("Item " + id)) + " - " + ConfidenceLabel(record.Suggestion) + ", ChapterDB set " + record.Suggestion.ChapterSetId + " rev " + record.Suggestion.SourceRevision,
            };
            foreach (var c in plan.Changes.Where(c => !c.Unchanged))
            {
                lines.Add(string.Empty);
                lines.Add(char.ToUpperInvariant(Group.Label(c.Group)[0]) + Group.Label(c.Group).Substring(1) + (c.Before == GroupState.Foreign ? " - REPLACES the item's current ones:" : c.Before == GroupState.Owned ? " - updates the plugin's earlier version:" : " - added (the item has none):"));
                if (c.Existing.Count > 0)
                {
                    lines.Add("  Now:      " + string.Join(", ", c.Existing.Select(Format)));
                }

                lines.Add("  Proposed: " + string.Join(", ", c.Proposed.Select(Format)));
            }

            if (plan.UnsupportedSegments > 0)
            {
                lines.Add(string.Empty);
                lines.Add(plan.UnsupportedSegments + " recap/preview segment(s) can't be stored in Emby and will be skipped.");
            }

            lines.Add(string.Empty);
            lines.Add("Entries of other kinds are kept. The current list is saved first, so you can restore it later.");
            return string.Join("\n", lines);
        }

        public static string Format(ChapterEntry e)
        {
            var t = TimeSpan.FromTicks(e.StartTicks);
            string time = t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture) : t.ToString(@"m\:ss", CultureInfo.InvariantCulture);
            return e.MarkerType == Marker.Chapter ? time + " " + e.Name : time + " [" + Marker.Describe(e.MarkerType) + "]";
        }

        private ActionResult WithState(Func<PluginState, ActionResult> action)
        {
            if (!RunLock.Wait(TimeSpan.FromSeconds(5)))
            {
                return new ActionResult { Ok = false, Message = "A ChapterDB sync is running. Try again when it has finished (see Scheduled Tasks)." };
            }

            try
            {
                var state = _store.Load();
                var result = action(state);
                _store.Save(state);
                return result;
            }
            finally
            {
                RunLock.Release();
            }
        }

        private static ActionResult Result(bool ok, string message) => new ActionResult { Ok = ok, Message = message };
    }
}
