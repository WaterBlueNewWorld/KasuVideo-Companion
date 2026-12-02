// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using Jellyfin.Plugin.KasuVideoCompanion.Requests;

namespace Jellyfin.Plugin.KasuVideoCompanion.Tests;

/// <summary>TMDB's client: what it asks, what it takes for an answer, and what it never does.</summary>
public sealed class RequestTmdbTests : IDisposable
{
    private const string Token = "aaa.bbb.ccc";
    private const string Frieren = "{\"id\":5,\"name\":\"Frieren\",\"original_name\":\"Sousou\",\"first_air_date\":\"2023-09-29\",\"overview\":\"An elf.\",\"poster_path\":\"/aB_c-1.jpg\",\"adult\":false,\"softcore\":false}";
    private readonly List<IDisposable> _used = [];
    private readonly FakeClock _clock = new();
    private string? _token = Token;

    public void Dispose() => _used.ForEach(u => u.Dispose());

    private static string PageOf(params string[] series) => $"{{\"page\":1,\"results\":[{string.Join(',', series)}],\"total_pages\":3,\"total_results\":9}}";

    private static string TitleOf(string ids = "{\"tvdb_id\":7}", string ratings = "{\"results\":[{\"iso_3166_1\":\"US\",\"rating\":\"TV-14\"}]}", string series = Frieren) =>
        series[..^1] + $",\"external_ids\":{ids},\"content_ratings\":{ratings}}}";

    private TmdbClient Client(FakeServer server, double seconds = 5)
    {
        var client = new TmdbClient(FakeServer.Outside(seconds), () => _token, _clock, server.Address);
        _used.Add(client);
        _used.Add(server);
        return client;
    }

    private TmdbClient Client(Func<string, string> answer, double seconds = 5) => Client(new FakeServer(answer), seconds);

    private static Task<TmdbAnswer<TmdbPage>> Search(TmdbClient client, string query = "frieren", int page = 1) =>
        client.SearchAsync(query, page, "en", true, CancellationToken.None);

    // --- What is asked --------------------------------------------------------
    [Fact]
    public async Task TheTokenIsInAHeaderAndNeverInTheAddress()
    {
        // Where the server is traced, the trace would go along too.
        using var trace = new Activity("test").SetIdFormat(ActivityIdFormat.W3C).Start();
        var server = new FakeServer(_ => FakeServer.Json(PageOf(Frieren)));
        var client = Client(server);
        await client.SearchAsync("a & b=c#d/../?e", 2, "es-MX", false, CancellationToken.None);
        var head = Assert.Single(server.Heads);
        Assert.Equal("GET /3/search/tv?query=a%20%26%20b%3Dc%23d%2F..%2F%3Fe&include_adult=false&page=2&language=es-MX HTTP/1.1", head.Split("\r\n")[0]);
        Assert.Contains($"Authorization: Bearer {Token}\r\n", head, StringComparison.Ordinal);
        Assert.Contains("Accept: application/json\r\n", head, StringComparison.Ordinal);
        Assert.DoesNotContain("Cookie", head, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("traceparent", head, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task EachQuestionHasItsAddress()
    {
        var server = new FakeServer(_ => FakeServer.Json(PageOf(Frieren)));
        var client = Client(server);
        await client.SearchAsync("x", 1, "en", true, CancellationToken.None);
        await client.TrendingAsync(3, "ja", CancellationToken.None);
        await client.TitleAsync(5, "zh", CancellationToken.None);
        await client.RatingsAsync(new TmdbSeries(5, "a", "a", 0, string.Empty, null, false, false), CancellationToken.None);
        Assert.Equal(
            ["/3/search/tv?query=x&include_adult=true&page=1&language=en-US", "/3/trending/tv/week?page=3&language=ja-JP", "/3/tv/5?append_to_response=external_ids,content_ratings&language=zh-CN", "/3/tv/5/content_ratings"],
            server.Paths);
    }

    [Theory]
    [InlineData("en", "en-US")]
    [InlineData("EN-gb", "en-GB")]
    [InlineData("es", "es-ES")]
    [InlineData("es-MX", "es-MX")]
    [InlineData("ja", "ja-JP")]
    [InlineData("zh", "zh-CN")]
    [InlineData(null, "en-US")]
    [InlineData("", "en-US")]
    [InlineData("fr&include_adult=true", "en-US")]
    public void OnlyTheAppsLanguagesAreAskedFor(string? language, string tmdb) => Assert.Equal(tmdb, TmdbClient.LanguageOf(language));

    [Fact]
    public async Task WithoutATokenNothingIsAsked()
    {
        _token = null;
        var server = new FakeServer(_ => FakeServer.Json(PageOf(Frieren)));
        Assert.Equal(TmdbFailure.NotSet, (await Search(Client(server))).Failure);
        Assert.Empty(server.Heads);
    }

    [Fact]
    public async Task NoRedirectIsFollowed()
    {
        using var elsewhere = new FakeServer(_ => FakeServer.Json(PageOf(Frieren)));
        foreach (var status in new[] { 301, 302, 303, 307, 308 })
        {
            var client = Client(_ => FakeServer.Json(PageOf(Frieren), status, $"Location: {elsewhere.Address}\r\n"));
            Assert.Equal(TmdbFailure.Unavailable, (await Search(client)).Failure);
            Assert.Equal(TmdbFailure.Unavailable, await client.CheckAsync(Token, CancellationToken.None));
        }

        Assert.Empty(elsewhere.Heads);
    }

    [Fact]
    public async Task NoCookieIsKept()
    {
        var server = new FakeServer(_ => FakeServer.Json(PageOf(Frieren), 200, "Set-Cookie: a=b; Path=/\r\n"));
        var client = Client(server);
        await Search(client, "one");
        await Search(client, "two");
        Assert.Equal(2, server.Heads.Count);
        Assert.DoesNotContain(server.Heads, h => h.Contains("Cookie", StringComparison.OrdinalIgnoreCase));
    }

    // --- What is taken for an answer --------------------------------------------
    [Fact]
    public async Task APageIsRead()
    {
        var page = (await Search(Client(_ => FakeServer.Json(PageOf(Frieren))))).Value!;
        Assert.Equal(new TmdbSeries(5, "Frieren", "Sousou", 2023, "An elf.", "/aB_c-1.jpg", false, false), Assert.Single(page.Series));
        Assert.True(page.HasMore);
    }

    [Theory]
    [InlineData(3, 3, false)]
    [InlineData(3, 4, true)]
    [InlineData(500, 900, false)]
    [InlineData(499, 900, true)]
    [InlineData(1, 0, false)]
    public async Task ThereIsMoreUntilTheLastPage(int page, int total, bool more)
    {
        var client = Client(_ => FakeServer.Json($"{{\"page\":{page},\"results\":[],\"total_pages\":{total}}}"));
        Assert.Equal(more, (await Search(client, "x", page)).Value!.HasMore);
    }

    [Theory]
    [InlineData("{\"page\":2,\"results\":[],\"total_pages\":1}")]
    [InlineData("{\"page\":\"1\",\"results\":[]}")]
    [InlineData("{\"page\":1,\"results\":{}}")]
    [InlineData("{\"page\":1}")]
    [InlineData("{\"results\":[]}")]
    [InlineData("{\"success\":false,\"status_code\":34,\"page\":1,\"results\":[]}")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("7")]
    [InlineData("{")]
    [InlineData("")]
    public async Task WhatIsntAPageIsNoAnswer(string body)
    {
        var answer = await Search(Client(_ => FakeServer.Json(body)));
        Assert.Equal((null, TmdbFailure.Unavailable), (answer.Value, answer.Failure));
    }

    [Theory]
    [InlineData("{\"id\":0,\"name\":\"a\"}")]
    [InlineData("{\"id\":-1,\"name\":\"a\"}")]
    [InlineData("{\"id\":\"5\",\"name\":\"a\"}")]
    [InlineData("{\"id\":99999999999,\"name\":\"a\"}")]
    [InlineData("{\"id\":6}")]
    [InlineData("{\"id\":6,\"name\":\" \"}")]
    [InlineData("{\"id\":6,\"name\":7}")]
    [InlineData("{\"id\":5,\"name\":\"Frieren again\"}")]
    [InlineData("null")]
    [InlineData("[]")]
    public async Task ASeriesThatIsntOneIsLeftOut(string series)
    {
        var page = (await Search(Client(_ => FakeServer.Json(PageOf(Frieren, series))))).Value!;
        Assert.Equal("Frieren", Assert.Single(page.Series).Name);
    }

    [Fact]
    public async Task TextIsMadeFitToShow()
    {
        var series = $"{{\"id\":5,\"name\":\"a\\u202Eb\\n c\",\"overview\":\"{new string('x', 5000)}\",\"adult\":false}}";
        var read = Assert.Single((await Search(Client(_ => FakeServer.Json(PageOf(series))))).Value!.Series);
        Assert.Equal(("ab c", "ab c", 2000), (read.Name, read.OriginalName, read.Overview.Length));
    }

    [Theory]
    [InlineData("\"adult\":false", false)]
    [InlineData("\"adult\":true", true)]
    [InlineData("\"adult\":null", true)]
    [InlineData("\"adult\":0", true)]
    [InlineData("\"adult\":\"false\"", true)]
    [InlineData("\"other\":1", true)]
    public async Task AMarkThatIsntANoIsAYes(string mark, bool adult)
    {
        var read = Assert.Single((await Search(Client(_ => FakeServer.Json(PageOf($"{{\"id\":5,\"name\":\"a\",{mark}}}"))))).Value!.Series);
        Assert.Equal(adult, read.Adult);
    }

    [Theory]
    [InlineData("\"softcore\":false", false)]
    [InlineData("\"softcore\":true", true)]
    [InlineData("\"softcore\":null", true)]
    [InlineData("\"other\":1", false)]
    public async Task SoftcoreIsHeardWhenItIsSaid(string mark, bool softcore)
    {
        // TMDB doesn't document it, so its absence says nothing.
        var read = Assert.Single((await Search(Client(_ => FakeServer.Json(PageOf($"{{\"id\":5,\"name\":\"a\",\"adult\":false,{mark}}}"))))).Value!.Series);
        Assert.Equal(softcore, read.Softcore);
    }

    [Theory]
    [InlineData("/abc.jpg", true)]
    [InlineData("/a_B-9.png", true)]
    [InlineData("abc.jpg", false)]
    [InlineData("//evil.example/a.jpg", false)]
    [InlineData("/../a.jpg", false)]
    [InlineData("/a.svg", false)]
    [InlineData("/a.jpg?x=1", false)]
    [InlineData("/a b.jpg", false)]
    [InlineData("https://evil.example/a.jpg", false)]
    [InlineData("/.jpg", false)]
    public async Task APosterIsOnlyAPathOnTmdbsPictureServer(string path, bool taken)
    {
        var read = Assert.Single((await Search(Client(_ => FakeServer.Json(PageOf($"{{\"id\":5,\"name\":\"a\",\"poster_path\":\"{path}\"}}"))))).Value!.Series);
        Assert.Equal(taken ? path : null, read.Poster);
    }

    [Theory]
    [InlineData("\"2023-09-29\"", 2023)]
    [InlineData("\"2023\"", 0)]
    [InlineData("\"2023-13-01\"", 0)]
    [InlineData("\"09/29/2023\"", 0)]
    [InlineData("\"\"", 0)]
    [InlineData("null", 0)]
    [InlineData("2023", 0)]
    public async Task AYearIsOfARealDate(string date, int year)
    {
        var read = Assert.Single((await Search(Client(_ => FakeServer.Json(PageOf($"{{\"id\":5,\"name\":\"a\",\"first_air_date\":{date}}}"))))).Value!.Series);
        Assert.Equal(year, read.Year);
    }

    [Fact]
    public async Task ATitleIsReadWithItsIdAndRatings()
    {
        var title = (await Client(_ => FakeServer.Json(TitleOf())).TitleAsync(5, "en", CancellationToken.None)).Value!;
        Assert.Equal((5, 7, "TV-14"), (title.Series.Id, title.TvdbId, title.Ratings.Ratings["US"]));
        Assert.Equal((false, false), (title.Ratings.Adult, title.Ratings.Softcore));
    }

    [Fact]
    public async Task ATitlesSeasonsSayHowManyEpisodesTheyHave()
    {
        var seasons = ",\"seasons\":[{\"season_number\":0,\"episode_count\":4},{\"season_number\":1,\"episode_count\":28},{\"season_number\":2,\"episode_count\":0},"
            + "{\"season_number\":3,\"episode_count\":5},{\"season_number\":3,\"episode_count\":6},{\"season_number\":-1,\"episode_count\":2},{\"season_number\":4},{\"season_number\":5,\"episode_count\":\"9\"},7]}";
        var title = (await Client(_ => FakeServer.Json(TitleOf()[..^1] + seasons)).TitleAsync(5, "en", CancellationToken.None)).Value!;
        Assert.Equal(new Dictionary<int, int> { [0] = 4, [1] = 28, [2] = 0 }, title.Episodes);
        Assert.Empty((await Client(_ => FakeServer.Json(TitleOf())).TitleAsync(5, "en", CancellationToken.None)).Value!.Episodes!);
    }

    [Theory]
    [InlineData("{\"tvdb_id\":0}")]
    [InlineData("{\"tvdb_id\":-4}")]
    [InlineData("{\"tvdb_id\":null}")]
    [InlineData("{\"tvdb_id\":\"7\"}")]
    [InlineData("{}")]
    [InlineData("null")]
    public async Task ATitleMayHaveNoTvdbId(string ids) =>
        Assert.Null((await Client(_ => FakeServer.Json(TitleOf(ids))).TitleAsync(5, "en", CancellationToken.None)).Value!.TvdbId);

    [Fact]
    public async Task AnotherTitleThanTheOneAskedForIsNoAnswer() =>
        Assert.Equal(TmdbFailure.Unavailable, (await Client(_ => FakeServer.Json(TitleOf())).TitleAsync(6, "en", CancellationToken.None)).Failure);

    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("{\"results\":null}")]
    public async Task ATitleWithoutItsRatingsListIsNoAnswer(string ratings) =>
        Assert.Equal(TmdbFailure.Unavailable, (await Client(_ => FakeServer.Json(TitleOf(ratings: ratings))).TitleAsync(5, "en", CancellationToken.None)).Failure);

    [Fact]
    public async Task AdultTitlesKeepTheirMarks()
    {
        var title = (await Client(_ => FakeServer.Json(TitleOf(series: Frieren.Replace("\"adult\":false,\"softcore\":false", "\"adult\":true,\"softcore\":true", StringComparison.Ordinal)))).TitleAsync(5, "en", CancellationToken.None)).Value!;
        Assert.Equal((true, true), (title.Ratings.Adult, title.Ratings.Softcore));
    }

    [Fact]
    public async Task RatingsThatContradictEachOtherAreNotTrusted()
    {
        var body = "{\"results\":[{\"iso_3166_1\":\"US\",\"rating\":\"TV-Y\"},{\"iso_3166_1\":\"US\",\"rating\":\"TV-MA\"},{\"iso_3166_1\":\"MX\",\"rating\":\"A\"},{\"iso_3166_1\":\"MX\",\"rating\":\"A\"},{\"iso_3166_1\":\"DE\",\"rating\":\" \"},{\"iso_3166_1\":\"DEU\",\"rating\":\"16\"},{\"iso_3166_1\":\"GB\"},{\"rating\":\"15\"},null,7]}";
        var series = new TmdbSeries(5, "a", "a", 0, string.Empty, null, false, true);
        var ratings = (await Client(_ => FakeServer.Json(body)).RatingsAsync(series, CancellationToken.None)).Value!;
        Assert.Equal(["MX", "US"], ratings.Ratings.Keys.Order());
        Assert.Equal(("?", "A"), (ratings.Ratings["US"], ratings.Ratings["MX"]));
        Assert.Equal((false, true), (ratings.Adult, ratings.Softcore));
    }

    [Theory]
    [InlineData(401, "{\"status_code\":7}", TmdbFailure.Refused)]
    [InlineData(403, "{}", TmdbFailure.Refused)]
    [InlineData(404, "{\"status_code\":34}", TmdbFailure.NotFound)]
    [InlineData(404, "{\"status_code\":6}", TmdbFailure.NotFound)]
    [InlineData(404, "{\"status_code\":99}", TmdbFailure.Unavailable)]
    [InlineData(404, "{}", TmdbFailure.Unavailable)]
    [InlineData(204, "", TmdbFailure.Unavailable)]
    [InlineData(400, "{\"status_code\":22}", TmdbFailure.Unavailable)]
    [InlineData(500, "{\"status_code\":11}", TmdbFailure.Unavailable)]
    [InlineData(503, "{}", TmdbFailure.Unavailable)]
    public async Task EachStatusMeansItsFailure(int status, string body, TmdbFailure failure) =>
        Assert.Equal(failure, (await Search(Client(_ => FakeServer.Json(body, status)))).Failure);

    [Theory]
    [InlineData("text/html")]
    [InlineData("text/plain")]
    [InlineData("application/octet-stream")]
    public async Task OnlyJsonIsAnAnswer(string type) =>
        Assert.Equal(TmdbFailure.Unavailable, (await Search(Client(_ => FakeServer.Raw(type, PageOf(Frieren))))).Failure);

    [Fact]
    public async Task ATooLongAnswerIsNoneEvenIfItDoesntSaySo()
    {
        // Without a length, it can only be found out by counting.
        var server = new FakeServer(async (_, stream, stop) =>
        {
            await stream.WriteAsync("HTTP/1.1 200 X\r\nContent-Type: application/json\r\nConnection: close\r\n\r\n"u8.ToArray(), stop);
            var spaces = Encoding.ASCII.GetBytes(new string(' ', 64 * 1024));
            for (var i = 0; i < 200; i++)
            {
                await stream.WriteAsync(spaces, stop);
            }

            await stream.WriteAsync(Encoding.UTF8.GetBytes(PageOf(Frieren)), stop);
        });
        Assert.Equal(TmdbFailure.Unavailable, (await Search(Client(server))).Failure);
    }

    [Fact]
    public async Task ThePackedSizeIsntWhatCounts()
    {
        var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.Optimal, true))
        {
            gzip.Write(new byte[OutsideJson.MaxBytes * 4].Select(_ => (byte)' ').ToArray());
            gzip.Write(Encoding.UTF8.GetBytes(PageOf(Frieren)));
        }

        Assert.True(packed.Length < 100_000);
        var server = new FakeServer(async (_, stream, stop) =>
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 X\r\nContent-Type: application/json\r\nContent-Encoding: gzip\r\nContent-Length: {packed.Length}\r\nConnection: close\r\n\r\n"), stop);
            await stream.WriteAsync(packed.ToArray(), stop);
        });
        Assert.Equal(TmdbFailure.Unavailable, (await Search(Client(server))).Failure);
    }

    [Fact]
    public async Task AnAnswerJustShortEnoughIsOne()
    {
        var body = PageOf(Frieren);
        var client = Client(_ => FakeServer.Json(body + new string(' ', OutsideJson.MaxBytes - body.Length)));
        Assert.Equal(TmdbFailure.None, (await Search(client)).Failure);
        var longer = Client(_ => FakeServer.Json(body + new string(' ', OutsideJson.MaxBytes - body.Length + 1)));
        Assert.Equal(TmdbFailure.Unavailable, (await Search(longer)).Failure);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASlowAnswerIsNotWaitedForLong(bool bodyToo)
    {
        var server = new FakeServer(async (_, stream, stop) =>
        {
            if (bodyToo)
            {
                await stream.WriteAsync("HTTP/1.1 200 X\r\nContent-Type: application/json\r\nConnection: close\r\n\r\n{\"page\":"u8.ToArray(), stop);
                for (var i = 0; i < 100; i++)
                {
                    // Always something, never an end.
                    await stream.WriteAsync(" "u8.ToArray(), stop);
                    await Task.Delay(100, stop);
                }
            }
            else
            {
                await Task.Delay(10_000, stop);
            }
        });
        var watch = Stopwatch.StartNew();
        Assert.Equal(TmdbFailure.Unavailable, (await Search(Client(server, 0.5))).Failure);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(4), watch.Elapsed.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("HTTP/1.1 200 X\r\nContent-Type: application/json\r\nContent-Length: 500\r\n\r\n{\"page\":1")]
    [InlineData("not http at all\r\n\r\n")]
    [InlineData("HTTP/1.1 200 X\r\nContent-Type: application/json\r\nContent-Encoding: gzip\r\nContent-Length: 4\r\n\r\nnope")]
    public async Task ABrokenAnswerIsNone(string raw) => Assert.Equal(TmdbFailure.Unavailable, (await Search(Client(_ => raw))).Failure);

    [Fact]
    public async Task ADeepAnswerIsNone() =>
        Assert.Equal(TmdbFailure.Unavailable, (await Search(Client(_ => FakeServer.Json(PageOf(Frieren)[..^1] + ",\"more\":" + new string('[', 40) + new string(']', 40) + "}")))).Failure);

    [Fact]
    public async Task NobodyThereIsUnavailable()
    {
        var server = new FakeServer(_ => string.Empty);
        var client = Client(server);
        server.Dispose();
        Assert.Equal(TmdbFailure.Unavailable, (await Search(client)).Failure);
    }

    // --- Being left alone ---------------------------------------------------
    [Theory]
    [InlineData("Retry-After: 30\r\n", 30)]
    [InlineData("", 10)]
    [InlineData("Retry-After: 0\r\n", 10)]
    [InlineData("Retry-After: 86400\r\n", 120)]
    public async Task WhenItAsksToBeLeftAloneItIs(string header, int seconds)
    {
        var busy = true;
        var server = new FakeServer(_ => busy ? FakeServer.Json("{}", 429, header) : FakeServer.Json(PageOf(Frieren)));
        var client = Client(server);
        Assert.Equal(TmdbFailure.Unavailable, (await Search(client, "one")).Failure);
        busy = false;
        _clock.Advance(TimeSpan.FromSeconds(seconds) - TimeSpan.FromMilliseconds(1));
        Assert.Equal(TmdbFailure.Unavailable, (await Search(client, "two")).Failure);
        Assert.Single(server.Heads);
        _clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(TmdbFailure.None, (await Search(client, "two")).Failure);
    }

    [Fact]
    public async Task OnlyAFewAreAskedAtOnce()
    {
        var server = new FakeServer(async (_, stream, stop) =>
        {
            await Task.Delay(60, stop);
            await stream.WriteAsync(Encoding.UTF8.GetBytes(FakeServer.Json(PageOf(Frieren))), stop);
        });
        var client = Client(server);
        var all = await Task.WhenAll(Enumerable.Range(0, 24).Select(i => Search(client, "name " + i)));
        Assert.All(all, a => Assert.Equal(TmdbFailure.None, a.Failure));
        Assert.InRange(server.MostAtOnce, 2, 4);
    }

    // --- Keeping ------------------------------------------------------------
    [Fact]
    public async Task AnAnswerIsKeptAWhile()
    {
        var server = new FakeServer(_ => FakeServer.Json(PageOf(Frieren)));
        var client = Client(server);
        await Search(client);
        _clock.Advance(TimeSpan.FromMinutes(10) - TimeSpan.FromMilliseconds(1));
        await Search(client);
        Assert.Single(server.Heads);
        _clock.Advance(TimeSpan.FromMilliseconds(1));
        await Search(client);
        Assert.Equal(2, server.Heads.Count);
    }

    [Fact]
    public async Task WhatDiffersIsAskedForByItself()
    {
        var server = new FakeServer(_ => FakeServer.Json(PageOf(Frieren)));
        var client = Client(server);
        foreach (var (query, page, language, adult) in new[] { ("a", 1, "en", true), ("b", 1, "en", true), ("a", 2, "en", true), ("a", 1, "ja", true), ("a", 1, "en", false) })
        {
            await client.SearchAsync(query, page, language, adult, CancellationToken.None);
        }

        Assert.Equal(5, server.Heads.Count);
    }

    [Fact]
    public async Task TheMarksAreKeptWithTheRatings()
    {
        // The same series from another list, marked differently: not the kept answer.
        var client = Client(_ => FakeServer.Json("{\"results\":[]}"));
        var series = new TmdbSeries(5, "a", "a", 0, string.Empty, null, false, false);
        Assert.False((await client.RatingsAsync(series, CancellationToken.None)).Value!.Adult);
        Assert.True((await client.RatingsAsync(series with { Adult = true }, CancellationToken.None)).Value!.Adult);
        Assert.True((await client.RatingsAsync(series with { Softcore = true }, CancellationToken.None)).Value!.Softcore);
    }

    [Fact]
    public async Task AFailureIsNotKept()
    {
        var fails = true;
        var client = Client(_ => fails ? FakeServer.Json("{}", 500) : FakeServer.Json(PageOf(Frieren)));
        Assert.Equal(TmdbFailure.Unavailable, (await Search(client)).Failure);
        fails = false;
        Assert.Equal(TmdbFailure.None, (await Search(client)).Failure);
    }

    [Fact]
    public async Task EverythingIsForgottenWithTheToken()
    {
        var server = new FakeServer(h => FakeServer.Json(h.Contains("/search/", StringComparison.Ordinal) ? PageOf(Frieren) : TitleOf()));
        var client = Client(server);
        var series = new TmdbSeries(5, "a", "a", 0, string.Empty, null, false, false);
        for (var i = 0; i < 2; i++)
        {
            await Search(client);
            await client.TitleAsync(5, "en", CancellationToken.None);
            client.Forget();
        }

        Assert.Equal(4, server.Heads.Count);
        _token = null;
        Assert.Equal(TmdbFailure.NotSet, (await Search(client)).Failure);
        Assert.Equal(TmdbFailure.NotSet, (await client.RatingsAsync(series, CancellationToken.None)).Failure);
    }

    [Fact]
    public async Task RatingsAreForgottenWithTheToken()
    {
        var server = new FakeServer(_ => FakeServer.Json("{\"results\":[]}"));
        var client = Client(server);
        var series = new TmdbSeries(5, "a", "a", 0, string.Empty, null, false, false);
        await client.RatingsAsync(series, CancellationToken.None);
        client.Forget();
        await client.RatingsAsync(series, CancellationToken.None);
        Assert.Equal(2, server.Heads.Count);
    }

    // --- The check -----------------------------------------------------------
    [Theory]
    [InlineData(200, "{\"success\":true}", TmdbFailure.None)]
    [InlineData(200, "{\"success\":false}", TmdbFailure.Unavailable)]
    [InlineData(200, "{\"success\":\"true\"}", TmdbFailure.Unavailable)]
    [InlineData(200, "{}", TmdbFailure.Unavailable)]
    [InlineData(200, "[]", TmdbFailure.Unavailable)]
    [InlineData(401, "{}", TmdbFailure.Refused)]
    [InlineData(403, "{}", TmdbFailure.Refused)]
    [InlineData(500, "{\"success\":true}", TmdbFailure.Unavailable)]
    public async Task ACheckSaysWhetherTheTokenIsTaken(int status, string body, TmdbFailure failure)
    {
        var server = new FakeServer(_ => FakeServer.Json(body, status));
        Assert.Equal(failure, await Client(server).CheckAsync("x.y.z", CancellationToken.None));
        Assert.Equal("/3/authentication", Assert.Single(server.Paths));
        Assert.Contains("Authorization: Bearer x.y.z\r\n", server.Heads.First(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACheckCanBeStopped()
    {
        using var stop = new CancellationTokenSource(100);
        var client = Client(new FakeServer((_, _, halt) => Task.Delay(10_000, halt)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.CheckAsync(Token, stop.Token));
    }
}

/// <summary>The cache by itself.</summary>
public class FreshCacheTests
{
    private readonly FakeClock _clock = new();

    [Fact]
    public async Task ManyAskingAtOnceShareOneFetchThatNoneCanCancel()
    {
        var cache = new FreshCache<string>(_clock, TimeSpan.FromMinutes(1), 10);
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fetches = 0;
        Task<string> Fetch()
        {
            Interlocked.Increment(ref fetches);
            return gate.Task;
        }

        using var leaving = new CancellationTokenSource();
        var first = cache.GetAsync("k", Fetch, _ => true, leaving.Token);
        var others = Enumerable.Range(0, 20).Select(_ => cache.GetAsync("k", Fetch, _ => true, CancellationToken.None)).ToArray();
        await leaving.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(TimeSpan.FromSeconds(5)));

        // Even one that takes longer than an answer is kept is still the one they share.
        _clock.Advance(TimeSpan.FromMinutes(5));
        var late = cache.GetAsync("k", Fetch, _ => true, CancellationToken.None);
        gate.SetResult("v");
        Assert.All(await Task.WhenAll([.. others, late]), v => Assert.Equal("v", v));
        Assert.Equal(1, fetches);
    }

    [Fact]
    public async Task TheLeastRecentlyUsedGoesFirst()
    {
        var cache = new FreshCache<string>(_clock, TimeSpan.FromMinutes(1), 2);
        var fetched = new List<string>();
        async Task Get(string key) => await cache.GetAsync(key, () => { fetched.Add(key); return Task.FromResult(key); }, _ => true, CancellationToken.None);
        foreach (var key in new[] { "a", "b", "a", "c", "a", "b" })
        {
            await Get(key);
        }

        Assert.Equal(["a", "b", "c", "b"], fetched);
    }

    [Fact]
    public async Task WhatThrowsOrIsntWorthItIsFetchedAgain()
    {
        var cache = new FreshCache<string>(_clock, TimeSpan.FromMinutes(1), 10);
        var fetches = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() => cache.GetAsync("k", async () => { fetches++; await Task.Yield(); throw new InvalidOperationException(); }, _ => true, CancellationToken.None));
        await cache.GetAsync("k", async () => { fetches++; await Task.Yield(); return "bad"; }, v => v != "bad", CancellationToken.None);
        await cache.GetAsync("k", () => { fetches++; return Task.FromResult("bad"); }, v => v != "bad", CancellationToken.None);
        Assert.Equal("good", await cache.GetAsync("k", () => { fetches++; return Task.FromResult("good"); }, _ => true, CancellationToken.None));
        Assert.Equal(4, fetches);
    }

    [Fact]
    public async Task WhatWasBeingFetchedWhenItWasClearedIsntKept()
    {
        var cache = new FreshCache<string>(_clock, TimeSpan.FromMinutes(1), 10);
        var gate = new TaskCompletionSource<string>();
        var old = cache.GetAsync("k", () => gate.Task, _ => true, CancellationToken.None);
        cache.Clear();
        gate.SetResult("old");
        Assert.Equal("old", await old);
        Assert.Equal("new", await cache.GetAsync("k", () => Task.FromResult("new"), _ => true, CancellationToken.None));
        Assert.Equal("new", await cache.GetAsync("k", () => Task.FromResult("newer"), _ => true, CancellationToken.None));
    }
}
