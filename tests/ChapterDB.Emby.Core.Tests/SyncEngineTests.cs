using ChapterDB.Emby.Core.Api;
using ChapterDB.Emby.Core.Sync;
using Xunit;

namespace ChapterDB.Emby.Core.Tests;

[Collection("engine")]
public sealed class SyncEngineTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cdb-emby-tests-" + Guid.NewGuid().ToString("n"));
    private readonly FakeLibrary _lib = new();
    private readonly FakeApi _api = new();
    private DateTimeOffset _now = new(2027, 1, 10, 12, 0, 0, TimeSpan.Zero);
    private readonly StateStore _store;

    public SyncEngineTests()
    {
        Directory.CreateDirectory(_dir);
        _store = new StateStore(Path.Combine(_dir, "state.json"));
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private SyncEngine Engine() => new(_lib, _api, _store, new ListLog(), () => _now, path => "0123456789abcdef");

    private static SyncOptions Opts(Action<SyncOptions>? f = null)
    {
        var o = new SyncOptions();
        f?.Invoke(o);
        return o;
    }

    [Fact]
    public async Task ExactMatchFillsAnItemWithoutChapters()
    {
        _lib.Add(1);
        _api.Responder = _ => Sets.Found(Sets.Named());
        var s = await Engine().RunAsync(Opts(), null, default);

        Assert.Equal(1, s.Applied);
        var saved = _lib.Chapters[1];
        Assert.Equal(new[] { "Opening", "The Heist", "Finale" }, saved.Select(c => c.Name));
        Assert.All(saved, c => Assert.Equal(Marker.Chapter, c.MarkerType));
        var rec = _store.Load().Items[1];
        Assert.Equal(ItemStatus.Applied, rec.Status);
        Assert.Empty(rec.Original!); // backup of the (empty) original list
    }

    [Fact]
    public async Task ExistingEmbeddedChaptersAreNeverOverwrittenAndCostNoLookup()
    {
        _lib.Add(1);
        _lib.Chapters[1] = new() { new ChapterEntry { StartTicks = 0, Name = "From the disc", MarkerType = Marker.Chapter } };
        _api.Responder = _ => Sets.Found(Sets.Named());
        var s = await Engine().RunAsync(Opts(o => { o.WriteIntroMarkers = false; o.WriteCreditsMarkers = false; }), null, default);

        Assert.Empty(_api.Requests);
        Assert.Equal(1, s.SkippedHasOwnData);
        Assert.Equal("From the disc", Assert.Single(_lib.Chapters[1]).Name);
        Assert.Equal(0, _lib.Saves);
    }

    [Fact]
    public async Task MarkersAreAddedNextToExistingChaptersWithoutTouchingThem()
    {
        _lib.Add(1, "episode");
        var disc = new ChapterEntry { StartTicks = 0, Name = "From the disc", MarkerType = Marker.Chapter, ImagePath = "/img/c0.jpg" };
        _lib.Chapters[1] = new() { disc };
        _api.Responder = _ => Sets.Found(Sets.Named(intro: true, credits: true));
        await Engine().RunAsync(Opts(), null, default);

        var saved = _lib.Chapters[1];
        var chapter = Assert.Single(saved, c => c.MarkerType == Marker.Chapter);
        Assert.Equal("From the disc", chapter.Name);
        Assert.Equal("/img/c0.jpg", chapter.ImagePath);
        Assert.Contains(saved, c => c.MarkerType == Marker.IntroStart && c.StartTicks == 30_000 * TimeSpan.TicksPerMillisecond);
        Assert.Contains(saved, c => c.MarkerType == Marker.IntroEnd && c.StartTicks == 90_000 * TimeSpan.TicksPerMillisecond);
        Assert.Contains(saved, c => c.MarkerType == Marker.CreditsStart);
    }

    [Fact]
    public async Task EmbyDetectedIntroIsKept()
    {
        _lib.Add(1, "episode");
        _lib.Chapters[1] = new()
        {
            new ChapterEntry { StartTicks = 10 * TimeSpan.TicksPerSecond, Name = "Emby intro", MarkerType = Marker.IntroStart },
            new ChapterEntry { StartTicks = 70 * TimeSpan.TicksPerSecond, Name = "Emby intro end", MarkerType = Marker.IntroEnd },
        };
        _api.Responder = _ => Sets.Found(Sets.Named(intro: true));
        await Engine().RunAsync(Opts(), null, default);

        var saved = _lib.Chapters[1];
        Assert.Equal(10 * TimeSpan.TicksPerSecond, saved.Single(c => c.MarkerType == Marker.IntroStart).StartTicks);
        Assert.Equal(3, saved.Count(c => c.MarkerType == Marker.Chapter));
    }

    [Fact]
    public async Task ApproximateMatchWaitsForReviewAndApplyingItKeepsABackup()
    {
        _lib.Add(1);
        _api.Responder = _ => Sets.Found(Sets.Named("high_confidence"));
        var engine = Engine();
        var s = await engine.RunAsync(Opts(), null, default);

        Assert.Equal(1, s.QueuedForReview);
        Assert.Equal(0, _lib.Saves);
        Assert.Contains("Proposed", engine.Preview(1, Opts()));

        var r = engine.ApplySuggestion(1, Opts());
        Assert.True(r.Ok);
        Assert.Equal(3, _lib.Chapters[1].Count);
        Assert.Equal(ItemStatus.Applied, _store.Load().Items[1].Status);
    }

    [Fact]
    public async Task ReviewEverythingModeWritesNothing()
    {
        _lib.Add(1);
        _api.Responder = _ => Sets.Found(Sets.Named());
        var s = await Engine().RunAsync(Opts(o => o.Mode = ApplyMode.ReviewEverything), null, default);

        Assert.Equal(0, _lib.Saves);
        Assert.Equal(1, s.QueuedForReview);
        Assert.True(s.DryRun);
    }

    [Fact]
    public async Task ReplacementIsOfferedOnlyWhenEnabledAndAppliedOnlyOnApproval()
    {
        _lib.Add(1);
        var own = new ChapterEntry { StartTicks = 0, Name = "Chapter 01", MarkerType = Marker.Chapter };
        _lib.Chapters[1] = new() { own, new ChapterEntry { StartTicks = 5 * TimeSpan.TicksPerMinute, Name = "Chapter 02", MarkerType = Marker.Chapter } };
        _api.Responder = _ => Sets.Found(Sets.Named());
        var engine = Engine();
        var opts = Opts(o => { o.OfferReplacements = true; o.WriteIntroMarkers = false; o.WriteCreditsMarkers = false; });
        var s = await engine.RunAsync(opts, null, default);

        Assert.Equal(1, s.QueuedForReview);
        Assert.Equal(0, _lib.Saves);
        Assert.Contains("REPLACES", engine.Preview(1, opts));

        engine.ApplySuggestion(1, opts);
        Assert.Equal("Opening", _lib.Chapters[1][0].Name);

        var restored = engine.Restore(1, force: false);
        Assert.True(restored.Ok, restored.Message);
        Assert.Equal(new[] { "Chapter 01", "Chapter 02" }, _lib.Chapters[1].Select(c => c.Name));
    }

    [Fact]
    public async Task RestoreSkipsItemsEditedAfterThePluginWroteUnlessForced()
    {
        _lib.Add(1);
        _api.Responder = _ => Sets.Found(Sets.Named());
        var engine = Engine();
        await engine.RunAsync(Opts(), null, default);
        _lib.Chapters[1][1].Name = "Renamed by the user";

        var r = engine.Restore(1, force: false);
        Assert.False(r.Ok);
        Assert.Equal("Renamed by the user", _lib.Chapters[1][1].Name);

        Assert.True(engine.Restore(1, force: true).Ok);
        Assert.Empty(_lib.Chapters[1]);
    }

    [Fact]
    public async Task RestoredItemIsNotReappliedOnTheNextScan()
    {
        _lib.Add(1);
        _api.Responder = _ => Sets.Found(Sets.Named());
        var engine = Engine();
        await engine.RunAsync(Opts(), null, default);
        engine.RestoreAll(force: false);
        _now = _now.AddDays(61);
        await engine.RunAsync(Opts(), null, default);

        Assert.Empty(_lib.Chapters[1]);
        Assert.Equal(ItemStatus.Dismissed, _store.Load().Items[1].Status);
    }

    [Fact]
    public async Task UserEditsAreLeftAloneOnRevision()
    {
        _lib.Add(1);
        _api.Responder = _ => Sets.Found(Sets.Named());
        var engine = Engine();
        await engine.RunAsync(Opts(), null, default);
        _lib.Chapters[1][0].Name = "My name";
        _api.Responder = _ => Sets.Found(Sets.Named(rev: 2));
        _now = _now.AddDays(61);
        await engine.RunAsync(Opts(o => { o.WriteIntroMarkers = false; o.WriteCreditsMarkers = false; }), null, default);

        Assert.Equal("My name", _lib.Chapters[1][0].Name);
    }

    [Fact]
    public async Task UnchangedOwnedListIsUpdatedToANewRevision()
    {
        _lib.Add(1);
        _api.Responder = _ => Sets.Found(Sets.Named());
        var engine = Engine();
        await engine.RunAsync(Opts(), null, default);
        var revised = Sets.Named(rev: 2);
        revised.Chapters[1].Name = "The Vault";
        _api.Responder = _ => Sets.Found(revised);
        _now = _now.AddDays(61);
        var s = await engine.RunAsync(Opts(), null, default);

        Assert.Equal(1, s.Updated);
        Assert.Equal("The Vault", _lib.Chapters[1][1].Name);
    }

    [Fact]
    public async Task WipedMarkersAreReappliedWithoutALookup()
    {
        _lib.Add(1, "episode");
        _api.Responder = _ => Sets.Found(Sets.Named(intro: true));
        var engine = Engine();
        await engine.RunAsync(Opts(), null, default);
        _lib.Chapters[1] = new(); // Emby "Replace all metadata"
        _now = _now.AddDays(1);
        var s = await engine.RunAsync(Opts(), null, default);

        Assert.Single(_api.Requests);
        Assert.Equal(1, s.Reapplied);
        Assert.Equal(5, _lib.Chapters[1].Count);
    }

    [Fact]
    public async Task NotDueItemsMakeNoRequests()
    {
        _lib.Add(1);
        _api.Responder = _ => Sets.Miss();
        var engine = Engine();
        await engine.RunAsync(Opts(), null, default);
        _now = _now.AddHours(2);
        var s = await engine.RunAsync(Opts(), null, default);

        Assert.Single(_api.Requests);
        Assert.Equal(1, s.SkippedNotDue);
    }

    [Fact]
    public async Task MissesBackOffUsingTheServerHintOrTheSchedule()
    {
        _lib.Add(1);
        _lib.Add(2, tmdb: 200);
        _api.Responder = r => r.Title!.TmdbId == 100 ? Sets.Miss(next: 86400 * 5) : Sets.Miss();
        await Engine().RunAsync(Opts(), null, default);
        var st = _store.Load();

        Assert.Equal(_now.AddDays(5), st.Items[1].NextCheck);
        Assert.Equal(_now.AddDays(1), st.Items[2].NextCheck);
    }

    [Fact]
    public async Task ChangedFileIsCheckedAgainImmediately()
    {
        var v = _lib.Add(1);
        _api.Responder = _ => Sets.Miss();
        var engine = Engine();
        await engine.RunAsync(Opts(), null, default);
        v.Size += 1;
        await engine.RunAsync(Opts(), null, default);

        Assert.Equal(2, _api.Requests.Count);
    }

    [Fact]
    public async Task DuplicateFilesShareOneLookup()
    {
        _lib.Add(1);
        var twin = _lib.Add(2);
        twin.Size = _lib.Videos[1].Size;
        _api.Responder = _ => Sets.Found(Sets.Named());
        var s = await Engine().RunAsync(Opts(), null, default);

        Assert.Single(_api.Requests);
        Assert.Equal(2, s.Applied);
    }

    [Fact]
    public async Task TheUpgradeOfferIsKeptForTheStatusTabAndLoggedOnce()
    {
        for (int i = 1; i <= 3; i++)
        {
            _lib.Add(i, tmdb: i);
        }

        var offer = new UpgradeOffer("ChapterDB monthly allowance used (500/500). Compare plans: https://chapterdb.net/membership", "https://chapterdb.net/membership");
        _api.Throw = new ChapterDbAllowanceException("month", _now.AddDays(3), "Monthly API allowance used up", offer);
        var log = new ListLog();
        var s = await new SyncEngine(_lib, _api, _store, log, () => _now, path => "0123456789abcdef").RunAsync(Opts(), null, default);
        Assert.Equal(offer, s.Upgrade);
        Assert.Equal(offer, _store.Load().LastRun!.Upgrade);
        Assert.Single(log.Lines, l => l.Contains("Compare plans", StringComparison.Ordinal));

        _now = _now.AddDays(4);
        _api.Throw = null;
        _api.Responder = _ => Sets.Miss();
        var next = await Engine().RunAsync(Opts(), null, default);
        Assert.Null(next.Upgrade);
        Assert.Null(_store.Load().LastRun!.Upgrade);
    }

    [Fact]
    public async Task ExhaustedAllowanceStopsTheRunAndPausesUntilReset()
    {
        for (int i = 1; i <= 5; i++)
        {
            _lib.Add(i, tmdb: i);
        }

        int n = 0;
        _api.Responder = _ => ++n < 3 ? Sets.Miss(next: 86400 * 30) : throw new ChapterDbAllowanceException("month", _now.AddDays(3), "Monthly API allowance used up");
        var engine = Engine();
        var s = await engine.RunAsync(Opts(), null, default);

        Assert.Equal(3, _api.Requests.Count);
        Assert.Contains("monthly API allowance is used up", s.StoppedReason);
        Assert.Equal(3, s.Deferred);

        var again = await engine.RunAsync(Opts(), null, default);
        Assert.Equal(3, _api.Requests.Count); // paused: no requests at all
        Assert.Contains("monthly", again.StoppedReason);

        _now = _now.AddDays(4);
        _api.Responder = _ => Sets.Miss();
        await engine.RunAsync(Opts(), null, default);
        Assert.Equal(6, _api.Requests.Count); // only the three not yet checked
    }

    [Fact]
    public async Task InvalidKeyStopsAfterTheFirstRequest()
    {
        _lib.Add(1);
        _lib.Add(2, tmdb: 2);
        _api.Throw = new ChapterDbAuthException("ChapterDB refused the API key.");
        var s = await Engine().RunAsync(Opts(), null, default);

        Assert.Single(_api.Requests);
        Assert.Contains("refused the API key", s.StoppedReason);
    }

    [Fact]
    public async Task UnavailableApiStopsWithoutTouchingTheLibrary()
    {
        _lib.Add(1);
        _api.Throw = new ChapterDbUnavailableException("ChapterDB can't be reached.");
        var s = await Engine().RunAsync(Opts(), null, default);

        Assert.Contains("can't be reached", s.StoppedReason);
        Assert.Equal(0, _lib.Saves);
    }

    [Fact]
    public async Task PerRunLookupCapDefersTheRest()
    {
        for (int i = 1; i <= 10; i++)
        {
            _lib.Add(i, tmdb: i);
        }

        _api.Responder = _ => Sets.Miss();
        var s = await Engine().RunAsync(Opts(o => o.MaxLookupsPerRun = 4), null, default);

        Assert.Equal(4, _api.Requests.Count);
        Assert.Equal(6, s.Deferred);
        Assert.Contains("limit of 4 lookups", s.StoppedReason);
    }

    [Fact]
    public async Task LargeLibraryIsSpreadOverRunsAndNeverLooksUpTheSameItemTwice()
    {
        // 20,000 synthetic items; 60% already have their own chapters.
        const int total = 20_000;
        for (int i = 1; i <= total; i++)
        {
            _lib.Add(i, tmdb: i);
            if (i % 5 < 3)
            {
                _lib.Chapters[i] = new List<ChapterEntry>
                {
                    new() { StartTicks = 0, Name = "Own 1", MarkerType = Marker.Chapter },
                    new() { StartTicks = 600_000_000, Name = "Own 2", MarkerType = Marker.Chapter },
                };
            }
        }

        _api.Responder = _ => Sets.Miss();
        _api.LastUsage = new UsageSnapshot { Limit = 1_000_000, Remaining = 1_000_000, ResetsAt = _now.AddDays(30), Window = "month" };
        var opts = Opts(o => { o.WriteIntroMarkers = false; o.WriteCreditsMarkers = false; o.MaxLookupsPerRun = 500; o.SpreadEvenly = false; });
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var runs = 0;
        while (true)
        {
            var s = await Engine().RunAsync(opts, null, default);
            runs++;
            if (s.Deferred == 0)
            {
                break;
            }

            Assert.True(runs < 50);
        }

        Assert.Equal(total * 2 / 5, _api.Requests.Count); // only items without chapters
        Assert.Equal(_api.Requests.Count, _api.Requests.Select(r => r.DedupeKey).Distinct().Count());
        Assert.Equal(16, runs);
        Assert.Equal(0, _lib.Saves);

        var before = _api.Requests.Count;
        await Engine().RunAsync(opts, null, default);
        Assert.Equal(before, _api.Requests.Count); // nothing due the next day
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(60), "took " + sw.Elapsed);
    }

    [Fact]
    public async Task AllowanceReserveIsRespected()
    {
        for (int i = 1; i <= 5; i++)
        {
            _lib.Add(i, tmdb: i);
        }

        _api.Responder = _ =>
        {
            _api.LastUsage = new UsageSnapshot { Limit = 100, Remaining = 10 - _api.Requests.Count };
            return Sets.Miss();
        };
        var s = await Engine().RunAsync(Opts(o => o.AllowanceReserve = 8), null, default);

        Assert.Equal(2, _api.Requests.Count);
        Assert.Contains("reserve", s.StoppedReason);
    }

    [Fact]
    public async Task RetractionRestoresThePreviousListWhenUnedited()
    {
        _lib.Add(1);
        _api.Responder = _ => Sets.Found(Sets.Named());
        var engine = Engine();
        await engine.RunAsync(Opts(), null, default);
        _api.Responder = _ => Sets.Miss();
        _now = _now.AddDays(61);
        var s = await engine.RunAsync(Opts(), null, default);

        Assert.Equal(1, s.Restored);
        Assert.Empty(_lib.Chapters[1]);
    }

    [Theory]
    [InlineData("NO_CHAPTER_DATA", true)]
    [InlineData("TITLE_NOT_FOUND", true)]
    [InlineData("PENDING_VERIFICATION", false)]
    [InlineData("MULTIPLE_CANDIDATES", false)]
    [InlineData("APPROXIMATE_NOT_REQUESTED", false)]
    public async Task OnlyAWithdrawalRemovesAppliedChapters(string reason, bool restored)
    {
        _lib.Add(1);
        _api.Responder = _ => Sets.Found(Sets.Named());
        var engine = Engine();
        await engine.RunAsync(Opts(), null, default);
        _api.Responder = _ => Sets.Miss(reason: reason);
        _now = _now.AddDays(61);
        var s = await engine.RunAsync(Opts(), null, default);

        Assert.Equal(restored ? 1 : 0, s.Restored);
        Assert.Equal(restored ? 0 : 3, _lib.Chapters[1].Count);
    }

    [Fact]
    public async Task ApprovedReplacementOfEditedChaptersCanBeUndoneToTheEditedList()
    {
        _lib.Add(1);
        _api.Responder = _ => Sets.Found(Sets.Named());
        var engine = Engine();
        var opts = Opts(o => { o.OfferReplacements = true; o.WriteIntroMarkers = false; o.WriteCreditsMarkers = false; });
        await engine.RunAsync(opts, null, default); // fills the empty item
        var edited = _lib.Chapters[1].Select(c => c.Clone()).ToList();
        edited.Add(new ChapterEntry { StartTicks = 50 * TimeSpan.TicksPerMinute, Name = "My scene", MarkerType = Marker.Chapter });
        _lib.Chapters[1] = edited; // someone edits the chapters in Emby

        _api.Responder = _ => Sets.Found(Sets.Named(rev: 2));
        _now = _now.AddDays(61);
        await engine.RunAsync(opts, null, default);
        Assert.Contains("My scene", _lib.Chapters[1].Select(c => c.Name)); // edits are never replaced automatically
        Assert.True(engine.ApplySuggestion(1, opts).Ok);
        Assert.DoesNotContain("My scene", _lib.Chapters[1].Select(c => c.Name));

        Assert.True(engine.Undo(1, force: false).Ok);
        Assert.Contains("My scene", _lib.Chapters[1].Select(c => c.Name)); // undo brings back the edited list it replaced

        Assert.True(engine.Restore(1, force: true).Ok);
        // The edits an approved replacement overwrote became that group's original, so restore brings them back.
        Assert.Contains("My scene", _lib.Chapters[1].Select(c => c.Name));
    }

    [Fact]
    public async Task CancelledRunKeepsWhatItWrote()
    {
        for (int i = 1; i <= 3; i++)
        {
            _lib.Add(i, tmdb: i);
        }

        using var cts = new CancellationTokenSource();
        _api.Responder = r => { if (r.Title!.TmdbId == 2) cts.Cancel(); return Sets.Found(Sets.Named()); };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Engine().RunAsync(Opts(), null, cts.Token));

        var st = _store.Load(); // new items go newest first: 3 was written before the cancel
        Assert.Equal(ItemStatus.Applied, st.Items[3].Status);
        Assert.NotNull(st.Items[3].Original);
        Assert.Contains("cancelled", st.LastRun!.StoppedReason);
    }

    [Fact]
    public void CorruptStateFileNeverOverwritesTheGoodBackup()
    {
        _store.Save(new PluginState());
        var s = new PluginState();
        s.Items[5] = new ItemRecord { Id = 5, Original = new List<ChapterEntry>() };
        _store.Save(s); // state.json has item 5, .bak is empty
        _store.Save(s); // now both have item 5
        File.WriteAllText(_store.Path, "{ torn");

        var loaded = _store.Load();
        Assert.True(loaded.Items.ContainsKey(5)); // from .bak
        _store.Save(loaded);
        Assert.True(File.Exists(_store.Path + ".corrupt"));
        Assert.True(new StateStore(_store.Path).Load().Items.ContainsKey(5));
        Assert.Contains("\"id\":5", File.ReadAllText(_store.Path + ".bak"));
    }

    [Fact]
    public void UnreadableStateFileFailsClosed()
    {
        _store.Save(new PluginState());
        using var locked = new FileStream(_store.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.ThrowsAny<IOException>(() => _store.Load());
    }

    [Fact]
    public async Task StreamsAndUnprobedItemsAreNotLookedUp()
    {
        _lib.Add(1).HasLocalFile = false;
        _lib.Add(2).RunTimeTicks = null;
        var s = await Engine().RunAsync(Opts(), null, default);

        Assert.Empty(_api.Requests);
        Assert.Equal(2, s.SkippedNotIdentifiable);
    }

    [Fact]
    public async Task RecapIsSkippedAndReported()
    {
        _lib.Add(1, "episode");
        _api.Responder = _ => Sets.Found(Sets.Named(recap: true));
        await Engine().RunAsync(Opts(), null, default);

        Assert.DoesNotContain(_lib.Chapters[1], c => c.Name == "Recap");
        Assert.Contains("recap/preview", _store.Load().Items[1].Message);
    }

    [Fact]
    public async Task UnknownMarkerTypesFromNewerEmbyAreKept()
    {
        _lib.Add(1, "episode");
        _lib.Chapters[1] = new() { new ChapterEntry { StartTicks = 100, Name = "Commercial", MarkerType = 5 } };
        _api.Responder = _ => Sets.Found(Sets.Named(intro: true));
        await Engine().RunAsync(Opts(), null, default);

        Assert.Contains(_lib.Chapters[1], c => c.MarkerType == 5 && c.Name == "Commercial");
    }

    [Fact]
    public async Task DismissedSuggestionIsNotOfferedAgainUntilRevised()
    {
        _lib.Add(1);
        _api.Responder = _ => Sets.Found(Sets.Named("possible"));
        var engine = Engine();
        await engine.RunAsync(Opts(), null, default);
        Assert.True(engine.Dismiss(1).Ok);
        _now = _now.AddDays(8);
        var s = await engine.RunAsync(Opts(), null, default);
        Assert.Equal(0, s.QueuedForReview);

        _api.Responder = _ => Sets.Found(Sets.Named("possible", rev: 2));
        _now = _now.AddDays(8);
        s = await engine.RunAsync(Opts(), null, default);
        Assert.Equal(1, s.QueuedForReview);
    }

    [Fact]
    public async Task BackupIsOnDiskBeforeEmbyChaptersChange()
    {
        _lib.Add(1);
        _lib.Chapters[1] = new List<ChapterEntry> { new() { StartTicks = 0, Name = "Own", MarkerType = Marker.Chapter } };
        _api.Responder = _ => Sets.Found(Sets.Named(intro: true));
        ItemRecord? atSave = null;
        _lib.OnSave = id => atSave = new StateStore(_store.Path).Load().Items[id]; // what a crash right now would leave
        await Engine().RunAsync(Opts(), null, default); // chapters are foreign and kept; the intro markers are added
        Assert.NotNull(atSave);
        Assert.Equal("Own", Assert.Single(atSave!.Original!).Name);
        Assert.NotEmpty(atSave.Owned);
        Assert.False(File.Exists(_store.Path + ".journal")); // a full save empties the journal
    }

    [Fact]
    public async Task FailedSaveLeavesNoOwnershipBehind()
    {
        _lib.Add(1);
        _api.Responder = _ => Sets.Found(Sets.Named());
        _lib.OnSave = _ => throw new IOException("disk full");
        await Engine().RunAsync(Opts(), null, default);
        var rec = _store.Load().Items[1];
        Assert.Equal(ItemStatus.Error, rec.Status);
        Assert.Empty(rec.Owned);
        Assert.Null(rec.AppliedResult);
    }

    [Fact]
    public async Task FailedSaveIsRolledBackInTheJournalToo()
    {
        _lib.Add(1, tmdb: 1);
        _lib.Add(2, tmdb: 2);
        _api.Responder = _ => Sets.Found(Sets.Named());
        ItemRecord? item1AfterCrash = null;
        _lib.OnSave = id =>
        {
            if (id == 2)
            {
                throw new IOException("disk full");
            }

            item1AfterCrash = new StateStore(_store.Path).Load().Items[2]; // what a crash at this point would leave (items go newest first)
        };
        await Engine().RunAsync(Opts(), null, default);

        Assert.NotNull(item1AfterCrash);
        Assert.Equal(ItemStatus.Error, item1AfterCrash!.Status);
        Assert.Empty(item1AfterCrash.Owned);
    }

    [Fact]
    public void TornJournalLineIsIgnored()
    {
        var r = new ItemRecord { Id = 7, Status = ItemStatus.Applied, Original = new List<ChapterEntry>() };
        _store.Journal(r);
        File.AppendAllText(_store.Path + ".journal", "{\"id\":8,\"sta");
        var loaded = _store.Load();
        Assert.True(loaded.Items.ContainsKey(7));
        Assert.False(loaded.Items.ContainsKey(8));
    }

    [Fact]
    public async Task StateSurvivesACorruptFileViaBackup()
    {
        _lib.Add(1);
        _api.Responder = _ => Sets.Found(Sets.Named());
        var engine = Engine();
        await engine.RunAsync(Opts(), null, default);
        await engine.RunAsync(Opts(), null, default); // second save creates the .bak
        File.WriteAllText(_store.Path, "{ not json");

        Assert.True(_store.Load().Items.ContainsKey(1));
    }

    [Fact]
    public async Task RequestCarriesOnlyFingerprintRuntimeAndIds()
    {
        _lib.Add(1, "episode");
        _api.Responder = _ => Sets.Miss();
        await Engine().RunAsync(Opts(), null, default);
        var json = _api.Requests[0].ToJson();

        Assert.DoesNotContain("synthetic", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Synthetic 1", json);
        Assert.Contains("\"file_hash\":\"0123456789abcdef\"", json);
        Assert.Contains("\"media_type\":\"episode\"", json);
    }
}
