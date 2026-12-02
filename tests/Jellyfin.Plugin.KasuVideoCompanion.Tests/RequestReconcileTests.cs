// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using System.Reflection;
using Jellyfin.Plugin.KasuVideoCompanion.Requests;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging.Abstractions;
using static Jellyfin.Plugin.KasuVideoCompanion.Tests.RequestWorld;

namespace Jellyfin.Plugin.KasuVideoCompanion.Tests;

/// <summary>The libraries, in memory. Everyone sees everything but what is hidden from them.</summary>
public sealed class FakeLibrary : IRequestLibrary
{
    public Dictionary<int, List<LibrarySeries>> Series { get; } = [];

    public HashSet<(Guid User, Guid Item)> Hidden { get; } = [];

    public int Finds { get; private set; }

    public Exception? Fails { get; set; }

    public IReadOnlyList<LibrarySeries> Find(int tvdbId, int tmdbId)
    {
        Finds++;
        return Fails is { } e ? throw e : Series.GetValueOrDefault(tvdbId) ?? [];
    }

    public bool CanSee(Guid userId, Guid itemId) => !Hidden.Contains((userId, itemId));

    /// <summary>Gets what each item is, for reports.</summary>
    public Dictionary<Guid, ReportedItem> Items { get; } = [];

    public ReportedItem? Describe(Guid itemId) => Items.GetValueOrDefault(itemId);

    /// <summary>Puts episodes of seasons of a series there, in a library of its own.</summary>
    public LibrarySeries Put(int tvdbId, params (int Season, int Count)[] seasons)
    {
        var series = new LibrarySeries(Guid.NewGuid(), seasons.ToDictionary(s => s.Season, s => new LibrarySeason(Enumerable.Range(0, s.Count).Select(_ => Guid.NewGuid()).ToArray(), s.Count)));
        if (!Series.TryGetValue(tvdbId, out var there))
        {
            Series[tvdbId] = there = [];
        }

        there.Add(series);
        return series;
    }

    public void Hide(Guid user, LibrarySeries series) => Hidden.Add((user, series.Id));
}

/// <summary>What became of the requests that wait for their episodes.</summary>
public class RequestReconcileTests
{
    private readonly RequestWorld _world = new();
    private readonly FakeTarget _target;
    private readonly FakeLibrary _library = new();
    private Reconciler _reconciler;
    private RequestConfig _config = new() { Enabled = true, SonarrUrl = "http://a", SonarrKey = "k", TmdbToken = "t", Target = Guid.Parse("99999999-9999-9999-9999-999999999999") };

    public RequestReconcileTests()
    {
        _target = new FakeTarget(_world.Clock);
        _world.Settings = _world.Settings with { Target = _config.Target };
        _reconciler = Open();
    }

    private Reconciler Open()
    {
        _world.Open();
        return _reconciler = new Reconciler(_world.Service, new RequestGate(_world.People), () => _config, _target, _library, _world.Clock, NullLogger<Reconciler>.Instance);
    }

    private Task<int> Pass() => _reconciler.PassAsync(CancellationToken.None);

    private SeriesRequest Sent(int tvdb = 100, params int[] seasons)
    {
        var request = _world.Approve(_world.Make(Mika, tvdb, seasons));
        _world.Service.FinishSend(request.Id, _world.Claim(request.Id).AttemptId!.Value, SendOutcome.Sent, 7);
        return _world.Get(request.Id);
    }

    private SeriesRequest Linked(int tvdb = 100, params int[] seasons)
    {
        var request = _world.Approve(_world.Make(Mika, tvdb, seasons));
        _world.Service.FinishSend(request.Id, _world.Claim(request.Id).AttemptId!.Value, SendOutcome.AlreadyThere, 7);
        _world.Ok(_world.Service.Link(Admin, request.Id, _world.Get(request.Id).Revision));
        return _world.Get(request.Id);
    }

    private void Has(int tvdb, params (int Season, int Files, int Aired, bool More)[] seasons) =>
        _target.Has[tvdb] = new TargetSeries(7, 4, SeriesType.Standard, seasons.Select(s => s.Season).ToArray())
        {
            Progress = seasons.ToDictionary(s => s.Season, s => new SeasonProgress(s.Files, s.Aired, s.More)),
        };

    private void Is(SeriesRequest request, RequestState state) => Assert.Equal(state, _world.Get(request.Id).State);

    // --- Completed -------------------------------------------------------------------
    [Fact]
    public async Task WhatTheTargetAndTheLibraryHaveIsCompleted()
    {
        var request = Sent();
        Has(100, (1, 12, 12, false));
        _library.Put(100, (1, 12));
        Assert.Equal(0, await Pass());
        Is(request, RequestState.Completed);
        Assert.Null(_reconciler.ProgressOf(request.Id));
    }

    [Fact]
    public async Task WhatIsCompletedHasNoProgressAnyMore()
    {
        var request = Sent();
        Has(100, (1, 3, 12, false));
        await Pass();
        Assert.NotNull(_reconciler.ProgressOf(request.Id));
        Has(100, (1, 12, 12, false));
        _library.Put(100, (1, 12));
        await Pass();
        Assert.Null(_reconciler.ProgressOf(request.Id));
    }

    [Theory]
    [InlineData(0, 0, false, 0)]
    [InlineData(0, 12, false, 0)]
    [InlineData(0, 12, false, 12)]
    [InlineData(11, 12, false, 12)]
    [InlineData(12, 12, true, 12)]
    [InlineData(12, 12, false, 0)]
    [InlineData(12, 12, false, 11)]
    public async Task WithOneOfThemMissingSomethingItIsnt(int files, int aired, bool more, int library)
    {
        var request = Sent();
        Has(100, (1, files, aired, more));
        if (library > 0)
        {
            _library.Put(100, (1, library));
        }

        Assert.Equal(1, await Pass());
        Is(request, RequestState.Sent);
        Assert.Equal(new RequestProgress(false, files, aired, more, false, false), _reconciler.ProgressOf(request.Id));
    }

    [Fact]
    public async Task MoreFilesThanAiredIsAsGoodAsAll()
    {
        var request = Sent();
        Has(100, (1, 13, 12, false));
        _library.Put(100, (1, 13));
        await Pass();
        Is(request, RequestState.Completed);
    }

    [Fact]
    public async Task EverySeasonAskedForCountsAndNoOther()
    {
        var request = Sent(100, 1, 2);
        Has(100, (0, 0, 5, true), (1, 12, 12, false), (2, 0, 12, false), (3, 0, 1, true));
        _library.Put(100, (1, 12), (2, 12));
        await Pass();
        Is(request, RequestState.Sent);
        Has(100, (0, 0, 5, true), (1, 12, 12, false), (2, 12, 12, false), (3, 0, 1, true));
        await Pass();
        Is(request, RequestState.Completed);
    }

    [Fact]
    public async Task EverySeasonHasToBeInTheLibrary()
    {
        var request = Sent(100, 1, 2);
        Has(100, (1, 12, 12, false), (2, 12, 12, false));
        _library.Put(100, (1, 12));
        _world.Clock.Advance(TimeSpan.FromHours(5));
        await Pass();
        Is(request, RequestState.Sent);
    }

    [Fact]
    public async Task EverySeasonHasToBeWholeInTheLibrary()
    {
        var request = Sent(100, 1, 2);
        Has(100, (1, 12, 12, false), (2, 12, 12, false));
        _library.Put(100, (1, 12), (2, 11));
        await Pass();
        Is(request, RequestState.Sent);
    }

    [Fact]
    public async Task ASeasonTheTargetSaysNothingOfHasNothing()
    {
        var request = Sent(100, 1, 2);
        Has(100, (1, 12, 12, false));
        _library.Put(100, (1, 12), (2, 12));
        await Pass();
        Is(request, RequestState.Sent);
    }

    [Fact]
    public async Task TheLibraryWithTheMostCounts()
    {
        var request = Sent();
        Has(100, (1, 12, 12, false));
        _library.Put(100, (1, 3));
        _library.Put(100, (1, 12));
        _library.Put(100, (2, 30));
        await Pass();
        Is(request, RequestState.Completed);
    }

    [Fact]
    public async Task TwoHalvesInTwoLibrariesArentAWhole()
    {
        var request = Sent();
        Has(100, (1, 12, 12, false));
        _library.Put(100, (1, 6));
        _library.Put(100, (1, 6));
        await Pass();
        Is(request, RequestState.Sent);
    }

    [Fact]
    public async Task AfterAnHourFewerInTheLibraryAreEnough()
    {
        var request = Sent();
        Has(100, (1, 12, 12, false));
        _library.Put(100, (1, 11));
        await Pass();
        _world.Clock.Advance(Reconciler.LibraryWait - TimeSpan.FromMilliseconds(1));
        await Pass();
        Is(request, RequestState.Sent);
        _world.Clock.Advance(TimeSpan.FromMilliseconds(1));
        await Pass();
        Is(request, RequestState.Completed);
    }

    [Fact]
    public async Task TheHourStartsAnewWhenTheTargetHasFewerAgain()
    {
        var request = Sent();
        _library.Put(100, (1, 11));
        Has(100, (1, 12, 12, false));
        await Pass();
        _world.Clock.Advance(TimeSpan.FromMinutes(59));
        Has(100, (1, 11, 12, false));
        await Pass();
        Has(100, (1, 12, 12, false));
        _world.Clock.Advance(TimeSpan.FromMinutes(59));
        await Pass();
        _world.Clock.Advance(TimeSpan.FromMinutes(59));
        await Pass();
        Is(request, RequestState.Sent);
        _world.Clock.Advance(TimeSpan.FromMinutes(1));
        await Pass();
        Is(request, RequestState.Completed);
    }

    [Fact]
    public async Task WhatDoesntComeToTheLibraryIsShownToTheAdministrator()
    {
        var request = Sent();
        Has(100, (1, 12, 12, false));
        await Pass();
        Assert.False(_reconciler.ProgressOf(request.Id)!.NotInLibrary);
        _world.Clock.Advance(Reconciler.LibraryWait);
        await Pass();
        Assert.True(_reconciler.ProgressOf(request.Id)!.NotInLibrary);
        Is(request, RequestState.Sent);
        _library.Put(100, (1, 12));
        await Pass();
        Is(request, RequestState.Completed);
    }

    [Fact]
    public async Task ALinkedOneIsCompletedAsWell()
    {
        var request = Linked();
        Has(100, (1, 12, 12, false));
        _library.Put(100, (1, 12));
        await Pass();
        Is(request, RequestState.Completed);
    }

    [Fact]
    public async Task OnlyWhatWaitsIsLookedAt()
    {
        foreach (var state in Enum.GetValues<RequestState>())
        {
            var test = new RequestReconcileTests();
            var request = test._world.Reach(state);
            test.Has(100, (1, 1, 1, false));
            test._library.Put(100, (1, 1));
            await test.Pass();
            var waits = state is RequestState.Sent or RequestState.Linked;
            test.Is(request, waits ? RequestState.Completed : state);
            Assert.Equal(waits ? 1 : 0, test._target.Calls.Count);
        }
    }

    // --- How far it is -----------------------------------------------------------------
    [Fact]
    public async Task HowFarItIsIsTheSumOfItsSeasons()
    {
        var request = Sent(100, 1, 3);
        Has(100, (1, 4, 12, false), (2, 50, 50, false), (3, 2, 5, true));
        await Pass();
        Assert.Equal(new RequestProgress(false, 6, 17, true, false, false), _reconciler.ProgressOf(request.Id));
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(3, true)]
    [InlineData(2, false)]
    public async Task WhatIsDownloadedIsOfTheSeasonsAskedFor(int season, bool downloading)
    {
        var request = Sent(100, 1, 3);
        Has(100, (1, 0, 12, false), (3, 0, 5, false));
        _target.Downloads[7] = [season];
        await Pass();
        Assert.Equal(downloading, _reconciler.ProgressOf(request.Id)!.Downloading);
        Assert.Contains("downloading 7", _target.Calls);
    }

    [Fact]
    public async Task WhatItHasItDoesntDownload()
    {
        var request = Sent();
        Has(100, (1, 12, 12, false));
        _target.Downloads[7] = [1];
        await Pass();
        Assert.False(_reconciler.ProgressOf(request.Id)!.Downloading);
        Assert.DoesNotContain("downloading 7", _target.Calls);
    }

    [Fact]
    public async Task ATargetThatCantBeAskedAboutDownloadsHasNone()
    {
        var request = Sent();
        Has(100, (1, 0, 12, false));
        _target.DownloadsFail = TargetReply.Unavailable;
        await Pass();
        Assert.Equal(new RequestProgress(false, 0, 12, false, false, false), _reconciler.ProgressOf(request.Id));
    }

    // --- A target that can't be asked ------------------------------------------------------
    [Theory]
    [InlineData(TargetReply.Unavailable)]
    [InlineData(TargetReply.Refused)]
    [InlineData(TargetReply.NotOne)]
    public async Task ATargetThatCantBeAskedSaysNothing(TargetReply reply)
    {
        var request = Sent();
        Has(100, (1, 3, 12, false));
        await Pass();
        _target.FindFails = reply;
        _library.Put(100, (1, 12));
        for (var i = 0; i < 10; i++)
        {
            _world.Clock.Advance(TimeSpan.FromHours(1));
            await Pass();
        }

        Is(request, RequestState.Sent);
        Assert.Equal(new RequestProgress(false, 3, 12, false, false, true), _reconciler.ProgressOf(request.Id));
        _target.FindFails = null;
        await Pass();
        Assert.False(_reconciler.ProgressOf(request.Id)!.Stale);
    }

    [Fact]
    public async Task ATargetThatCantBeAskedIsntAskedAboutTheRest()
    {
        Sent();
        var second = Sent(200, 1);
        _target.FindFails = TargetReply.Unavailable;
        await Pass();
        Assert.Equal(["find 100"], _target.Calls);
        Assert.Equal(RequestProgress.Unknown, _reconciler.ProgressOf(second.Id));
    }

    [Fact]
    public async Task ATargetThatHasntGotOneIsAskedAboutTheRest()
    {
        Sent();
        var second = Sent(200, 1);
        Has(200, (1, 1, 1, false));
        _library.Put(200, (1, 1));
        await Pass();
        Assert.Equal(["find 100", "find 200"], _target.Calls);
        Is(second, RequestState.Completed);
    }

    [Fact]
    public async Task WhileRequestsAreOffTheTargetIsntAsked()
    {
        var request = Sent();
        _library.Put(100, (1, 12));
        _config = _config with { Enabled = false };
        await Pass();
        Assert.Empty(_target.Calls);
        Is(request, RequestState.Sent);
    }

    [Fact]
    public async Task ALibraryThatCantBeAskedKeepsNoOtherFromBeingLookedAt()
    {
        var request = Sent();
        Has(100, (1, 12, 12, false));
        _library.Put(100, (1, 12));
        _library.Fails = new InvalidOperationException();
        Assert.Equal(1, await Pass());
        Is(request, RequestState.Sent);
        _library.Fails = null;
        await Pass();
        Is(request, RequestState.Completed);
    }

    [Fact]
    public async Task AStoppedPassAsksNothingMore()
    {
        Sent();
        await Assert.ThrowsAsync<OperationCanceledException>(() => _reconciler.PassAsync(new CancellationToken(true)));
        Assert.Empty(_target.Calls);
    }

    // --- Gone ----------------------------------------------------------------------------
    [Fact]
    public async Task WhatTheTargetGoesOnNotHavingIsGone()
    {
        var request = Sent();
        await Pass();
        _world.Clock.Advance(Reconciler.GoneWait - TimeSpan.FromMilliseconds(1));
        await Pass();
        Is(request, RequestState.Sent);
        _world.Clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(0, await Pass());
        Is(request, RequestState.Gone);
    }

    [Fact]
    public async Task OneNoIsntEnoughHoweverLate()
    {
        var request = Sent();
        _world.Clock.Advance(TimeSpan.FromDays(1));
        await Pass();
        Is(request, RequestState.Sent);
    }

    [Fact]
    public async Task AYesInBetweenStartsItAnew()
    {
        var request = Sent();
        await Pass();
        _world.Clock.Advance(TimeSpan.FromMinutes(4));
        Has(100, (1, 0, 12, false));
        await Pass();
        _target.Has.Clear();
        _world.Clock.Advance(TimeSpan.FromMinutes(4));
        await Pass();
        _world.Clock.Advance(TimeSpan.FromMinutes(4));
        await Pass();
        Is(request, RequestState.Sent);
        _world.Clock.Advance(TimeSpan.FromMinutes(1));
        await Pass();
        Is(request, RequestState.Gone);
    }

    [Fact]
    public async Task ARestartStartsItAnew()
    {
        var request = Sent();
        await Pass();
        _world.Clock.Advance(TimeSpan.FromHours(1));
        Open();
        await Pass();
        Is(request, RequestState.Sent);
    }

    [Fact]
    public async Task WhatArrivedBeforeItWasTakenOutIsCompleted()
    {
        var request = Sent();
        _library.Put(100, (1, 2));
        await Pass();
        Is(request, RequestState.Completed);
    }

    [Fact]
    public async Task WhatArrivedInPartIsGoneAllTheSame()
    {
        var request = Sent(100, 1, 2);
        _library.Put(100, (1, 12));
        await Pass();
        _world.Clock.Advance(Reconciler.GoneWait);
        await Pass();
        Is(request, RequestState.Gone);
    }

    [Fact]
    public async Task ALinkedOneTheTargetHasntGotWaitsForTheLibrary()
    {
        var request = Linked();
        for (var i = 0; i < 5; i++)
        {
            await Pass();
            _world.Clock.Advance(TimeSpan.FromHours(1));
        }

        Is(request, RequestState.Linked);
        Assert.Equal(new RequestProgress(false, 0, 0, false, false, false), _reconciler.ProgressOf(request.Id));
        _library.Put(100, (1, 1));
        await Pass();
        Is(request, RequestState.Completed);
    }

    [Fact]
    public async Task WhatWaitedForAGoneOneIsTheAdministratorsAgain()
    {
        var request = Sent();
        var other = _world.Approve(_world.MakeBefore(Rin));
        Assert.Equal(request.Id, other.LinkedTo);
        await Pass();
        _world.Clock.Advance(Reconciler.GoneWait);
        await Pass();
        Is(request, RequestState.Gone);
        Is(other, RequestState.Pending);
    }

    // --- Another target ---------------------------------------------------------------------
    [Fact]
    public async Task WhatWasSentToAnotherTargetIsntAskedOfThisOne()
    {
        var request = Sent();
        _config = _config with { Target = Guid.NewGuid() };
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(1, await Pass());
            _world.Clock.Advance(TimeSpan.FromHours(1));
        }

        Is(request, RequestState.Sent);
        Assert.Empty(_target.Calls);
        _library.Put(100, (1, 3));
        Assert.Equal(0, await Pass());
        Is(request, RequestState.Completed);
    }

    [Fact]
    public async Task WhatNobodySentIsAskedOfThisOne()
    {
        var request = Linked();
        _config = _config with { Target = Guid.NewGuid() };
        Has(100, (1, 3, 12, false));
        _library.Put(100, (1, 3));
        await Pass();
        Is(request, RequestState.Linked);
        Has(100, (1, 12, 12, false));
        _library.Put(100, (1, 12));
        await Pass();
        Is(request, RequestState.Completed);
    }

    // --- Keeping ---------------------------------------------------------------------------
    [Fact]
    public async Task ADeletedUsersRequestsGoButNotAtTheFirstWord()
    {
        var sent = Sent();
        var pending = _world.Make(Mika, 200);
        var rins = _world.Make(Rin, 300);
        Has(100, (1, 0, 12, false));
        _world.People.People.Remove(Mika);
        await Pass();
        _world.Clock.Advance(Reconciler.GoneWait - TimeSpan.FromMilliseconds(1));
        await Pass();
        Assert.Equal(3, _world.Store.All().Count);
        _world.Clock.Advance(TimeSpan.FromMilliseconds(1));
        await Pass();
        Assert.Equal([sent.Id, rins.Id], _world.Store.All().Select(r => r.Id));
        Assert.DoesNotContain(_world.Store.All(), r => r.Id == pending.Id);

        // The one under way goes once it has ended.
        Has(100, (1, 12, 12, false));
        _library.Put(100, (1, 12));
        await Pass();
        await Pass();
        Assert.Equal([rins.Id], _world.Store.All().Select(r => r.Id));
    }

    [Fact]
    public async Task ReportsAreKeptTidyByTheSamePass()
    {
        var file = new FakeRequestFile();
        var item = Guid.NewGuid();
        _library.Items[item] = new ReportedItem(item, ReportScope.Episode, Guid.NewGuid(), "Elf", 100, 5, 1, 1, null, null);
        var reports = new ReportService(new ReportStore(file, _world.Clock), new RequestGate(_world.People), _library, () => _world.Settings, _world.Clock, NullLogger<ReportService>.Instance);
        var reconciler = new Reconciler(_world.Service, new RequestGate(_world.People), () => _config, _target, _library, _world.Clock, NullLogger<Reconciler>.Instance, reports);
        var other = Guid.NewGuid();
        _library.Items[other] = _library.Items[item] with { ItemId = other };
        var closed = reports.Report(Rin, other, ReportKind.Quality, null).Value!;
        reports.Dismiss(Admin, closed.Id, closed.Revision, null);
        reports.Report(Mika, item, ReportKind.Quality, null);

        // Mika has no request, only a report: deleted, and forgotten after the wait.
        _world.People.People.Remove(Mika);
        await reconciler.PassAsync(CancellationToken.None);
        Assert.Equal(2, reports.Queue(Admin).Value!.Count);
        _world.Clock.Advance(Reconciler.GoneWait);
        await reconciler.PassAsync(CancellationToken.None);
        Assert.Equal([closed.Id], reports.Queue(Admin).Value!.Select(r => r.Id));

        // Closed ones go after ninety days.
        _world.Clock.Advance(RequestService.ClosedKept);
        await reconciler.PassAsync(CancellationToken.None);
        Assert.Empty(reports.Queue(Admin).Value!);
    }

    [Fact]
    public async Task ReportsThatCantBeReadDontHoldUpTheRequests()
    {
        var file = new FakeRequestFile { Text = "{ not json" };
        var reports = new ReportService(new ReportStore(file, _world.Clock), new RequestGate(_world.People), _library, () => _world.Settings, _world.Clock, NullLogger<ReportService>.Instance);
        var reconciler = new Reconciler(_world.Service, new RequestGate(_world.People), () => _config, _target, _library, _world.Clock, NullLogger<Reconciler>.Instance, reports);
        var pending = _world.Make(Mika, 200);
        _world.People.People.Remove(Mika);
        await reconciler.PassAsync(CancellationToken.None);
        _world.Clock.Advance(Reconciler.GoneWait);
        await reconciler.PassAsync(CancellationToken.None);
        Assert.DoesNotContain(_world.Store.All(), r => r.Id == pending.Id);
        Assert.Equal("{ not json", file.Text);
    }

    [Fact]
    public async Task AServerThatKnowsNobodyForAMomentLosesNothing()
    {
        _world.Make(Mika);
        _world.Make(Rin, 200);
        var people = _world.People.People.ToDictionary();
        for (var i = 0; i < 6; i++)
        {
            _world.People.People.Clear();
            await Pass();
            foreach (var (id, person) in people)
            {
                _world.People.People[id] = person;
            }

            _world.Clock.Advance(TimeSpan.FromMinutes(4));
            await Pass();
        }

        Assert.Equal(2, _world.Store.All().Count);
    }

    [Fact]
    public async Task OldClosedOnesGo()
    {
        _world.Reach(RequestState.Declined);
        _world.Clock.Advance(RequestService.ClosedKept);
        await Pass();
        Assert.Empty(_world.Store.All());
    }

    [Fact]
    public async Task WhatWaitsNoMoreIsForgotten()
    {
        var request = Sent();
        Has(100, (1, 0, 12, false));
        await Pass();
        Assert.NotNull(_reconciler.ProgressOf(request.Id));
        _world.Service.Complete(request.Id);
        await Pass();
        Assert.Null(_reconciler.ProgressOf(request.Id));
    }

    [Fact]
    public async Task AFailureToSaveIsTold()
    {
        Sent();
        Has(100, (1, 12, 12, false));
        _library.Put(100, (1, 12));
        _world.File.WriteFails = new IOException();
        await Assert.ThrowsAsync<RequestStoreException>(Pass);
        _world.File.WriteFails = null;
        Assert.Equal(0, await Pass());
    }
}

/// <summary>When it looks.</summary>
public class ReconcileClockTests
{
    private readonly FakeClock _clock = new();
    private readonly ReconcileClock _when;

    public ReconcileClockTests() => _when = new ReconcileClock(_clock);

    private void After(double seconds) => _clock.Advance(TimeSpan.FromSeconds(seconds));

    [Fact]
    public void EveryFiveMinutes()
    {
        Assert.False(_when.Due());
        After(299.999);
        Assert.False(_when.Due());
        After(0.001);
        Assert.True(_when.Due());
        Assert.False(_when.Due());
        After(300);
        Assert.True(_when.Due());
    }

    [Fact]
    public void SoonAfterTheLibraryIsQuiet()
    {
        _when.Hint();
        After(9.999);
        Assert.False(_when.Due());
        _when.Hint();
        After(9.999);
        Assert.False(_when.Due());
        After(0.001);
        Assert.True(_when.Due());
        After(60);
        Assert.False(_when.Due());
    }

    [Fact]
    public void ALibraryThatIsNeverQuietIsWaitedForAMinute()
    {
        for (var i = 0; i < 12; i++)
        {
            _when.Hint();
            Assert.False(_when.Due());
            After(5);
        }

        _when.Hint();
        Assert.True(_when.Due());

        // And the next minute is another's.
        _when.Hint();
        After(5);
        Assert.False(_when.Due());
    }

    [Fact]
    public void WhenSomeoneLooksAndTheLastLookIsOld()
    {
        _when.Ask();
        Assert.False(_when.Due());
        After(29.999);
        _when.Ask();
        Assert.False(_when.Due());
        After(0.001);
        _when.Ask();
        Assert.True(_when.Due());
        _when.Ask();
        Assert.False(_when.Due());
    }
}

/// <summary>The service around it.</summary>
public class ReconcileServiceTests
{
    [Fact]
    public async Task ItLooksWhenToldTheLibraryChangedAndStops()
    {
        var world = new RequestWorld();
        var target = new FakeTarget(world.Clock);
        var config = new RequestConfig { Enabled = true, SonarrUrl = "a", SonarrKey = "k", TmdbToken = "t" };
        var library = new FakeLibrary();
        var request = world.Reach(RequestState.Linked);
        var reconciler = new Reconciler(world.Service, new RequestGate(world.People), () => config, target, library, world.Clock, NullLogger<Reconciler>.Instance);
        var when = new ReconcileClock(world.Clock);
        var manager = DispatchProxy.Create<ILibraryManager, Events>();
        var events = (Events)(object)manager;
        using var service = new ReconcileService(reconciler, when, manager, NullLogger<ReconcileService>.Instance);
        await service.StartAsync(CancellationToken.None);
        Assert.Equal(["ItemAdded", "ItemUpdated"], events.Handlers.Keys.Order());

        // Something else than a series' isn't a hint.
        events.Raise("ItemAdded", new Movie());
        world.Clock.Advance(TimeSpan.FromSeconds(60));
        await Task.Delay(1500);
        Assert.Empty(target.Calls);

        // A failure doesn't end it.
        target.Before = _ => throw new InvalidOperationException();
        events.Raise("ItemUpdated", new Series());
        world.Clock.Advance(ReconcileClock.Quiet);
        Assert.True(await Until(() => target.Calls.Count == 1));
        target.Before = _ => { };
        target.Has[100] = new TargetSeries(7, 4, SeriesType.Standard, [1]) { Progress = new Dictionary<int, SeasonProgress> { [1] = new(1, 1, false) } };
        library.Put(100, (1, 1));
        events.Raise("ItemAdded", new Episode());
        world.Clock.Advance(ReconcileClock.Quiet);
        Assert.True(await Until(() => world.Get(request.Id).State == RequestState.Completed));
        await service.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.All(events.Handlers.Values, h => Assert.Null(h));
        var finds = library.Finds;
        world.Clock.Advance(TimeSpan.FromHours(1));
        await Task.Delay(1500);
        Assert.Equal(finds, library.Finds);
    }

    private static async Task<bool> Until(Func<bool> done)
    {
        for (var i = 0; i < 250 && !done(); i++)
        {
            await Task.Delay(20);
        }

        return done();
    }

    /// <summary>Jellyfin's library manager, of which only its events are used.</summary>
    public class Events : DispatchProxy
    {
        public Dictionary<string, Delegate?> Handlers { get; } = [];

        public void Raise(string name, BaseItem item) => ((EventHandler<ItemChangeEventArgs>?)Handlers[name])?.Invoke(this, new ItemChangeEventArgs { Item = item });

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var name = targetMethod!.Name;
            if (name.StartsWith("add_", StringComparison.Ordinal))
            {
                Handlers[name[4..]] = Delegate.Combine(Handlers.GetValueOrDefault(name[4..]), (Delegate)args![0]!);
            }
            else if (name.StartsWith("remove_", StringComparison.Ordinal))
            {
                Handlers[name[7..]] = Delegate.Remove(Handlers.GetValueOrDefault(name[7..]), (Delegate)args![0]!);
            }

            return null;
        }
    }
}

/// <summary>What is told of the library, and to whom.</summary>
public class RequestLibraryTests
{
    private readonly FakeLibrary _library = new();

    private static MyRequest Told(RequestState state, SeenSeries? seen = null, RequestProgress? progress = null)
    {
        var world = new RequestWorld();
        var request = world.Reach(state);
        return MyRequest.Of(request with { ChangedAt = request.CreatedAt.AddHours(1) }, seen, progress);
    }

    [Fact]
    public void OneSeesTheSeasonsOfWhichTheySeeAnEpisode()
    {
        var there = _library.Put(100, (1, 2), (2, 2), (3, 0));
        Assert.Equal(there.Id, _library.SeenBy(Mika, 100, 1)!.ItemId);
        Assert.Equal([1, 2], _library.SeenBy(Mika, 100, 1)!.Seasons.Order());
        _library.Hidden.Add((Mika, there.Seasons[1].Episodes[0]));
        Assert.Equal([1, 2], _library.SeenBy(Mika, 100, 1)!.Seasons.Order());
        _library.Hidden.Add((Mika, there.Seasons[1].Episodes[1]));
        Assert.Equal([2], _library.SeenBy(Mika, 100, 1)!.Seasons.Order());
        Assert.Equal([1, 2], _library.SeenBy(Rin, 100, 1)!.Seasons.Order());
    }

    [Fact]
    public void ASeriesWithoutAnythingToSeeIsntThere()
    {
        Assert.Null(_library.SeenBy(Mika, 100, 1));
        _library.Put(100);
        Assert.Null(_library.SeenBy(Mika, 100, 1));
        var there = _library.Put(100, (1, 1));
        _library.Hidden.Add((Mika, there.Seasons[1].Episodes[0]));
        Assert.Null(_library.SeenBy(Mika, 100, 1));
    }

    [Fact]
    public void AHiddenSeriesIsntThereWhateverItsEpisodes()
    {
        var hidden = _library.Put(100, (1, 1));
        _library.Hide(Mika, hidden);
        Assert.Null(_library.SeenBy(Mika, 100, 1));
        var other = _library.Put(100, (2, 1));
        Assert.Equal((other.Id, 1), (_library.SeenBy(Mika, 100, 1)!.ItemId, _library.SeenBy(Mika, 100, 1)!.Seasons.Count));
    }

    [Fact]
    public void SeasonsOfSeveralLibrariesAddUp()
    {
        var first = _library.Put(100, (1, 1));
        _library.Put(100, (2, 1));
        var seen = _library.SeenBy(Mika, 100, 1)!;
        Assert.Equal(first.Id, seen.ItemId);
        Assert.Equal([1, 2], seen.Seasons.Order());
    }

    [Fact]
    public void ARequesterWhoSeesNothingIsToldNothingOfTheLibrary()
    {
        foreach (var state in new[] { RequestState.Approved, RequestState.Sending, RequestState.Sent, RequestState.Failed, RequestState.NeedsAdmin, RequestState.Linked, RequestState.Completed })
        {
            var told = Told(state);
            Assert.Equal(("approved", null, told.CreatedAt), (told.State, told.ItemId, told.ChangedAt));
        }
    }

    [Fact]
    public void ARequesterWhoSeesOtherSeasonsIsToldNoMore()
    {
        var other = new SeenSeries(Guid.NewGuid(), new HashSet<int> { 2 });
        foreach (var state in new[] { RequestState.Sent, RequestState.Linked, RequestState.Completed })
        {
            Assert.Equal(("approved", null), (Told(state, other).State, Told(state, other).ItemId));
        }
    }

    [Theory]
    [InlineData(RequestState.Completed, "completed")]
    [InlineData(RequestState.Sent, "partly-available")]
    [InlineData(RequestState.Linked, "partly-available")]
    [InlineData(RequestState.Approved, "approved")]
    [InlineData(RequestState.Sending, "approved")]
    [InlineData(RequestState.Failed, "approved")]
    [InlineData(RequestState.NeedsAdmin, "approved")]
    [InlineData(RequestState.Pending, "pending")]
    [InlineData(RequestState.Declined, "declined")]
    [InlineData(RequestState.Cancelled, "cancelled")]
    [InlineData(RequestState.Gone, "gone")]
    public void ARequesterWhoSeesSomeIsToldWhatItIs(RequestState state, string word)
    {
        var seen = new SeenSeries(Guid.NewGuid(), new HashSet<int> { 1 });
        Assert.Equal((word, seen.ItemId), (Told(state, seen).State, Told(state, seen).ItemId));
    }

    [Theory]
    [InlineData(RequestState.Sent, "downloading")]
    [InlineData(RequestState.Linked, "approved")]
    [InlineData(RequestState.Completed, "approved")]
    [InlineData(RequestState.NeedsAdmin, "approved")]
    public void ADownloadIsToldOnlyOfWhatWasSentForThem(RequestState state, string word)
    {
        // What was linked to may be somebody else's, in a library they can't see.
        Assert.Equal(word, Told(state, null, new RequestProgress(true, 1, 2, false, false, false)).State);
        Assert.Equal("approved", Told(state, null, new RequestProgress(false, 1, 2, false, false, false)).State);
    }

    [Fact]
    public void WhenItWasCompletedIsToldOnlyToWhoSeesIt()
    {
        var seen = new SeenSeries(Guid.NewGuid(), new HashSet<int> { 1 });
        var told = Told(RequestState.Completed, seen);
        Assert.Equal(told.CreatedAt.AddHours(1), told.ChangedAt);
        Assert.Equal(told.CreatedAt, Told(RequestState.Sent, seen).ChangedAt);
        Assert.Equal(told.CreatedAt.AddHours(1), Told(RequestState.Declined).ChangedAt);
    }
}
