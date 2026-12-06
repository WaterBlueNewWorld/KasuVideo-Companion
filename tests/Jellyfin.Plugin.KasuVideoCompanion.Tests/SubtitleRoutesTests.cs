// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.KasuVideoCompanion.Api;
using Jellyfin.Plugin.KasuVideoCompanion.Requests;
using MediaBrowser.Controller.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using static Jellyfin.Plugin.KasuVideoCompanion.Tests.RequestWorld;
using static Jellyfin.Plugin.KasuVideoCompanion.Tests.SubtitleWorld;

namespace Jellyfin.Plugin.KasuVideoCompanion.Tests;

/// <summary>The routes of subtitle requests: what each answers, with which status, and the check of Bazarr.</summary>
public sealed class SubtitleRoutesTests
{
    private readonly SubtitleWorld _world = new();
    private readonly UserLimiter _limiter;
    private readonly As _as = new();

    public SubtitleRoutesTests() => _limiter = new UserLimiter(_world.Clock);

    private static ControllerContext Context() => new() { HttpContext = new DefaultHttpContext() };

    private SubtitlesController Members(Guid who)
    {
        _as.Who = who;
        return new SubtitlesController(_world.Service, _world.Desk, new RequestGate(_world.People.People), _limiter, _as) { ControllerContext = Context() };
    }

    private SubtitleAdminController Administrators(Guid who)
    {
        _as.Who = who;
        return new SubtitleAdminController(_world.Service, _world.Desk, new RequestGate(_world.People.People), _limiter, _as) { ControllerContext = Context() };
    }

    private static (int Status, string? Error) Refusal<T>(ActionResult<T> result) => Refusal(result.Result);

    private static (int Status, string? Error) Refusal(ActionResult? result)
    {
        var refusal = Assert.IsAssignableFrom<ObjectResult>(result);
        return (refusal.StatusCode!.Value, refusal.Value?.GetType().GetProperty("Error")?.GetValue(refusal.Value) as string);
    }

    private Task<ActionResult<MySubtitleRequest>> Ask(Guid who, Guid item, string language = "es") =>
        Members(who).Create(new SubtitleInput { ItemId = item, Language = language });

    [Fact]
    public async Task TheStatusAnswersTheLanguages()
    {
        var status = (await Members(Mika).Status()).Value!;
        Assert.Equal((true, 2), (status.Enabled, status.Languages.Count));
        Assert.Equal((403, "guest-not-allowed"), Refusal(await Members(Guest).Status()));
    }

    [Fact]
    public async Task EachRefusalHasItsStatus()
    {
        Assert.NotNull((await Ask(Mika, S1E1)).Value);
        Assert.Equal((409, "already-requested"), Refusal(await Ask(Mika, S1E1)));
        Assert.Equal((400, "unknown-language"), Refusal(await Ask(Mika, S1E2, "fr")));
        Assert.Equal((404, "not-found"), Refusal(await Ask(Mika, Guid.NewGuid())));
        Assert.Equal((403, "guest-not-allowed"), Refusal(await Ask(Guest, S1E2)));
        Assert.Equal((403, "no-user"), Refusal(await Ask(Guid.Empty, S1E2)));
        _world.Sonarr.Episodes[2].Clear();
        Assert.Equal((422, "no-episodes"), Refusal(await Ask(Rin, Season2)));
        _world.Sonarr.Fails = TargetReply.Unavailable;
        Assert.Equal((424, "sonarr-unavailable"), Refusal(await Ask(Rin, Season1)));
        _world.Sonarr.Show = null;
        _world.Sonarr.Fails = TargetReply.Ok;
        Assert.Equal((409, "not-in-sonarr"), Refusal(await Ask(Rin, Season1)));
        _world.Bazarr.LanguagesFail = TargetReply.Refused;
        _world.Desk.ForgetLanguages();
        Assert.Equal((424, "bazarr-unavailable"), Refusal(await Ask(Rin, Season1)));
        _world.Config = _world.Config with { SubtitlesEnabled = false };
        Assert.Equal((403, "off"), Refusal(await Ask(Rin, Season1)));
    }

    [Fact]
    public async Task ThePendingLimitIsTooMany()
    {
        _world.Config = _world.Config with { MaxPendingSubtitles = 1 };
        Assert.NotNull((await Ask(Mika, S1E1)).Value);
        Assert.Equal((409, "too-many"), Refusal(await Ask(Mika, S1E2)));
    }

    [Fact]
    public async Task TenAMinuteAndNoMore()
    {
        for (var i = 0; i < 10; i++)
        {
            await Ask(Mika, Guid.NewGuid());
        }

        var routes = Members(Mika);
        Assert.Equal((429, "too-many-requests"), Refusal(await routes.Create(new SubtitleInput { ItemId = S1E1, Language = "es" })));
        Assert.Equal("60", routes.Response.Headers.RetryAfter.ToString());
        Assert.NotNull((await Ask(Rin, S1E1)).Value);
        _world.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.NotNull((await Ask(Mika, S1E1)).Value);
    }

    [Fact]
    public async Task TheirOwnAreInAList()
    {
        var made = (await Ask(Mika, S1E1)).Value!;
        var mine = (await Members(Mika).Mine()).Value!;
        Assert.Equal([made.Id], mine.Requests.Select(r => r.Id));
        Assert.Empty((await Members(Rin).Mine()).Value!.Requests);
    }

    [Fact]
    public async Task TakingOneBackAnswersNothingOrWhyNot()
    {
        var made = (await Ask(Mika, S1E1)).Value!;
        Assert.Equal((404, "not-found"), Refusal(await Members(Rin).Withdraw(made.Id)));
        Assert.IsType<NoContentResult>(await Members(Mika).Withdraw(made.Id));
        Assert.Equal((404, "not-found"), Refusal(await Members(Mika).Withdraw(made.Id)));
        var approved = (await Ask(Mika, S1E2)).Value!;
        _world.Approve(approved.Id);
        Assert.Equal((409, "state"), Refusal(await Members(Mika).Withdraw(approved.Id)));
    }

    [Fact]
    public async Task AdministratorsDecideOnTheRevisionTheySaw()
    {
        var made = (await Ask(Mika, S1E1)).Value!;
        Assert.Equal((403, "not-admin"), Refusal(await Administrators(Mika).Queue()));
        Assert.Equal((403, "not-admin"), Refusal(await Administrators(Mika).Approve(made.Id, new SubtitleDecisionInput { Revision = 1 })));
        var queue = (await Administrators(Admin).Queue()).Value!;
        Assert.Equal((1, made.Id), (queue.Total, queue.Requests.Single().Id));
        Assert.Equal((400, "bad-page"), Refusal(await Administrators(Admin).Queue(limit: 101)));
        Assert.Equal((409, "changed"), Refusal(await Administrators(Admin).Approve(made.Id, new SubtitleDecisionInput { Revision = 3 })));
        Assert.Equal((404, "not-found"), Refusal(await Administrators(Admin).Approve(Guid.NewGuid(), new SubtitleDecisionInput { Revision = 1 })));
        var approved = (await Administrators(Admin).Approve(made.Id, new SubtitleDecisionInput { Revision = 1 })).Value!;
        Assert.Equal(("approved", 2), (approved.State, approved.Revision));
        Assert.Equal((409, "state"), Refusal(await Administrators(Admin).Decline(made.Id, new SubtitleDecisionInput { Revision = 2, Reason = "no" })));
        _world.Bazarr.Results[11] = SubtitleSearch.Refused;
        _world.Step();
        var failed = _world.Get(made.Id);
        var retried = (await Administrators(Admin).Retry(made.Id, new SubtitleDecisionInput { Revision = failed.Revision })).Value!;
        Assert.Equal(("approved", null), (retried.State, retried.Problem));
        var other = (await Ask(Rin, S1E2)).Value!;
        var declined = (await Administrators(Admin).Decline(other.Id, new SubtitleDecisionInput { Revision = 1, Reason = "Not now" })).Value!;
        Assert.Equal(("declined", "Not now"), (declined.State, declined.DeclineReason));
    }

    // --- The check of Bazarr, and forgetting its key ------------------------------------------
    private RequestAdminController Settings(Guid who, RequestConfigService config, ISubtitleSource bazarr)
    {
        _as.Who = who;
        return new RequestAdminController(null!, null!, config, null!, null!, bazarr, new RequestGate(_world.People.People), _limiter, _as) { ControllerContext = Context() };
    }

    private RequestConfigService Config(bool withBazarr)
    {
        var config = new RequestConfigService(new FakeRequestFile(), new RequestGate(_world.People.People), _world.Clock, NullLogger<RequestConfigService>.Instance);
        if (withBazarr)
        {
            Assert.NotNull(config.Save(Admin, new RequestConfigInput { SonarrUrl = "http://sonarr", SonarrKey = "0123456789abcdef0123456789abcdef", BazarrUrl = "http://bazarr", BazarrKey = "b4zarrb4zarrb4zarrb4zarrb4zarr12", SubtitlesEnabled = true }).View);
        }

        return config;
    }

    [Theory]
    [InlineData(TargetReply.Ok, "ok")]
    [InlineData(TargetReply.Refused, "refused")]
    [InlineData(TargetReply.NotOne, "not-bazarr")]
    [InlineData(TargetReply.Unavailable, "unavailable")]
    [InlineData(TargetReply.None, "unavailable")]
    public async Task TheCheckSaysWhatBazarrSaid(TargetReply reply, string result)
    {
        var bazarr = new Checked(reply);
        Assert.Equal(result, (await Settings(Admin, Config(true), bazarr).CheckBazarr(new BazarrCheckInput())).Value!.Result);
        Assert.Equal(result, (await Settings(Admin, Config(false), bazarr).CheckBazarr(new BazarrCheckInput { Url = "http://other:6767/", Key = "ffffffffffffffffffffffffffffffff" })).Value!.Result);
        Assert.Equal([("http://bazarr", "b4zarrb4zarrb4zarrb4zarrb4zarr12"), ("http://other:6767", "ffffffffffffffffffffffffffffffff")], bazarr.Asked);
    }

    [Fact]
    public async Task NothingSavedIsNotSetAndHalfOfItIsRefused()
    {
        var bazarr = new Checked(TargetReply.Ok);
        Assert.Equal("not-set", (await Settings(Admin, Config(false), bazarr).CheckBazarr(null)).Value!.Result);
        Assert.Equal((400, "bad-check"), Refusal(await Settings(Admin, Config(true), bazarr).CheckBazarr(new BazarrCheckInput { Url = "http://elsewhere" })));
        Assert.Equal((400, "bad-check"), Refusal(await Settings(Admin, Config(true), bazarr).CheckBazarr(new BazarrCheckInput { Key = "ffffffffffffffffffffffffffffffff" })));
        Assert.Equal((403, "not-admin"), Refusal(await Settings(Mika, Config(true), bazarr).CheckBazarr(null)));
        Assert.Empty(bazarr.Asked);
    }

    [Fact]
    public async Task ForgettingBazarrsKeyAnswersTheSettings()
    {
        var config = Config(true);
        var view = (await Settings(Admin, config, new Checked(TargetReply.Ok)).ForgetBazarrKey()).Value!;
        Assert.Equal((false, false, "http://bazarr"), (view.HasBazarrKey, view.SubtitlesEnabled, view.BazarrUrl));
        Assert.Equal((403, "not-admin"), Refusal(await Settings(Rin, config, new Checked(TargetReply.Ok)).ForgetBazarrKey()));
    }

    /// <summary>Whoever the test says is asking.</summary>
    private sealed class As : IAuthorizationContext
    {
        public Guid Who { get; set; }

        public Task<AuthorizationInfo> GetAuthorizationInfo(HttpContext requestContext) => Task.FromResult(Info());

        public Task<AuthorizationInfo> GetAuthorizationInfo(HttpRequest requestContext) => Task.FromResult(Info());

        // Jellyfin's user, whose id is what the routes read; none for an API key.
        private AuthorizationInfo Info() => new() { User = Who == Guid.Empty ? null : new User("someone", "provider", "reset") { Id = Who } };
    }

    /// <summary>A Bazarr that answers a check as told, and notes what it was asked with.</summary>
    private sealed class Checked(TargetReply reply) : ISubtitleSource
    {
        public List<(string Url, string Key)> Asked { get; } = [];

        public Task<TargetAnswer<IReadOnlyList<SubtitleLanguage>>> LanguagesAsync(RequestConfig to, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<SubtitleSearch> SearchAsync(RequestConfig to, int seriesId, int episodeId, SubtitleRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<TargetReply> CheckAsync(string url, string key, CancellationToken cancellationToken)
        {
            Asked.Add((url, key));
            return Task.FromResult(reply);
        }
    }
}
