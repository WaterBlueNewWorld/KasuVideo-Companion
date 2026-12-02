// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using Jellyfin.Plugin.KasuVideoCompanion.Requests;
using Microsoft.Extensions.Logging.Abstractions;
using static Jellyfin.Plugin.KasuVideoCompanion.Tests.RequestWorld;

namespace Jellyfin.Plugin.KasuVideoCompanion.Tests;

/// <summary>The server stops dead.</summary>
public sealed class CrashException : Exception
{
}

/// <summary>A target in memory. It refuses a series it has, as Sonarr does.</summary>
public sealed class FakeTarget : ISeriesTarget
{
    private readonly FakeClock _clock;
    private readonly List<(DateTime At, TargetSeries Series, int TvdbId)> _late = [];
    private int _nextId = 40;

    public FakeTarget(FakeClock clock) => _clock = clock;

    public Dictionary<int, TargetSeries> Has { get; } = [];

    public Dictionary<int, LookedUpSeries> Knows { get; } = new() { [100] = new(100, "Series 100", 2023, [0, 1, 2, 3]), [200] = new(200, "Series 200", 2020, [1]) };

    public List<string> Calls { get; } = [];

    /// <summary>The adds that took effect.</summary>
    public List<SeriesRequest> Added { get; } = [];

    /// <summary>Runs before a call has its effect; what it throws, the call throws.</summary>
    public Action<string> Before { get; set; } = _ => { };

    /// <summary>Runs after it has had it.</summary>
    public Action<string> After { get; set; } = _ => { };

    public TargetReply? FindFails { get; set; }

    public TargetReply? LookupFails { get; set; }

    /// <summary>The seasons being downloaded, by the target's own id of the series.</summary>
    public Dictionary<int, int[]> Downloads { get; } = [];

    public TargetReply? DownloadsFail { get; set; }

    /// <summary>What an add answers, whatever became of it.</summary>
    public AddReply? AddSays { get; set; }

    /// <summary>Whether an add takes effect.</summary>
    public bool AddWorks { get; set; } = true;

    /// <summary>When set, an add takes effect only after this long.</summary>
    public TimeSpan? AddTakes { get; set; }

    public Task<TargetAnswer<LookedUpSeries>> LookupAsync(RequestConfig to, int tvdbId, CancellationToken cancellationToken) => Do("lookup", tvdbId, () =>
        LookupFails is { } fails ? new TargetAnswer<LookedUpSeries>(fails, null)
        : Knows.TryGetValue(tvdbId, out var series) ? new TargetAnswer<LookedUpSeries>(TargetReply.Ok, series)
        : new TargetAnswer<LookedUpSeries>(TargetReply.None, null));

    public Task<TargetAnswer<TargetSeries>> FindAsync(RequestConfig to, int tvdbId, CancellationToken cancellationToken) => Do("find", tvdbId, () =>
    {
        Land();
        return FindFails is { } fails ? new TargetAnswer<TargetSeries>(fails, null)
            : Has.TryGetValue(tvdbId, out var series) ? new TargetAnswer<TargetSeries>(TargetReply.Ok, series)
            : new TargetAnswer<TargetSeries>(TargetReply.None, null);
    });

    public Task<(AddReply Reply, int? SeriesId)> AddAsync(RequestConfig to, SeriesRequest request, LookedUpSeries series, CancellationToken cancellationToken) => Do("add", request.TvdbId, () =>
    {
        Land();
        if (Has.ContainsKey(request.TvdbId))
        {
            return (AddSays ?? AddReply.Refused, (int?)null);
        }

        if (!AddWorks)
        {
            return (AddSays ?? AddReply.Unclear, null);
        }

        var made = new TargetSeries(++_nextId, request.Options!.ProfileId, request.Options.Type, request.Seasons);
        Added.Add(request);
        if (AddTakes is { } takes)
        {
            _late.Add((_clock.Now + takes, made, request.TvdbId));
        }
        else
        {
            Has[request.TvdbId] = made;
        }

        return (AddSays ?? AddReply.Added, AddSays is null ? made.Id : null);
    });

    public Task<TargetAnswer<TargetDownloads>> DownloadingAsync(RequestConfig to, int seriesId, CancellationToken cancellationToken) => Do("downloading", seriesId, () =>
        DownloadsFail is { } fails ? new TargetAnswer<TargetDownloads>(fails, null)
        : new TargetAnswer<TargetDownloads>(TargetReply.Ok, new TargetDownloads(Downloads.GetValueOrDefault(seriesId) ?? [])));

    /// <summary>Gets or sets what the target offers.</summary>
    public TargetChoices Choices { get; set; } = new([new(4, "HD")], [new("/tv", true)]);

    /// <summary>Gets how often it was asked what it offers.</summary>
    public int ChoicesAsked { get; private set; }

    public Task<TargetAnswer<TargetChoices>> ChoicesAsync(RequestConfig to, CancellationToken cancellationToken)
    {
        ChoicesAsked++;
        return Task.FromResult(FindFails is { } fails ? new TargetAnswer<TargetChoices>(fails, null) : new TargetAnswer<TargetChoices>(TargetReply.Ok, Choices));
    }

    public Task<TargetReply> CheckAsync(string url, string key, CancellationToken cancellationToken) => Task.FromResult(TargetReply.Ok);

    private void Land()
    {
        foreach (var late in _late.Where(l => l.At <= _clock.Now).ToArray())
        {
            Has.TryAdd(late.TvdbId, late.Series);
            _late.Remove(late);
        }
    }

    private async Task<T> Do<T>(string what, int tvdbId, Func<T> effect)
    {
        await Task.Yield();
        Calls.Add($"{what} {tvdbId}");
        Before(what);
        var answer = effect();
        After(what);
        return answer;
    }
}

/// <summary>Sending: whatever happens, the target has a series once, and what became of a request is known in the end.</summary>
public class RequestSendTests
{
    private readonly RequestWorld _world = new();
    private readonly FakeTarget _target;
    private RequestConfig _config = new() { Enabled = true, SonarrUrl = "http://a", SonarrKey = "k", TmdbToken = "t", Target = Guid.Parse("99999999-9999-9999-9999-999999999999") };
    private SendWorker _worker;

    public RequestSendTests()
    {
        _target = new FakeTarget(_world.Clock);
        _world.Settings = _world.Settings with { Target = _config.Target };
        _worker = Open();
    }

    private RequestService Service => _world.Service;

    /// <summary>As after a restart: only the disk and the target are what they were.</summary>
    private SendWorker Open()
    {
        _world.Open();
        return _worker = new SendWorker(_world.Service, () => _config, _target, _world.Clock, NullLogger<SendWorker>.Instance);
    }

    private SeriesRequest Approved(int tvdb = 100, params int[] seasons) => _world.Approve(_world.Make(Mika, tvdb, seasons));

    private Task<bool> Step() => _worker.StepAsync(CancellationToken.None);

    /// <summary>Steps, with time passing, until nothing more happens.</summary>
    private async Task Settle(int minutes = 12)
    {
        for (var i = 0; i < minutes * 2; i++)
        {
            for (var steps = 0; await Step(); steps++)
            {
                Assert.True(steps < 50, "it goes round and round");
            }

            _world.Clock.Advance(TimeSpan.FromSeconds(30));
        }
    }

    private void Is(SeriesRequest request, RequestState state, string? problem = null)
    {
        var now = _world.Get(request.Id);
        Assert.Equal((state, problem), (now.State, now.Problem));
        Assert.Equal(state == RequestState.Sending, now.AttemptId is not null);
    }

    // --- The way it should go ---------------------------------------------------
    [Fact]
    public async Task AnApprovedRequestIsSentOnce()
    {
        var request = Approved(100, 2, 1);
        Assert.True(await Step());
        Is(request, RequestState.Sent);
        Assert.Equal(["find 100", "lookup 100", "add 100"], _target.Calls);
        var sent = Assert.Single(_target.Added);
        Assert.Equal((100, Options), (sent.TvdbId, sent.Options));
        Assert.Equal([1, 2], sent.Seasons);
        Assert.Equal((41, 1), (_world.Get(request.Id).TargetSeriesId, _world.Get(request.Id).Attempts));
        Assert.False(await Step());
        Assert.Equal(3, _target.Calls.Count);
    }

    [Fact]
    public async Task NothingIsDoneWithoutAnythingApproved()
    {
        _world.Make(Mika);
        Assert.False(await Step());
        Assert.Empty(_target.Calls);
    }

    [Fact]
    public async Task SeveralAreSentOneAfterAnother()
    {
        var first = Approved();
        var second = Approved(200, 1);
        Assert.True(await Step());
        Is(second, RequestState.Approved);
        Assert.True(await Step());
        Is(first, RequestState.Sent);
        Is(second, RequestState.Sent);
    }

    [Fact]
    public async Task WhatIsSavedBeforeTheAddIsThatItIsBeingMade()
    {
        var request = Approved();
        string? saved = null;
        _target.Before = what => saved = what == "add" ? _world.File.Text : saved;
        await Step();
        Assert.Contains("\"State\": \"Sending\"", saved, StringComparison.Ordinal);
        Assert.Contains("\"Asked\": true", saved, StringComparison.Ordinal);
        Is(request, RequestState.Sent);
    }

    // --- Dying at every step ------------------------------------------------------
    [Fact]
    public async Task WhereverTheServerDiesTheSeriesIsAddedOnceAndKnown()
    {
        var died = 0;
        foreach (var after in new[] { false, true })
        {
            for (var at = 1; at <= 20; at++)
            {
                var test = new RequestSendTests();
                var request = test.Approved(100, 1, 3);
                var events = 0;
                void Event(bool isAfter)
                {
                    if (isAfter == after && ++events == at)
                    {
                        throw new CrashException();
                    }
                }

                test._target.Before = _ => Event(false);
                test._target.After = _ => Event(true);
                test._world.File.Before = () => Event(false);
                test._world.File.After = () => Event(true);
                try
                {
                    await test.Step();
                }
                catch (CrashException)
                {
                    died++;
                }

                test._target.Before = test._target.After = _ => { };
                test._world.File.Before = test._world.File.After = () => { };
                test.Open();
                await test.Settle();
                test.Is(request, RequestState.Sent);
                Assert.Equal([1, 3], Assert.Single(test._target.Added).Seasons);
                Assert.Equal(test._target.Has[100].Id, test._world.Get(request.Id).TargetSeriesId);
            }
        }

        // Three calls and three writes, before and after each.
        Assert.Equal(12, died);
    }

    [Fact]
    public async Task WhereverTheDiskFailsTheSeriesIsAddedOnceAndKnown()
    {
        for (var at = 1; at <= 4; at++)
        {
            var test = new RequestSendTests();
            var request = test.Approved();
            var writes = 0;
            test._world.File.Before = () =>
            {
                if (++writes == at)
                {
                    throw new IOException("full");
                }
            };
            for (var i = 0; i < 40; i++)
            {
                try
                {
                    for (var steps = 0; await test.Step(); steps++)
                    {
                        Assert.True(steps < 50, "it goes round and round");
                    }
                }
                catch (RequestStoreException)
                {
                    // As the service does: it goes on at the next step, without a restart.
                }

                test._world.Clock.Advance(TimeSpan.FromSeconds(30));
            }

            test.Is(request, RequestState.Sent);
            Assert.Single(test._target.Added);
        }
    }

    // --- Answers that don't come ---------------------------------------------------
    [Fact]
    public async Task ALostAnswerToAnAddThatWorkedIsFoundOutAbout()
    {
        var request = Approved();
        _target.AddSays = AddReply.Unclear;
        await Step();
        Is(request, RequestState.Sending);
        await Step();
        Is(request, RequestState.Sent);
        Assert.Equal(41, _world.Get(request.Id).TargetSeriesId);
        Assert.Single(_target.Calls, c => c == "add 100");
    }

    [Fact]
    public async Task TheTargetsNoIsntBelievedAtOnce()
    {
        var request = Approved();
        _target.AddWorks = false;
        await Step();
        _target.AddWorks = true;
        _world.Clock.Advance(SendWorker.Settling - TimeSpan.FromMilliseconds(1));
        await Step();
        Is(request, RequestState.Sending);
        Assert.Single(_target.Calls, c => c == "add 100");
        _world.Clock.Advance(TimeSpan.FromMilliseconds(1));
        await Step();
        Is(request, RequestState.Sent);
        Assert.Equal(2, _target.Calls.Count(c => c == "add 100"));
    }

    [Fact]
    public async Task AnAddThatArrivesLateIsTheOnlyOne()
    {
        foreach (var seconds in new[] { 1, 30, 119, 121, 300 })
        {
            var test = new RequestSendTests();
            var request = test.Approved();
            test._target.AddSays = AddReply.Unclear;
            test._target.AddTakes = TimeSpan.FromSeconds(seconds);
            await test.Step();
            test._target.AddTakes = null;
            test._target.AddSays = null;
            await test.Settle();
            test.Is(request, RequestState.Sent);
            Assert.Single(test._target.Has);
            Assert.Equal(test._target.Has[100].Id, test._world.Get(request.Id).TargetSeriesId);
        }
    }

    [Fact]
    public async Task ALateFirstAddThatMakesTheSecondBeRefusedIsStillOurs()
    {
        var request = Approved();
        _target.AddWorks = false;
        await Step();
        _world.Clock.Advance(SendWorker.Settling);

        // It lands between the question and the second add.
        _target.Before = what =>
        {
            if (what == "add")
            {
                _target.Has[100] = new TargetSeries(77, Options.ProfileId, Options.Type, [1]);
            }
        };
        await Step();
        Is(request, RequestState.Sent);
        Assert.Equal(77, _world.Get(request.Id).TargetSeriesId);
    }

    [Fact]
    public async Task AddsThatComeToNothingAreTheAdministratorsInTheEnd()
    {
        var request = Approved();
        _target.AddWorks = false;
        await Settle(30);
        Is(request, RequestState.NeedsAdmin, RequestProblems.NoAnswer);
        Assert.Equal(3, _target.Calls.Count(c => c == "add 100"));
        _target.AddWorks = true;
        _world.Ok(Service.Retry(Admin, request.Id, _world.Get(request.Id).Revision, null));
        await Settle();
        Is(request, RequestState.Sent);
    }

    [Fact]
    public async Task AnotherSeriesIsntHeldUpByOneThatIsUnclear()
    {
        var first = Approved();
        _target.AddWorks = false;
        await Step();
        _target.AddWorks = true;
        var second = Approved(200, 1);
        await Step();
        Is(first, RequestState.Sending);
        Is(second, RequestState.Sent);
    }

    [Fact]
    public async Task BeingStoppedInTheMiddleOfAnAddLeavesItToBeFoundOut()
    {
        var request = Approved();
        _target.After = what =>
        {
            if (what == "add")
            {
                throw new OperationCanceledException();
            }
        };
        await Assert.ThrowsAsync<OperationCanceledException>(Step);
        _target.After = _ => { };
        Is(request, RequestState.Sending);
        Open();
        await Step();
        Is(request, RequestState.Sent);
        Assert.Single(_target.Added);
    }

    [Fact]
    public async Task AStoppedStepAsksNothingMore()
    {
        var request = Approved();
        _target.AddWorks = false;
        await Step();
        var calls = _target.Calls.Count;
        await Assert.ThrowsAsync<OperationCanceledException>(() => _worker.StepAsync(new CancellationToken(true)));
        Assert.Equal(calls, _target.Calls.Count);
        Is(request, RequestState.Sending);
    }

    // --- What the target says --------------------------------------------------------
    [Fact]
    public async Task ASeriesThatWasThereIsTheAdministrators()
    {
        // Even when it looks just as ours would: nothing was ever asked for this one.
        _target.Has[100] = new TargetSeries(9, Options.ProfileId, Options.Type, [1]);
        var request = Approved();
        await Step();
        Is(request, RequestState.NeedsAdmin, RequestProblems.AlreadyThere);
        Assert.Equal((9, 0), (_world.Get(request.Id).TargetSeriesId, _world.Get(request.Id).Attempts));
        Assert.Equal(["find 100"], _target.Calls);
    }

    [Theory]
    [InlineData(5, SeriesType.Standard, 1)]
    [InlineData(4, SeriesType.Anime, 1)]
    [InlineData(4, null, 1)]
    [InlineData(4, SeriesType.Standard, 2)]
    public async Task OneThatDoesntLookAsOursWouldIsTheAdministrators(int profile, SeriesType? type, int season)
    {
        var request = Approved();
        _target.AddWorks = false;
        await Step();
        _target.Has[100] = new TargetSeries(9, profile, type, [season]);
        await Step();
        Is(request, RequestState.NeedsAdmin, RequestProblems.AlreadyThere);
    }

    [Fact]
    public async Task SeasonsMoreOrFewerThanOursAreNotOurs()
    {
        foreach (var seasons in new[] { new[] { 1 }, [1, 2, 3], [] })
        {
            var test = new RequestSendTests();
            var request = test.Approved(100, 1, 2);
            test._target.AddWorks = false;
            await test.Step();
            test._target.Has[100] = new TargetSeries(9, Options.ProfileId, Options.Type, seasons);
            await test.Step();
            test.Is(request, RequestState.NeedsAdmin, RequestProblems.AlreadyThere);
        }
    }

    [Fact]
    public async Task ARefusedOneIsFailed()
    {
        var request = Approved();
        (_target.AddWorks, _target.AddSays) = (false, AddReply.Refused);
        await Step();
        Is(request, RequestState.Failed, RequestProblems.Refused);
        Assert.Equal(["find 100", "lookup 100", "add 100", "find 100"], _target.Calls);
    }

    [Fact]
    public async Task ARefusalThatCantBeLookedIntoIsFoundOutAboutLater()
    {
        var request = Approved();
        (_target.AddWorks, _target.AddSays) = (false, AddReply.Refused);
        _target.Before = what => _target.FindFails = what == "add" ? TargetReply.Unavailable : _target.FindFails;
        await Step();
        Is(request, RequestState.Sending);
        _target.Before = _ => { };
        _target.FindFails = null;
        await Settle(30);
        Is(request, RequestState.Failed, RequestProblems.Refused);
    }

    [Fact]
    public async Task SomeoneElsesAddInBetweenIsTheAdministrators()
    {
        var request = Approved();
        _target.Before = what =>
        {
            if (what == "add")
            {
                _target.Has[100] = new TargetSeries(9, 1, SeriesType.Standard, [1, 2, 3]);
            }
        };
        await Step();
        Is(request, RequestState.NeedsAdmin, RequestProblems.AlreadyThere);
    }

    [Fact]
    public async Task ASeriesItDoesntKnowIsFailed()
    {
        _target.Knows.Clear();
        var request = Approved();
        await Step();
        Is(request, RequestState.Failed, RequestProblems.Unknown);
        Assert.DoesNotContain("add 100", _target.Calls);
    }

    [Fact]
    public async Task SeasonsItHasNoMoreAreFailedBeforeAnythingIsAsked()
    {
        _target.Knows[100] = _target.Knows[100] with { Seasons = [0, 1, 2] };
        var request = Approved(100, 1, 3);
        await Step();
        Is(request, RequestState.Failed, RequestProblems.SeasonsGone);
        Assert.DoesNotContain("add 100", _target.Calls);
    }

    [Theory]
    [InlineData(TargetReply.Unavailable)]
    [InlineData(TargetReply.Refused)]
    [InlineData(TargetReply.NotOne)]
    public async Task ATargetThatCantBeAskedIsWaitedForLongerAndLonger(TargetReply reply)
    {
        var request = Approved();
        _target.FindFails = reply;
        var waits = new List<double>();
        var last = _world.Clock.Now;
        for (var i = 0; i < 20_000 && waits.Count < 8; i++)
        {
            var before = _target.Calls.Count;
            await Step();
            Is(request, RequestState.Approved);
            if (_target.Calls.Count > before)
            {
                waits.Add((_world.Clock.Now - last).TotalSeconds);
                last = _world.Clock.Now;
            }

            _world.Clock.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.Equal([0, 15, 30, 60, 120, 240, 300, 300], waits);
        Assert.Equal(0, _world.Get(request.Id).Attempts);
        _target.FindFails = null;
        _world.Clock.Advance(SendWorker.LongestPause);
        await Step();
        Is(request, RequestState.Sent);
    }

    [Theory]
    [InlineData(TargetReply.Unavailable)]
    [InlineData(TargetReply.Refused)]
    public async Task ALookupThatCantBeHadIsWaitedFor(TargetReply reply)
    {
        var request = Approved();
        _target.LookupFails = reply;
        await Step();
        Is(request, RequestState.Approved);
        Assert.False(await Step());
        Assert.Equal(["find 100", "lookup 100"], _target.Calls);
    }

    [Fact]
    public async Task AnAddThatNeverGotThereIsWaitedFor()
    {
        var request = Approved();
        (_target.AddWorks, _target.AddSays) = (false, AddReply.NotAsked);
        await Step();
        Is(request, RequestState.Approved);
        Assert.False(await Step());
        (_target.AddWorks, _target.AddSays) = (true, null);
        _world.Clock.Advance(SendWorker.FirstPause);
        await Step();
        Is(request, RequestState.Sent);
    }

    [Fact]
    public async Task WhatIsUnclearIsntAskedAboutWhileTheTargetCantBeAsked()
    {
        var request = Approved();
        _target.AddWorks = false;
        await Step();
        _target.FindFails = TargetReply.Unavailable;
        await Step();
        var calls = _target.Calls.Count;
        await Step();
        Assert.Equal(calls, _target.Calls.Count);
        _world.Clock.Advance(TimeSpan.FromHours(1));
        await Step();
        Is(request, RequestState.Sending);
        Assert.Equal(calls + 1, _target.Calls.Count);
    }

    [Fact]
    public async Task AnAnswerMakesTheNextPauseShortAgain()
    {
        Approved();
        _target.FindFails = TargetReply.Unavailable;
        for (var i = 0; i < 4; i++)
        {
            await Step();
            _world.Clock.Advance(SendWorker.LongestPause);
        }

        _target.FindFails = null;
        await Step();
        Approved(200, 1);
        _target.FindFails = TargetReply.Unavailable;
        await Step();
        _target.FindFails = null;
        _world.Clock.Advance(SendWorker.FirstPause - TimeSpan.FromMilliseconds(1));
        Assert.False(await Step());
        _world.Clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.True(await Step());
    }

    [Fact]
    public async Task NewSettingsEndThePause()
    {
        var request = Approved();
        _target.FindFails = TargetReply.Refused;
        await Step();
        _target.FindFails = null;
        Assert.False(await Step());
        _worker.Resume();
        Assert.True(await Step());
        Is(request, RequestState.Sent);
    }

    [Fact]
    public async Task WhatFailsWithTheOldSettingsDoesntHoldUpTheNew()
    {
        // They are saved while the target is being asked.
        var request = Approved();
        _target.FindFails = TargetReply.Refused;
        _target.Before = _ => _worker.Resume();
        await Step();
        _target.Before = _ => { };
        _target.FindFails = null;
        Assert.True(await Step());
        Is(request, RequestState.Sent);
    }

    [Fact]
    public async Task WhatFailsWithTheNewSettingsIsWaitedForAsBefore()
    {
        Approved();
        _worker.Resume();
        _target.FindFails = TargetReply.Refused;
        await Step();
        _target.FindFails = null;
        Assert.False(await Step());
    }

    [Fact]
    public async Task AfterNewSettingsThePauseIsShortAgain()
    {
        Approved();
        _target.FindFails = TargetReply.Refused;
        for (var i = 0; i < 4; i++)
        {
            await Step();
            _world.Clock.Advance(SendWorker.LongestPause);
        }

        _worker.Resume();
        await Step();
        _target.FindFails = null;
        _world.Clock.Advance(SendWorker.FirstPause);
        Assert.True(await Step());
    }

    [Fact]
    public async Task NothingIsSentWhileRequestsAreOff()
    {
        var request = Approved();
        _world.Settings = _world.Settings with { Enabled = false };
        Assert.False(await Step());
        Is(request, RequestState.Approved);
        Assert.Empty(_target.Calls);
    }

    // --- Another target ---------------------------------------------------------------
    [Theory]
    [InlineData("find")]
    [InlineData("lookup")]
    public async Task ATargetChangedBeforeTheAddIsntAskedForIt(string during)
    {
        var request = Approved();
        _target.After = what =>
        {
            if (what == during)
            {
                Change();
                Service.TargetChanged();
            }
        };
        await Step();
        Is(request, RequestState.NeedsAdmin, RequestProblems.TargetChanged);
        Assert.Empty(_target.Added);
    }

    [Fact]
    public async Task ATargetChangedDuringTheAddLeavesItToTheAdministrator()
    {
        var request = Approved();
        _target.After = what =>
        {
            if (what == "add")
            {
                Change();
                Service.TargetChanged();
            }
        };
        await Step();
        Is(request, RequestState.NeedsAdmin, RequestProblems.TargetChanged);
    }

    [Fact]
    public async Task AnotherTargetIsntAskedWhatBecameOfASend()
    {
        // Even when the requests weren't told that it changed.
        var request = Approved();
        _target.AddWorks = false;
        await Step();
        Change();
        var calls = _target.Calls.Count;
        await Step();
        Is(request, RequestState.NeedsAdmin, RequestProblems.TargetChanged);
        Assert.Null(_world.Get(request.Id).Options);
        Assert.Equal(calls, _target.Calls.Count);
    }

    [Fact]
    public async Task SettingsSavedBetweenReadingThemAndTheClaimAreReadAnew()
    {
        // The worker read the old settings; the claim is by the new ones.
        var old = _config;
        Change();
        var request = Approved();
        var reads = 0;
        _worker = new SendWorker(_world.Service, () => reads++ == 0 ? old : _config, _target, _world.Clock, NullLogger<SendWorker>.Instance);
        Assert.True(await Step());
        Is(request, RequestState.Approved);
        Assert.Empty(_target.Calls);
        Assert.True(await Step());
        Is(request, RequestState.Sent);
    }

    [Fact]
    public async Task ASeriesTheNewTargetHasIsntOursHoweverOftenTheOldOneWasAsked()
    {
        var request = Approved();
        _target.AddWorks = false;
        await Step();
        Change();
        Service.TargetChanged();
        _target.Has[100] = new TargetSeries(9, Options.ProfileId, Options.Type, [1]);
        _world.Ok(Service.Retry(Admin, request.Id, _world.Get(request.Id).Revision, Options));
        await Step();
        Is(request, RequestState.NeedsAdmin, RequestProblems.AlreadyThere);
    }

    private void Change()
    {
        _config = _config with { Target = Guid.NewGuid(), SonarrUrl = "http://b" };
        _world.Settings = _world.Settings with { Target = _config.Target };
    }

    // --- The service around it -------------------------------------------------------
    [Fact]
    public async Task TheServiceSendsWhatIsApprovedWithoutBeingAskedAndStops()
    {
        var config = new RequestConfigService(new FakeRequestFile(), new RequestGate(_world.People), _world.Clock, NullLogger<RequestConfigService>.Instance);
        using var service = new SendService(_worker, Service, config, TimeProvider.System, NullLogger<SendService>.Instance);
        await service.StartAsync(CancellationToken.None);
        await Task.Delay(100);
        var request = Approved();
        Assert.True(await Until(() => _world.Get(request.Id).State == RequestState.Sent));

        // A failure of any kind doesn't end it.
        _target.Before = _ => throw new InvalidOperationException();
        var second = Approved(200, 1);
        Assert.True(await Until(() => _target.Calls.Contains("find 200")));
        _target.Before = _ => { };
        Assert.Null(config.Save(Admin, new RequestConfigInput { MaxPending = 5 }).Error);
        Assert.True(await Until(() => _world.Get(second.Id).State == RequestState.Sent));
        await service.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        var third = _world.Approve(_world.Make(Rin, 300));
        await Task.Delay(100);
        Is(third, RequestState.Approved);
    }

    [Fact]
    public async Task TheServiceEndsThePauseWhenTheSettingsChange()
    {
        var config = new RequestConfigService(new FakeRequestFile(), new RequestGate(_world.People), _world.Clock, NullLogger<RequestConfigService>.Instance);
        using var service = new SendService(_worker, Service, config, TimeProvider.System, NullLogger<SendService>.Instance);
        _target.FindFails = TargetReply.Refused;
        var request = Approved();
        await service.StartAsync(CancellationToken.None);
        Assert.True(await Until(() => _target.Calls.Count == 1));
        _target.FindFails = null;
        config.Save(Admin, new RequestConfigInput { MaxPending = 5 });
        Assert.True(await Until(() => _world.Get(request.Id).State == RequestState.Sent));
        await service.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task AStopThatTakesTooLongIsntWaitedFor()
    {
        var config = new RequestConfigService(new FakeRequestFile(), new RequestGate(_world.People), _world.Clock, NullLogger<RequestConfigService>.Instance);
        using var service = new SendService(_worker, Service, config, TimeProvider.System, NullLogger<SendService>.Instance);
        using var release = new ManualResetEventSlim();
        _target.Before = _ => release.Wait(TimeSpan.FromSeconds(10));
        Approved();
        await service.StartAsync(CancellationToken.None);
        Assert.True(await Until(() => _target.Calls.Count == 1));
        using var enough = new CancellationTokenSource(100);
        await service.StopAsync(enough.Token).WaitAsync(TimeSpan.FromSeconds(3));
        release.Set();
    }

    private static async Task<bool> Until(Func<bool> done)
    {
        for (var i = 0; i < 250 && !done(); i++)
        {
            await Task.Delay(20);
        }

        return done();
    }
}
