// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using System.Text.Json;
using Jellyfin.Plugin.KasuVideoCompanion.Requests;
using static Jellyfin.Plugin.KasuVideoCompanion.Tests.RequestWorld;
using static Jellyfin.Plugin.KasuVideoCompanion.Tests.SubtitleWorld;

namespace Jellyfin.Plugin.KasuVideoCompanion.Tests;

/// <summary>Subtitle requests: who may ask for what, the same thing asked once, the limits, and administrators' decisions on a revision.</summary>
public sealed class SubtitleRequestTests
{
    private readonly SubtitleWorld _world = new();

    private SubtitleService Service => _world.Service;

    private SubtitleStatus Status(Guid who = default)
    {
        var status = _world.Desk.StatusAsync(who == default ? Mika : who, CancellationToken.None).GetAwaiter().GetResult();
        Assert.Null(status.Error);
        return status.Value!;
    }

    private RequestError? Refusal(Guid who, Guid item, string language = "es") => _world.Ask(who, item, language).Error;

    // --- Status ---------------------------------------------------------------------
    [Fact]
    public void TheStatusOffersBazarrsEnabledLanguages()
    {
        var status = Status();
        Assert.True(status.Enabled);
        Assert.Equal([new SubtitleLanguage("en", "English"), new SubtitleLanguage("es", "Spanish")], status.Languages);
    }

    [Fact]
    public void TheLanguagesAreKeptForTenMinutes()
    {
        Status();
        Status(Rin);
        _world.Ask(Mika, S1E1);
        Assert.Equal(1, _world.Bazarr.LanguagesAsked);
        _world.Bazarr.Languages.Add(new("fr", "French"));
        _world.Clock.Advance(TimeSpan.FromMinutes(9));
        Assert.Equal(2, Status().Languages.Count);
        Assert.Equal(RequestError.UnknownLanguage, Refusal(Mika, S1E2, "fr"));
        _world.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(3, Status().Languages.Count);
        Assert.Equal(2, _world.Bazarr.LanguagesAsked);
        Assert.Null(Refusal(Mika, S1E2, "fr"));
    }

    [Fact]
    public void ForgettingTheLanguagesAsksAgain()
    {
        Status();
        _world.Bazarr.Languages.RemoveAt(0);
        _world.Desk.ForgetLanguages();
        Assert.Equal([new SubtitleLanguage("es", "Spanish")], Status().Languages);
    }

    [Fact]
    public void ABazarrThatCantBeAskedOffersNoneAndIsAskedAgain()
    {
        _world.Bazarr.LanguagesFail = TargetReply.Unavailable;
        var status = Status();
        Assert.Equal((true, 0), (status.Enabled, status.Languages.Count));
        Assert.Equal(RequestError.BazarrUnavailable, Refusal(Mika, S1E1));
        _world.Bazarr.LanguagesFail = null;
        Assert.Equal(2, Status().Languages.Count);
    }

    [Theory]
    [InlineData("off")]
    [InlineData("no-bazarr-key")]
    [InlineData("no-bazarr")]
    [InlineData("no-sonarr-key")]
    [InlineData("no-sonarr")]
    public void OffOrIncompleteItIsOffWithNoLanguages(string how)
    {
        _world.Config = how switch
        {
            "off" => _world.Config with { SubtitlesEnabled = false },
            "no-bazarr-key" => _world.Config with { BazarrKey = null },
            "no-bazarr" => _world.Config with { BazarrUrl = null },
            "no-sonarr-key" => _world.Config with { SonarrKey = null },
            _ => _world.Config with { SonarrUrl = null },
        };
        Assert.Equal((false, 0), (Status().Enabled, Status().Languages.Count));
        Assert.Equal(0, _world.Bazarr.LanguagesAsked);
        Assert.Equal(RequestError.Off, Refusal(Mika, S1E1));
        Assert.Empty(_world.Sonarr.Calls);
    }

    [Fact]
    public async Task TheStatusIsForMembersOnly()
    {
        foreach (var (who, error) in new[] { (Guest, RequestError.Guest), (Guid.Empty, RequestError.NoUser), (Nobody, RequestError.NoUser), (Disabled, RequestError.NoUser) })
        {
            Assert.Equal(error, (await _world.Desk.StatusAsync(who, CancellationToken.None)).Error);
        }

        Assert.Equal(0, _world.Bazarr.LanguagesAsked);
    }

    [Fact]
    public async Task SettingsThatCantBeReadAreUnavailable()
    {
        _world.ConfigFails = new RequestStoreException("no");
        Assert.Equal(RequestError.StoreUnavailable, (await _world.Desk.StatusAsync(Mika, CancellationToken.None)).Error);
        Assert.Equal(RequestError.StoreUnavailable, Refusal(Mika, S1E1));
    }

    // --- Asking -----------------------------------------------------------------------
    [Fact]
    public void AMemberAsksForAnEpisode()
    {
        var made = _world.Ask(Mika, S1E2, "es", forced: true, hearingImpaired: true, note: "  for\tmy\nmother ").Value!;
        Assert.Equal(("episode", "Elf", "S1E2 · The second", "es", "Spanish", true, true, "for my mother", "waiting"), (made.Kind, made.SeriesName, made.Title, made.Language, made.LanguageName, made.Forced, made.HearingImpaired, made.Note, made.State));
        Assert.Equal([new SubtitleEpisodeView(S1E2, 1, 2, "The second", "pending", null, null)], made.Episodes);
        Assert.Equal((1, S1E2, _world.Clock.Now, _world.Clock.Now, (DateTime?)null), (made.Revision, made.ItemId, made.CreatedAt, made.ChangedAt, made.DecidedAt));
        Assert.Equal(0, _world.ApprovedTold);
    }

    [Fact]
    public void ASeasonIsItsEpisodesAndASeriesAllOfThem()
    {
        var season = _world.Made(Mika, Season1);
        Assert.Equal(("season", "S1"), (season.Kind, season.Title));
        Assert.Equal([S1E1, S1E2, S1E3], season.Episodes.Select(e => e.ItemId));
        var series = _world.Made(Mika, SeriesId);
        Assert.Equal(("series", "Elf"), (series.Kind, series.Title));
        Assert.Equal([(1, 1), (1, 2), (1, 3), (2, 1)], series.Episodes.Select(e => (e.Season, e.Episode)));
        Assert.Equal("S1E3", _world.Made(Mika, S1E3).Title);
    }

    [Fact]
    public void OnlyTheEpisodesTheyCanSeeAndSonarrHasAreAskedFor()
    {
        _world.Library.Hidden.Add((Mika, S1E2));
        _world.Sonarr.Episodes[1].RemoveAll(e => e.Number == 3);
        Assert.Equal([S1E1, S2E1], _world.Made(Mika, SeriesId).Episodes.Select(e => e.ItemId));
        Assert.Equal([S1E1, S1E2, S2E1], _world.Made(Rin, SeriesId).Episodes.Select(e => e.ItemId));
    }

    [Fact]
    public void TwoVersionsOfAnEpisodeAreAskedForOnce()
    {
        var copy = Guid.NewGuid();
        _world.Episodes.Series[SeriesId].Insert(1, new LibraryEpisode(copy, 1, 1, "Pilot (director's cut)"));
        Assert.Equal([S1E1, S1E2, S1E3], _world.Made(Mika, Season1).Episodes.Select(e => e.ItemId));
    }

    [Fact]
    public void WhatTheyCantSeeIsAsIfItWerentThere()
    {
        _world.Library.Hidden.Add((Mika, Season2));
        Assert.Equal(RequestError.NotFound, Refusal(Mika, Season2));
        Assert.Equal(RequestError.NotFound, Refusal(Mika, Guid.NewGuid()));
        Assert.Equal(RequestError.NotFound, Refusal(Mika, Guid.Empty));
        Assert.Null(Refusal(Rin, Season2));
        Assert.Single(Service.Queue(Admin).Value!);
    }

    [Fact]
    public void AnItemThatIsntPartOfASeriesIsntThere()
    {
        // A movie: the library doesn't describe it as a series, a season or an episode.
        var movie = Guid.NewGuid();
        Assert.Equal(RequestError.NotFound, Refusal(Mika, movie));
    }

    [Theory]
    [InlineData("fr")]
    [InlineData("ES")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("es&hi=true")]
    public async Task OnlyALanguageBazarrOffersIsTaken(string? language) =>
        Assert.Equal(RequestError.UnknownLanguage, (await _world.Desk.CreateAsync(Mika, S1E1, language, false, false, null, CancellationToken.None)).Error);

    [Fact]
    public void ASeriesSonarrDoesntHaveCantBeAskedFor()
    {
        _world.Sonarr.Show = null;
        Assert.Equal(RequestError.NotInTarget, Refusal(Mika, SeriesId));
        _world.Library.Items[S1E1] = _world.Library.Items[S1E1] with { TvdbId = 0 };
        Assert.Equal(RequestError.NotInTarget, Refusal(Mika, S1E1));
        Assert.Empty(Service.Queue(Admin).Value!);
    }

    [Theory]
    [InlineData(TargetReply.Unavailable)]
    [InlineData(TargetReply.Refused)]
    public void ASonarrThatCantBeAskedIsSaidSo(TargetReply reply)
    {
        _world.Sonarr.Fails = reply;
        Assert.Equal(RequestError.SonarrUnavailable, Refusal(Mika, SeriesId));
        _world.Sonarr.Fails = TargetReply.Ok;
        _world.Sonarr.EpisodesFail = reply;
        Assert.Equal(RequestError.SonarrUnavailable, Refusal(Mika, SeriesId));
        Assert.Empty(Service.Queue(Admin).Value!);
    }

    [Fact]
    public void WithoutEpisodesThereIsNothingToAskFor()
    {
        _world.Library.Hidden.Add((Mika, S2E1));
        Assert.Equal(RequestError.NoEpisodes, Refusal(Mika, Season2));
        _world.Sonarr.Episodes[1].Clear();
        Assert.Equal(RequestError.NoEpisodes, Refusal(Rin, Season1));
        _world.Episodes.Series[SeriesId].Clear();
        Assert.Equal(RequestError.NoEpisodes, Refusal(Rin, SeriesId));
        Assert.Empty(Service.Queue(Admin).Value!);
    }

    [Fact]
    public void TheSameItemAndLanguageIsAskedForOnceWhileItIsUnderWay()
    {
        var first = _world.Made(Mika, Season1);
        Assert.Equal(RequestError.AlreadyRequested, Refusal(Mika, Season1));
        Assert.Null(Refusal(Mika, Season1, "en"));
        Assert.Null(Refusal(Mika, S1E1));
        Assert.Null(Refusal(Rin, Season1));
        _world.Approve(first.Id);
        Assert.Equal(RequestError.AlreadyRequested, Refusal(Mika, Season1));
        Assert.Equal(first.Id, Service.ClaimNext()!.Id);
        Assert.Equal(RequestError.AlreadyRequested, Refusal(Mika, Season1));

        // Once it is over, it may be asked for again.
        Service.Restart();
        _world.Step();
        Assert.Equal(SubtitleState.Done, _world.Get(first.Id).State);
        Assert.Null(Refusal(Mika, Season1));
    }

    [Fact]
    public void AFailedOneMayBeAskedForAgain()
    {
        _world.Bazarr.Results[11] = SubtitleSearch.Unavailable;
        var first = _world.Made(Mika, S1E1);
        _world.Approve(first.Id);
        _world.Step();
        Assert.Equal(SubtitleState.Failed, _world.Get(first.Id).State);
        Assert.Null(Refusal(Mika, S1E1));
    }

    [Fact]
    public void EachMayHaveFiveWaitingUnlessTheSettingsSayOtherwise()
    {
        Guid[] items = [SeriesId, Season1, Season2, S1E1, S1E2];
        foreach (var item in items)
        {
            _world.Made(Mika, item);
        }

        Assert.Equal(RequestError.TooMany, Refusal(Mika, S1E3));
        Assert.Null(Refusal(Rin, S1E3));

        // An approved one waits no more; one taken back neither.
        _world.Approve(Service.Mine(Mika).Value!.Last().Id);
        Assert.Null(Refusal(Mika, S1E3));
        Assert.Equal(RequestError.TooMany, Refusal(Mika, S2E1));
        Assert.Null(Service.Withdraw(Mika, Service.Mine(Mika).Value![0].Id).Error);
        Assert.Null(Refusal(Mika, S2E1));

        _world.Config = _world.Config with { MaxPendingSubtitles = 1 };
        Assert.Equal(RequestError.TooMany, Refusal(Rin, S1E1));
    }

    [Fact]
    public void AnAdministratorsOwnIsApprovedAtOnceAndNotCounted()
    {
        _world.Config = _world.Config with { MaxPendingSubtitles = 1 };
        var own = _world.Made(Admin, Season1);
        Assert.Equal("approved", own.State);
        Assert.Equal(1, _world.ApprovedTold);
        var saved = _world.Get(own.Id);
        Assert.Equal((Admin, _world.Clock.Now), (saved.DecidedBy, saved.DecidedAt));
        Assert.Null(Refusal(Admin, Season2));
        Assert.Null(Refusal(Admin, SeriesId));
    }

    [Fact]
    public void GuestsAndNobodyCantAsk()
    {
        foreach (var (who, error) in new[] { (Guest, RequestError.Guest), (Guid.Empty, RequestError.NoUser), (Nobody, RequestError.NoUser), (Disabled, RequestError.NoUser) })
        {
            Assert.Equal(error, Refusal(who, S1E1));
        }

        Assert.Empty(_world.Sonarr.Calls);
        Assert.Empty(Service.Queue(Admin).Value!);
    }

    [Fact]
    public void ANoteIsCutToItsLongest()
    {
        var made = _world.Ask(Mika, S1E1, note: new string('a', 600)).Value!;
        Assert.Equal(SubtitleService.MaxNote, made.Note!.Length);
        Assert.Null(_world.Ask(Mika, S1E2, note: " \n\t ").Value!.Note);
    }

    [Fact]
    public void AStoreThatCantBeReadOrSavedIsUnavailable()
    {
        _world.Made(Mika, S1E1);
        _world.File.WriteFails = new IOException("full");
        Assert.Equal(RequestError.StoreUnavailable, Refusal(Mika, S1E2));
        _world.File.WriteFails = null;
        _world.File.Text = "{\"Version\": 9, \"Content\": []}";
        _world.Open();
        Assert.Equal(RequestError.StoreUnavailable, Refusal(Mika, S1E2));
        Assert.Equal(RequestError.StoreUnavailable, _world.Desk.Mine(Mika).Error);
        Assert.Equal(RequestError.StoreUnavailable, _world.Desk.Queue(Admin, false, 0, 50).Error);
        Assert.Equal("{\"Version\": 9, \"Content\": []}", _world.File.Text);
    }

    [Fact]
    public void WhatIsSavedIsReadAfterARestart()
    {
        var made = _world.Made(Mika, Season1);
        _world.Open();
        Assert.Equal(made, _world.Desk.Mine(Mika).Value!.Requests.Single(), new JsonComparer<MySubtitleRequest>());
    }

    // --- One's own ------------------------------------------------------------------------
    [Fact]
    public void TheirOwnAreNewestFirstAndOnlyTheirs()
    {
        var first = _world.Made(Mika, S1E1);
        _world.Clock.Advance(TimeSpan.FromMinutes(1));
        var second = _world.Made(Mika, S1E2);
        _world.Made(Rin, S1E3);
        Assert.Equal([second.Id, first.Id], _world.Desk.Mine(Mika).Value!.Requests.Select(r => r.Id));
        Assert.Equal(RequestError.Guest, _world.Desk.Mine(Guest).Error);
    }

    [Fact]
    public void TheyAreNeverToldWhyItFailedNorWhoDecided()
    {
        _world.Bazarr.Results[12] = SubtitleSearch.NotThere;
        var made = _world.Made(Mika, Season1);
        _world.Approve(made.Id);
        _world.Step();
        var mine = _world.Desk.Mine(Mika).Value!.Requests.Single();
        Assert.Equal("partly", mine.State);
        Assert.All(mine.Episodes, e => Assert.Null(e.Problem));
        Assert.Contains(mine.Episodes, e => e.State == "failed");
        var json = JsonSerializer.Serialize(_world.Desk.Mine(Mika).Value);
        Assert.DoesNotContain("not-in-bazarr", json, StringComparison.Ordinal);
        Assert.DoesNotContain(Admin.ToString(), json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Problem\":\"", json, StringComparison.Ordinal);

        // Administrators are.
        var queued = _world.Desk.Queue(Admin, true, 0, 50).Value!.Requests.Single();
        Assert.Equal("not-in-bazarr", queued.Episodes.Single(e => e.State == "failed").Problem);
    }

    [Fact]
    public void AWaitingOneCanBeTakenBackAndIsGone()
    {
        var made = _world.Made(Mika, S1E1);
        Assert.Equal(RequestError.NotFound, Service.Withdraw(Rin, made.Id).Error);
        Assert.Equal(RequestError.NotFound, Service.Withdraw(Mika, Guid.NewGuid()).Error);
        Assert.Equal(RequestError.Guest, Service.Withdraw(Guest, made.Id).Error);
        Assert.Null(Service.Withdraw(Mika, made.Id).Error);
        Assert.Empty(_world.Desk.Mine(Mika).Value!.Requests);
        Assert.Equal(RequestError.NotFound, Service.Withdraw(Mika, made.Id).Error);
    }

    [Fact]
    public void OneThatNoLongerWaitsCantBeTakenBack()
    {
        var made = _world.Made(Mika, S1E1);
        _world.Approve(made.Id);
        Assert.Equal(RequestError.State, Service.Withdraw(Mika, made.Id).Error);
        _world.Step();
        Assert.Equal(RequestError.State, Service.Withdraw(Mika, made.Id).Error);
        Assert.Equal(SubtitleState.Done, _world.Get(made.Id).State);
    }

    // --- Administrators ----------------------------------------------------------------------
    [Fact]
    public void TheQueueIsForAdministrators()
    {
        _world.Made(Mika, S1E1);
        foreach (var (who, error) in new[] { (Mika, RequestError.NotAdmin), (Guest, RequestError.Guest), (Guid.Empty, RequestError.NoUser), (Disabled, RequestError.NoUser) })
        {
            Assert.Equal(error, _world.Desk.Queue(who, false, 0, 50).Error);
            var id = _world.Desk.Queue(Admin, false, 0, 50).Value!.Requests[0].Id;
            Assert.Equal(error, Service.Approve(who, id, 1).Error);
            Assert.Equal(error, Service.Decline(who, id, 1, "no").Error);
            Assert.Equal(error, Service.Retry(who, id, 1).Error);
        }

        Assert.Equal("waiting", _world.Desk.Queue(Admin, false, 0, 50).Value!.Requests[0].State);
    }

    [Fact]
    public void TheQueueHasTheOpenOnesOldestFirstAndTheClosedNewestFirst()
    {
        var first = _world.Made(Mika, S1E1);
        _world.Clock.Advance(TimeSpan.FromMinutes(1));
        var second = _world.Made(Rin, S1E2);
        _world.Clock.Advance(TimeSpan.FromMinutes(1));
        var third = _world.Made(Mika, S1E3);
        _world.Bazarr.Results[12] = SubtitleSearch.Refused;
        _world.Approve(second.Id);
        _world.Step();
        Assert.Equal(SubtitleState.Failed, _world.Get(second.Id).State);
        _world.Clock.Advance(TimeSpan.FromMinutes(1));
        Service.Decline(Admin, first.Id, 1, "no");
        _world.Clock.Advance(TimeSpan.FromMinutes(1));
        _world.Approve(third.Id);
        _world.Step();

        var open = _world.Desk.Queue(Admin, false, 0, 50).Value!;
        Assert.Equal(1, open.Total);
        Assert.Equal([second.Id], open.Requests.Select(r => r.Id));
        var closed = _world.Desk.Queue(Admin, true, 0, 50).Value!;
        Assert.Equal(2, closed.Total);
        Assert.Equal([third.Id, first.Id], closed.Requests.Select(r => r.Id));
        var page = _world.Desk.Queue(Admin, true, 1, 1).Value!;
        Assert.Equal(2, page.Total);
        Assert.Equal([first.Id], page.Requests.Select(r => r.Id));
    }

    [Theory]
    [InlineData(-1, 50)]
    [InlineData(0, 0)]
    [InlineData(0, 101)]
    public void APageThatCantBeIsRefused(int start, int limit) =>
        Assert.Equal(RequestError.BadPage, _world.Desk.Queue(Admin, false, start, limit).Error);

    [Fact]
    public void TheQueueNamesWhoAskedAndWhoDecided()
    {
        _world.People.People.People[Mika] = new RequestPerson(false, false, false) { Name = "mika" };
        _world.People.People.People[Admin] = new RequestPerson(true, false, false) { Name = "kasuadmin" };
        var made = _world.Made(Mika, S1E1);
        var queued = _world.Desk.Seen(Service.Decline(Admin, made.Id, 1, "  Not   this one ")).Value!;
        Assert.Equal((Mika, "mika", "kasuadmin", "declined", "Not this one", _world.Clock.Now), (queued.RequesterId, queued.RequesterName, queued.DecidedByName, queued.State, queued.DeclineReason, queued.DecidedAt));
        Assert.Equal("Not this one", _world.Desk.Mine(Mika).Value!.Requests.Single().DeclineReason);
    }

    [Fact]
    public void ADecisionIsOnTheRevisionTheAdministratorSaw()
    {
        var made = _world.Made(Mika, S1E1);
        Assert.Equal(RequestError.Changed, Service.Approve(Admin, made.Id, 2).Error);
        Assert.Equal(RequestError.Changed, Service.Decline(Admin, made.Id, 0, null).Error);
        Assert.Equal(RequestError.NotFound, Service.Approve(Admin, Guid.NewGuid(), 1).Error);
        var approved = SubtitleWorld.Ok(Service.Approve(Admin, made.Id, 1));
        Assert.Equal((2, SubtitleState.Approved, Admin), (approved.Revision, approved.State, approved.DecidedBy));
        Assert.Equal(1, _world.ApprovedTold);
        Assert.Equal(RequestError.Changed, Service.Approve(Admin, made.Id, 1).Error);
    }

    [Fact]
    public void EachDecisionHasTheStatesItCanBeMadeFrom()
    {
        var made = _world.Made(Mika, S1E1);
        Assert.Equal(RequestError.State, Service.Retry(Admin, made.Id, 1).Error);
        var approved = _world.Approve(made.Id);
        Assert.Equal(RequestError.State, Service.Approve(Admin, made.Id, approved.Revision).Error);
        Assert.Equal(RequestError.State, Service.Decline(Admin, made.Id, approved.Revision, null).Error);
        Assert.Equal(RequestError.State, Service.Retry(Admin, made.Id, approved.Revision).Error);
        _world.Step();
        var done = _world.Get(made.Id);
        Assert.Equal(SubtitleState.Done, done.State);
        Assert.Equal(RequestError.State, Service.Retry(Admin, made.Id, done.Revision).Error);
        Assert.Equal(RequestError.State, Service.Decline(Admin, made.Id, done.Revision, null).Error);
    }

    [Fact]
    public void ARequestOfSomeoneGoneIsntApproved()
    {
        var made = _world.Made(Mika, S1E1);
        _world.People.People.People.Remove(Mika);
        Assert.Equal(RequestError.RequesterGone, Service.Approve(Admin, made.Id, 1).Error);
        Assert.Null(Service.Decline(Admin, made.Id, 1, null).Error);
    }

    [Fact]
    public void AFailedOneCanBeDeclined()
    {
        _world.Bazarr.Results[11] = SubtitleSearch.CantSave;
        var made = _world.Made(Mika, S1E1);
        _world.Approve(made.Id);
        _world.Step();
        var failed = _world.Get(made.Id);
        Assert.Equal((SubtitleState.Failed, SubtitleProblems.CantSave), (failed.State, failed.Problem));
        var declined = SubtitleWorld.Ok(Service.Decline(Admin, made.Id, failed.Revision, "Bazarr's disk is full"));
        Assert.Equal(SubtitleState.Declined, declined.State);
    }

    [Fact]
    public void ARetrySearchesAgainForWhatWasntFound()
    {
        _world.Bazarr.Results[12] = SubtitleSearch.Nothing;
        _world.Bazarr.Results[13] = SubtitleSearch.NotThere;
        var made = _world.Made(Mika, Season1);
        _world.Approve(made.Id);
        _world.Step();
        var partly = _world.Get(made.Id);
        Assert.Equal(SubtitleState.Partly, partly.State);
        Assert.Equal(RequestError.Changed, Service.Retry(Admin, made.Id, partly.Revision - 1).Error);
        var again = SubtitleWorld.Ok(Service.Retry(Admin, made.Id, partly.Revision));
        Assert.Equal((SubtitleState.Approved, null), (again.State, again.Problem));
        Assert.Equal([EpisodeSubtitleState.Found, EpisodeSubtitleState.Pending, EpisodeSubtitleState.Pending], again.Episodes.Select(e => e.State));
        Assert.All(again.Episodes, e => Assert.Null(e.Problem));
        Assert.Equal(2, _world.ApprovedTold);

        _world.Bazarr.Results.Clear();
        _world.Bazarr.Searches.Clear();
        _world.Step();
        Assert.Equal([12, 13], _world.Bazarr.Searches.Select(s => s.Episode));
        Assert.Equal(SubtitleState.Done, _world.Get(made.Id).State);
    }

    [Fact]
    public void NothingFoundCanBeRetriedToo()
    {
        _world.Bazarr.Results[11] = SubtitleSearch.Nothing;
        var made = _world.Made(Mika, S1E1);
        _world.Approve(made.Id);
        _world.Step();
        var nothing = _world.Get(made.Id);
        Assert.Equal(SubtitleState.Nothing, nothing.State);
        Assert.Null(Service.Retry(Admin, made.Id, nothing.Revision).Error);
    }

    [Fact]
    public void ClosedOnesGoAfterNinetyDays()
    {
        var made = _world.Made(Mika, S1E1);
        Service.Decline(Admin, made.Id, 1, null);
        var open = _world.Made(Mika, S1E2);
        _world.Clock.Advance(RequestService.ClosedKept);
        Service.Prune();
        Assert.Equal([open.Id], Service.Queue(Admin).Value!.Select(r => r.Id));
    }

    // --- What the routes answer ------------------------------------------------------------
    [Fact]
    public void TheAnswersHaveTheseFieldsAsJellyfinWritesThem()
    {
        _world.People.People.People[Mika] = new RequestPerson(false, false, false) { Name = "mika" };
        _world.People.People.People[Admin] = new RequestPerson(true, false, false) { Name = "kasuadmin" };
        var made = _world.Made(Mika, S1E2);
        var options = Jellyfin.Extensions.Json.JsonDefaults.Options;
        string Keys<T>(T value) => string.Join(',', JsonSerializer.SerializeToElement(value, options).EnumerateObject().Select(p => p.Name));

        Assert.Equal("Enabled,Languages", Keys(Status()));
        Assert.Equal("Code,Name", Keys(Status().Languages[0]));
        Assert.Equal("Requests", Keys(_world.Desk.Mine(Mika).Value));
        Assert.Equal("Id,Revision,ItemId,Kind,SeriesName,Title,Language,LanguageName,Forced,HearingImpaired,State,CreatedAt,ChangedAt,Episodes", Keys(made));
        Assert.Equal("ItemId,Season,Episode,Name,State", Keys(made.Episodes[0]));

        var queued = _world.Desk.Seen(Service.Decline(Admin, made.Id, 1, "no")).Value!;
        Assert.Equal(
            "Id,Revision,RequesterId,RequesterName,ItemId,Kind,SeriesName,Title,Language,LanguageName,Forced,HearingImpaired,State,DeclineReason,DecidedByName,DecidedAt,CreatedAt,ChangedAt,Episodes",
            Keys(queued));
        Assert.Equal("Total,Requests", Keys(_world.Desk.Queue(Admin, true, 0, 50).Value));

        // Ids as Jellyfin writes them everywhere; dates in UTC.
        var json = JsonSerializer.Serialize(queued, options);
        Assert.Contains($"\"Id\":\"{made.Id:N}\"", json, StringComparison.Ordinal);
        Assert.Contains("\"CreatedAt\":\"2026-11-25T12:00:00", json, StringComparison.Ordinal);
    }

    [Fact]
    public void TheStatesAndKindsHaveTheirNames()
    {
        Assert.Equal(
            ["waiting", "approved", "searching", "done", "partly", "nothing", "declined", "failed"],
            Enum.GetValues<SubtitleState>().Select(SubtitleNames.Of));
        Assert.Equal(["series", "season", "episode"], Enum.GetValues<SubtitleKind>().Select(SubtitleNames.Of));
        Assert.Equal(
            ["pending", "found", "nothing", "failed"],
            Enum.GetValues<EpisodeSubtitleState>().Select(s => SubtitleNames.Of(new SubtitleEpisode(Guid.Empty, 1, 1, null) { State = s }, true).State));
    }

    private sealed class JsonComparer<T> : IEqualityComparer<T>
    {
        public bool Equals(T? x, T? y) => JsonSerializer.Serialize(x) == JsonSerializer.Serialize(y);

        public int GetHashCode(T obj) => 0;
    }
}
