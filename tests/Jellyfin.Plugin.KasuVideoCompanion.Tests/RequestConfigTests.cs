// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using System.Reflection;
using System.Text.Json;
using Jellyfin.Plugin.KasuVideoCompanion.Api;
using Jellyfin.Plugin.KasuVideoCompanion.Community;
using Jellyfin.Plugin.KasuVideoCompanion.Guests;
using Jellyfin.Plugin.KasuVideoCompanion.Requests;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.Logging;
using static Jellyfin.Plugin.KasuVideoCompanion.Tests.RequestWorld;

namespace Jellyfin.Plugin.KasuVideoCompanion.Tests;

/// <summary>The settings of series requests, and that their keys go nowhere.</summary>
public class RequestConfigTests
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    private const string Other = "ffffffffffffffffffffffffffffffff";
    private const string Token = "eyJhbGci.eyJzdWIi.c2ln_x-y";
    private readonly RequestWorld _world = new();
    private readonly FakeRequestFile _file = new();
    private readonly Lines _log = new();
    private RequestConfigService _config;

    public RequestConfigTests() => _config = Open();

    private RequestConfigService Open() => _config = new RequestConfigService(_file, new RequestGate(_world.People), _world.Clock, _log);

    private RequestConfigInput Input(Action<RequestConfigInput>? change = null)
    {
        var now = _config.Current();
        var input = new RequestConfigInput { Revision = now.Revision, Enabled = now.Enabled, MaxPending = now.MaxPending, SonarrUrl = now.SonarrUrl, Defaults = now.Defaults };
        change?.Invoke(input);
        return input;
    }

    private RequestConfigView Save(Action<RequestConfigInput>? change = null)
    {
        var saved = _config.Save(Admin, Input(change));
        Assert.Null(saved.Error);
        Assert.Null(saved.Problems);
        return saved.View!;
    }

    private RequestConfigView Complete() => Save(i =>
    {
        (i.Enabled, i.SonarrUrl, i.SonarrKey, i.TmdbToken) = (true, "http://sonarr:8989", Key, Token);
    });

    private string Problem(string name, Action<RequestConfigInput> change)
    {
        var before = _file.Text;
        var saved = _config.Save(Admin, Input(change));
        Assert.Null(saved.View);
        Assert.Equal(before, _file.Text);
        return Assert.Contains(name, saved.Problems!);
    }

    [Fact]
    public void ItIsOffAndEmptyUntilSet()
    {
        Assert.Equal(new RequestConfigView(0, false, 5, null, false, false, null, "sonarr"), _config.Get(Admin).Value);
        Assert.False(_config.Current().ToSettings().Enabled);
        Assert.Equal(0, _file.Writes);
    }

    [Fact]
    public void EpisodeCountsAreSonarrsUntilChosenAndOnlyTheThreeNamesAreTaken()
    {
        Complete();
        Assert.Equal(EpisodeCounts.Sonarr, _config.Current().EpisodeCounts);
        foreach (var (name, counts) in new[] { ("tmdb", EpisodeCounts.Tmdb), ("agree", EpisodeCounts.Agree), ("sonarr", EpisodeCounts.Sonarr), ("agree", EpisodeCounts.Agree) })
        {
            Assert.Equal(name, Save(i => i.EpisodeCounts = name).EpisodeCounts);
            Assert.Equal(counts, _config.Current().EpisodeCounts);
        }

        // Left out, it stays as it is; another name is refused, and nothing is saved.
        Assert.Equal("agree", Save().EpisodeCounts);
        foreach (var bad in new[] { "", "Sonarr", "both", "tmdb " })
        {
            var refused = _config.Save(Admin, Input(i => i.EpisodeCounts = bad));
            Assert.Equal(["EpisodeCounts"], refused.Problems!.Keys);
        }

        Assert.Equal(EpisodeCounts.Agree, _config.Current().EpisodeCounts);
    }

    [Fact]
    public void WhatIsSavedComesBackButNeverTheKeys()
    {
        var view = Complete();
        Assert.Equal(new RequestConfigView(1, true, 5, "http://sonarr:8989", true, true, null, "sonarr"), view);
        Assert.Equal(view, _config.Get(Admin).Value);
        var answered = JsonSerializer.Serialize(view) + JsonSerializer.Serialize(_config.Get(Admin).Value) + JsonSerializer.Serialize(_config.Save(Admin, Input()));
        Assert.DoesNotContain(Key, answered, StringComparison.Ordinal);
        Assert.DoesNotContain(Token, answered, StringComparison.Ordinal);
        Open();
        Assert.Equal((Key, Token), (_config.Current().SonarrKey, _config.Current().TmdbToken));
    }

    [Fact]
    public void TheKeysAreNeverInTextOrTheLog()
    {
        Complete();
        _file.WriteFails = new IOException("full");
        _config.Save(Admin, Input(i => i.SonarrKey = Other));
        _file.WriteFails = null;
        _file.Text = _file.Text.Replace("\"MaxPending\": 5", "\"MaxPending\": \"" + Key + "\"", StringComparison.Ordinal);
        Open();
        _config.Get(Admin);
        var text = $"{RequestConfig.Initial with { SonarrKey = Key, TmdbToken = Token }}";
        Assert.DoesNotContain(Key, text, StringComparison.Ordinal);
        Assert.DoesNotContain(Token, text, StringComparison.Ordinal);
        Assert.NotEmpty(_log.Written);
        Assert.DoesNotContain(_log.Written, l => l.Contains(Other, StringComparison.Ordinal) || l.Contains(Token, StringComparison.Ordinal) || l.Contains("sonarr:8989", StringComparison.Ordinal));
        Assert.DoesNotContain(_log.Written, l => l.Contains(Key, StringComparison.Ordinal));
    }

    [Fact]
    public void OnlyAdministratorsWhoAreUsersReadOrChangeThem()
    {
        Complete();
        var before = _file.Text;
        foreach (var (who, error) in new[] { (Guid.Empty, RequestError.NoUser), (Nobody, RequestError.NoUser), (Disabled, RequestError.NoUser), (Guest, RequestError.Guest), (Mika, RequestError.NotAdmin) })
        {
            Assert.Equal(error, _config.Get(who).Error);
            Assert.Equal(error, _config.Save(who, Input()).Error);
            Assert.Equal(error, _config.Forget(who, RequestKey.Sonarr).Error);
            Assert.Equal(error, _config.Forget(who, RequestKey.Tmdb).Error);
        }

        Assert.Equal(before, _file.Text);
    }

    [Fact]
    public void ASaveIsOnWhatTheAdministratorSaw()
    {
        Complete();
        foreach (var revision in new[] { 0, 2, -1 })
        {
            Assert.Equal(RequestError.Changed, _config.Save(Admin, Input(i => i.Revision = revision)).Error);
        }

        Assert.Equal(2, Save().Revision);
    }

    [Fact]
    public async Task TwoSavesAtOnceAreOne()
    {
        Complete();
        var input = Input();
        var saves = await Task.WhenAll(Enumerable.Range(0, 30).Select(_ => Task.Run(() => _config.Save(Admin, input))));
        Assert.Single(saves, s => s.View is not null);
    }

    [Fact]
    public void AnEmptyKeyKeepsTheSavedOne()
    {
        Complete();
        Save(i => (i.SonarrKey, i.TmdbToken) = (string.Empty, string.Empty));
        Assert.Equal((Key, Token), (_config.Current().SonarrKey, _config.Current().TmdbToken));
        Save(i => i.SonarrKey = Other);
        Assert.Equal((Other, Token), (_config.Current().SonarrKey, _config.Current().TmdbToken));
        Save(i => i.TmdbToken = "x.y.z");
        Assert.Equal((Other, "x.y.z"), (_config.Current().SonarrKey, _config.Current().TmdbToken));
    }

    [Theory]
    [InlineData("http://elsewhere:8989")]
    [InlineData("https://sonarr:8989")]
    [InlineData("http://sonarr:8990")]
    [InlineData("http://sonarr:8989/base")]
    public void AnotherAddressNeverGetsTheSavedKey(string url)
    {
        Complete();
        Problem("Enabled", i => i.SonarrUrl = url);
        Assert.Equal(Key, _config.Current().SonarrKey);
        var view = Save(i => (i.SonarrUrl, i.Enabled) = (url, false));
        Assert.False(view.HasSonarrKey);
        Assert.Null(_config.Current().SonarrKey);
        Assert.Equal(Token, _config.Current().TmdbToken);

        // Nor does it come back with the old address.
        Assert.False(Save(i => i.SonarrUrl = "http://sonarr:8989").HasSonarrKey);
    }

    [Fact]
    public void NoAddressKeepsNoKeyEvenIfOneIsGiven()
    {
        Complete();
        var view = Save(i => (i.SonarrUrl, i.SonarrKey, i.Enabled) = (null, Other, false));
        Assert.Equal((null, false), (view.SonarrUrl, view.HasSonarrKey));
    }

    [Theory]
    [InlineData("http://sonarr:8989/")]
    [InlineData(" http://sonarr:8989 ")]
    [InlineData("HTTP://SONARR:8989")]
    public void TheSameAddressWrittenOtherwiseIsTheSame(string url)
    {
        Complete();
        var target = _config.Current().Target;
        Assert.True(Save(i => i.SonarrUrl = url).HasSonarrKey);
        Assert.Equal((target, "http://sonarr:8989"), (_config.Current().Target, _config.Current().SonarrUrl));
    }

    [Fact]
    public void AnotherAddressIsAnotherTargetWithoutTheOldOnesDefaults()
    {
        Complete();
        Save(i => i.Defaults = Options);
        var before = _config.Current();
        Save(i => (i.SonarrUrl, i.SonarrKey) = ("http://other:8989", Other));
        var after = _config.Current();
        Assert.NotEqual(before.Target, after.Target);
        Assert.NotEqual(Guid.Empty, after.Target);
        Assert.Null(after.Defaults);
        Save(i => i.SonarrKey = Key);
        Assert.Equal(after.Target, _config.Current().Target);
    }

    [Theory]
    [InlineData("sonarr:8989")]
    [InlineData("ftp://sonarr")]
    [InlineData("file:///etc/passwd")]
    [InlineData("http://")]
    [InlineData("http://user:pw@sonarr")]
    [InlineData("http://user@sonarr")]
    [InlineData("http://@sonarr")]
    [InlineData("http://sonarr\\@elsewhere")]
    [InlineData("http://sonarr/?a=b")]
    [InlineData("http://sonarr/?")]
    [InlineData("http://sonarr/#a")]
    [InlineData("http://sonarr/#")]
    [InlineData("/sonarr")]
    [InlineData("javascript:alert(1)")]
    public void WhatIsntAnAddressIsRefused(string url) => Problem("SonarrUrl", i => i.SonarrUrl = url);

    [Fact]
    public void ATooLongAddressIsRefused()
    {
        Problem("SonarrUrl", i => i.SonarrUrl = "http://sonarr/" + new string('a', 500));
        Assert.Equal("http://192.168.1.5:8989/base", Save(i => i.SonarrUrl = "http://192.168.1.5:8989/base/").SonarrUrl);
    }

    [Theory]
    [InlineData("short")]
    [InlineData("0123456789abcdef 0123456789abcdef")]
    [InlineData("0123456789abcdef\r\nX-Other: 1")]
    [InlineData("0123456789abcdef0123456789abcde\u00E9")]
    public void WhatIsntAKeyIsRefused(string key) => Problem("SonarrKey", i => i.SonarrKey = key);

    [Fact]
    public void ATooLongKeyIsRefused() => Problem("SonarrKey", i => i.SonarrKey = new string('a', 129));

    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef")]
    [InlineData("a.b")]
    [InlineData("a.b.c.d")]
    [InlineData("a..c")]
    [InlineData("a.b.c\r\nX: 1")]
    [InlineData("a.b.c=")]
    [InlineData("a b.c.d")]
    public void OnlyAReadTokenIsTaken(string token) => Problem("TmdbToken", i => i.TmdbToken = token);

    [Fact]
    public void ATooLongTokenIsRefused()
    {
        Assert.False(RequestConfigService.ValidToken("a.b." + new string('c', 1021)));
        Assert.True(RequestConfigService.ValidToken("a.b." + new string('c', 1020)));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(51)]
    public void TheLimitHasItsRange(int pending) => Problem("MaxPending", i => i.MaxPending = pending);

    [Fact]
    public void BothEndsOfTheRangeAreFine()
    {
        Assert.Equal(0, Save(i => i.MaxPending = 0).MaxPending);
        Assert.Equal(50, Save(i => i.MaxPending = 50).MaxPending);
    }

    [Fact]
    public void ItTurnsOnOnlyWhenEverythingIsSet()
    {
        Problem("Enabled", i => i.Enabled = true);
        Problem("Enabled", i => (i.Enabled, i.SonarrUrl, i.SonarrKey) = (true, "http://sonarr", Key));
        Problem("Enabled", i => (i.Enabled, i.SonarrUrl, i.TmdbToken) = (true, "http://sonarr", Token));
        Problem("Enabled", i => (i.Enabled, i.SonarrKey, i.TmdbToken) = (true, Key, Token));
        Complete();
        Assert.Equal((true, 5), (_config.Current().ToSettings().Enabled, _config.Current().ToSettings().MaxPending));
    }

    [Fact]
    public void EnabledWithSomethingMissingIsOff()
    {
        var all = new RequestConfig { Enabled = true, SonarrUrl = "http://a", SonarrKey = Key, TmdbToken = Token, Target = Guid.NewGuid() };
        Assert.True(all.ToSettings().Enabled);
        Assert.False((all with { SonarrUrl = null }).ToSettings().Enabled);
        Assert.False((all with { SonarrKey = null }).ToSettings().Enabled);
        Assert.False((all with { TmdbToken = null }).ToSettings().Enabled);
        Assert.False((all with { Enabled = false }).ToSettings().Enabled);
        Assert.Equal(all.Target, all.ToSettings().Target);
    }

    [Fact]
    public void DefaultsThatArentAreRefused()
    {
        Complete();
        Problem("Defaults", i => i.Defaults = Options with { ProfileId = 0 });
        Problem("Defaults", i => i.Defaults = Options with { RootFolder = null! });
        Assert.Equal(Options, Save(i => i.Defaults = Options).Defaults);
        Assert.Equal(Options, _config.Current().ToSettings().Defaults);
        Assert.Null(Save(i => i.Defaults = null).Defaults);
    }

    [Fact]
    public void AForgottenKeyTurnsItOff()
    {
        Complete();
        var view = _config.Forget(Admin, RequestKey.Sonarr).View!;
        Assert.Equal((false, false, true), (view.Enabled, view.HasSonarrKey, view.HasTmdbToken));
        Assert.DoesNotContain(Key, _file.Text, StringComparison.Ordinal);
        view = _config.Forget(Admin, RequestKey.Tmdb).View!;
        Assert.Equal((false, false, 3), (view.HasSonarrKey, view.HasTmdbToken, view.Revision));
        Assert.DoesNotContain(Token, _file.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void ASaveThatFailsChangesNothing()
    {
        Complete();
        _file.WriteFails = new IOException();
        var told = 0;
        _config.Changed += (_, _) => told++;
        Assert.Equal(RequestError.StoreUnavailable, _config.Save(Admin, Input(i => i.SonarrKey = Other)).Error);
        Assert.Equal(RequestError.StoreUnavailable, _config.Forget(Admin, RequestKey.Tmdb).Error);
        Assert.Equal((Key, Token, 0), (_config.Current().SonarrKey, _config.Current().TmdbToken, told));
    }

    [Theory]
    [InlineData("\"MaxPending\": 5", "\"MaxPending\": 5000")]
    [InlineData("\"SonarrUrl\": \"http://sonarr:8989\"", "\"SonarrUrl\": \"http://u:p@sonarr:8989\"")]
    [InlineData("\"SonarrUrl\": \"http://sonarr:8989\"", "\"SonarrUrl\": \"file:///x\"")]
    [InlineData("\"SonarrKey\": \"0123456789abcdef", "\"SonarrKey\": \"\\r\\n0123456789abcdef")]
    [InlineData("\"TmdbToken\": \"eyJ", "\"TmdbToken\": \"\\n.eyJ")]
    [InlineData("\"Defaults\": null", "\"Defaults\": {\"ProfileId\": 0, \"RootFolder\": \"/tv\", \"Type\": \"Anime\"}")]
    public void ASpoiltFileIsUnavailableAndNotWrittenOver(string from, string to)
    {
        Complete();
        Assert.Contains(from, _file.Text, StringComparison.Ordinal);
        _file.Text = _file.Text.Replace(from, to, StringComparison.Ordinal);
        var spoilt = _file.Text;
        Open();
        Assert.Throws<RequestStoreException>(() => _config.Current());
        Assert.Equal(RequestError.StoreUnavailable, _config.Get(Admin).Error);
        Assert.Equal(RequestError.StoreUnavailable, _config.Save(Admin, new RequestConfigInput { Revision = 1 }).Error);
        Assert.Equal(spoilt, _file.Text);
    }

    // --- Told to the rest -----------------------------------------------------
    [Fact]
    public void AChangeIsToldWithBothSides()
    {
        var told = new List<(RequestConfig Before, RequestConfig After)>();
        _config.Changed += (before, after) => told.Add((before, after));
        Complete();
        _config.Forget(Admin, RequestKey.Tmdb);
        _config.Save(Admin, new RequestConfigInput { Revision = 99 });
        Assert.Equal([(0, 1), (1, 2)], told.Select(t => (t.Before.Revision, t.After.Revision)));
    }

    [Fact]
    public void AFailureToTellDoesntUndoTheSave()
    {
        _config.Changed += (_, _) => throw new RequestStoreException("no");
        Assert.Equal(1, Complete().Revision);
    }

    [Fact]
    public void WhatWasApprovedForAnotherTargetIsNeverSent()
    {
        // Even when the requests weren't told that the target changed.
        _world.Settings = _world.Settings with { Target = Guid.NewGuid() };
        var mine = _world.Reach(RequestState.Approved);
        Assert.Equal(_world.Settings.Target, mine.Target);
        _world.Settings = _world.Settings with { Target = Guid.NewGuid() };
        Assert.Null(_world.Service.ClaimNext());
        var after = _world.Get(mine.Id);
        Assert.Equal((RequestState.NeedsAdmin, RequestProblems.TargetChanged, null), (after.State, after.Problem, after.Options));
        Assert.Equal(RequestError.BadOptions, _world.Service.Retry(Admin, after.Id, after.Revision, null).Error);
        var again = _world.Ok(_world.Service.Retry(Admin, after.Id, after.Revision, Options));
        Assert.Equal(_world.Settings.Target, again.Target);
        _world.Claim(mine.Id);
    }

    [Fact]
    public void AStrangersPlaceIsTakenByTheNext()
    {
        var first = _world.Reach(RequestState.Approved);
        _world.Settings = _world.Settings with { Target = Guid.NewGuid() };
        var second = _world.Approve(_world.Make(Rin, 200));
        _world.Claim(second.Id);
        Assert.Equal(RequestState.NeedsAdmin, _world.Get(first.Id).State);
    }

    [Fact]
    public void AnAdministratorsOwnIsForTheTargetOfThatMoment()
    {
        _world.Settings = new RequestSettings(true, 5, Options, Guid.NewGuid());
        Assert.Equal(_world.Settings.Target, _world.Make(Admin).Target);
    }

    [Fact]
    public void TheStatusSaysHowManyMore()
    {
        _world.Make(Mika, 1);
        _world.Make(Rin, 2);
        _world.Approve(_world.Make(Mika, 3));
        Assert.Equal(new RequestStatus(true, 1, 5), _world.Service.Status(Mika).Value);
        Assert.Equal(RequestError.Guest, _world.Service.Status(Guest).Error);
        Assert.Equal(RequestError.NoUser, _world.Service.Status(Guid.Empty).Error);
        _world.Settings = _world.Settings with { Enabled = false };
        Assert.Equal(new RequestStatus(false, 0, 5), _world.Service.Status(Mika).Value);
    }

    // --- The routes -----------------------------------------------------------
    public static TheoryData<string, string> Routes => new()
    {
        { "Requests", "GET Status" }, { "Requests", "GET Search" }, { "Requests", "GET Trending" }, { "Requests", "GET Titles/{tmdbId:int}" },
        { "Requests", "POST " }, { "Requests", "GET Mine" }, { "Requests", "DELETE Mine/{id:guid}" },
        { "RequestAdmin", "GET Queue" }, { "RequestAdmin", "POST Queue/{id:guid}/Approve" }, { "RequestAdmin", "POST Queue/{id:guid}/Decline" },
        { "RequestAdmin", "POST Queue/{id:guid}/Retry" }, { "RequestAdmin", "POST Queue/{id:guid}/Link" }, { "RequestAdmin", "GET Settings" },
        { "RequestAdmin", "POST Settings" }, { "RequestAdmin", "DELETE Settings/Keys/Sonarr" }, { "RequestAdmin", "DELETE Settings/Keys/Tmdb" },
        { "RequestAdmin", "GET Settings/Choices" }, { "RequestAdmin", "POST Check/Tmdb" }, { "RequestAdmin", "POST Check/Sonarr" },
        { "RequestAdmin", "DELETE Settings/Keys/Bazarr" }, { "RequestAdmin", "POST Check/Bazarr" },
        { "Reports", "GET Status" }, { "Reports", "POST " }, { "Reports", "GET Mine" }, { "Reports", "DELETE Mine/{id:guid}" },
        { "Reports", "GET Queue" }, { "Reports", "GET Queue/{id:guid}/Facts" }, { "Reports", "POST Queue/{id:guid}/Search" }, { "Reports", "PUT Mine/{id:guid}" },
        { "Reports", "POST Queue/{id:guid}/AddSeason" }, { "Reports", "POST Queue/{id:guid}/Replace" },
        { "Reports", "POST Queue/{id:guid}/Resolve" }, { "Reports", "POST Queue/{id:guid}/Dismiss" },
        { "Subtitles", "GET Status" }, { "Subtitles", "POST Requests" }, { "Subtitles", "GET Requests/Mine" }, { "Subtitles", "DELETE Requests/Mine/{id:guid}" },
        { "SubtitleAdmin", "GET Queue" }, { "SubtitleAdmin", "POST Queue/{id:guid}/Approve" }, { "SubtitleAdmin", "POST Queue/{id:guid}/Decline" },
        { "SubtitleAdmin", "POST Queue/{id:guid}/Retry" },
        { "Reviews", "GET Status" }, { "Reviews", "GET Items/{itemId:guid}" }, { "Reviews", "PUT Items/{itemId:guid}/Mine" },
        { "Reviews", "DELETE Items/{itemId:guid}/Mine" }, { "Reviews", "DELETE {reviewId:guid}" },
        { "Reviews", "POST {reviewId:guid}/Report" }, { "Reviews", "GET Reports" }, { "Reviews", "DELETE Reports/{reviewId:guid}" },
        { "Profiles", "GET Status" }, { "Profiles", "GET " }, { "Profiles", "GET {userId:guid}/Card" }, { "Profiles", "GET {userId:guid}" },
        { "Profiles", "GET {userId:guid}/Items" }, { "Profiles", "GET {userId:guid}/Reviews" }, { "Profiles", "PUT Me" },
        { "Profiles", "GET Me/WantToWatch/{itemId:guid}" }, { "Profiles", "PUT Me/WantToWatch/{itemId:guid}" },
        { "Profiles", "DELETE Me/WantToWatch/{itemId:guid}" }, { "Profiles", "POST Me/Background" }, { "Profiles", "GET {userId:guid}/Background" },
    };

    private static Type[] Controllers => typeof(RequestControllerBase).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(RequestControllerBase))).ToArray();

    private static string Route(MethodInfo action)
    {
        var verb = action.GetCustomAttribute<HttpMethodAttribute>()!;
        return $"{verb.HttpMethods.Single()} {verb.Template}";
    }

    private static MethodInfo[] Actions(Type controller) => controller.GetMethods().Where(m => m.GetCustomAttributes<HttpMethodAttribute>().Any()).ToArray();

    [Fact]
    public void TheRoutesAreTheseAndNoMore() =>
        Assert.Equal(
            Routes.Select(r => $"{r[0]} {r[1]}").Order(),
            Controllers.SelectMany(c => Actions(c).Select(a => $"{c.Name.Replace("Controller", string.Empty, StringComparison.Ordinal)} {Route(a)}")).Order());

    [Theory]
    [MemberData(nameof(Routes))]
    public void EveryRouteNeedsASignInAndTheAdministratorsAnAdministrator(string controller, string route)
    {
        var action = Assert.Single(Actions(Controllers.Single(c => c.Name == controller + "Controller")), a => Route(a) == route);
        var authorize = Assert.Single(action.GetCustomAttributes<AuthorizeAttribute>());
        var forAdministrators = controller is "RequestAdmin" or "SubtitleAdmin" || (controller == "Reports" && route.Contains(" Queue", StringComparison.Ordinal));
        Assert.Equal(forAdministrators ? Policies.RequiresElevation : null, authorize.Policy);
        Assert.Empty(action.GetCustomAttributes<AllowAnonymousAttribute>());
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public void EveryRouteIsRefusedToGuests(string controller, string route)
    {
        var type = Controllers.Single(c => c.Name == controller + "Controller");
        var scope = new GuestScope(Guid.NewGuid(), new HashSet<string>(), _ => true);
        var request = new GuestRequest(type.Namespace!, controller, Actions(type).Single(a => Route(a) == route).Name, new Dictionary<string, string?>(), null, null);

        // The one exception: a member's card, which Watch together shows guests too.
        var expected = (controller, route) == ("Profiles", "GET {userId:guid}/Card") ? GuestVerdictKind.Allow : GuestVerdictKind.Deny;
        Assert.Equal(expected, GuestAccessRules.Decide(request, scope).Kind);
    }

    // --- What is announced and documented ----------------------------------------
    private static string Readme([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        File.ReadAllText(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "README.md"));

    [Fact]
    public void ItIsAnnouncedWithWhatWasThereBefore() =>
        Assert.Equal(["manifests", "implementations", "settings", "roomSettings", "guestPasses", "endNotices", "seriesRequests", "playbackSettings", "subtitleRequests", "reviews", "profiles"], CompanionController.Capabilities);

    [Theory]
    [MemberData(nameof(Routes))]
    public void TheReadmeNamesEveryRoute(string controller, string route)
    {
        Assert.NotEmpty(controller);
        Assert.Contains(route.EndsWith(' ') ? $"| `{route.TrimEnd()}` (no more path) |" : $"`{route}`", Readme(), StringComparison.Ordinal);
    }

    [Fact]
    public void TheReadmeNamesEveryRefusalWithItsStatus()
    {
        var list = Readme().Split("Refusals\nanswer", StringSplitOptions.None).Last().Split("## Settings")[0].ReplaceLineEndings(" ");
        foreach (var error in typeof(RequestError).GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => (RequestError)f.GetValue(null)!))
        {
            Assert.Matches($"`{error.Code}`[^()]*\\({RequestControllerBase.StatusOf(error)}\\b", list);
        }
    }

    [Fact]
    public void TheReadmeNamesEveryFieldOfTheAnswers()
    {
        var readme = Readme();
        foreach (var type in new[]
        {
            typeof(RequestStatus), typeof(TmdbPage), typeof(TmdbSeries), typeof(TitleView), typeof(MyRequest), typeof(QueuePage), typeof(QueuedRequest), typeof(RequestProgress), typeof(RequestConfigView), typeof(RequestConfigInput), typeof(SendOptions), typeof(TargetChoices), typeof(TargetProfile), typeof(TargetFolder), typeof(DecisionInput), typeof(RequestInput),
            typeof(BazarrCheckInput), typeof(SubtitleStatus), typeof(SubtitleLanguage), typeof(SubtitleInput), typeof(MySubtitleRequests), typeof(MySubtitleRequest), typeof(SubtitleEpisodeView), typeof(SubtitleQueuePage), typeof(QueuedSubtitleRequest), typeof(SubtitleDecisionInput),
            typeof(ReviewStatus), typeof(ItemReviews), typeof(ReviewView), typeof(ReviewInput),
            typeof(ProfileStatus), typeof(ProfileCard), typeof(ProfileView), typeof(ProfileCounts), typeof(ProfileInput), typeof(ProfileItemPage),
            typeof(WantToWatchState), typeof(ProfileMatches), typeof(ProfileMatch), typeof(ReviewPage), typeof(ReviewedItem), typeof(CommunityItem),
        })
        {
            foreach (var name in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => p.Name))
            {
                Assert.True(readme.Contains($"\"{name}\"", StringComparison.Ordinal) || readme.Contains($"`{name}`", StringComparison.Ordinal), $"{type.Name}.{name}");
            }
        }
    }

    [Fact]
    public void EveryProblemOfASubtitleRequestIsInTheReadme()
    {
        var readme = Readme();
        foreach (var problem in typeof(SubtitleProblems).GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => (string)f.GetValue(null)!))
        {
            Assert.Contains($"`{problem}`", readme, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TheReadmeNamesEveryStateARequesterIsTold()
    {
        var readme = Readme();
        foreach (var state in new[] { "pending", "approved", "downloading", "partly-available", "completed", "declined", "cancelled", "gone", "waiting", "searching", "done", "partly", "nothing", "failed", "found", "series", "season", "episode" })
        {
            Assert.Contains($"`{state}`", readme, StringComparison.Ordinal);
        }
    }

    // --- What a check is about -------------------------------------------------
    [Theory]
    [InlineData("http://elsewhere", null)]
    [InlineData("http://elsewhere", "")]
    [InlineData(null, Other)]
    [InlineData("", Other)]
    [InlineData("ftp://x", Other)]
    [InlineData("http://u:p@x", Other)]
    [InlineData("http://elsewhere", "short")]
    public void ACheckNeverMixesWhatIsGivenWithWhatIsSaved(string? url, string? key)
    {
        Complete();
        Assert.False(RequestConfigService.WhatToCheck(url, key, _config.Current(), out var which));
        Assert.Null(which);
    }

    [Fact]
    public void ACheckIsOfBothGivenOrBothSaved()
    {
        Assert.True(RequestConfigService.WhatToCheck(null, string.Empty, _config.Current(), out var which));
        Assert.Null(which);
        Complete();
        Assert.True(RequestConfigService.WhatToCheck(null, null, _config.Current(), out which));
        Assert.Equal(("http://sonarr:8989", Key), which);
        Assert.True(RequestConfigService.WhatToCheck("http://other:1/", Other, _config.Current(), out which));
        Assert.Equal(("http://other:1", Other), which);
    }

    [Fact]
    public void EveryRefusalHasItsStatusAndNoneIsASignOut()
    {
        var errors = typeof(RequestError).GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => (RequestError)f.GetValue(null)!).ToArray();
        Assert.Equal(errors.Length, errors.Select(e => e.Code).Distinct().Count());
        foreach (var error in errors)
        {
            var status = RequestControllerBase.StatusOf(error);
            Assert.True(status is 400 or 403 or 404 or 409 or 413 or 422 or 424 or 429 or 503, $"{error.Code}: {status}");
        }

        Assert.Equal(424, RequestControllerBase.StatusOf(RequestError.TmdbUnavailable));
        Assert.Equal(424, RequestControllerBase.StatusOf(RequestError.SonarrUnavailable));
        Assert.Equal(424, RequestControllerBase.StatusOf(RequestError.BazarrUnavailable));
        Assert.Equal(400, RequestControllerBase.StatusOf(RequestError.UnknownLanguage));
        Assert.Equal(422, RequestControllerBase.StatusOf(RequestError.NoEpisodes));
        Assert.Equal(400, RequestControllerBase.StatusOf(RequestError.BadImage));
        Assert.Equal(413, RequestControllerBase.StatusOf(RequestError.ImageTooLarge));
    }

    /// <summary>What is logged.</summary>
    private sealed class Lines : ILogger<RequestConfigService>
    {
        public List<string> Written { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Written.Add(formatter(state, exception) + exception);
    }
}

/// <summary>How often one user may do something.</summary>
public class UserLimiterTests
{
    private readonly FakeClock _clock = new();

    [Fact]
    public void AMinutesWorthAndNoMore()
    {
        var limiter = new UserLimiter(_clock);
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(0, limiter.Wait(Mika, "a", 3));
            _clock.Advance(TimeSpan.FromSeconds(10));
        }

        Assert.Equal(30, limiter.Wait(Mika, "a", 3));
        Assert.Equal(0, limiter.Wait(Rin, "a", 3));
        Assert.Equal(0, limiter.Wait(Mika, "b", 3));
        _clock.Advance(TimeSpan.FromMilliseconds(500));
        Assert.Equal(30, limiter.Wait(Mika, "a", 3));
        _clock.Advance(TimeSpan.FromMilliseconds(29_499));
        Assert.Equal(1, limiter.Wait(Mika, "a", 3));
        _clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(0, limiter.Wait(Mika, "a", 3));
        Assert.True(limiter.Wait(Mika, "a", 3) > 0);
    }

    [Fact]
    public async Task TheLimitHoldsWhenManyAskAtOnce()
    {
        var limiter = new UserLimiter(_clock);
        var waits = await Task.WhenAll(Enumerable.Range(0, 100).Select(_ => Task.Run(() => limiter.Wait(Mika, "a", 20))));
        Assert.Equal(20, waits.Count(w => w == 0));
    }
}

/// <summary>Uninstalling and deleting.</summary>
public class RequestFileDeleteTests
{
    [Fact]
    public void TheFileGoesWithWhatACrashLeftBesideIt()
    {
        var folder = Directory.CreateTempSubdirectory("kasu-requests-").FullName;
        try
        {
            var path = Path.Combine(folder, RequestConfig.FileName);
            File.WriteAllText(path, "keys");
            File.WriteAllText(path + ".tmp", "keys");
            File.WriteAllText(Path.Combine(folder, RequestStore.FileName), "requests");
            RequestFile.Delete(path);
            RequestFile.Delete(path);
            Assert.Equal([RequestStore.FileName], Directory.GetFiles(folder).Select(Path.GetFileName));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
