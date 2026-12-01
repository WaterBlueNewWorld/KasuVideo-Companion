// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using System.Globalization;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.KasuVideoCompanion.Requests;

namespace Jellyfin.Plugin.KasuVideoCompanion.Tests;

/// <summary>Jellyfin's scale, as 10.11.11 and 12.1 answer it (asked of both).</summary>
public sealed class FakeScale : IRatingScale
{
    private static readonly Dictionary<string, RatingScore> Known = new(StringComparer.Ordinal)
    {
        ["US TV-Y"] = new(0, 0), ["US TV-Y7"] = new(7, 0), ["US TV-G"] = new(0, 0), ["US TV-PG"] = new(10, 0),
        ["US TV-14"] = new(14, 0), ["US TV-MA"] = new(17, 1), ["US A"] = new(0, null), ["US R"] = new(17, 0),
        ["MX A"] = new(0, null), ["MX B-15"] = new(15, null), ["MX C"] = new(18, null), ["MX D"] = new(1000, null),
        ["IL A"] = new(0, null), ["PE C"] = new(1001, null), ["DE 16"] = new(16, null),
        ["GB U"] = new(0, null), ["DE 0"] = new(0, null), ["DE 12"] = new(12, null), ["ES 18"] = new(18, null), ["BR 18"] = new(18, null),
        ["CA 14+"] = new(14, null), ["AU MA 15+"] = new(15, null), ["FR 10"] = new(10, null), ["CA 18+"] = new(18, null), ["KR 15"] = new(15, null), ["KR 3"] = new(3, null), ["KR 4"] = new(4, null), ["JP 3"] = new(3, null), ["JP 4"] = new(4, null), ["NL 17"] = new(17, 2), ["NO 17"] = new(17, null),
    };

    public string? Country { get; set; } = "US";

    public List<string> Asked { get; } = [];

    public RatingScore? Score(string rating, string country)
    {
        // As Jellyfin does.
        ArgumentException.ThrowIfNullOrWhiteSpace(rating);
        lock (Asked)
        {
            Asked.Add($"{country} {rating}");
        }

        return Known.GetValueOrDefault($"{country} {rating}");
    }
}

/// <summary>Who may find a title: the rules by themselves.</summary>
public class ParentalRulesTests
{
    private readonly FakeScale _scale = new();

    public static TheoryData<int, bool> SouthPark => new() { { 0, false }, { 7, false }, { 10, false }, { 14, false }, { 15, true }, { 18, true } };

    private static ParentalLimits Max(int score, int? sub = null) => new(score, sub, false, false);

    private static TitleRatings Title(string? us, bool adult = false, bool softcore = false, params (string Country, string Rating)[] more)
    {
        var ratings = more.ToDictionary(m => m.Country, m => m.Rating);
        if (us is not null)
        {
            ratings["US"] = us;
        }

        // Two more countries that rate it for everyone, where a test is about something else.
        if (more.Length == 0 || more.All(m => m.Country is not ("GB" or "DE")))
        {
            ratings["GB"] = "U";
            ratings["DE"] = "0";
        }

        return new TitleRatings(adult, softcore, ratings);
    }

    private bool Allows(ParentalLimits limits, TitleRatings title) => ParentalRules.Allows(limits, title, _scale);

    [Fact]
    public void AnOrdinaryAccountFindsEverything()
    {
        Assert.True(Allows(ParentalLimits.None, Title("TV-MA", true, true)));
        Assert.True(Allows(ParentalLimits.None, Title(null)));
        Assert.Empty(_scale.Asked);
    }

    [Fact]
    public void AnyLimitIsParentalControl()
    {
        Assert.False(ParentalLimits.None.Any);
        Assert.True(Max(10).Any);
        Assert.True(new ParentalLimits(null, 1, false, false).Any);
        Assert.True(new ParentalLimits(null, null, true, false).Any);
        Assert.True(new ParentalLimits(null, null, false, true).Any);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void MarkedTitlesAreKeptFromEveryLimitedAccountWhateverTheirRating(bool adult, bool softcore)
    {
        foreach (var limits in new[] { Max(2000), new ParentalLimits(null, null, true, false), new ParentalLimits(null, null, false, true), new ParentalLimits(null, 1, false, false) })
        {
            Assert.False(Allows(limits, Title("TV-Y", adult, softcore)));
        }
    }

    [Theory]
    [InlineData("TV-Y", 0, true)]
    [InlineData("TV-PG", 9, false)]
    [InlineData("TV-PG", 10, true)]
    [InlineData("TV-14", 13, false)]
    [InlineData("TV-14", 14, true)]
    [InlineData("TV-MA", 16, false)]
    [InlineData("TV-MA", 17, true)]
    [InlineData("TV-MA", 18, true)]
    public void ARatingIsWithinTheLimitOrNot(string rating, int max, bool allowed) => Assert.Equal(allowed, Allows(Max(max), Title(rating)));

    [Theory]
    [InlineData("TV-MA", 17, 0, false)]
    [InlineData("TV-MA", 17, 1, true)]
    [InlineData("TV-MA", 18, 0, true)]
    [InlineData("TV-14", 14, 0, true)]
    public void ASubScoreCountsWhereTheScoresAreTheSame(string rating, int max, int sub, bool allowed) => Assert.Equal(allowed, Allows(Max(max, sub), Title(rating)));

    [Fact]
    public void ASubScoreLimitAloneCantBeJudgedSoNothingPasses() =>
        Assert.False(Allows(new ParentalLimits(null, 5, false, false), Title("TV-Y")));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("NR")]
    [InlineData("Unrated")]
    [InlineData("?")]
    [InlineData("A")]
    [InlineData("R")]
    [InlineData("tv-y")]
    [InlineData(" TV-Y")]
    public void WithoutAUsRatingForTelevisionNothingPasses(string? rating)
    {
        // "A" scores 0 on Jellyfin's scale: it falls through to another country's table.
        Assert.False(Allows(Max(2000), Title(rating)));
        Assert.False(Allows(new ParentalLimits(null, null, true, false), Title(rating)));
        Assert.Empty(_scale.Asked);
    }

    [Fact]
    public void ARatingTheScaleDoesntKnowDoesntPass()
    {
        var nothing = new NothingScale();
        Assert.False(ParentalRules.Allows(Max(2000), Title("TV-Y"), nothing));
    }

    [Theory]
    [InlineData("IL", "A")]
    [InlineData("MX", "A")]
    [InlineData("DE", "16")]
    public void AnotherCountrysRatingAloneIsntEnough(string country, string rating)
    {
        _scale.Country = country;
        Assert.False(Allows(Max(2000), Title(null, more: (country, rating))));
    }

    [Theory]
    [InlineData("MX", "C", 17, false)]
    [InlineData("MX", "C", 18, true)]
    [InlineData("mx", "C", 17, false)]
    [InlineData("PE", "C", 17, false)]
    [InlineData("MX", "unheard of", 17, true)]
    [InlineData("MX", " ", 17, true)]
    [InlineData("MX", "A", 13, false)]
    public void TheServersOwnCountryOnlyMakesItStricter(string country, string rating, int max, bool allowed)
    {
        // Attack on Titan: A in Mexico, and not for children in the US.
        _scale.Country = country;
        Assert.Equal(allowed, Allows(Max(max), Title("TV-14", more: (country.ToUpperInvariant(), rating))));
    }

    [Theory]
    [MemberData(nameof(SouthPark))]
    public void OneWrongRatingOpensNothing(int max, bool allowed)
    {
        // South Park's, as TMDB had them on 2026-11-30: for all children in the US and the UK.
        var title = new TitleRatings(false, false, new Dictionary<string, string>
        {
            ["US"] = "TV-Y", ["GB"] = "U", ["DE"] = "16", ["AU"] = "MA 15+", ["CA"] = "14+", ["ES"] = "18", ["BR"] = "18", ["MX"] = "C",
        });
        Assert.Equal(max >= 16, Allows(Max(max), title));
        Assert.Equal(allowed, Allows(Max(max), title with { Ratings = title.Ratings.Where(r => r.Key is not ("BR" or "MX")).ToDictionary() }));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void ThreeCountriesHaveToHaveRatedIt(int countries)
    {
        var ratings = new Dictionary<string, string> { ["US"] = "TV-Y", ["GB"] = "U", ["DE"] = "0", ["MX"] = "A", ["FR"] = "10" }.Take(countries).ToDictionary();
        Assert.Equal(countries >= 3, Allows(Max(0), new TitleRatings(false, false, ratings)));
    }

    [Fact]
    public void CountriesWithoutATableAndRatingsThatArentKnownArentCounted()
    {
        Assert.False(Allows(Max(10), new TitleRatings(false, false, new Dictionary<string, string> { ["US"] = "TV-Y", ["GB"] = "U", ["IL"] = "A" })));
        Assert.False(Allows(Max(10), new TitleRatings(false, false, new Dictionary<string, string> { ["US"] = "TV-Y", ["GB"] = "U", ["DE"] = "unheard of" })));
        Assert.False(Allows(Max(10), new TitleRatings(false, false, new Dictionary<string, string> { ["US"] = "TV-Y", ["GB"] = "U", ["DE"] = " " })));
    }

    [Fact]
    public void OfTwoInTheMiddleTheStricterCounts()
    {
        var title = new TitleRatings(false, false, new Dictionary<string, string> { ["US"] = "TV-Y", ["GB"] = "U", ["DE"] = "12", ["MX"] = "C" });
        Assert.False(Allows(Max(10), title));
        Assert.True(Allows(Max(12), title));
    }

    [Fact]
    public void AMedianALittleAboveTheUsRatingIsOnlyAnotherScale()
    {
        // Frieren: TV-14, and 12 to 16 elsewhere.
        var frieren = new TitleRatings(false, false, new Dictionary<string, string> { ["US"] = "TV-14", ["GB"] = "U", ["KR"] = "15", ["DE"] = "16", ["AU"] = "MA 15+" });
        Assert.True(Allows(Max(14), frieren));
        Assert.False(Allows(Max(13), frieren));
    }

    [Theory]
    [InlineData("3", true)]
    [InlineData("4", false)]
    public void ThreeYearsIsTheMostItMayBe(string rating, bool allowed) =>
        Assert.Equal(allowed, Allows(Max(0), new TitleRatings(false, false, new Dictionary<string, string> { ["US"] = "TV-Y", ["KR"] = rating, ["JP"] = rating })));

    [Fact]
    public void AContradictedRatingPassesWhenTheMedianDoes() =>
        Assert.True(Allows(Max(4), new TitleRatings(false, false, new Dictionary<string, string> { ["US"] = "TV-Y", ["KR"] = "4", ["JP"] = "4" })));

    [Fact]
    public void AMedianBelowTheUsRatingDoesntOpenIt() =>
        Assert.False(Allows(Max(14), new TitleRatings(false, false, new Dictionary<string, string> { ["US"] = "TV-MA", ["GB"] = "U", ["DE"] = "0" })));

    [Fact]
    public void ScoresThatAreTheSameAreOrderedByTheirSubScores()
    {
        // Norway 17/-, the Netherlands 17/2: the one without is the lower.
        var title = new TitleRatings(false, false, new Dictionary<string, string> { ["NL"] = "17", ["US"] = "TV-Y", ["NO"] = "17" });
        Assert.True(Allows(Max(17, 0), title));
        Assert.False(Allows(Max(16, 0), title));
    }

    [Fact]
    public void OneStrictCountryAmongManyDoesntCloseATitle()
    {
        Assert.True(Allows(Max(14), Title("TV-14", more: ("MX", "D"))));
        _scale.Country = null;
        Assert.True(Allows(Max(14), Title("TV-14", more: ("MX", "D"))));
    }

    [Fact]
    public void BlockingUnratedAloneNeedsARatingAndNoMore()
    {
        var limits = new ParentalLimits(null, null, true, false);
        Assert.True(Allows(limits, Title("TV-MA")));
        Assert.True(Allows(limits, new TitleRatings(false, false, new Dictionary<string, string> { ["US"] = "TV-MA" })));
        Assert.False(Allows(limits, Title(null)));
    }

    [Fact]
    public void TagsAloneOnlyKeepMarkedTitlesAway()
    {
        var limits = new ParentalLimits(null, null, false, true);
        Assert.True(Allows(limits, Title(null)));
        Assert.False(ParentalRules.NeedsRatings(limits));
        Assert.Empty(_scale.Asked);
    }

    private sealed class NothingScale : IRatingScale
    {
        public string? Country => "US";

        public RatingScore? Score(string rating, string country) => null;
    }
}

/// <summary>What members find, and what an account under parental control doesn't.</summary>
public sealed class RequestCatalogueTests : IDisposable
{
    private static readonly Guid Child = Guid.Parse("77777777-7777-7777-7777-777777777777");
    private static readonly Guid Tagged = Guid.Parse("88888888-8888-8888-8888-888888888888");
    private readonly RequestWorld _world = new();
    private readonly FakeScale _scale = new();
    private readonly FakeServer _server;
    private readonly TmdbClient _tmdb;
    private readonly RequestCatalogue _catalogue;
    private readonly Dictionary<int, (string? Us, bool Adult, bool Softcore)> _titles = new()
    {
        [1] = ("TV-Y", false, false), [2] = ("TV-PG", false, false), [3] = ("TV-MA", false, false),
        [4] = (null, false, false), [5] = ("TV-Y", true, false), [6] = ("TV-Y", false, true),
    };

    private int _failRatingsOf;
    private Func<string, Task>? _before;

    public RequestCatalogueTests()
    {
        _world.People.People[Child] = new RequestPerson(false, false, false) { Limits = new ParentalLimits(10, null, false, false) };
        _world.People.People[Tagged] = new RequestPerson(false, false, false) { Limits = new ParentalLimits(null, null, false, true) };
        _server = new FakeServer(async (head, stream, stop) =>
        {
            if (_before is { } before)
            {
                await before(head);
            }

            await stream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(Answer(head.Split(' ')[1])), stop);
        });
        _tmdb = new TmdbClient(new OutsideJson(TimeSpan.FromSeconds(5)), () => "a.b.c", _world.Clock, _server.Address);
        _catalogue = new RequestCatalogue(_tmdb, new RequestGate(_world.People), _scale, () => _world.Settings);
    }

    public void Dispose()
    {
        _tmdb.Dispose();
        _server.Dispose();
    }

    private string Series(int id) => $"\"id\":{id},\"name\":\"Series {id}\",\"adult\":{(_titles[id].Adult ? "true" : "false")},\"softcore\":{(_titles[id].Softcore ? "true" : "false")}";

    private string Rated(int id) => _titles[id].Us is { } us
        ? $"{{\"results\":[{string.Join(',', new[] { ("US", us), ("GB", "U"), ("DE", "0") }.Select(r => $"{{\"iso_3166_1\":\"{r.Item1}\",\"rating\":\"{r.Item2}\"}}"))}]}}"
        : "{\"results\":[]}";

    private string Answer(string path)
    {
        if (Regex.Match(path, "^/3/tv/(\\d+)/content_ratings$") is { Success: true } ratings)
        {
            var id = int.Parse(ratings.Groups[1].Value, CultureInfo.InvariantCulture);
            return id == _failRatingsOf ? FakeServer.Json("{}", 500) : FakeServer.Json(Rated(id));
        }

        if (Regex.Match(path, "^/3/tv/(\\d+)\\?") is { Success: true } title)
        {
            var id = int.Parse(title.Groups[1].Value, CultureInfo.InvariantCulture);
            return _titles.ContainsKey(id)
                ? FakeServer.Json($"{{{Series(id)},\"external_ids\":{{\"tvdb_id\":{id + 100}}},\"content_ratings\":{Rated(id)}}}")
                : FakeServer.Json("{\"status_code\":34}", 404);
        }

        // As TMDB: include_adult=false leaves out what is marked adult, trending leaves out nothing.
        var ids = _titles.Keys.Where(id => !path.Contains("include_adult=false", StringComparison.Ordinal) || !_titles[id].Adult);
        return FakeServer.Json($"{{\"page\":1,\"results\":[{string.Join(',', ids.Select(id => $"{{{Series(id)}}}"))}],\"total_pages\":2}}");
    }

    private Task<RequestResult<TmdbPage>> Search(Guid who, string? query = "name", int page = 1) =>
        _catalogue.SearchAsync(who, query, page, "en", CancellationToken.None);

    private Task<RequestResult<TmdbPage>> Trending(Guid who, int page = 1) => _catalogue.TrendingAsync(who, page, "en", CancellationToken.None);

    private static void Same(int[] expected, int[] actual) => Assert.Equal(expected, actual);

    private async Task<int[]> Ids(Task<RequestResult<TmdbPage>> list) => (await list).Value!.Series.Select(s => s.Id).ToArray();

    [Fact]
    public async Task AnOrdinaryMemberFindsEverythingAndCostsNoRatings()
    {
        Same([1, 2, 3, 4, 5, 6], await Ids(Search(RequestWorld.Mika)));
        Same([1, 2, 3, 4, 5, 6], await Ids(Trending(RequestWorld.Mika)));
        Assert.Equal(2, _server.Heads.Count);
        Assert.Contains("include_adult=true", _server.Paths.First(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALimitedAccountFindsOnlyWhatIsWithinItsLimit()
    {
        Same([1, 2], await Ids(Search(Child)));
        Assert.Contains("include_adult=false", _server.Paths.First(), StringComparison.Ordinal);
        Same([1, 2], await Ids(Trending(Child)));
        Assert.DoesNotContain(_server.Paths, p => p is "/3/tv/5/content_ratings" or "/3/tv/6/content_ratings");
    }

    [Fact]
    public async Task AnAccountLimitedByTagsLosesOnlyWhatIsMarked()
    {
        Same([1, 2, 3, 4], await Ids(Search(Tagged)));
        Same([1, 2, 3, 4], await Ids(Trending(Tagged)));
        Assert.DoesNotContain(_server.Paths, p => p.Contains("content_ratings", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WhatOneFoundIsntGivenToAnotherFromTheCache()
    {
        Assert.Equal(6, (await Ids(Trending(RequestWorld.Mika))).Length);
        Same([1, 2], await Ids(Trending(Child)));
        Assert.Equal(6, (await Ids(Trending(RequestWorld.Mika))).Length);
    }

    [Fact]
    public async Task TheAnswerDoesntSayHowManyWereKeptBack()
    {
        Assert.Equal(["HasMore", "Series"], typeof(TmdbPage).GetProperties().Select(p => p.Name).Where(n => n != "EqualityContract").Order());
        Assert.True((await Search(Child)).Value!.HasMore);
    }

    [Fact]
    public async Task ARatingThatCantBeHadGivesNoPage()
    {
        _failRatingsOf = 3;
        Assert.Equal(RequestError.TmdbUnavailable, (await Search(Child)).Error);
        Assert.True((await Search(RequestWorld.Mika)).Ok);
    }

    [Fact]
    public async Task OneTitleIsFoundByWhoMayFindIt()
    {
        foreach (var id in _titles.Keys)
        {
            Assert.Equal(id, (await _catalogue.FindAsync(RequestWorld.Mika, id, "en", CancellationToken.None)).Value!.Series.Id);
            var child = await _catalogue.FindAsync(Child, id, "en", CancellationToken.None);
            Assert.Equal(id <= 2, child.Ok);
            Assert.Equal(id <= 2 ? null : RequestError.NotFound, child.Error);
            Assert.Equal(id <= 4, (await _catalogue.FindAsync(Tagged, id, "en", CancellationToken.None)).Ok);
        }
    }

    [Fact]
    public async Task WhatIsKeptBackLooksLikeWhatDoesntExist()
    {
        var kept = await _catalogue.FindAsync(Child, 3, "en", CancellationToken.None);
        var missing = await _catalogue.FindAsync(Child, 999, "en", CancellationToken.None);
        Assert.Equal(missing, kept);
        Assert.Equal(RequestError.NotFound, (await _catalogue.FindAsync(Child, 0, "en", CancellationToken.None)).Error);
        Assert.Equal(RequestError.NotFound, (await _catalogue.FindAsync(Child, -3, "en", CancellationToken.None)).Error);
        Assert.DoesNotContain(_server.Paths, p => p.StartsWith("/3/tv/0", StringComparison.Ordinal) || p.StartsWith("/3/tv/-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ALimitLoweredWhileTmdbAnswersCounts()
    {
        _before = _ =>
        {
            _world.People.People[RequestWorld.Mika] = _world.People.People[Child];
            return Task.CompletedTask;
        };
        Assert.Equal(RequestError.NotFound, (await _catalogue.FindAsync(RequestWorld.Mika, 3, "en", CancellationToken.None)).Error);
    }

    [Fact]
    public async Task ALimitLoweredBetweenASearchAndATitleCounts()
    {
        Assert.Contains(3, await Ids(Search(RequestWorld.Mika)));
        _world.People.People[RequestWorld.Mika] = _world.People.People[Child];
        Assert.Equal(RequestError.NotFound, (await _catalogue.FindAsync(RequestWorld.Mika, 3, "en", CancellationToken.None)).Error);
        Same([1, 2], await Ids(Search(RequestWorld.Mika)));
    }

    [Fact]
    public async Task WhoMayNotAskFindsNothingAndAsksTmdbNothing()
    {
        foreach (var (who, error) in new[] { (Guid.Empty, RequestError.NoUser), (RequestWorld.Nobody, RequestError.NoUser), (RequestWorld.Disabled, RequestError.NoUser), (RequestWorld.Guest, RequestError.Guest) })
        {
            Assert.Equal(error, (await Search(who)).Error);
            Assert.Equal(error, (await Search(who, "x")).Error);
            Assert.Equal(error, (await Trending(who)).Error);
            Assert.Equal(error, (await _catalogue.FindAsync(who, 1, "en", CancellationToken.None)).Error);
        }

        _world.Settings = _world.Settings with { Enabled = false };
        Assert.Equal(RequestError.Off, (await Search(RequestWorld.Mika)).Error);
        Assert.Equal(RequestError.Off, (await Trending(RequestWorld.Admin)).Error);
        Assert.Equal(RequestError.Off, (await _catalogue.FindAsync(RequestWorld.Mika, 1, "en", CancellationToken.None)).Error);
        Assert.Empty(_server.Heads);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("a")]
    [InlineData(" a ")]
    public async Task ATooShortNameIsRefused(string? query) => Assert.Equal(RequestError.BadQuery, (await Search(RequestWorld.Mika, query)).Error);

    [Fact]
    public async Task ATooLongNameIsRefused()
    {
        Assert.Equal(RequestError.BadQuery, (await Search(RequestWorld.Mika, new string('a', 101))).Error);
        Assert.True((await Search(RequestWorld.Mika, new string('a', 100))).Ok);
        Assert.True((await Search(RequestWorld.Mika, "ab")).Ok);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(501)]
    public async Task APageThatCantBeIsRefused(int page)
    {
        Assert.Equal(RequestError.BadPage, (await Search(RequestWorld.Mika, "name", page)).Error);
        Assert.Equal(RequestError.BadPage, (await Trending(RequestWorld.Mika, page)).Error);
    }

    [Fact]
    public async Task ACallerWhoLeavesStopsOnlyTheirOwnWait()
    {
        _before = _ => Task.Delay(200);
        using var leaving = new CancellationTokenSource(50);
        var left = _catalogue.TrendingAsync(RequestWorld.Mika, 1, "en", leaving.Token);
        var stays = Trending(RequestWorld.Rin);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => left.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(6, (await stays).Value!.Series.Count);
        Assert.Single(_server.Heads);
    }

    [Fact]
    public async Task SettingsThatCantBeReadAreSaidToBe()
    {
        var catalogue = new RequestCatalogue(_tmdb, new RequestGate(_world.People), _scale, () => throw new RequestStoreException("no"));
        Assert.Equal(RequestError.StoreUnavailable, (await catalogue.SearchAsync(RequestWorld.Mika, "name", 1, "en", CancellationToken.None)).Error);
        using var broken = new TmdbClient(new OutsideJson(TimeSpan.FromSeconds(5)), () => throw new RequestStoreException("no"), _world.Clock, _server.Address);
        var other = new RequestCatalogue(broken, new RequestGate(_world.People), _scale, () => _world.Settings);
        Assert.Equal(RequestError.StoreUnavailable, (await other.SearchAsync(RequestWorld.Mika, "name", 1, "en", CancellationToken.None)).Error);
    }
}
