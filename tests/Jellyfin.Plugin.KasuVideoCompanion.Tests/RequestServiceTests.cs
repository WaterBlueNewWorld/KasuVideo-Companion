// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using Jellyfin.Plugin.KasuVideoCompanion.Requests;
using static Jellyfin.Plugin.KasuVideoCompanion.Tests.RequestWorld;

namespace Jellyfin.Plugin.KasuVideoCompanion.Tests;

/// <summary>Series requests' rules: who may ask, who decides, and which state follows which.</summary>
public class RequestServiceTests
{
    private readonly RequestWorld _world = new();

    private RequestService Service => _world.Service;

    public static TheoryData<int[]> BadSeasons => new() { Array.Empty<int>(), new[] { 4 }, new[] { -1 }, new[] { 1, 99 }, Enumerable.Range(0, 101).ToArray() };

    // --- Asking -------------------------------------------------------------
    [Fact]
    public void RequestsAreOffUntilTurnedOn()
    {
        Assert.False(RequestSettings.Initial.Enabled);
        Assert.Equal(5, RequestSettings.Initial.MaxPending);
        _world.Settings = RequestSettings.Initial;
        Assert.Equal(RequestError.Off, Service.Create(Mika, Series(), [1]).Error);
        Assert.Equal(RequestError.Off, Service.Create(Admin, Series(), [1]).Error);
        Assert.Empty(_world.Store.All());
    }

    [Fact]
    public void AMemberAsksAndItWaits()
    {
        var made = _world.Make(Mika, 100, 2, 1, 2);
        Assert.Equal((RequestState.Pending, 1, Mika), (made.State, made.Revision, made.RequesterId));
        Assert.Equal((1100, 100, "Series 100", 2023), (made.TmdbId, made.TvdbId, made.Title, made.Year));
        Assert.Equal([1, 2], made.Seasons);
        Assert.Equal((_world.Clock.Now, _world.Clock.Now), (made.CreatedAt, made.ChangedAt));
        Assert.Null(made.Options);
        Assert.Null(Service.ClaimNext());
        Assert.Equal(made, Assert.Single(Service.Mine(Mika).Value!));
    }

    [Fact]
    public void WhoMayNotAskIsRefusedEverywhere()
    {
        var id = _world.Make(Mika).Id;
        foreach (var (who, error) in new[] { (Guid.Empty, RequestError.NoUser), (Nobody, RequestError.NoUser), (Disabled, RequestError.NoUser), (Guest, RequestError.Guest) })
        {
            Assert.Equal(error, Service.Create(who, Series(), [1]).Error);
            Assert.Equal(error, Service.Mine(who).Error);
            Assert.Equal(error, Service.Cancel(who, id).Error);
            Assert.Equal(error, Service.Queue(who).Error);
            Assert.Equal(error, Service.Approve(who, id, 1, Options).Error);
            Assert.Equal(error, Service.Decline(who, id, 1, null).Error);
            Assert.Equal(error, Service.Retry(who, id, 1, Options).Error);
            Assert.Equal(error, Service.Link(who, id, 1).Error);
        }

        Assert.Single(_world.Store.All());
    }

    [Fact]
    public void AnEmptyIdIsNoUserEvenIfJellyfinKnewOne()
    {
        _world.People.People[Guid.Empty] = new RequestPerson(true, false, false);
        Assert.Equal(RequestError.NoUser, Service.Create(Guid.Empty, Series(), [1]).Error);
        Assert.Equal(RequestError.NoUser, Service.Queue(Guid.Empty).Error);
    }

    [Fact]
    public void AGuestWhoIsAnAdministratorIsStillAGuest()
    {
        _world.People.People[Guest] = new RequestPerson(true, true, false);
        Assert.Equal(RequestError.Guest, Service.Create(Guest, Series(), [1]).Error);
        Assert.Equal(RequestError.Guest, Service.Queue(Guest).Error);
    }

    [Theory]
    [MemberData(nameof(BadSeasons))]
    public void SeasonsTheSeriesDoesntHaveAreRefused(int[] seasons)
    {
        Assert.Equal(RequestError.BadSeasons, Service.Create(Mika, Series(), seasons).Error);
        Assert.Empty(_world.Store.All());
    }

    [Fact]
    public void NoSeasonsAtAllIsRefused() => Assert.Equal(RequestError.BadSeasons, Service.Create(Mika, Series(), null).Error);

    [Fact]
    public void ANegativeSeasonIsRefusedEvenIfTheLookupHasIt() =>
        Assert.Equal(RequestError.BadSeasons, Service.Create(Mika, Series() with { Seasons = [-1, 1] }, [-1]).Error);

    [Fact]
    public void TheMostSeasonsIsTheMostAndNoMore()
    {
        var long1 = Series() with { Seasons = Enumerable.Range(0, 200).ToArray() };
        Assert.Equal(RequestError.BadSeasons, Service.Create(Mika, long1, Enumerable.Range(0, RequestService.MaxSeasons + 1).ToArray()).Error);
        Assert.Null(Service.Create(Mika, long1, Enumerable.Range(0, RequestService.MaxSeasons).ToArray()).Error);
    }

    [Fact]
    public void SpecialsAreTakenOnlyWhenNamed()
    {
        Assert.Equal([0], _world.Make(Mika, 100, 0).Seasons);
        Assert.Equal([1], _world.Make(Rin, 100, 1).Seasons);
    }

    [Theory]
    [InlineData(0, 5, "A")]
    [InlineData(-1, 5, "A")]
    [InlineData(5, 0, "A")]
    [InlineData(5, -1, "A")]
    [InlineData(5, 5, "")]
    [InlineData(5, 5, " \u202E\n")]
    public void ASeriesWithoutItsIdsOrTitleCantBeAskedFor(int tmdb, int tvdb, string title) =>
        Assert.Equal(RequestError.NotRequestable, Service.Create(Mika, new ResolvedSeries(tmdb, tvdb, title, 2020, [1]), [1]).Error);

    [Fact]
    public void AYearBeforeZeroIsNone() => Assert.Equal(0, _world.Ok(Service.Create(Mika, Series() with { Year = -5 }, [1])).Year);

    [Fact]
    public void OnePersonAsksForASeriesOnceWhileItIsOpen()
    {
        foreach (var state in Enum.GetValues<RequestState>())
        {
            var world = new RequestWorld();
            var first = world.Reach(state);
            var again = world.Service.Create(Mika, Series(), [2]);
            Assert.Equal(first.IsOpen() ? RequestError.AlreadyRequested : null, again.Error);
            Assert.Null(world.Service.Create(Rin, Series(), [2]).Error);
            Assert.Null(world.Service.Create(Mika, Series(200), [2]).Error);
        }
    }

    [Fact]
    public void OpenIsEverythingThatCanStillGoSomewhere() =>
        Assert.Equal(
            [RequestState.Declined, RequestState.Cancelled, RequestState.Completed, RequestState.Gone],
            Enum.GetValues<RequestState>().Where(s => !new RequestWorld().Reach(s).IsOpen()));

    [Fact]
    public void PendingRequestsAreLimitedPerPerson()
    {
        for (var i = 1; i <= 5; i++)
        {
            _world.Make(Mika, i);
        }

        Assert.Equal(RequestError.TooMany, Service.Create(Mika, Series(6), [1]).Error);
        _world.Make(Rin, 6);
        _world.Approve(_world.Store.All()[0]);
        _world.Make(Mika, 6);
        Assert.Equal(RequestError.TooMany, Service.Create(Mika, Series(7), [1]).Error);
        Service.Cancel(Mika, _world.Store.All().First(r => r.RequesterId == Mika && r.State == RequestState.Pending).Id);
        _world.Make(Mika, 7);
    }

    [Fact]
    public void TheLimitIsTheSettings()
    {
        _world.Settings = _world.Settings with { MaxPending = 0 };
        Assert.Equal(RequestError.TooMany, Service.Create(Mika, Series(), [1]).Error);
    }

    [Fact]
    public void ADuplicateIsSaidToBeOneEvenAtTheLimit()
    {
        _world.Settings = _world.Settings with { MaxPending = 1 };
        _world.Make(Mika);
        Assert.Equal(RequestError.AlreadyRequested, Service.Create(Mika, Series(), [2]).Error);
    }

    [Fact]
    public async Task TheLimitHoldsWhenManyAskAtOnce()
    {
        var results = await Task.WhenAll(Enumerable.Range(1, 40).Select(i => Task.Run(() => Service.Create(Mika, Series(i), [1]))));
        Assert.Equal(5, results.Count(r => r.Ok));
        Assert.Equal(5, _world.Store.All().Count);
    }

    [Fact]
    public async Task OneSeriesIsAskedForOnceWhenManyAskAtOnce()
    {
        var results = await Task.WhenAll(Enumerable.Range(1, 40).Select(_ => Task.Run(() => Service.Create(Mika, Series(), [1]))));
        Assert.Single(results, r => r.Ok);
    }

    [Fact]
    public void AnAdministratorsOwnIsApprovedAtOnceWhenThereAreDefaults()
    {
        _world.Settings = new RequestSettings(true, 0, Options);
        var made = _world.Make(Admin);
        Assert.Equal((RequestState.Approved, Admin, Options), (made.State, made.DecidedBy, made.Options));
        Assert.Equal(made, _world.Get(made.Id));
        _world.Claim(made.Id);
    }

    [Fact]
    public void AnAdministratorsOwnWaitsWithoutDefaultsThatWork()
    {
        Assert.Equal(RequestState.Pending, _world.Make(Admin, 1).State);
        _world.Settings = new RequestSettings(true, 5, Options with { ProfileId = 0 });
        Assert.Equal(RequestState.Pending, _world.Make(Admin, 2).State);
    }

    [Fact]
    public void AMembersIsNeverApprovedByItself()
    {
        _world.Settings = new RequestSettings(true, 5, Options);
        Assert.Equal(RequestState.Pending, _world.Make(Mika).State);
    }

    // --- One's own ----------------------------------------------------------
    [Fact]
    public void AMemberSeesOnlyTheirOwnNewestFirst()
    {
        var first = _world.Make(Mika, 1);
        _world.Make(Rin, 2);
        var second = _world.Make(Mika, 3);
        Assert.Equal([second.Id, first.Id], Service.Mine(Mika).Value!.Select(r => r.Id));
        Assert.Equal(RequestError.NotAdmin, Service.Queue(Mika).Error);
        Assert.Equal(3, Service.Queue(Admin).Value!.Count);
    }

    [Fact]
    public void OnlyItsRequesterTakesARequestBack()
    {
        var id = _world.Make(Mika).Id;
        Assert.Equal(RequestError.NotFound, Service.Cancel(Rin, id).Error);
        Assert.Equal(RequestError.NotFound, Service.Cancel(Admin, id).Error);
        Assert.Equal(RequestError.NotFound, Service.Cancel(Mika, Guid.NewGuid()).Error);
        Assert.Equal(RequestState.Cancelled, _world.Ok(Service.Cancel(Mika, id)).State);
    }

    [Fact]
    public void AMemberDecidesNothing()
    {
        var id = _world.Make(Mika).Id;
        Assert.Equal(RequestError.NotAdmin, Service.Approve(Mika, id, 1, Options).Error);
        Assert.Equal(RequestError.NotAdmin, Service.Decline(Mika, id, 1, null).Error);
        Assert.Equal(RequestError.NotAdmin, Service.Retry(Mika, id, 1, Options).Error);
        Assert.Equal(RequestError.NotAdmin, Service.Link(Mika, id, 1).Error);
    }

    [Fact]
    public void AnAdministratorWhoIsOneNoMoreDecidesNothing()
    {
        var id = _world.Make(Mika).Id;
        _world.People.People[Admin] = new RequestPerson(false, false, false);
        Assert.Equal(RequestError.NotAdmin, Service.Approve(Admin, id, 1, Options).Error);
    }

    // --- Every action against every state -----------------------------------
    [Fact]
    public void EachActionWorksOnlyFromItsStates()
    {
        var actions = new (string Name, RequestState[] From, RequestState To, Func<RequestWorld, SeriesRequest, object?> Act)[]
        {
            ("cancel", [RequestState.Pending], RequestState.Cancelled, (w, r) => w.Service.Cancel(Mika, r.Id).Value),
            ("approve", [RequestState.Pending], RequestState.Approved, (w, r) => w.Service.Approve(Admin, r.Id, r.Revision, Options).Value),
            ("decline", [RequestState.Pending, RequestState.Failed, RequestState.NeedsAdmin], RequestState.Declined, (w, r) => w.Service.Decline(Admin, r.Id, r.Revision, null).Value),
            ("retry", [RequestState.Failed, RequestState.NeedsAdmin], RequestState.Approved, (w, r) => w.Service.Retry(Admin, r.Id, r.Revision, null).Value),
            ("link", [RequestState.NeedsAdmin], RequestState.Linked, (w, r) => w.Service.Link(Admin, r.Id, r.Revision).Value),
            ("claim", [RequestState.Approved], RequestState.Sending, (w, _) => w.Service.ClaimNext()),
            ("sent", [RequestState.Sending], RequestState.Sent, (w, r) => w.Service.FinishSend(r.Id, r.AttemptId ?? Guid.Empty, SendOutcome.Sent, 7)),
            ("refused", [RequestState.Sending], RequestState.Failed, (w, r) => w.Service.FinishSend(r.Id, r.AttemptId ?? Guid.Empty, SendOutcome.Refused)),
            ("unknown", [RequestState.Sending], RequestState.Failed, (w, r) => w.Service.FinishSend(r.Id, r.AttemptId ?? Guid.Empty, SendOutcome.Unknown)),
            ("there", [RequestState.Sending], RequestState.NeedsAdmin, (w, r) => w.Service.FinishSend(r.Id, r.AttemptId ?? Guid.Empty, SendOutcome.AlreadyThere, 7)),
            ("release", [RequestState.Sending], RequestState.Approved, (w, r) => w.Service.ReleaseSend(r.Id, r.AttemptId ?? Guid.Empty)),
            ("complete", [RequestState.Sent, RequestState.Linked], RequestState.Completed, (w, r) => w.Service.Complete(r.Id)),
            ("gone", [RequestState.Sent, RequestState.Linked], RequestState.Gone, (w, r) => w.Service.MarkGone(r.Id)),
        };
        foreach (var (name, from, to, act) in actions)
        {
            foreach (var state in Enum.GetValues<RequestState>())
            {
                var world = new RequestWorld();
                var request = world.Reach(state);
                var saved = world.File.Text;
                var worked = act(world, request) is not null;
                var after = world.Get(request.Id);
                Assert.True(worked == from.Contains(state), $"{name} from {state}: {worked}");
                if (worked)
                {
                    Assert.True(after.State == to, $"{name} from {state} went to {after.State}");
                    Assert.Equal(request.Revision + 1, after.Revision);
                }
                else
                {
                    Assert.True(saved == world.File.Text, $"{name} from {state} changed something");
                }
            }
        }
    }

    [Fact]
    public void AWrongStateIsSaidToBeOne()
    {
        var sent = _world.Reach(RequestState.Sent);
        Assert.Equal(RequestError.State, Service.Cancel(Mika, sent.Id).Error);
        Assert.Equal(RequestError.State, Service.Approve(Admin, sent.Id, sent.Revision, Options).Error);
        Assert.Equal(RequestError.State, Service.Decline(Admin, sent.Id, sent.Revision, null).Error);
    }

    [Fact]
    public void ADecisionIsOnWhatTheAdministratorSaw()
    {
        var id = _world.Make(Mika).Id;
        foreach (var revision in new[] { 0, 2, -1 })
        {
            Assert.Equal(RequestError.Changed, Service.Approve(Admin, id, revision, Options).Error);
            Assert.Equal(RequestError.Changed, Service.Decline(Admin, id, revision, null).Error);
        }

        Service.Cancel(Mika, id);
        Assert.Equal(RequestError.Changed, Service.Approve(Admin, id, 1, Options).Error);
        Assert.Equal(RequestError.NotFound, Service.Approve(Admin, Guid.NewGuid(), 1, Options).Error);
    }

    [Fact]
    public async Task TwoAdministratorsDecideOnce()
    {
        var id = _world.Make(Mika).Id;
        var results = await Task.WhenAll(Enumerable.Range(0, 40).Select(i => Task.Run(() =>
            i % 2 == 0 ? Service.Approve(Admin, id, 1, Options) : Service.Decline(Admin, id, 1, null))));
        Assert.Single(results, r => r.Ok);
        Assert.Equal(2, _world.Get(id).Revision);
    }

    [Theory]
    [InlineData(0, "/tv", SeriesType.Standard)]
    [InlineData(-1, "/tv", SeriesType.Standard)]
    [InlineData(1, "", SeriesType.Standard)]
    [InlineData(1, "  ", SeriesType.Standard)]
    [InlineData(1, "/tv\n", SeriesType.Standard)]
    [InlineData(1, null, SeriesType.Standard)]
    [InlineData(1, "/tv", (SeriesType)3)]
    public void OptionsThatArentAreRefused(int profile, string? root, SeriesType type)
    {
        var bad = new SendOptions(profile, root!, type);
        var pending = _world.Make(Rin, 1);
        Assert.Equal(RequestError.BadOptions, Service.Approve(Admin, pending.Id, 1, bad).Error);
        Assert.Equal(RequestState.Pending, _world.Get(pending.Id).State);
        var failed = _world.Reach(RequestState.Failed);
        Assert.Equal(RequestError.BadOptions, Service.Retry(Admin, failed.Id, failed.Revision, bad).Error);
    }

    [Fact]
    public void NoOptionsAreRefused()
    {
        var id = _world.Make(Mika).Id;
        Assert.Equal(RequestError.BadOptions, Service.Approve(Admin, id, 1, null).Error);
        Assert.Equal(RequestError.BadOptions, Service.Approve(Admin, id, 1, Options with { RootFolder = new string('a', 401) }).Error);
        Assert.Null(Service.Approve(Admin, id, 1, Options with { RootFolder = new string('a', 400), Type = SeriesType.Daily }).Error);
    }

    [Fact]
    public void ApprovalKeepsWhatItWasApprovedWith()
    {
        var id = _world.Make(Mika).Id;
        _world.Clock.Advance(TimeSpan.FromHours(1));
        var approved = _world.Ok(Service.Approve(Admin, id, 1, Options with { Type = SeriesType.Anime }));
        Assert.Equal((Admin, SeriesType.Anime, _world.Clock.Now), (approved.DecidedBy, approved.Options!.Type, approved.ChangedAt));
        Assert.Equal(_world.Clock.Now - TimeSpan.FromHours(1), approved.CreatedAt);
    }

    [Fact]
    public void ADeletedPersonsRequestIsntApproved()
    {
        var id = _world.Make(Mika).Id;
        var failed = new RequestWorld();
        var other = failed.Reach(RequestState.Failed);
        _world.People.People.Remove(Mika);
        failed.People.People.Remove(Mika);
        Assert.Equal(RequestError.RequesterGone, Service.Approve(Admin, id, 1, Options).Error);
        Assert.Equal(RequestError.RequesterGone, failed.Service.Retry(Admin, other.Id, other.Revision, null).Error);
        Assert.Null(Service.Decline(Admin, id, 1, null).Error);
    }

    [Fact]
    public void ARetryTakesNewOptionsOrKeepsTheOld()
    {
        var failed = _world.Reach(RequestState.Failed);
        Assert.Equal(RequestProblems.Refused, failed.Problem);
        var again = _world.Ok(Service.Retry(Admin, failed.Id, failed.Revision, null));
        Assert.Equal((Options, null), (again.Options, again.Problem));
        Service.FinishSend(again.Id, _world.Claim(again.Id).AttemptId!.Value, SendOutcome.Unknown);
        var unknown = _world.Get(again.Id);
        Assert.Equal(RequestProblems.Unknown, unknown.Problem);
        var other = Options with { ProfileId = 9 };
        Assert.Equal(other, _world.Ok(Service.Retry(Admin, unknown.Id, unknown.Revision, other)).Options);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData(" \n\t ", null)]
    [InlineData("  too\r\n long\u0000  now ", "too long now")]
    [InlineData("a\u202Eb\u2066c\u200Bd\uFEFF", "abcd")]
    [InlineData("\uD83D\uDC68\u200D\uD83D\uDC69", "\uD83D\uDC68\u200D\uD83D\uDC69")]
    public void AReasonIsPlainTextOnOneLine(string? raw, string? kept)
    {
        var id = _world.Make(Mika).Id;
        Assert.Equal(kept, _world.Ok(Service.Decline(Admin, id, 1, raw)).DeclineReason);
    }

    [Fact]
    public void HalfACharacterIsMadeAWholeOne()
    {
        // Not in an attribute: the compiler can't keep half a character there.
        var id = _world.Make(Mika).Id;
        Assert.Equal("a\uFFFDb", _world.Ok(Service.Decline(Admin, id, 1, "a" + '\uD800' + "b")).DeclineReason);
    }

    [Fact]
    public void AReasonIsCutWithoutSplittingACharacter()
    {
        var id = _world.Make(Mika).Id;
        var declined = _world.Ok(Service.Decline(Admin, id, 1, new string('a', 199) + "\uD83C\uDF5E" + "more"));
        Assert.Equal(new string('a', 199), declined.DeclineReason);
        Assert.Equal(200, _world.Ok(Service.Decline(Admin, _world.Make(Rin).Id, 1, new string('b', 500))).DeclineReason!.Length);
    }

    // --- Sending ------------------------------------------------------------
    [Fact]
    public void AClaimIsSavedBeforeItIsGiven()
    {
        var id = _world.Reach(RequestState.Approved).Id;
        var claimed = _world.Claim(id);
        Assert.Equal((RequestState.Sending, 0, false), (claimed.State, claimed.Attempts, claimed.Asked));
        Assert.NotNull(claimed.AttemptId);

        // As after a crash right here: it is asked about, not sent again.
        _world.Open();
        Assert.Null(Service.ClaimNext());
        Assert.Equal((id, claimed.AttemptId), (Assert.Single(Service.InFlight()).Id, Service.InFlight()[0].AttemptId));
    }

    [Fact]
    public void NothingIsClaimedWhileRequestsAreOff()
    {
        var id = _world.Reach(RequestState.Approved).Id;
        _world.Settings = _world.Settings with { Enabled = false };
        Assert.Null(Service.ClaimNext());
        _world.Settings = _world.Settings with { Enabled = true };
        _world.Claim(id);
    }

    [Fact]
    public void TheOldestIsClaimedFirst()
    {
        var first = _world.Make(Mika, 1);
        var second = _world.Make(Mika, 2);
        _world.Approve(second);
        _world.Approve(first);
        _world.Claim(first.Id);
        _world.Claim(second.Id);
        Assert.Null(Service.ClaimNext());
    }

    [Fact]
    public void OneSeriesIsSentAtATime()
    {
        // Two approved for one series can't come from the rules; the store may still hold them.
        var first = _world.Reach(RequestState.Approved);
        _world.Store.Update(all =>
        {
            all.Add(first with { Id = Guid.NewGuid(), RequesterId = Rin, Seasons = [2] });
            return (0, true);
        });
        _world.Claim(first.Id);
        Assert.Null(Service.ClaimNext());
        Service.FinishSend(first.Id, _world.Get(first.Id).AttemptId!.Value, SendOutcome.Sent);
        Assert.NotNull(Service.ClaimNext());
    }

    [Fact]
    public async Task ARequestIsClaimedOnceWhenManyClaim()
    {
        _world.Reach(RequestState.Approved);
        var claims = await Task.WhenAll(Enumerable.Range(0, 40).Select(_ => Task.Run(() => Service.ClaimNext())));
        Assert.Single(claims, c => c is not null);
    }

    [Fact]
    public void OnlyTheSendThatHoldsARequestIsHeard()
    {
        var id = _world.Reach(RequestState.Approved).Id;
        var old = _world.Claim(id).AttemptId!.Value;
        Assert.NotNull(Service.ReleaseSend(id, old));
        var now = _world.Claim(id).AttemptId!.Value;
        Assert.NotEqual(old, now);
        Assert.Null(Service.FinishSend(id, old, SendOutcome.Refused));
        Assert.Null(Service.ReleaseSend(id, old));
        Assert.Null(Service.FinishSend(Guid.NewGuid(), now, SendOutcome.Sent));
        var sent = Service.FinishSend(id, now, SendOutcome.Sent, 7)!;
        Assert.Equal((RequestState.Sent, 7, null), (sent.State, sent.TargetSeriesId, sent.AttemptId));
        Assert.Null(Service.FinishSend(id, now, SendOutcome.Refused));
        Assert.Empty(Service.InFlight());
    }

    [Fact]
    public void AskingIsSavedAndCountedAndOnlyByTheSendThatHoldsIt()
    {
        var id = _world.Reach(RequestState.Approved).Id;
        var attempt = _world.Claim(id).AttemptId!.Value;
        Assert.Null(Service.MarkAsked(id, Guid.NewGuid()));
        Assert.Null(Service.MarkAsked(Guid.NewGuid(), attempt));
        _world.Clock.Advance(TimeSpan.FromSeconds(5));
        Service.MarkAsked(id, attempt);
        _world.Open();
        var asked = _world.Get(id);
        Assert.Equal((RequestState.Sending, true, 1, _world.Clock.Now), (asked.State, asked.Asked, asked.Attempts, asked.AttemptAt));
        Service.ReleaseSend(id, attempt);
        Assert.Equal((RequestState.Approved, false, 1), (_world.Get(id).State, _world.Get(id).Asked, _world.Get(id).Attempts));
        Assert.Null(Service.MarkAsked(id, attempt));
        Assert.False(_world.Claim(id).Asked);
        Service.MarkAsked(id, _world.Get(id).AttemptId!.Value);
        Assert.Equal(2, _world.Get(id).Attempts);
        Service.FinishSend(id, _world.Get(id).AttemptId!.Value, SendOutcome.Refused);
        Assert.False(_world.Get(id).Asked);
    }

    [Fact]
    public void AClaimHasAskedNothingYetWhateverWasSaved()
    {
        // The rules leave no approved request that says so; the store may still hold one.
        var id = _world.Reach(RequestState.Approved).Id;
        _world.Store.Update(all =>
        {
            all[0] = all[0] with { Asked = true };
            return (0, true);
        });
        Assert.False(_world.Claim(id).Asked);
    }

    [Fact]
    public void ASaveOfAskingThatFailsDidntHappen()
    {
        var id = _world.Reach(RequestState.Approved).Id;
        var attempt = _world.Claim(id).AttemptId!.Value;
        _world.File.WriteFails = new IOException();
        Assert.Throws<RequestStoreException>(() => Service.MarkAsked(id, attempt));
        Assert.Equal((false, 0), (_world.Get(id).Asked, _world.Get(id).Attempts));
    }

    [Fact]
    public void HowOftenOneTargetWasAskedSaysNothingAboutAnother()
    {
        _world.Settings = _world.Settings with { Target = Guid.NewGuid() };
        var id = _world.Reach(RequestState.Approved).Id;
        Service.MarkAsked(id, _world.Claim(id).AttemptId!.Value);
        Service.FinishSend(id, _world.Get(id).AttemptId!.Value, SendOutcome.Refused);
        Assert.Equal(1, _world.Ok(Service.Retry(Admin, id, _world.Get(id).Revision, null)).Attempts);
        _world.Settings = _world.Settings with { Target = Guid.NewGuid() };
        Service.ClaimNext();
        Assert.Equal(0, _world.Ok(Service.Retry(Admin, id, _world.Get(id).Revision, Options)).Attempts);
    }

    [Theory]
    [InlineData(SendOutcome.SeasonsGone, RequestState.Failed, RequestProblems.SeasonsGone, true)]
    [InlineData(SendOutcome.NoAnswer, RequestState.NeedsAdmin, RequestProblems.NoAnswer, true)]
    [InlineData(SendOutcome.TargetChanged, RequestState.NeedsAdmin, RequestProblems.TargetChanged, false)]
    public void EachEndIsItsOwn(SendOutcome outcome, RequestState state, string problem, bool keepsOptions)
    {
        var id = _world.Reach(RequestState.Approved).Id;
        var ended = Service.FinishSend(id, _world.Claim(id).AttemptId!.Value, outcome)!;
        Assert.Equal((state, problem, keepsOptions), (ended.State, ended.Problem, ended.Options is not null));
    }

    [Fact]
    public void AnApprovalIsToldAndNothingElse()
    {
        var told = 0;
        Service.Approved += () => told++;
        var mine = _world.Make(Mika);
        Service.Decline(Admin, mine.Id, 1, null);
        Service.Approve(Admin, mine.Id, 2, Options);
        Service.Create(Mika, Series(), []);
        Assert.Equal(0, told);
        _world.Approve(_world.Make(Rin));
        Assert.Equal(1, told);
        Service.FinishSend(_world.Store.All()[1].Id, _world.Claim(_world.Store.All()[1].Id).AttemptId!.Value, SendOutcome.Refused);
        _world.Ok(Service.Retry(Admin, _world.Store.All()[1].Id, _world.Store.All()[1].Revision, null));
        Assert.Equal(2, told);
        _world.Settings = new RequestSettings(true, 5, Options);
        _world.Make(Admin, 300);
        Assert.Equal(3, told);
    }

    [Fact]
    public void ASeriesThatIsThereIsTheAdministrators()
    {
        var request = _world.Reach(RequestState.NeedsAdmin);
        Assert.Equal((RequestProblems.AlreadyThere, 7), (request.Problem, request.TargetSeriesId));
        var linked = _world.Ok(Service.Link(Admin, request.Id, request.Revision));
        Assert.Equal((RequestState.Linked, null, null, Admin), (linked.State, linked.Problem, linked.LinkedTo, linked.DecidedBy));
        Assert.Null(Service.ClaimNext());
    }

    // --- The same series, asked for by several --------------------------------
    [Fact]
    public void ApprovingOneLinksThePendingOnesForTheSameSeasons()
    {
        var mine = _world.Make(Mika, 100, 1, 2);
        var same = _world.Make(Rin, 100, 2, 1);
        var otherSeasons = _world.Make(Admin, 100, 1);
        _world.Approve(mine);
        var linked = _world.Get(same.Id);
        Assert.Equal((RequestState.Linked, mine.Id, Admin, 2), (linked.State, linked.LinkedTo, linked.DecidedBy, linked.Revision));
        Assert.Equal(otherSeasons, _world.Get(otherSeasons.Id));
    }

    [Fact]
    public void TheSameSeasonsAreOfTheSameSeries()
    {
        var one = _world.Make(Mika, 100, 1, 2);
        Assert.True(one.SameSeasons(_world.Make(Rin, 100, 2, 1)));
        Assert.False(one.SameSeasons(_world.Make(Rin, 200, 1, 2)));
        Assert.False(one.SameSeasons(_world.Make(Admin, 100, 1)));
    }

    [Fact]
    public void AnotherSeriesWithTheSameSeasonsIsLeftAlone()
    {
        var other = _world.Make(Rin, 200, 1);
        _world.Approve(_world.Make(Mika, 100, 1));
        Assert.Equal(other, _world.Get(other.Id));
    }

    [Theory]
    [InlineData(RequestState.Approved)]
    [InlineData(RequestState.Sending)]
    [InlineData(RequestState.Sent)]
    public void ApprovingTheSameSeasonsOfOneUnderWayLinksToIt(RequestState state)
    {
        var first = _world.Reach(state);
        Assert.Equal(RequestError.SeasonsTaken, Service.Create(Rin, RequestWorld.Series(100), [1]).Error);
        var later = _world.Approve(_world.MakeBefore(Rin, 100, 1));
        Assert.Equal((RequestState.Linked, first.Id), (later.State, later.LinkedTo));
        Assert.Equal(first, _world.Get(first.Id));
    }

    [Theory]
    [InlineData(RequestState.Pending, "requested")]
    [InlineData(RequestState.Approved, "approved")]
    [InlineData(RequestState.Sending, "approved")]
    [InlineData(RequestState.Sent, "approved")]
    [InlineData(RequestState.Declined, null)]
    [InlineData(RequestState.Cancelled, null)]
    public void SeasonsOnTheirWayForSomeoneElseArentAskedForAgain(RequestState state, string? taken)
    {
        _world.Reach(state);
        var told = Service.Taken(Rin, 100).Value!;
        Assert.Equal(taken, told.TryGetValue(1, out var how) ? how.ToString().ToLowerInvariant() : null);
        Assert.Empty(Service.Taken(Mika, 100).Value!);
        Assert.Empty(Service.Taken(Rin, 200).Value!);
        Assert.Equal(taken == "approved" ? RequestError.SeasonsTaken : null, Service.Create(Rin, RequestWorld.Series(100), [1, 2]).Error);
        Assert.Equal(taken == "approved", Service.ApprovedForSomeone(100));
    }

    [Fact]
    public void WhatIsOnItsWayOutweighsWhatWaitsWhateverCameFirst()
    {
        _world.Reach(RequestState.Approved);
        _world.MakeBefore(Admin, 100, 1, 2);
        var told = Service.Taken(Rin, 100).Value!;
        Assert.Equal((SeasonTaken.Approved, SeasonTaken.Requested), (told[1], told[2]));
    }

    [Fact]
    public void OneThatFailedOrNeedsAnAdministratorWaitsForADecisionAgain()
    {
        var first = _world.Make(Mika);
        _world.Approve(first);
        Service.FinishSend(first.Id, _world.Claim(first.Id).AttemptId!.Value, SendOutcome.Refused);
        Assert.Equal(RequestState.Failed, _world.Get(first.Id).State);
        Assert.Equal(SeasonTaken.Requested, Service.Taken(Rin, 100).Value![1]);
        Assert.False(Service.ApprovedForSomeone(100));
        Assert.Null(Service.Create(Rin, RequestWorld.Series(100), [1]).Error);
        Assert.Equal(RequestError.NoUser, Service.Taken(Nobody, 100).Error);
        Assert.Equal(RequestError.Guest, Service.Taken(Guest, 100).Error);
    }

    [Theory]
    [InlineData(RequestState.Approved)]
    [InlineData(RequestState.Sending)]
    [InlineData(RequestState.Sent)]
    public void ApprovingOtherSeasonsOfOneUnderWayIsLeftForTheAdministrator(RequestState state)
    {
        _world.Reach(state);
        var later = _world.Approve(_world.Make(Rin, 100, 2));
        Assert.Equal((RequestState.NeedsAdmin, RequestProblems.OtherSeasons, Options), (later.State, later.Problem, later.Options));
    }

    [Theory]
    [InlineData(RequestState.Pending)]
    [InlineData(RequestState.Declined)]
    [InlineData(RequestState.Cancelled)]
    [InlineData(RequestState.Failed)]
    [InlineData(RequestState.NeedsAdmin)]
    [InlineData(RequestState.Completed)]
    [InlineData(RequestState.Gone)]
    public void OneThatIsntUnderWayIsNothingToLinkTo(RequestState state)
    {
        _world.Reach(state);
        Assert.Equal(RequestState.Approved, _world.Approve(_world.Make(Rin, 100, 2)).State);
    }

    [Fact]
    public void WhatWaitedForADeclinedOneIsPendingAgain()
    {
        var first = _world.Make(Mika);
        var second = _world.Make(Rin);
        _world.Approve(first);
        Service.FinishSend(first.Id, _world.Claim(first.Id).AttemptId!.Value, SendOutcome.Refused);
        Assert.Equal(RequestState.Linked, _world.Get(second.Id).State);
        _world.Ok(Service.Decline(Admin, first.Id, _world.Get(first.Id).Revision, null));
        var again = _world.Get(second.Id);
        Assert.Equal((RequestState.Pending, null, null), (again.State, again.LinkedTo, again.DecidedBy));
        Assert.Equal(RequestState.Approved, _world.Approve(again).State);
    }

    [Fact]
    public void WhatWaitedForAGoneOneIsPendingAgain()
    {
        var first = _world.Reach(RequestState.Sent);
        var second = _world.Approve(_world.MakeBefore(Rin));
        Service.MarkGone(first.Id);
        Assert.Equal((RequestState.Pending, null), (_world.Get(second.Id).State, _world.Get(second.Id).LinkedTo));
    }

    [Fact]
    public void WhatWaitedForACompletedOneStillWaitsForItsOwnEpisodes()
    {
        var first = _world.Reach(RequestState.Sent);
        var second = _world.Approve(_world.MakeBefore(Rin));
        Service.Complete(first.Id);
        Assert.Equal(second, _world.Get(second.Id));
        Assert.Equal(RequestState.Completed, Service.Complete(second.Id)!.State);
    }

    [Fact]
    public void WhatWaitedForOneThatIsLinkedItselfFollowsIt()
    {
        var first = _world.Make(Mika);
        var second = _world.Make(Rin);
        _world.Approve(first);
        Service.FinishSend(first.Id, _world.Claim(first.Id).AttemptId!.Value, SendOutcome.Refused);
        _world.Settings = new RequestSettings(true, 5, Options);
        var third = _world.Make(Admin);
        var linked = _world.Ok(Service.Retry(Admin, first.Id, _world.Get(first.Id).Revision, null));
        Assert.Equal((RequestState.Linked, third.Id), (linked.State, linked.LinkedTo));
        Assert.Equal(third.Id, _world.Get(second.Id).LinkedTo);
    }

    // --- Another target -----------------------------------------------------
    [Theory]
    [InlineData(RequestState.Approved)]
    [InlineData(RequestState.Sending)]
    public void AnotherTargetLeavesWhatWasOnItsWayToTheAdministrator(RequestState state)
    {
        var before = _world.Reach(state);
        Service.TargetChanged();
        var after = _world.Get(before.Id);
        Assert.Equal((RequestState.NeedsAdmin, RequestProblems.TargetChanged), (after.State, after.Problem));
        Assert.Null(after.AttemptId);
        Assert.Null(after.Options);
        Assert.Null(Service.ClaimNext());
        if (before.AttemptId is { } attempt)
        {
            Assert.Null(Service.FinishSend(before.Id, attempt, SendOutcome.Sent, 7));
        }

        // The old target's options are gone, so new ones have to be given.
        Assert.Equal(RequestError.BadOptions, Service.Retry(Admin, after.Id, after.Revision, null).Error);
        Assert.Equal(RequestState.Approved, _world.Ok(Service.Retry(Admin, after.Id, after.Revision, Options)).State);
    }

    [Fact]
    public void AnotherTargetMakesTheOldOnesIdsAndOptionsMeanNothing()
    {
        foreach (var state in Enum.GetValues<RequestState>())
        {
            var world = new RequestWorld();
            var before = world.Reach(state);
            world.Service.TargetChanged();
            var after = world.Get(before.Id);
            Assert.Null(after.Options);
            Assert.Null(after.TargetSeriesId);
            if (state is not (RequestState.Approved or RequestState.Sending))
            {
                Assert.Equal((before.State, before.Problem), (after.State, after.Problem));
            }
        }
    }

    // --- Keeping ------------------------------------------------------------
    [Fact]
    public void ClosedRequestsAreKeptForATimeAndOpenOnesForGood()
    {
        foreach (var state in Enum.GetValues<RequestState>())
        {
            var world = new RequestWorld();
            var request = world.Reach(state);
            world.Clock.Advance(RequestService.ClosedKept - TimeSpan.FromSeconds(1));
            world.Service.Prune();
            Assert.Single(world.Store.All());
            world.Clock.Advance(TimeSpan.FromSeconds(1));
            world.Service.Prune();
            Assert.Equal(request.IsOpen() ? 1 : 0, world.Store.All().Count);
        }
    }

    [Fact]
    public void AskingAndTakingBackOverAndOverKeepsOnlyTheNewest()
    {
        var rins = _world.Make(Rin, 1);
        Service.Cancel(Rin, rins.Id);
        var first = Guid.Empty;
        for (var i = 0; i < RequestService.MaxClosedEach + 5; i++)
        {
            _world.Clock.Advance(TimeSpan.FromSeconds(1));
            var id = _world.Make(Mika, 100).Id;
            first = first == Guid.Empty ? id : first;
            Service.Cancel(Mika, id);
        }

        Assert.Equal(RequestService.MaxClosedEach, _world.Store.All().Count(r => r.RequesterId == Mika));
        Assert.DoesNotContain(_world.Store.All(), r => r.Id == first);
        Assert.Contains(_world.Store.All(), r => r.Id == rins.Id);
    }

    [Fact]
    public void ADeletedUsersRequestsGoExceptTheOnesUnderWay()
    {
        foreach (var state in Enum.GetValues<RequestState>())
        {
            var world = new RequestWorld();
            var request = world.Reach(state);
            var rins = world.Make(Rin, 200);
            world.Service.Forget(Mika);
            var stays = state is RequestState.Approved or RequestState.Sending or RequestState.Sent;
            Assert.Equal(stays, request.IsUnderWay());
            Assert.Equal(stays ? 2 : 1, world.Store.All().Count);
            Assert.Equal(rins, world.Get(rins.Id));
        }
    }

    [Fact]
    public void WhatWaitedForAForgottenOneIsPendingAgain()
    {
        var first = _world.Make(Mika);
        var second = _world.Make(Rin);
        _world.Approve(first);
        Service.FinishSend(first.Id, _world.Claim(first.Id).AttemptId!.Value, SendOutcome.Refused);
        Service.Forget(Mika);
        Assert.Equal((RequestState.Pending, null), (_world.Get(second.Id).State, _world.Get(second.Id).LinkedTo));
    }

    [Fact]
    public void AnUnavailableStoreIsSaidToBeOneOnEveryRoute()
    {
        _world.File.ReadFails = new IOException();
        _world.Open();
        Assert.Equal(RequestError.StoreUnavailable, Service.Create(Mika, Series(), [1]).Error);
        Assert.Equal(RequestError.StoreUnavailable, Service.Mine(Mika).Error);
        Assert.Equal(RequestError.StoreUnavailable, Service.Cancel(Mika, Guid.NewGuid()).Error);
        Assert.Equal(RequestError.StoreUnavailable, Service.Queue(Admin).Error);
        Assert.Equal(RequestError.StoreUnavailable, Service.Approve(Admin, Guid.NewGuid(), 1, Options).Error);
        Assert.Equal(RequestError.StoreUnavailable, Service.Decline(Admin, Guid.NewGuid(), 1, null).Error);
        Assert.Equal(RequestError.StoreUnavailable, Service.Retry(Admin, Guid.NewGuid(), 1, null).Error);
        Assert.Equal(RequestError.StoreUnavailable, Service.Link(Admin, Guid.NewGuid(), 1).Error);
        Assert.Throws<RequestStoreException>(() => Service.InFlight());
    }
}
