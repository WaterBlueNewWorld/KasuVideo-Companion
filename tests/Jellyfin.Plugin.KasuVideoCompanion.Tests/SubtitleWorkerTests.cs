// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using Jellyfin.Plugin.KasuVideoCompanion.Requests;
using Microsoft.Extensions.Logging.Abstractions;
using static Jellyfin.Plugin.KasuVideoCompanion.Tests.RequestWorld;
using static Jellyfin.Plugin.KasuVideoCompanion.Tests.SubtitleWorld;

namespace Jellyfin.Plugin.KasuVideoCompanion.Tests;

/// <summary>Searching: one request and one episode at a time, what each answer means, and what a stop leaves.</summary>
public sealed class SubtitleWorkerTests
{
    private readonly SubtitleWorld _world = new();

    private SubtitleService Service => _world.Service;

    private SubtitleRequest Approved(Guid item, Guid who = default, string language = "es")
    {
        var made = _world.Made(who == default ? Mika : who, item, language);
        return _world.Approve(made.Id);
    }

    private SubtitleRequest Searched(Guid item)
    {
        var request = Approved(item);
        Assert.True(_world.Step());
        return _world.Get(request.Id);
    }

    private static EpisodeSubtitleState[] States(SubtitleRequest request) => request.Episodes.Select(e => e.State).ToArray();

    [Fact]
    public void EveryEpisodeFoundIsDoneAndRefreshedInJellyfin()
    {
        var request = Approved(Season1);
        _world.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(_world.Step());
        var done = _world.Get(request.Id);
        Assert.Equal((SubtitleState.Done, null, null), (done.State, done.Problem, done.AttemptId));
        Assert.All(done.Episodes, e => Assert.Equal((EpisodeSubtitleState.Found, _world.Clock.Now), (e.State, e.Tried!.Value)));
        Assert.Equal([S1E1, S1E2, S1E3], _world.Episodes.Refreshed);
        Assert.Equal([(3, 11, "es", false, false), (3, 12, "es", false, false), (3, 13, "es", false, false)], _world.Bazarr.Searches);
        Assert.False(_world.Step());
    }

    [Fact]
    public void TheLanguageAndChoicesAskedForAreWhatBazarrIsAsked()
    {
        var made = _world.Ask(Mika, S2E1, "en", forced: true, hearingImpaired: true).Value!;
        _world.Approve(made.Id);
        _world.Step();
        Assert.Equal([(3, 21, "en", true, true)], _world.Bazarr.Searches);
    }

    [Fact]
    public void SomeFoundIsPartlyAndOnlyThoseAreRefreshed()
    {
        _world.Bazarr.Results[12] = SubtitleSearch.Nothing;
        var partly = Searched(Season1);
        Assert.Equal((SubtitleState.Partly, null), (partly.State, partly.Problem));
        Assert.Equal([EpisodeSubtitleState.Found, EpisodeSubtitleState.Nothing, EpisodeSubtitleState.Found], States(partly));
        Assert.Equal([S1E1, S1E3], _world.Episodes.Refreshed);
    }

    [Fact]
    public void NoneFoundIsNothing()
    {
        _world.Bazarr.Results[11] = SubtitleSearch.Nothing;
        _world.Bazarr.Results[12] = SubtitleSearch.Nothing;
        _world.Bazarr.Results[13] = SubtitleSearch.NotThere;
        var nothing = Searched(Season1);
        Assert.Equal((SubtitleState.Nothing, null), (nothing.State, nothing.Problem));
        Assert.Equal([EpisodeSubtitleState.Nothing, EpisodeSubtitleState.Nothing, EpisodeSubtitleState.Failed], States(nothing));
        Assert.Equal(SubtitleProblems.NotInBazarr, nothing.Episodes[2].Problem);
        Assert.Empty(_world.Episodes.Refreshed);
    }

    [Fact]
    public void AnEpisodeBazarrDoesntKnowFailsAndTheOthersGoOn()
    {
        _world.Bazarr.Results[11] = SubtitleSearch.NotThere;
        var partly = Searched(Season1);
        Assert.Equal(SubtitleState.Partly, partly.State);
        Assert.Equal([11, 12, 13], _world.Bazarr.Searches.Select(s => s.Episode));
        Assert.Equal((EpisodeSubtitleState.Failed, SubtitleProblems.NotInBazarr), (partly.Episodes[0].State, partly.Episodes[0].Problem));
    }

    [Fact]
    public void AllFailedIsFailedWithWhy()
    {
        foreach (var id in new[] { 11, 12, 13 })
        {
            _world.Bazarr.Results[id] = SubtitleSearch.NotThere;
        }

        var failed = Searched(Season1);
        Assert.Equal((SubtitleState.Failed, SubtitleProblems.NotInBazarr), (failed.State, failed.Problem));
        Assert.Equal(3, _world.Bazarr.Searches.Count);
    }

    [Theory]
    [InlineData(SubtitleSearch.Refused, SubtitleProblems.Refused)]
    [InlineData(SubtitleSearch.CantSave, SubtitleProblems.CantSave)]
    [InlineData(SubtitleSearch.Unavailable, SubtitleProblems.BazarrUnavailable)]
    public void WhatBazarrCantDoForAnyStopsTheRequest(SubtitleSearch search, string problem)
    {
        _world.Bazarr.Results[12] = search;
        var failed = Searched(Season1);
        Assert.Equal((SubtitleState.Failed, problem), (failed.State, failed.Problem));
        Assert.Equal([11, 12], _world.Bazarr.Searches.Select(s => s.Episode));
        Assert.Equal([EpisodeSubtitleState.Found, EpisodeSubtitleState.Failed, EpisodeSubtitleState.Pending], States(failed));
        Assert.Equal(problem, failed.Episodes[1].Problem);
        Assert.Equal([S1E1], _world.Episodes.Refreshed);
    }

    [Fact]
    public void ASeriesSonarrNoLongerHasFails()
    {
        var request = Approved(Season1);
        _world.Sonarr.Show = null;
        _world.Step();
        var failed = _world.Get(request.Id);
        Assert.Equal((SubtitleState.Failed, SubtitleProblems.NotInSonarr), (failed.State, failed.Problem));
        Assert.Empty(_world.Bazarr.Searches);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASonarrThatCantBeAskedFailsTheRequest(bool episodes)
    {
        var request = Approved(Season1);
        if (episodes)
        {
            _world.Sonarr.EpisodesFail = TargetReply.Unavailable;
        }
        else
        {
            _world.Sonarr.Fails = TargetReply.Refused;
        }

        _world.Step();
        var failed = _world.Get(request.Id);
        Assert.Equal((SubtitleState.Failed, SubtitleProblems.SonarrUnavailable), (failed.State, failed.Problem));
        Assert.Empty(_world.Bazarr.Searches);
    }

    [Fact]
    public void AnEpisodeSonarrNoLongerHasFailsAlone()
    {
        var request = Approved(Season1);
        _world.Sonarr.Episodes[1].RemoveAll(e => e.Number == 2);
        _world.Step();
        var partly = _world.Get(request.Id);
        Assert.Equal(SubtitleState.Partly, partly.State);
        Assert.Equal((EpisodeSubtitleState.Failed, SubtitleProblems.NotInSonarr), (partly.Episodes[1].State, partly.Episodes[1].Problem));
        Assert.Equal([11, 13], _world.Bazarr.Searches.Select(s => s.Episode));
    }

    [Fact]
    public void SonarrsIdsAreReadWhenItIsSearchedFor()
    {
        // Sonarr's ids changed since it was asked for (the series was added to it again).
        var request = Approved(S2E1);
        _world.Sonarr.Show = _world.Sonarr.Show! with { Id = 30 };
        _world.Sonarr.Episodes[2] = [new(210, 1, true, 4, null)];
        _world.Step();
        Assert.Equal([(30, 210, "es", false, false)], _world.Bazarr.Searches);
        Assert.Equal(SubtitleState.Done, _world.Get(request.Id).State);
    }

    [Fact]
    public void AFailedRefreshDoesntUndoWhatWasFound()
    {
        _world.Episodes.RefreshFails = new InvalidOperationException("no");
        Assert.Equal(SubtitleState.Done, Searched(Season1).State);
    }

    [Fact]
    public void OneRequestAtATimeInTheOrderTheyWereApproved()
    {
        var first = Approved(S1E1);
        var second = Approved(S1E2, Rin);
        Assert.True(_world.Step());
        Assert.Equal((SubtitleState.Done, SubtitleState.Approved), (_world.Get(first.Id).State, _world.Get(second.Id).State));
        Assert.True(_world.Step());
        Assert.Equal(SubtitleState.Done, _world.Get(second.Id).State);
        Assert.False(_world.Step());
    }

    [Fact]
    public void NothingWaitingIsntSearchedFor()
    {
        var made = _world.Made(Mika, S1E1);
        Assert.False(_world.Step());
        Assert.Equal(SubtitleState.Waiting, _world.Get(made.Id).State);
        Assert.Empty(_world.Bazarr.Searches);
    }

    [Fact]
    public void NothingIsSearchedForWhileTheyAreOff()
    {
        var request = Approved(S1E1);
        _world.Config = _world.Config with { SubtitlesEnabled = false };
        Assert.False(_world.Step());
        Assert.Equal(SubtitleState.Approved, _world.Get(request.Id).State);
        _world.Config = _world.Config with { SubtitlesEnabled = true, BazarrKey = null };
        Assert.False(_world.Step());
        Assert.Empty(_world.Bazarr.Searches);
    }

    [Fact]
    public void TurnedOffMidwayTheRestWaitsForItsTurn()
    {
        var request = Approved(Season1);
        _world.Bazarr.During = episode =>
        {
            if (episode == 12)
            {
                _world.Config = _world.Config with { SubtitlesEnabled = false };
            }

            return Task.CompletedTask;
        };
        _world.Step();
        var released = _world.Get(request.Id);
        Assert.Equal((SubtitleState.Approved, null), (released.State, released.AttemptId));
        Assert.Equal([EpisodeSubtitleState.Found, EpisodeSubtitleState.Found, EpisodeSubtitleState.Pending], States(released));

        _world.Config = _world.Config with { SubtitlesEnabled = true };
        _world.Bazarr.During = _ => Task.CompletedTask;
        _world.Step();
        Assert.Equal([11, 12, 13], _world.Bazarr.Searches.Select(s => s.Episode));
        Assert.Equal(SubtitleState.Done, _world.Get(request.Id).State);
    }

    [Fact]
    public async Task AStopLeavesItForTheRestartWhichSearchesOnlyWhatIsLeft()
    {
        var request = Approved(Season1);
        using var stop = new CancellationTokenSource();
        _world.Bazarr.During = async episode =>
        {
            if (episode == 12)
            {
                await stop.CancelAsync();
            }
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _world.Worker.StepAsync(stop.Token));
        Assert.Equal(SubtitleState.Searching, _world.Get(request.Id).State);

        // As after a restart: only the disk is what it was.
        _world.Open();
        _world.Bazarr.During = _ => Task.CompletedTask;
        Assert.False(_world.Step());
        Assert.Equal(1, Service.Restart());
        var back = _world.Get(request.Id);
        Assert.Equal((SubtitleState.Approved, null), (back.State, back.AttemptId));
        Assert.Equal([EpisodeSubtitleState.Found, EpisodeSubtitleState.Pending, EpisodeSubtitleState.Pending], States(back));
        _world.Bazarr.Searches.Clear();
        Assert.True(_world.Step());
        Assert.Equal([12, 13], _world.Bazarr.Searches.Select(s => s.Episode));
        Assert.Equal(SubtitleState.Done, _world.Get(request.Id).State);
    }

    [Fact]
    public void ASearchThatBreaksPutsTheRequestBackInLine()
    {
        var request = Approved(Season1);
        _world.Bazarr.During = episode => episode == 12 ? throw new InvalidOperationException("broken") : Task.CompletedTask;
        Assert.Throws<InvalidOperationException>(() => _world.Step());
        Assert.Equal(SubtitleState.Approved, _world.Get(request.Id).State);
    }

    [Fact]
    public void AStoreThatFailsMidwayLeavesWhatWasSaved()
    {
        var request = Approved(Season1);
        _world.Bazarr.During = episode =>
        {
            if (episode == 12)
            {
                _world.File.WriteFails = new IOException("full");
            }

            return Task.CompletedTask;
        };
        Assert.Throws<RequestStoreException>(() => _world.Step());
        _world.File.WriteFails = null;
        _world.Open();
        Service.Restart();
        var back = _world.Get(request.Id);
        Assert.Equal([EpisodeSubtitleState.Found, EpisodeSubtitleState.Pending, EpisodeSubtitleState.Pending], States(back));
    }

    [Fact]
    public void ADeletedUsersRequestsGoAfterFiveMinutes()
    {
        var mine = _world.Made(Mika, S1E1);
        var theirs = _world.Made(Rin, S1E1);
        _world.People.People.People.Remove(Mika);
        _world.Step();
        _world.Clock.Advance(SubtitleWorker.GoneWait - TimeSpan.FromSeconds(1));
        _world.Step();
        Assert.Equal(2, Service.Queue(Admin).Value!.Count);
        _world.Clock.Advance(TimeSpan.FromSeconds(1));
        _world.Step();
        Assert.Equal([theirs.Id], Service.Queue(Admin).Value!.Select(r => r.Id));
        Assert.NotEqual(mine.Id, theirs.Id);
    }

    [Fact]
    public void AUserBackInTimeKeepsTheirRequests()
    {
        _world.Made(Mika, S1E1);
        var mika = _world.People.People.People[Mika];
        _world.People.People.People.Remove(Mika);
        _world.Step();
        _world.Clock.Advance(TimeSpan.FromMinutes(4));
        _world.People.People.People[Mika] = mika;
        _world.Step();
        _world.People.People.People.Remove(Mika);
        _world.Clock.Advance(TimeSpan.FromMinutes(4));
        _world.Step();
        Assert.Single(Service.Queue(Admin).Value!);
    }

    // --- In the background ------------------------------------------------------------------
    [Fact]
    public async Task TheServicePutsBackWhatAStopCutShortAndSearchesItAlone()
    {
        var first = Approved(Season1);
        var second = Approved(SeriesId, Rin);
        Assert.Equal(first.Id, Service.ClaimNext()!.Id);
        _world.Open();
        var config = new RequestConfigService(new FakeRequestFile(), new RequestGate(_world.People.People), _world.Clock, NullLogger<RequestConfigService>.Instance);
        using var service = new SubtitleSearchService(_world.Worker, Service, config, TimeProvider.System, NullLogger<SubtitleSearchService>.Instance);
        await service.StartAsync(CancellationToken.None);
        try
        {
            for (var i = 0; i < 200 && _world.Get(second.Id).State != SubtitleState.Done; i++)
            {
                await Task.Delay(25);
            }
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }

        Assert.Equal((SubtitleState.Done, SubtitleState.Done), (_world.Get(first.Id).State, _world.Get(second.Id).State));
        Assert.Equal(1, _world.Bazarr.MostAtOnce);
        Assert.Equal([11, 12, 13, 11, 12, 13, 21], _world.Bazarr.Searches.Select(s => s.Episode));
    }

    [Fact]
    public async Task AnApprovalWakesTheService()
    {
        var config = new RequestConfigService(new FakeRequestFile(), new RequestGate(_world.People.People), _world.Clock, NullLogger<RequestConfigService>.Instance);
        using var service = new SubtitleSearchService(_world.Worker, Service, config, TimeProvider.System, NullLogger<SubtitleSearchService>.Instance);
        await service.StartAsync(CancellationToken.None);
        try
        {
            await Task.Delay(100);
            var request = Approved(S1E1);
            for (var i = 0; i < 200 && _world.Get(request.Id).State != SubtitleState.Done; i++)
            {
                await Task.Delay(25);
            }

            Assert.Equal(SubtitleState.Done, _world.Get(request.Id).State);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }
}
