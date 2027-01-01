using ChapterDB.Emby.Core.Api;
using ChapterDB.Emby.Core.Sync;
using Xunit;

namespace ChapterDB.Emby.Core.Tests;

/// <summary>Allowance pacing, saved answers, lookup order, automatic corrections and undo.</summary>
[Collection("engine")] // one sync per process (static run lock): never run these in parallel
public sealed class BudgetTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cdb-emby-budget-" + Guid.NewGuid().ToString("n"));
    private readonly FakeLibrary _lib = new();
    private readonly FakeApi _api = new();
    private DateTimeOffset _now = new(2027, 1, 1, 3, 0, 0, TimeSpan.Zero);
    private readonly StateStore _store;
    private int _hashReads;

    public BudgetTests()
    {
        Directory.CreateDirectory(_dir);
        _store = new StateStore(Path.Combine(_dir, "state.json"));
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private SyncEngine Engine() => new(_lib, _api, _store, new ListLog(), () => _now, path => { _hashReads++; return "hash-" + path; });

    private static SyncOptions Opts(Action<SyncOptions>? f = null)
    {
        var o = new SyncOptions { WriteIntroMarkers = false, WriteCreditsMarkers = false };
        f?.Invoke(o);
        return o;
    }

    private static readonly DateTimeOffset Reset = new(2027, 2, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>An account with a monthly allowance; answers carry the rate headers like ChapterDB's.</summary>
    private void Allowance(long remaining, Func<MatchRequest, MatchOutcome> answer)
    {
        _api.LastUsage = new UsageSnapshot { Limit = 500, Remaining = remaining, ResetsAt = Reset, Window = "month" };
        _api.Responder = r =>
        {
            if (_api.LastUsage!.Remaining <= 0)
            {
                throw new ChapterDbAllowanceException("month", Reset, "Monthly API allowance used up");
            }

            _api.LastUsage = new UsageSnapshot { Limit = 500, Remaining = _api.LastUsage.Remaining - 1, ResetsAt = Reset, Window = "month" };
            return answer(r);
        };
    }

    [Fact]
    public async Task FreeAllowanceIsSpreadOverTheMonthInsteadOfUsedInOneNight()
    {
        for (int i = 1; i <= 2000; i++)
        {
            _lib.Add(i, tmdb: i);
        }

        Allowance(500, _ => Sets.Miss());
        var s = await Engine().RunAsync(Opts(), null, default);

        Assert.Equal(17, s.Lookups); // ceil(500 / 31 days left)
        Assert.Contains("today's share", s.StoppedReason);
        Assert.Equal(2000 - 17, s.Deferred);
        Assert.Equal(1, _api.Probes); // one free allowance check per run

        // A second run the same day doesn't spend more.
        var again = await Engine().RunAsync(Opts(), null, default);
        Assert.Equal(0, again.Lookups);

        _now = _now.AddDays(1);
        var next = await Engine().RunAsync(Opts(), null, default);
        Assert.Equal(17, next.Lookups); // ceil(483 / 30)
    }

    [Fact]
    public async Task SmallLibraryIsCheckedInOneNightWhenItFitsInAFifthOfTheAllowance()
    {
        for (int i = 1; i <= 100; i++)
        {
            _lib.Add(i, tmdb: i);
        }

        Allowance(500, _ => Sets.Miss());
        var s = await Engine().RunAsync(Opts(), null, default);
        Assert.Equal(100, s.Lookups);
        Assert.Equal(0, s.Deferred);
    }

    [Fact]
    public async Task HourlyRunsCantDrainTheAllowanceInOneDay()
    {
        Allowance(500, _ => Sets.Miss());
        long id = 1;
        int total = 0;
        for (int hour = 0; hour < 20; hour++)
        {
            for (int j = 0; j < 60; j++, id++)
            {
                _lib.Add(id, tmdb: (int)id); // 60 new files every hour
            }

            total += (await Engine().RunAsync(Opts(), null, default)).Lookups;
            _now = _now.AddMinutes(50);
        }

        Assert.True(total <= 100, "used " + total); // at most a fifth of the morning's 500
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedAllowanceCheckMeansNoLookupsAndKeepsThisMonthsCount(bool usedUp)
    {
        for (int i = 1; i <= 10; i++)
        {
            _lib.Add(i, tmdb: i);
        }

        Allowance(500, _ => Sets.Miss());
        await Engine().RunAsync(Opts(o => o.MaxLookupsPerRun = 4), null, default);
        Assert.Equal(4, _store.Load().Budget.UsedThisWindow);

        _api.Requests.Clear();
        _api.ProbeThrow = usedUp ? new ChapterDbAllowanceException("month", Reset, "used up") : new ChapterDbAuthException("ChapterDB rejected the API key.");
        var s = await Engine().RunAsync(Opts(), null, default);
        Assert.Empty(_api.Requests);
        Assert.Equal(6, s.Deferred);
        var st = _store.Load();
        Assert.Equal(4, st.Budget.UsedThisWindow);
        Assert.Equal(usedUp, st.PausedUntil != null);
    }

    [Fact]
    public async Task SpreadingCanBeTurnedOffButTheReserveAndMonthlyBudgetStillApply()
    {
        for (int i = 1; i <= 100; i++)
        {
            _lib.Add(i, tmdb: i);
        }

        Allowance(500, _ => Sets.Miss());
        var s = await Engine().RunAsync(Opts(o => { o.SpreadEvenly = false; o.MonthlyBudget = 40; }), null, default);
        Assert.Equal(40, s.Lookups);
        Assert.Contains("monthly budget of 40", s.StoppedReason);

        _now = _now.AddDays(1);
        var next = await Engine().RunAsync(Opts(o => { o.SpreadEvenly = false; o.MonthlyBudget = 40; }), null, default);
        Assert.Equal(0, next.Lookups); // budget used for this window
    }

    [Fact]
    public async Task ManualSyncIgnoresTheDailyShareButNotTheAccountAllowance()
    {
        for (int i = 1; i <= 300; i++)
        {
            _lib.Add(i, tmdb: i);
        }

        Allowance(120, _ => Sets.Miss());
        var s = await Engine().RunAsync(Opts(o => o.AllowanceReserve = 20), null, default, ignorePacing: true);

        Assert.True(s.IgnoredPacing);
        Assert.Equal(100, s.Lookups); // 120 left minus the reserve of 20, not today's share of 4
        Assert.Equal(200, s.Deferred);
    }

    [Fact]
    public async Task NewAndChangedFilesAreLookedUpBeforeReChecks()
    {
        for (int i = 1; i <= 50; i++)
        {
            _lib.Add(i, tmdb: i);
        }

        Allowance(500, _ => Sets.Miss());
        var opts = Opts(o => { o.SpreadEvenly = false; o.MaxLookupsPerRun = 50; });
        await Engine().RunAsync(opts, null, default); // everything checked once: all misses

        _now = _now.AddDays(2); // the 1-day misses are due again
        _lib.Add(51, tmdb: 51);
        _lib.Add(52, tmdb: 52);
        _api.Requests.Clear();
        await Engine().RunAsync(Opts(o => { o.SpreadEvenly = false; o.MaxLookupsPerRun = 3; }), null, default);

        Assert.Equal(new int?[] { 52, 51 }, _api.Requests.Take(2).Select(r => r.Title!.TmdbId).ToArray()); // newest first
        Assert.Equal(3, _api.Requests.Count);
    }

    [Fact]
    public async Task SavedAnswerServesACopyOfTheSameFileAndARecreatedItemWithoutANewLookup()
    {
        var a = _lib.Add(1, tmdb: 9);
        Allowance(500, _ => Sets.Found(Sets.Named()));
        await Engine().RunAsync(Opts(o => o.SpreadEvenly = false), null, default);
        Assert.Single(_api.Requests);

        // Emby re-creates the item (library rebuilt): new id, same file.
        _lib.Videos.Remove(1);
        _lib.Chapters.Remove(1);
        var b = _lib.Add(2, tmdb: 9);
        b.Path = a.Path;
        b.Size = a.Size;
        b.DateModifiedTicks = a.DateModifiedTicks;
        int reads = _hashReads;
        var s = await Engine().RunAsync(Opts(o => o.SpreadEvenly = false), null, default);

        Assert.Single(_api.Requests); // answered from the saved result
        Assert.Equal(1, s.CacheHits);
        Assert.Equal(reads, _hashReads); // fingerprint reused, the file isn't read again
        Assert.Equal(3, _lib.Chapters[2].Count);
    }

    [Fact]
    public async Task UsedUpAccountResumesAsSoonAsChapterDbReportsAllowanceAgain()
    {
        for (int i = 1; i <= 5; i++)
        {
            _lib.Add(i, tmdb: i);
        }

        Allowance(2, _ => Sets.Miss());
        var s = await Engine().RunAsync(Opts(o => o.SpreadEvenly = false), null, default);
        Assert.Equal(2, s.Lookups); // stops at what's left instead of running into a 429
        Assert.Contains("remaining ChapterDB allowance", s.StoppedReason);

        var paused = await Engine().RunAsync(Opts(o => o.SpreadEvenly = false), null, default);
        Assert.Equal(0, paused.Lookups);

        // The account was upgraded (or the window reset): the free check sees it and the sync carries on.
        Allowance(25_000, _ => Sets.Miss());
        var resumed = await Engine().RunAsync(Opts(o => o.SpreadEvenly = false), null, default);
        Assert.Equal(3, resumed.Lookups);
    }

    private async Task<SyncEngine> AppliedItem(SyncOptions o)
    {
        _lib.Add(1);
        Allowance(500, _ => Sets.Found(Sets.Named()));
        var engine = Engine();
        await engine.RunAsync(o, null, default);
        Assert.Equal(3, _lib.Chapters[1].Count);
        _now = _now.AddDays(61);
        return engine;
    }

    private static MatchResult Revised(string status = "verified", string confidence = "exact", long setId = 7)
    {
        var r = Sets.Named(confidence: confidence, rev: 2, setId: setId);
        r.SetStatus = status;
        r.Chapters[1].Name = "The Vault";
        return r;
    }

    [Fact]
    public async Task VerifiedCorrectionUpdatesUneditedChaptersAndCanBeUndone()
    {
        var o = Opts(x => x.SpreadEvenly = false);
        var engine = await AppliedItem(o);
        Allowance(500, _ => Sets.Found(Revised()));
        var s = await engine.RunAsync(o, null, default);

        Assert.Equal(1, s.Updated);
        Assert.Equal("The Vault", _lib.Chapters[1][1].Name);
        var history = engine.History(1);
        Assert.Equal(new[] { "Corrected", "Added" }, history.Select(h => h.Action));

        Assert.True(engine.Undo(1, force: false).Ok);
        Assert.Equal("The Heist", _lib.Chapters[1][1].Name); // back to revision 1
        var rec = _store.Load().Items[1];
        Assert.Equal(1, rec.Revision);
        Assert.Equal("7:2", rec.DismissedKey); // not re-applied on the next scan

        _now = _now.AddDays(61);
        await engine.RunAsync(o, null, default);
        Assert.Equal("The Heist", _lib.Chapters[1][1].Name);

        Assert.True(engine.Undo(1, force: false).Ok); // the original add can be undone too
        Assert.Empty(_lib.Chapters[1]);
    }

    [Fact]
    public async Task RestoreOriginalCanBeUndoneAndTheItemIsKeptUpToDateAgain()
    {
        var o = Opts(x => x.SpreadEvenly = false);
        var engine = await AppliedItem(o);
        Assert.True(engine.Restore(1, force: false).Ok);
        Assert.Empty(_lib.Chapters[1]);

        Assert.True(engine.Undo(1, force: false).Ok);
        Assert.Equal("The Heist", _lib.Chapters[1][1].Name);
        var rec = _store.Load().Items[1];
        Assert.Equal(ItemStatus.Applied, rec.Status);
        Assert.Null(rec.DismissedKey);
        Assert.NotNull(rec.Original);

        Allowance(500, _ => Sets.Found(Revised()));
        var s = await engine.RunAsync(o, null, default);
        Assert.Equal(1, s.Updated); // its own entries again, so a verified correction applies
        Assert.True(engine.Restore(1, force: false).Ok);
        Assert.Empty(_lib.Chapters[1]); // restore original still goes back to before the first write
    }

    [Fact]
    public async Task UndoLeavesEntriesEditedSinceAloneUnlessForced()
    {
        var o = Opts(x => x.SpreadEvenly = false);
        var engine = await AppliedItem(o);
        _lib.Chapters[1][0].Name = "Mine";
        Assert.False(engine.Undo(1, force: false).Ok);
        Assert.Equal("Mine", _lib.Chapters[1][0].Name);
        Assert.True(engine.Undo(1, force: true).Ok);
        Assert.Empty(_lib.Chapters[1]);
    }

    [Theory]
    [InlineData("pending", "exact", true, "isn't verified or exact")]
    [InlineData("verified", "high_confidence", true, "isn't verified or exact")]
    [InlineData("verified", "exact", false, "automatic corrections are off")]
    public async Task UncertainOrDisabledCorrectionsWaitForReview(string status, string confidence, bool autoCorrections, string why)
    {
        var o = Opts(x => { x.SpreadEvenly = false; x.AutoCorrections = autoCorrections; });
        var engine = await AppliedItem(o);
        Allowance(500, _ => Sets.Found(Revised(status, confidence)));
        var s = await engine.RunAsync(o, null, default);

        Assert.Equal(0, s.Updated);
        Assert.Equal(1, s.QueuedForReview);
        Assert.Equal("The Heist", _lib.Chapters[1][1].Name);
        var rec = _store.Load().Items[1];
        Assert.Equal(ItemStatus.Review, rec.Status);
        if (confidence == "exact")
        {
            Assert.Contains(why, rec.Message);
        }

        Assert.True(engine.ApplySuggestion(1, o).Ok);
        Assert.Equal("The Vault", _lib.Chapters[1][1].Name);
        Assert.Equal("Approved", engine.History(1)[0].Action);
    }

    [Fact]
    public async Task DifferentChapterSetIsNeverSwappedInAutomatically()
    {
        var o = Opts(x => x.SpreadEvenly = false);
        var engine = await AppliedItem(o);
        Allowance(500, _ => Sets.Found(Revised(setId: 8)));
        var s = await engine.RunAsync(o, null, default);

        Assert.Equal(0, s.Updated);
        Assert.Contains("different chapter set", _store.Load().Items[1].Message);
    }

    [Fact]
    public async Task CorrectionOfEditedChaptersIsAConflictForReviewAndUndoBringsTheEditsBack()
    {
        var o = Opts(x => x.SpreadEvenly = false);
        var engine = await AppliedItem(o);
        var edited = _lib.Chapters[1].Select(c => c.Clone()).ToList();
        edited[2].Name = "My finale";
        _lib.Chapters[1] = edited;

        Allowance(500, _ => Sets.Found(Revised()));
        var s = await engine.RunAsync(o, null, default);
        Assert.Equal(0, s.Updated);
        Assert.Equal("My finale", _lib.Chapters[1][2].Name); // never overwritten on its own
        Assert.Contains("revised entries you edited", _store.Load().Items[1].Message);
        Assert.Contains("REPLACES your edits", engine.Preview(1, o));

        Assert.True(engine.ApplySuggestion(1, o).Ok);
        Assert.Equal("Finale", _lib.Chapters[1][2].Name);
        Assert.True(engine.Undo(1, force: false).Ok);
        Assert.Equal("My finale", _lib.Chapters[1][2].Name);
    }

    [Fact]
    public async Task EditedChaptersWithoutANewRevisionAreNotOffered()
    {
        var o = Opts(x => x.SpreadEvenly = false);
        var engine = await AppliedItem(o);
        var edited = _lib.Chapters[1].Select(c => c.Clone()).ToList();
        edited[2].Name = "My finale";
        _lib.Chapters[1] = edited;

        Allowance(500, _ => Sets.Found(Sets.Named())); // same revision as applied
        var s = await engine.RunAsync(o, null, default);
        Assert.Equal(0, s.QueuedForReview);
        Assert.Equal("My finale", _lib.Chapters[1][2].Name);
    }

    [Fact]
    public async Task EmbysOwnMarkersAreNotReplacedByApprovingACorrection()
    {
        var o = Opts(x => { x.SpreadEvenly = false; x.WriteIntroMarkers = true; });
        var engine = await AppliedItem(o);
        // Emby's intro detection adds markers of its own after the plugin wrote the chapters.
        _lib.Chapters[1].Add(new ChapterEntry { StartTicks = 20 * TimeSpan.TicksPerSecond, Name = "Intro", MarkerType = Marker.IntroStart });
        _lib.Chapters[1].Add(new ChapterEntry { StartTicks = 80 * TimeSpan.TicksPerSecond, Name = "Intro End", MarkerType = Marker.IntroEnd });

        var revised = Revised("pending");
        revised.Chapters.Add(new MatchedChapter { StartMs = 30_000, EndMs = 90_000, Name = "Intro", Kind = "intro" });
        Allowance(500, _ => Sets.Found(revised));
        await engine.RunAsync(o, null, default);
        Assert.True(engine.ApplySuggestion(1, o).Ok);

        var intro = _lib.Chapters[1].Where(c => c.MarkerType == Marker.IntroStart).ToList();
        Assert.Equal(20 * TimeSpan.TicksPerSecond, Assert.Single(intro).StartTicks); // Emby's marker kept
        Assert.Equal("The Vault", _lib.Chapters[1].Where(c => c.MarkerType == Marker.Chapter).ElementAt(1).Name);
    }

    [Fact]
    public async Task HistoryIsKeptAcrossRestartsAndCapped()
    {
        var o = Opts(x => x.SpreadEvenly = false);
        var engine = await AppliedItem(o);
        for (int rev = 2; rev <= 14; rev++)
        {
            var r = Sets.Named(rev: rev);
            r.Chapters[1].Name = "Rev " + rev;
            Allowance(500, _ => Sets.Found(r));
            await engine.RunAsync(o, null, default);
            _now = _now.AddDays(61);
        }

        var history = new StateStore(_store.Path).Load().Items[1].History;
        Assert.Equal(ItemRecord.MaxHistory, history.Count);
        Assert.Equal(14, history[^1].Revision);
        Assert.Empty(_store.Load().Items[1].Original!); // the pre-plugin list is never trimmed
    }

    [Fact]
    public async Task UnknownAllowanceIsPacedAsIfOnTheFreePlan()
    {
        for (int i = 1; i <= 2000; i++)
        {
            _lib.Add(i, tmdb: i);
        }

        _api.LastUsage = null; // ChapterDB sent no rate headers
        _api.Responder = _ => Sets.Miss();
        var s = await Engine().RunAsync(Opts(), null, default);

        Assert.Equal(17, _api.Requests.Count); // 500 over the 31 days to the month's end, not the 500 per-run cap
        Assert.Contains("today's share", s.BudgetLimitedBy);
    }

    /// <summary>Copies the state files as they are on disk, as if the process died at this moment.</summary>
    private string Snapshot()
    {
        var crash = Path.Combine(_dir, "crash-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(crash);
        foreach (var f in Directory.GetFiles(_dir))
        {
            File.Copy(f, Path.Combine(crash, Path.GetFileName(f)));
        }

        return Path.Combine(crash, "state.json");
    }

    [Fact]
    public async Task LookupsSpentBeforeACrashAreStillCounted()
    {
        for (int i = 1; i <= 2000; i++)
        {
            _lib.Add(i, tmdb: i);
        }

        string? crashed = null;
        Allowance(500, r =>
        {
            if (_api.Requests.Count == 6)
            {
                crashed = Snapshot(); // dies during the 6th lookup: 5 were answered and handled
            }

            return Sets.Miss();
        });
        await Engine().RunAsync(Opts(), null, default);

        var after = new StateStore(crashed!).Load();
        Assert.Equal(6, after.Budget.UsedToday); // the one in flight is counted too
        Assert.Equal(5, after.Items.Values.Count(r => r.LastChecked != null)); // and those items aren't looked up again
    }

    [Fact]
    public async Task WriteInterruptedBeforeEmbySavedIsRedoneOnTheNextRun()
    {
        _lib.Add(1);
        _api.Responder = _ => Sets.Found(Sets.Named());
        string? crashed = null;
        _lib.OnSave = _ => crashed ??= Snapshot(); // journaled, then the process dies before Emby saves
        await Engine().RunAsync(Opts(), null, default);
        _lib.OnSave = null;
        _lib.Chapters[1] = new List<ChapterEntry>(); // Emby never got the write

        var store = new StateStore(crashed!);
        Assert.NotNull(store.Load().Items[1].PendingBefore);
        var s = await new SyncEngine(_lib, _api, store, new ListLog(), () => _now, path => "hash-" + path).RunAsync(Opts(), null, default);

        Assert.Equal(1, s.Applied);
        Assert.Equal(3, _lib.Chapters[1].Count);
        var record = store.Load().Items[1];
        Assert.Null(record.PendingBefore);
        Assert.Single(record.History);
    }

    [Fact]
    public async Task WriteInterruptedAfterEmbySavedIsKept()
    {
        _lib.Add(1);
        _api.Responder = _ => Sets.Found(Sets.Named());
        string? crashed = null;
        _lib.OnSave = _ => crashed ??= Snapshot();
        await Engine().RunAsync(Opts(), null, default); // Emby saved; the state file was never updated
        _lib.OnSave = null;

        var store = new StateStore(crashed!);
        var s = await new SyncEngine(_lib, _api, store, new ListLog(), () => _now, path => "hash-" + path).RunAsync(Opts(), null, default);

        Assert.Equal(0, s.Applied + s.Updated);
        var record = store.Load().Items[1];
        Assert.Null(record.PendingBefore);
        Assert.Equal(ItemStatus.Applied, record.Status);
        Assert.NotEmpty(record.Owned);
    }

    [Fact]
    public async Task WriteInterruptedAfterEmbySavedKeepsItsBackupEvenIfEditedSince()
    {
        _lib.Chapters[1] = new List<ChapterEntry> { new() { StartTicks = 0, Name = "Mine", MarkerType = Marker.IntroStart } };
        _lib.Add(1);
        _api.Responder = _ => Sets.Found(Sets.Named());
        string? crashed = null;
        _lib.OnSave = _ => crashed ??= Snapshot();
        await Engine().RunAsync(Opts(), null, default); // saved; state file not updated
        _lib.OnSave = null;
        _lib.Chapters[1].Add(new ChapterEntry { StartTicks = 5 * TimeSpan.TicksPerMinute, Name = "Added later", MarkerType = Marker.Chapter });

        var store = new StateStore(crashed!);
        var engine = new SyncEngine(_lib, _api, store, new ListLog(), () => _now, path => "hash-" + path);
        Assert.True(engine.Undo(1, force: true).Ok); // the write is still known, with its backup

        var record = store.Load().Items[1];
        Assert.Null(record.PendingBefore);
        Assert.NotNull(record.Original);
        Assert.NotEmpty(record.History);
    }

    [Fact]
    public async Task ASecondSyncAndAdminActionsDontRunDuringASync()
    {
        for (int i = 1; i <= 3; i++)
        {
            _lib.Add(i, tmdb: i);
        }

        using var inLookup = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        Allowance(500, r =>
        {
            inLookup.Set();
            release.Wait(TimeSpan.FromSeconds(30));
            return Sets.Miss();
        });
        var first = Task.Run(() => Engine().RunAsync(Opts(), null, default));
        Assert.True(inLookup.Wait(TimeSpan.FromSeconds(30)));

        var second = await Engine().RunAsync(Opts(), null, default);
        Assert.Contains("already running", second.StoppedReason);
        var undo = Engine().Undo(1, force: true);
        Assert.False(undo.Ok);
        Assert.Contains("sync is running", undo.Message);
        var restore = Engine().RestoreAll(force: true);
        Assert.False(restore.Ok);

        release.Set();
        await first;
        Assert.Equal(3, _api.Requests.Count); // the second sync sent nothing
        Assert.Equal(3, _store.Load().Budget.UsedToday);
    }
}
