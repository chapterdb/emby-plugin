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

        /// <summary>Reads the allowance without using it (GET /v1/keys/current has no cost).</summary>
        Task<UsageSnapshot> RefreshUsageAsync(CancellationToken ct);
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

        /// <summary>
        /// Runs a scan. <paramref name="onlyIds"/> limits it to some items and ignores their schedule ("Check now").
        /// <paramref name="ignorePacing"/> (the "sync now without daily pacing" button) skips today's share and the
        /// per-run cap; the monthly budget, the reserve and ChapterDB's own limits still apply.
        /// </summary>
        public async Task<RunSummary> RunAsync(SyncOptions o, IProgress<double> progress, CancellationToken ct, ICollection<long> onlyIds = null, bool ignorePacing = false)
        {
            if (!await RunLock.WaitAsync(0, ct).ConfigureAwait(false))
            {
                return new RunSummary { StartedAt = _now(), FinishedAt = _now(), StoppedReason = "Another ChapterDB scan is already running." };
            }

            try
            {
                return await RunCoreAsync(o, progress, ct, onlyIds, ignorePacing || onlyIds != null).ConfigureAwait(false);
            }
            finally
            {
                RunLock.Release();
            }
        }

        private sealed class Candidate
        {
            public LibraryVideo Video;
            public ItemRecord Record;
            public List<ChapterEntry> Current;
            public bool FileChanged;
            public int Priority;
        }

        /// <summary>Lookup order: new or changed files first (newest first), then misses that are due, then
        /// items waiting for review, then re-checks of items that already have ChapterDB data.</summary>
        private static int PriorityOf(ItemRecord r, bool fileChanged)
        {
            if (fileChanged || r.LastChecked == null)
            {
                return 0;
            }

            if (r.Owned.Count > 0 || r.Status == ItemStatus.Applied || r.Status == ItemStatus.HasOwnData)
            {
                return 3;
            }

            return r.Status == ItemStatus.Review || r.Status == ItemStatus.Dismissed ? 2 : 1;
        }

        private async Task<RunSummary> RunCoreAsync(SyncOptions o, IProgress<double> progress, CancellationToken ct, ICollection<long> onlyIds, bool manual)
        {
            var state = _store.Load();
            var now = _now();
            var summary = new RunSummary { StartedAt = now, DryRun = o.Mode == ApplyMode.ReviewEverything, IgnoredPacing = manual };
            int requestsBefore = _api?.RequestsSent ?? 0;

            if (state.PausedUntil is DateTimeOffset until && until > now && !manual)
            {
                // The allowance ran out earlier. Ask ChapterDB (free) whether it has been reset or raised since.
                UsageSnapshot probe = null;
                try
                {
                    probe = await ProbeAsync(ct).ConfigureAwait(false);
                }
                catch (ChapterDbException)
                {
                    // Still used up (or ChapterDB can't be reached): stay paused.
                }

                if (!(probe?.Remaining is long left) || left <= Math.Max(0, o.AllowanceReserve))
                {
                    summary.StoppedReason = state.PausedReason ?? "Paused until the ChapterDB allowance resets.";
                    summary.FinishedAt = _now();
                    return summary; // not recorded as the last run: the paused reason is already on the page
                }
            }

            state.PausedUntil = null;
            state.PausedReason = null;
            state.PruneCache(now);

            var videos = onlyIds == null
                ? _library.GetVideos(o).ToList()
                : onlyIds.Select(_library.GetVideo).Where(v => v != null).ToList();
            var answers = new Dictionary<string, MatchOutcome>();
            var seenFiles = new HashSet<string>(StringComparer.Ordinal);
            var queue = new List<Candidate>();
            bool finished = false;
            try
            {
                // Phase 1: everything that needs no lookup. Reading chapters and the local state is free.
                for (int index = 0; index < videos.Count; index++)
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Report(videos.Count == 0 ? 50 : 50.0 * index / videos.Count);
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

                    seenFiles.Add(FileKey(video));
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
                        Settle(record, current);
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
                            if (Write(video, record, current, replan, record.AppliedResult, "Re-applied"))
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

                    queue.Add(new Candidate { Video = video, Record = record, Current = current, FileChanged = fileChanged, Priority = PriorityOf(record, fileChanged) });
                }

                if (onlyIds == null)
                {
                    // Forget fingerprints of files that are no longer in the library.
                    foreach (var k in state.FileHashes.Keys.Where(k => !seenFiles.Contains(k)).ToList())
                    {
                        state.FileHashes.Remove(k);
                    }
                }

                queue = queue.OrderBy(c => c.Priority)
                    .ThenBy(c => c.Priority == 0 ? -c.Video.Id : (c.Record.NextCheck ?? DateTimeOffset.MinValue).UtcTicks)
                    .ToList();

                // Phase 2: lookups, most useful first, within this run's share of the allowance.
                RunBudget budget = null;
                UsageSnapshot probed = null;
                int cap = int.MaxValue;
                if (queue.Count > 0)
                {
                    try
                    {
                        probed = await ProbeAsync(ct).ConfigureAwait(false);
                    }
                    catch (ChapterDbAllowanceException ex)
                    {
                        NoteUpgrade(summary, ex);
                        summary.StoppedReason = ex.Message;
                        state.PausedUntil = ex.ResetsAt ?? now.AddDays(1);
                        state.PausedReason = ex.Message;
                        summary.Deferred += queue.Count;
                        queue.Clear();
                    }
                    catch (ChapterDbException ex)
                    {
                        // Wrong key, wrong address or ChapterDB down: no lookup would work either.
                        summary.StoppedReason = ex.Message;
                        summary.Errors++;
                        summary.Deferred += queue.Count;
                        queue.Clear();
                    }
                }

                if (queue.Count > 0)
                {
                    var usage = probed ?? state.Usage;
                    budget = Pacing.Compute(state.Budget, o, usage, now, manual, queue.Count);
                    summary.LookupBudget = budget.Lookups;
                    summary.BudgetLimitedBy = budget.LimitedBy;
                    if (budget.Lookups is int allowed)
                    {
                        cap = allowed;
                    }

                    if (!manual && o.MaxLookupsPerRun > 0 && o.MaxLookupsPerRun < cap)
                    {
                        cap = o.MaxLookupsPerRun;
                        summary.LookupBudget = cap;
                        summary.BudgetLimitedBy = "the limit of " + o.MaxLookupsPerRun + " lookups per run";
                    }
                }

                int sinceSave = 0;
                var saveClock = System.Diagnostics.Stopwatch.StartNew();
                for (int index = 0; index < queue.Count; index++)
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Report(50 + 50.0 * index / queue.Count);
                    var c = queue[index];
                    var video = c.Video;
                    var record = c.Record;
                    bool canLookUp = summary.Lookups < cap;

                    if (record.Hash == null)
                    {
                        string fileKey = FileKey(video);
                        if (state.FileHashes.TryGetValue(fileKey, out var known))
                        {
                            record.Hash = known;
                        }
                        else if (canLookUp || state.Cache.Count > 0)
                        {
                            try
                            {
                                record.Hash = _hash(video.Path);
                                state.FileHashes[fileKey] = record.Hash;
                            }
                            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                            {
                                Fail(record, summary, "Couldn't read the file to fingerprint it: " + ex.Message);
                                record.NextCheck = now.AddDays(1);
                                continue;
                            }
                        }
                        else
                        {
                            Defer(record, summary, budget);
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

                    string key = request.DedupeKey;
                    MatchOutcome outcome;
                    bool fresh = false;
                    if (answers.TryGetValue(key, out outcome))
                    {
                        summary.CacheHits++;
                    }
                    else if (onlyIds == null && state.Cache.TryGetValue(key, out var saved) && saved.Expires > now)
                    {
                        outcome = saved.ToOutcome();
                        answers[key] = outcome;
                        summary.CacheHits++;
                    }
                    else
                    {
                        if (!canLookUp)
                        {
                            Defer(record, summary, budget);
                            continue;
                        }

                        if (o.AllowanceReserve > 0 && _api.LastUsage?.Remaining is long left && left <= o.AllowanceReserve)
                        {
                            summary.StoppedReason = "Stopped to keep " + o.AllowanceReserve + " requests of your ChapterDB allowance in reserve (set in the plugin's advanced settings).";
                            summary.Deferred += queue.Count - index;
                            break;
                        }

                        try
                        {
                            summary.Lookups++;
                            Pacing.Record(state.Budget);
                            _store.JournalBudget(state.Budget); // counted before it's spent: a crash can only over-count
                            outcome = await _api.MatchAsync(request, ct).ConfigureAwait(false);
                            answers[key] = outcome;
                            fresh = true;
                        }
                        catch (ChapterDbAllowanceException ex)
                        {
                            NoteUpgrade(summary, ex);
                            summary.StoppedReason = ex.Message;
                            state.PausedUntil = ex.ResetsAt ?? now.AddDays(1);
                            state.PausedReason = ex.Message;
                            summary.Deferred += queue.Count - index;
                            break;
                        }
                        catch (ChapterDbException ex)
                        {
                            // Wrong key, wrong address or ChapterDB down: every other item would fail the same way.
                            summary.StoppedReason = ex.Message;
                            summary.Errors++;
                            summary.Deferred += queue.Count - index - 1;
                            record.Message = ex.Message;
                            break;
                        }
                    }

                    record.LastChecked = now;
                    int writesBefore = summary.Applied + summary.Updated + summary.Restored;
                    try
                    {
                        Handle(video, record, c.Current, outcome, o, summary, now);
                        if (fresh || summary.Applied + summary.Updated + summary.Restored != writesBefore)
                        {
                            // With its schedule and the lookup count, so a crash doesn't repeat this lookup or
                            // forget it was spent.
                            _store.Journal(record, fresh ? state.Budget : null);
                        }
                    }
                    catch (Exception ex)
                    {
                        Fail(record, summary, "Couldn't update this item: " + ex.Message);
                        record.NextCheck = now.AddDays(1);
                    }

                    if (fresh && (outcome.Kind == MatchOutcomeKind.Found || outcome.Kind == MatchOutcomeKind.NoMatch))
                    {
                        // Other items with the same file reuse this answer until it is due for a re-check.
                        var expires = record.NextCheck ?? now.AddDays(1);
                        state.Cache[key] = new CachedAnswer
                        {
                            Kind = outcome.Kind, Result = outcome.Result, NextCheckSeconds = outcome.NextCheckSeconds,
                            Reason = outcome.Reason, FetchedAt = now, Expires = expires > now ? expires : now.AddDays(1),
                        };
                    }

                    if (fresh && ++sinceSave >= 50 && saveClock.Elapsed >= TimeSpan.FromSeconds(10))
                    {
                        // Writes are journaled as they happen; this keeps the schedule and saved answers, so a crash
                        // repeats only the last few dozen lookups.
                        SaveProgress(state, summary, requestsBefore);
                        sinceSave = 0;
                        saveClock.Restart();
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

            if (summary.Deferred > 0 && summary.StoppedReason == null)
            {
                summary.StoppedReason = "Used this run's share of lookups (" + summary.BudgetLimitedBy + "); "
                    + summary.Deferred + " item(s) wait for the next runs, newest and unmatched first.";
            }

            summary.FinishedAt = _now();
            SaveProgress(state, summary, requestsBefore);
            progress?.Report(100);
            _log?.Info(string.Format(CultureInfo.InvariantCulture,
                "Scan: {0} items, {1} lookups ({2} requests, {11} answered from saved results), {3} applied, {4} updated, {5} re-applied, {6} for review, {7} no match, {8} restored, {9} errors{10}",
                summary.Considered, summary.Lookups, summary.Requests, summary.Applied, summary.Updated, summary.Reapplied, summary.QueuedForReview,
                summary.NoMatch, summary.Restored, summary.Errors, summary.StoppedReason == null ? string.Empty : ". Stopped: " + summary.StoppedReason,
                summary.CacheHits));
            return summary;
        }

        private static string FileKey(LibraryVideo v)
            => (v.Path ?? string.Empty) + "|" + v.Size.ToString(CultureInfo.InvariantCulture) + "|" + v.DateModifiedTicks.ToString(CultureInfo.InvariantCulture);

        /// <summary>The server's upgrade offer for the limit that stopped this run: kept for the Status tab and logged once.</summary>
        private void NoteUpgrade(RunSummary summary, ChapterDbAllowanceException ex)
        {
            if (ex.Upgrade == null || summary.Upgrade != null)
            {
                return;
            }

            summary.Upgrade = ex.Upgrade;
            _log?.Info("ChapterDB: " + ex.Upgrade.Message);
        }

        private static void Defer(ItemRecord record, RunSummary summary, RunBudget budget)
        {
            summary.Deferred++;
            if (record.Status == ItemStatus.New)
            {
                record.Message = "Queued: waits for the next run's share of lookups" + (budget?.LimitedBy == null ? "." : " (" + budget.LimitedBy + ").");
            }
        }

        /// <summary>
        /// Asks ChapterDB how much allowance is left; GET /v1/keys/current doesn't count against it. ChapterDB's own
        /// errors (bad key, used up, unreachable) are passed on, since every lookup would fail the same way.
        /// </summary>
        private async Task<UsageSnapshot> ProbeAsync(CancellationToken ct)
        {
            if (_api == null)
            {
                return null;
            }

            try
            {
                return await _api.RefreshUsageAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException || ex is ChapterDbException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log?.Warn("Couldn't read the ChapterDB allowance before the scan: " + ex.Message);
                return null;
            }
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

            // Automatic writes: exact or confirmed matches, into groups the item has none of. A new revision of the set
            // the plugin already applied also updates its own, unedited entries when it is a verified correction and
            // automatic corrections are on. Everything else (a different set, an unverified or approximate
            // correction, entries someone edited since) waits for the administrator.
            bool exact = result.IsExactOrConfirmed;
            bool differentSet = record.Owned.Count > 0 && record.ChapterSetId != result.ChapterSetId;
            bool newRevision = record.Owned.Count > 0 && (differentSet || record.Revision != result.SourceRevision);
            bool auto = o.Mode == ApplyMode.FillEmptyExact && exact && !differentSet;
            bool correctionOk = auto && o.AutoCorrections && result.SetStatus == "verified";
            var safePlan = ChapterPlanner.BuildPlan(current, record, result, video.RunTimeTicks, o, includeForeign: false, includeOwned: correctionOk);
            bool applied = false;
            if (auto && safePlan.HasEffect)
            {
                bool update = safePlan.Changes.Any(c => c.Before == GroupState.Owned && !c.Unchanged);
                if (!Write(video, record, current, safePlan, result, update ? "Corrected" : "Added"))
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

                record.Message = (update ? "Corrected to ChapterDB revision " + result.SourceRevision + ": " : "Added: ") + safePlan.Summary() + Notes(safePlan) + ".";
                current = _library.GetChapters(video.Id) ?? new List<ChapterEntry>();
            }

            // What's left needs the administrator: lower-confidence matches, corrections that can't be applied on
            // their own, entries edited after the plugin wrote them (only when ChapterDB has something new for
            // them) and, when offered, replacements of the item's own entries.
            var edited = newRevision ? ChapterPlanner.EditedGroups(current, record) : new List<string>();
            var reviewPlan = ChapterPlanner.BuildPlan(current, record, result, video.RunTimeTicks, o, includeForeign: o.OfferReplacements, includeOwned: true, foreignGroups: edited);
            if (reviewPlan.HasEffect)
            {
                record.Suggestion = result;
                record.Status = ItemStatus.Review;
                record.Confidence = result.Confidence;
                string why = edited.Any(g => reviewPlan.Changes.Any(c => c.Group == g && !c.Unchanged))
                    ? "ChapterDB revised entries you edited"
                    : differentSet ? "ChapterDB now matches a different chapter set"
                    : newRevision && reviewPlan.Changes.Any(c => c.Before == GroupState.Owned && !c.Unchanged) ? (o.AutoCorrections ? "correction that isn't verified or exact" : "automatic corrections are off")
                    : ConfidenceLabel(result);
                record.Message = (applied ? record.Message + " " : string.Empty) + "Waiting for review: " + reviewPlan.Summary()
                    + " (" + why + ")" + Notes(reviewPlan) + ".";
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

                record.NextCheck = NextAppliedCheck(outcome, o, now);
                return;
            }

            record.Status = ItemStatus.HasOwnData;
            record.Message = "ChapterDB's set adds nothing this plugin is set to write" + Notes(safePlan) + ".";
            record.NextCheck = NextAppliedCheck(outcome, o, now);
        }

        /// <summary>The server's Next-Check hint, if any, kept between 1 day and the configured re-check interval.</summary>
        private static DateTimeOffset NextAppliedCheck(MatchOutcome outcome, SyncOptions o, DateTimeOffset now)
        {
            var max = TimeSpan.FromDays(Math.Max(1, o.AppliedRecheckDays));
            if (outcome.NextCheckSeconds is long secs && secs > 0)
            {
                var hint = TimeSpan.FromSeconds(Math.Min(secs, (long)max.TotalSeconds));
                return now + (hint < TimeSpan.FromDays(1) ? TimeSpan.FromDays(1) : hint);
            }

            return now + max;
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
                var restored = ChapterPlanner.RestoreGroups(current, record.Original, ownedNow);
                var entry = Snapshot(record, current, "Withdrawn", ownedNow, "ChapterDB withdrew the set; previous entries restored");
                if (!Commit(record, video.Id, restored, entry, () =>
                {
                    foreach (var g in ownedNow)
                    {
                        record.Owned.Remove(g);
                    }

                    if (record.Owned.Count == 0)
                    {
                        record.AppliedResult = null;
                    }

                    record.Status = ItemStatus.Restored;
                    record.Message = "ChapterDB withdrew the chapters applied earlier; the previous chapters were restored.";
                }))
                {
                    summary.Errors++;
                    return;
                }

                _log?.Info("ChapterDB withdrew the set for item " + video.Id + "; restored its previous chapters.");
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

        private bool Write(LibraryVideo video, ItemRecord record, List<ChapterEntry> current, Plan plan, MatchResult result, string action)
        {
            var merged = ChapterPlanner.Merge(current, plan);
            var changed = plan.Changes.Where(c => !c.Unchanged).ToList();
            var entry = Snapshot(record, current, action, changed.Select(c => c.Group).ToList(), plan.Summary());
            entry.SetId = result.ChapterSetId;
            entry.Revision = result.SourceRevision;
            return Commit(record, video.Id, merged, entry, () =>
            {
                if (record.Original == null)
                {
                    // The item's list before the plugin's first write: "Restore original" always goes back to this.
                    // Later changes are undone step by step from the history.
                    record.Original = current.Select(e => e.Clone()).ToList();
                }
                else
                {
                    // An approved replacement of entries the plugin didn't write (someone's edits since): those
                    // groups' originals become what was replaced, so restore brings the edits back, not older ones.
                    var replaced = changed.Where(ch => ch.Before == GroupState.Foreign).Select(ch => ch.Group).ToList();
                    if (replaced.Count > 0)
                    {
                        record.Original = ChapterPlanner.RestoreGroups(record.Original, current, replaced);
                    }
                }

                foreach (var c in changed)
                {
                    record.Owned[c.Group] = Digest.Of(c.Proposed);
                }

                record.AppliedResult = result;
                record.ChapterSetId = result.ChapterSetId;
                record.Revision = result.SourceRevision;
                record.Confidence = result.Confidence;
                record.AppliedAt = _now();
                record.Status = ItemStatus.Applied;
            });
        }

        private HistoryEntry Snapshot(ItemRecord record, List<ChapterEntry> current, string action, List<string> groups, string summary) => new HistoryEntry
        {
            At = _now(),
            Action = action,
            SetId = record.ChapterSetId,
            Revision = record.Revision,
            Summary = summary,
            Groups = groups,
            Before = current.Select(e => e.Clone()).ToList(),
            OwnedBefore = new Dictionary<string, string>(record.Owned),
            SetIdBefore = record.ChapterSetId,
            RevisionBefore = record.Revision,
            AppliedBefore = record.AppliedResult,
        };

        /// <summary>
        /// Finishes a write that a crash interrupted: if Emby's list holds what the write was to leave, it went
        /// through; otherwise Emby never saved it, so the record goes back to how it was and the item is handled
        /// again as if the write never started.
        /// </summary>
        internal static void Settle(ItemRecord record, IList<ChapterEntry> current)
        {
            if (record?.PendingBefore == null || current == null)
            {
                return;
            }

            Func<Dictionary<string, string>, bool> holds = d => d != null && d.Count > 0
                && d.All(kv => kv.Value == Digest.Of(current.Where(e => Group.Of(e.MarkerType) == kv.Key)));
            bool neverSaved = !holds(record.PendingAfter) && holds(record.PendingFrom);
            var before = record.PendingBefore;
            record.PendingBefore = null;
            record.PendingAfter = null;
            record.PendingFrom = null;
            if (neverSaved)
            {
                record.CopyFrom(before);
            }

            // Otherwise the write went through (Emby has what it wrote, or something edited since): keep its
            // backup, history and ownership; an edit since shows up as usual when the plugin compares digests.
        }

        /// <summary>
        /// Applies <paramref name="change"/> to the record, journals it (with its history entry) and only then changes
        /// Emby's list, so a crash in between can't leave a changed item without its backup. If Emby refuses the
        /// save, the record goes back to what it was and that is journaled too.
        /// </summary>
        private bool Commit(ItemRecord record, long id, List<ChapterEntry> after, HistoryEntry entry, Action change)
        {
            Action save = () => _library.SaveChapters(id, after);
            foreach (var g in entry.Groups)
            {
                entry.AfterDigests[g] = Digest.Of(after.Where(e => Group.Of(e.MarkerType) == g));
            }

            var before = ItemRecord.FromJson(JsonText.Parse(JsonText.Write(record.ToJson())));
            change();
            record.AddHistory(entry);
            try
            {
                record.PendingBefore = before;
                record.PendingAfter = new Dictionary<string, string>(entry.AfterDigests);
                record.PendingFrom = entry.Groups.ToDictionary(g => g, g => Digest.Of(entry.Before.Where(e => Group.Of(e.MarkerType) == g)));
                _store.Journal(record);
                save();
                record.PendingBefore = null; // saved: a crash from here on finds Emby's list matching, so nothing to settle
                record.PendingAfter = null;
                record.PendingFrom = null;
            }
            catch (Exception ex)
            {
                record.PendingBefore = null;
                record.PendingAfter = null;
                record.PendingFrom = null;
                record.Owned = before.Owned;
                record.Original = before.Original;
                record.AppliedResult = before.AppliedResult;
                record.ChapterSetId = before.ChapterSetId;
                record.Revision = before.Revision;
                record.Confidence = before.Confidence;
                record.AppliedAt = before.AppliedAt;
                record.DismissedKey = before.DismissedKey;
                record.History = before.History;
                record.Status = ItemStatus.Error;
                record.Message = "Emby refused to save chapters: " + ex.Message;
                _log?.Warn("Saving chapters for item " + record.Id + " failed: " + ex.Message);
                try
                {
                    _store.Journal(record); // a later line wins on replay, so a crash now can't resurrect the failed write
                }
                catch (Exception journalEx)
                {
                    _log?.Warn("Couldn't record the failed save for item " + record.Id + ": " + journalEx.Message);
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
                Settle(record, current);
                var plan = ReviewPlan(current, record, record.Suggestion, video.RunTimeTicks, o);
                if (!plan.HasEffect)
                {
                    record.Suggestion = null;
                    return Result(true, "Nothing to change.");
                }

                if (!Write(video, record, current, plan, record.Suggestion, "Approved"))
                {
                    return Result(false, record.Message);
                }

                record.Suggestion = null;
                record.Message = "Applied after review: " + plan.Summary() + ". You can undo it from the item's history.";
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
            var current = _library.GetChapters(record.Id);
            if (current == null)
            {
                return Result(false, "The item is no longer in the library.");
            }

            Settle(record, current);
            if (record.Owned.Count == 0 || record.Original == null)
            {
                return Result(false, "The plugin hasn't changed this item.");
            }

            var groups = record.Owned.Keys.Where(g => force || ChapterPlanner.StateOf(g, current, record) == GroupState.Owned).ToList();
            if (groups.Count == 0)
            {
                return Result(false, "Changed since the plugin wrote to it; left as is (use a forced restore to put the original back anyway).");
            }

            var restored = ChapterPlanner.RestoreGroups(current, record.Original, groups);
            var entry = Snapshot(record, current, "Restored", groups, "Original " + string.Join(" and ", groups.Select(Group.Label)) + " put back");
            bool ok = Commit(record, record.Id, restored, entry, () =>
            {
                foreach (var g in groups)
                {
                    record.Owned.Remove(g);
                }

                if (record.Owned.Count == 0)
                {
                    // Don't re-apply the same set on the next scan: the administrator chose to remove it.
                    record.DismissedKey = record.ChapterSetId + ":" + record.Revision;
                    record.AppliedResult = null;
                    record.Status = ItemStatus.Restored; // Original stays: it is still the pre-plugin list, and undo may need it
                }

                record.Message = "Restored the original " + string.Join(" and ", groups.Select(Group.Label)) + ".";
            });
            return Result(ok, record.Message);
        }

        /// <summary>
        /// Undoes the plugin's most recent change to the item that hasn't been undone yet: the groups it changed go back
        /// to exactly what they were just before it (including someone's edits an approved replacement overwrote).
        /// Without <paramref name="force"/>, groups changed again since are left alone.
        /// </summary>
        public ActionResult Undo(long id, bool force)
        {
            return WithState(state =>
            {
                if (!state.Items.TryGetValue(id, out var record))
                {
                    return Result(false, "The plugin hasn't changed this item.");
                }

                var current = _library.GetChapters(id);
                if (current == null)
                {
                    return Result(false, "The item is no longer in the library.");
                }

                Settle(record, current);
                var last = record.History.LastOrDefault(h => !h.Reverted && h.Action != "Undone");
                if (last == null)
                {
                    return Result(false, "Nothing to undo.");
                }

                bool changedSince = last.Groups.Any(g => last.AfterDigests.TryGetValue(g, out var d)
                    ? d != Digest.Of(current.Where(e => Group.Of(e.MarkerType) == g))
                    : ChapterPlanner.StateOf(g, current, record) == GroupState.Foreign);
                if (!force && changedSince)
                {
                    return Result(false, "Changed since the plugin's last change; left as is (use a forced undo to go back anyway).");
                }

                var back = ChapterPlanner.RestoreGroups(current, last.Before, last.Groups);
                var entry = Snapshot(record, current, "Undone", last.Groups, "Undid: " + last.Action + " " + last.Summary);
                bool ok = Commit(record, id, back, entry, () =>
                {
                    last.Reverted = true;
                    foreach (var g in last.Groups)
                    {
                        if (last.OwnedBefore.TryGetValue(g, out var d))
                        {
                            record.Owned[g] = d;
                        }
                        else
                        {
                            record.Owned.Remove(g);
                        }
                    }

                    // Undoing a write: don't apply that revision again on the next scan (a newer one is offered normally).
                    // Undoing a restore or withdrawal: the plugin's entries are back, so it may keep them up to date again.
                    record.DismissedKey = last.IsWrite ? last.SetId + ":" + last.Revision : null;
                    record.AppliedResult = last.AppliedBefore;
                    record.ChapterSetId = last.SetIdBefore;
                    record.Revision = last.RevisionBefore;
                    record.Suggestion = null;
                    if (record.Owned.Count == 0)
                    {
                        record.AppliedResult = null;
                        record.Status = ItemStatus.Restored;
                    }
                    else
                    {
                        record.Status = ItemStatus.Applied;
                    }

                    record.Message = "Undid the change of " + last.At.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " UTC (" + last.Action.ToLowerInvariant() + ").";
                });
                return Result(ok, record.Message);
            });
        }

        /// <summary>The item's change history, newest first, for the history dialog.</summary>
        public List<HistoryEntry> History(long id)
        {
            var state = _store.Load();
            return state.Items.TryGetValue(id, out var r) ? Enumerable.Reverse(r.History).ToList() : new List<HistoryEntry>();
        }

        private static Plan ReviewPlan(List<ChapterEntry> current, ItemRecord record, MatchResult suggestion, long? runTimeTicks, SyncOptions o)
            => ChapterPlanner.BuildPlan(current, record, suggestion, runTimeTicks, o, includeForeign: o.OfferReplacements, includeOwned: true,
                foreignGroups: ChapterPlanner.EditedGroups(current, record));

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
            Settle(record, current);
            var plan = ReviewPlan(current, record, record.Suggestion, video?.RunTimeTicks, o);
            var lines = new List<string>
            {
                (record.DisplayName ?? ("Item " + id)) + " - " + ConfidenceLabel(record.Suggestion) + ", ChapterDB set " + record.Suggestion.ChapterSetId + " rev " + record.Suggestion.SourceRevision,
            };
            foreach (var c in plan.Changes.Where(c => !c.Unchanged))
            {
                lines.Add(string.Empty);
                lines.Add(char.ToUpperInvariant(Group.Label(c.Group)[0]) + Group.Label(c.Group).Substring(1) + (c.Before == GroupState.Foreign && record.Owned.ContainsKey(c.Group) ? " - REPLACES your edits of the plugin's earlier version:" : c.Before == GroupState.Foreign ? " - REPLACES the item's current ones:" : c.Before == GroupState.Owned ? " - updates the plugin's earlier version:" : " - added (the item has none):"));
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
            lines.Add("Entries of other kinds are kept. The current list is saved in the item's history first, so you can undo this later.");
            return string.Join("\n", lines);
        }

        public static string Format(ChapterEntry e)
        {
            var t = TimeSpan.FromTicks(e.StartTicks);
            string time = t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture) : t.ToString(@"m\:ss", CultureInfo.InvariantCulture);
            return e.MarkerType == Marker.Chapter ? time + " " + e.Name : time + " [" + Marker.Describe(e.MarkerType) + "]";
        }

        /// <summary>Adds to the lifetime request counter under the same lock as syncs and admin actions.</summary>
        public void AddLifetimeRequests(int count)
        {
            if (count > 0)
            {
                WithState(state =>
                {
                    state.LifetimeRequests += count;
                    return Result(true, string.Empty);
                });
            }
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
