// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using System.Text;
using System.Text.Json;
using Jellyfin.Plugin.KasuVideoCompanion.Requests;
using static Jellyfin.Plugin.KasuVideoCompanion.Tests.RequestWorld;

namespace Jellyfin.Plugin.KasuVideoCompanion.Tests;

/// <summary>Sonarr's client. The answers are those of Sonarr 4.0.20, shortened.</summary>
public sealed class RequestSonarrTests : IDisposable
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    private const string Seasons = "\"seasons\":[{\"seasonNumber\":0,\"monitored\":false},{\"seasonNumber\":2,\"monitored\":false},{\"seasonNumber\":1,\"monitored\":true}]";
    private const string Found = "{\"id\":3,\"tvdbId\":100,\"title\":\"Elf\",\"year\":2023,\"qualityProfileId\":4,\"seriesType\":\"standard\"," + Seasons + "}";
    private const string Looked = "{\"tvdbId\":100,\"title\":\"Elf\",\"year\":2023,\"seriesType\":\"standard\"," + Seasons + "}";
    private readonly List<IDisposable> _used = [];
    private RequestConfig _config = new();

    public void Dispose() => _used.ForEach(u => u.Dispose());

    private SonarrClient Client(FakeServer server, double seconds = 5)
    {
        var client = new SonarrClient(FakeServer.Outside(seconds), FakeServer.Outside(seconds, true));
        _used.Add(client);
        _used.Add(server);
        _config = new RequestConfig { SonarrUrl = server.Address.AbsoluteUri.Replace("/3/", string.Empty, StringComparison.Ordinal) + "/base", SonarrKey = Key };
        return client;
    }

    private SonarrClient Client(Func<string, string> answer, double seconds = 5) => Client(new FakeServer(answer), seconds);

    private Task<TargetAnswer<TargetSeries>> Find(string body, int status = 200) =>
        Client(_ => FakeServer.Json(body, status)).FindAsync(_config, 100, CancellationToken.None);

    private Task<TargetAnswer<LookedUpSeries>> Lookup(string body, int status = 200) =>
        Client(_ => FakeServer.Json(body, status)).LookupAsync(_config, 100, CancellationToken.None);

    private static SeriesRequest Request(SendOptions? options = null, params int[] seasons)
    {
        var world = new RequestWorld();
        var request = world.Make(Mika, 100, seasons.Length == 0 ? [1] : seasons);
        return request with { Options = options ?? Options };
    }

    private Task<(AddReply Reply, int? SeriesId)> Add(Func<string, string> answer) =>
        Client(answer).AddAsync(_config, Request(), new LookedUpSeries(100, "Elf", 2023, [0, 1, 2]), CancellationToken.None);

    // --- Asking ---------------------------------------------------------------------
    [Fact]
    public async Task TheKeyIsInAHeaderAndNeverInTheAddress()
    {
        var server = new FakeServer(_ => FakeServer.Json("[]"));
        var client = Client(server);
        await client.FindAsync(_config, 100, CancellationToken.None);
        await client.LookupAsync(_config, 100, CancellationToken.None);
        await client.ChoicesAsync(_config, CancellationToken.None);
        await client.CheckAsync(_config.SonarrUrl!, Key, CancellationToken.None);
        Assert.Equal(
            ["/base/api/v3/series?tvdbId=100", "/base/api/v3/series/lookup?term=tvdb:100", "/base/api/v3/qualityprofile", "/base/api/v3/rootfolder", "/base/api/v3/system/status"],
            server.Paths);
        Assert.All(server.Heads, h =>
        {
            Assert.StartsWith("GET ", h, StringComparison.Ordinal);
            Assert.Contains($"X-Api-Key: {Key}\r\n", h, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task WithoutAnAddressOrAKeyNothingIsAsked()
    {
        var server = new FakeServer(_ => FakeServer.Json("[]"));
        var client = Client(server);
        foreach (var config in new[] { _config with { SonarrUrl = null }, _config with { SonarrKey = null } })
        {
            Assert.Equal(TargetReply.Unavailable, (await client.FindAsync(config, 100, CancellationToken.None)).Reply);
            Assert.Equal(TargetReply.Unavailable, (await client.LookupAsync(config, 100, CancellationToken.None)).Reply);
            Assert.Equal(TargetReply.Unavailable, (await client.ChoicesAsync(config, CancellationToken.None)).Reply);
        }

        Assert.Empty(server.Heads);
    }

    [Fact]
    public async Task NoRedirectIsFollowed()
    {
        using var elsewhere = new FakeServer(_ => FakeServer.Json("[]"));
        var client = Client(_ => FakeServer.Json("[]", 302, $"Location: {elsewhere.Address}\r\n"));
        Assert.Equal(TargetReply.Unavailable, (await client.FindAsync(_config, 100, CancellationToken.None)).Reply);
        Assert.Equal(AddReply.Unclear, (await client.AddAsync(_config, Request(), new LookedUpSeries(100, "Elf", 2023, [1]), CancellationToken.None)).Reply);
        Assert.Equal(TargetReply.Unavailable, await client.CheckAsync(_config.SonarrUrl!, Key, CancellationToken.None));
        Assert.Empty(elsewhere.Heads);
    }

    // --- Whether it has it ------------------------------------------------------------
    [Fact]
    public async Task ASeriesItHasIsRead()
    {
        var answer = await Find($"[{Found}]");
        Assert.Equal((TargetReply.Ok, 3, 4, SeriesType.Standard), (answer.Reply, answer.Value!.Id, answer.Value.ProfileId, answer.Value.Type));
        Assert.Equal([1], answer.Value.MonitoredSeasons);
    }

    [Theory]
    [InlineData("anime", SeriesType.Anime)]
    [InlineData("daily", SeriesType.Daily)]
    [InlineData("standard", SeriesType.Standard)]
    [InlineData("Standard", null)]
    [InlineData("other", null)]
    public async Task ItsKindIsRead(string type, SeriesType? expected) =>
        Assert.Equal(expected, (await Find($"[{Found.Replace("\"standard\"", $"\"{type}\"", StringComparison.Ordinal)}]")).Value!.Type);

    [Fact]
    public async Task OnlyAListWithoutItSaysThatItHasntGotIt()
    {
        Assert.Equal(TargetReply.None, (await Find("[]")).Reply);
        Assert.Equal(TargetReply.None, (await Find($"[{Found.Replace("\"tvdbId\":100", "\"tvdbId\":101", StringComparison.Ordinal)}]")).Reply);
    }

    [Theory]
    [InlineData("{}", 200)]
    [InlineData("null", 200)]
    [InlineData("[null]", 200)]
    [InlineData("[{}]", 200)]
    [InlineData("[{\"id\":3}]", 200)]
    [InlineData("[{\"tvdbId\":0}]", 200)]
    [InlineData("[{\"tvdbId\":\"100\"}]", 200)]
    [InlineData("[{\"tvdbId\":100}]", 200)]
    [InlineData("[{\"tvdbId\":100,\"id\":0,\"qualityProfileId\":4,\"seasons\":[]}]", 200)]
    [InlineData("[{\"tvdbId\":100,\"id\":3,\"seasons\":[]}]", 200)]
    [InlineData("[{\"tvdbId\":100,\"id\":3,\"qualityProfileId\":4}]", 200)]
    [InlineData("[{\"tvdbId\":100,\"id\":3,\"qualityProfileId\":4,\"seasons\":[{\"seasonNumber\":1}]}]", 200)]
    [InlineData("[{\"tvdbId\":100,\"id\":3,\"qualityProfileId\":4,\"seasons\":[{\"monitored\":true}]}]", 200)]
    [InlineData("[{\"tvdbId\":100,\"id\":3,\"qualityProfileId\":4,\"seasons\":[{\"seasonNumber\":-1,\"monitored\":true}]}]", 200)]
    [InlineData("[{\"tvdbId\":100,\"id\":3,\"qualityProfileId\":4,\"seasons\":[null]}]", 200)]
    [InlineData("[]", 201)]
    [InlineData("[]", 204)]
    [InlineData("[]", 404)]
    [InlineData("[]", 500)]
    [InlineData("[]", 503)]
    public async Task WhatCantBeReadDoesntSayThatItHasntGotIt(string body, int status) =>
        Assert.Equal((TargetReply.Unavailable, null), (await Find(body, status) is var a ? (a.Reply, a.Value) : default));

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    public async Task AKeyItDoesntTakeIsSaidToBeOne(int status)
    {
        Assert.Equal(TargetReply.Refused, (await Find("[]", status)).Reply);
        Assert.Equal(TargetReply.Refused, (await Lookup("[]", status)).Reply);
    }

    [Fact]
    public async Task AWebPageIsNoAnswer()
    {
        // What Sonarr itself answers below a wrong address: 200, and its page.
        var client = Client(_ => FakeServer.Raw("text/html", "<!doctype html>"));
        Assert.Equal(TargetReply.Unavailable, (await client.FindAsync(_config, 100, CancellationToken.None)).Reply);
        Assert.Equal(TargetReply.Unavailable, (await client.LookupAsync(_config, 100, CancellationToken.None)).Reply);
        Assert.Equal(TargetReply.Unavailable, (await client.ChoicesAsync(_config, CancellationToken.None)).Reply);
        Assert.Equal(TargetReply.NotOne, await client.CheckAsync(_config.SonarrUrl!, Key, CancellationToken.None));
    }

    // --- How far it is ------------------------------------------------------------------
    [Fact]
    public async Task HowFarItIsIsReadBySeason()
    {
        // As a Sonarr 4.0.20 answers: a season with a double file, one still airing, one without anything.
        var answer = await Find("[{\"id\":3,\"tvdbId\":100,\"qualityProfileId\":4,\"seasons\":["
            + "{\"seasonNumber\":1,\"monitored\":true,\"statistics\":{\"previousAiring\":\"2018-12-30T13:00:00Z\",\"episodeFileCount\":3,\"episodeCount\":12,\"totalEpisodeCount\":12,\"percentOfEpisodes\":25.0}},"
            + "{\"seasonNumber\":38,\"monitored\":true,\"statistics\":{\"nextAiring\":\"2026-12-07T01:00:00Z\",\"episodeFileCount\":9,\"episodeCount\":9,\"totalEpisodeCount\":15}},"
            + "{\"seasonNumber\":0,\"monitored\":false},"
            + "{\"seasonNumber\":2,\"monitored\":false,\"statistics\":{\"nextAiring\":null,\"episodeFileCount\":1,\"episodeCount\":1}},"
            + "{\"seasonNumber\":3,\"monitored\":false,\"statistics\":{\"episodeFileCount\":-1,\"episodeCount\":1}},"
            + "{\"seasonNumber\":4,\"monitored\":false,\"statistics\":{\"episodeFileCount\":1}},"
            + "{\"seasonNumber\":5,\"monitored\":false,\"statistics\":null}]}]");
        var progress = answer.Value!.Progress;
        Assert.Equal(new SeasonProgress(3, 12, false, 12), progress[1]);
        Assert.Equal(new SeasonProgress(9, 9, true, 15), progress[38]);
        Assert.Equal(new SeasonProgress(1, 1, false), progress[2]);
        Assert.All(new[] { 0, 3, 4, 5 }, s => Assert.Equal(SeasonProgress.Nothing, progress[s]));
    }

    [Fact]
    public async Task WhatItDownloadsIsReadBySeason()
    {
        var server = new FakeServer(_ => FakeServer.Json("[{\"seriesId\":3,\"seasonNumber\":2,\"trackedDownloadState\":\"downloading\"},{\"seriesId\":3,\"seasonNumber\":2},{\"seriesId\":3,\"seasonNumber\":1},{\"seriesId\":4,\"seasonNumber\":9},{\"seriesId\":3},{},null]"));
        var client = Client(server);
        var answer = await client.DownloadingAsync(_config, 3, CancellationToken.None);
        Assert.Equal("1 2", string.Join(' ', answer.Value!.Seasons));
        Assert.Equal("/base/api/v3/queue/details?seriesId=3", Assert.Single(server.Paths));
        Assert.True(answer.Value.Any(s => s == 2));
        Assert.False(answer.Value.Any(s => s == 9));
    }

    [Theory]
    [InlineData(200, "{}", TargetReply.Unavailable)]
    [InlineData(500, "[]", TargetReply.Unavailable)]
    [InlineData(401, "[]", TargetReply.Refused)]
    public async Task DownloadsThatCantBeHadAreNone(int status, string body, TargetReply reply)
    {
        var answer = await Client(_ => FakeServer.Json(body, status)).DownloadingAsync(_config, 3, CancellationToken.None);
        Assert.Equal((reply, null), (answer.Reply, answer.Value));
    }

    // --- Looking it up -----------------------------------------------------------------
    [Fact]
    public async Task ALookupIsRead()
    {
        var answer = await Lookup($"[{Looked}]");
        Assert.Equal((TargetReply.Ok, 100, "Elf", 2023), (answer.Reply, answer.Value!.TvdbId, answer.Value.Title, answer.Value.Year));
        Assert.Equal([0, 1, 2], answer.Value.Seasons);
    }

    [Fact]
    public async Task OnlyTheSeriesWithThatIdIsTheOne()
    {
        var other = Looked.Replace("\"tvdbId\":100", "\"tvdbId\":7", StringComparison.Ordinal).Replace("Elf", "Other", StringComparison.Ordinal);
        Assert.Equal("Elf", (await Lookup($"[{other},{Looked}]")).Value!.Title);
        Assert.Equal(TargetReply.None, (await Lookup($"[{other}]")).Reply);
        Assert.Equal(TargetReply.None, (await Lookup("[]")).Reply);
    }

    [Theory]
    [InlineData("{}", 200)]
    [InlineData("[{\"tvdbId\":100,\"title\":\" \",\"seasons\":[]}]", 200)]
    [InlineData("[{\"tvdbId\":100,\"title\":\"a\"}]", 200)]
    [InlineData("[{\"tvdbId\":100,\"title\":\"a\",\"seasons\":{}}]", 200)]
    [InlineData("[]", 503)]
    public async Task ALookupThatCantBeReadIsNone(string body, int status) =>
        Assert.Equal(TargetReply.Unavailable, (await Lookup(body, status)).Reply);

    [Fact]
    public async Task ALookupsTextAndNumbersAreMadeFit()
    {
        var answer = (await Lookup("[{\"tvdbId\":100,\"title\":\"a\\u202Eb\\n c\",\"year\":-4,\"seasons\":[{\"seasonNumber\":2,\"monitored\":true},{\"seasonNumber\":1,\"monitored\":true},{\"seasonNumber\":2,\"monitored\":false}]}]")).Value!;
        Assert.Equal(("ab c", 0), (answer.Title, answer.Year));
        Assert.Equal([1, 2], answer.Seasons);
        Assert.Equal(0, (await Lookup("[{\"tvdbId\":100,\"title\":\"a\",\"seasons\":[]}]")).Value!.Year);
    }

    // --- Adding -------------------------------------------------------------------------
    [Fact]
    public async Task AnAddSaysEverythingAndNoMore()
    {
        var server = new FakeServer(_ => FakeServer.Json("{\"id\":9,\"tvdbId\":100}", 201));
        var client = Client(server);
        var answer = await client.AddAsync(_config, Request(new SendOptions(6, "/tv shows", SeriesType.Anime), 0, 2), new LookedUpSeries(100, "The \"Elf\"", 2023, [0, 1, 2]), CancellationToken.None);
        Assert.Equal((AddReply.Added, 9), answer);
        var sent = Assert.Single(server.Heads);
        Assert.StartsWith("POST /base/api/v3/series HTTP/1.1\r\n", sent, StringComparison.Ordinal);
        Assert.Contains("Content-Type: application/json\r\n", sent, StringComparison.Ordinal);
        Assert.Contains($"X-Api-Key: {Key}\r\n", sent, StringComparison.Ordinal);
        using var body = JsonDocument.Parse(sent[(sent.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4)..]);
        Assert.Equal(
            "{\"tvdbId\":100,\"title\":\"The \\u0022Elf\\u0022\",\"qualityProfileId\":6,\"rootFolderPath\":\"/tv shows\",\"seriesType\":\"anime\",\"monitored\":true,\"monitorNewItems\":\"none\",\"seasonFolder\":true,"
            + "\"seasons\":[{\"seasonNumber\":0,\"monitored\":true},{\"seasonNumber\":1,\"monitored\":false},{\"seasonNumber\":2,\"monitored\":true}],\"addOptions\":{\"searchForMissingEpisodes\":true}}",
            body.RootElement.GetRawText());
    }

    [Theory]
    [InlineData(SeriesType.Standard, "standard")]
    [InlineData(SeriesType.Daily, "daily")]
    [InlineData(SeriesType.Anime, "anime")]
    public async Task EachKindHasItsName(SeriesType type, string name)
    {
        var server = new FakeServer(_ => FakeServer.Json("{}", 500));
        await Client(server).AddAsync(_config, Request(Options with { Type = type }), new LookedUpSeries(100, "a", 0, [1]), CancellationToken.None);
        Assert.Contains($"\"seriesType\":\"{name}\"", server.Heads.Single(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithoutOptionsNothingIsAsked()
    {
        var server = new FakeServer(_ => FakeServer.Json("{}", 201));
        Assert.Equal((AddReply.NotAsked, null), await Client(server).AddAsync(_config, Request() with { Options = null }, new LookedUpSeries(100, "a", 0, [1]), CancellationToken.None));
        Assert.Empty(server.Heads);
    }

    [Theory]
    [InlineData(201, "{\"id\":9,\"tvdbId\":100}", AddReply.Added)]
    [InlineData(201, "{\"id\":9,\"tvdbId\":101}", AddReply.Unclear)]
    [InlineData(201, "{\"id\":0,\"tvdbId\":100}", AddReply.Unclear)]
    [InlineData(201, "{\"tvdbId\":100}", AddReply.Unclear)]
    [InlineData(201, "[]", AddReply.Unclear)]
    [InlineData(201, "{", AddReply.Unclear)]
    [InlineData(200, "{\"id\":9,\"tvdbId\":100}", AddReply.Unclear)]
    [InlineData(202, "{}", AddReply.Unclear)]
    [InlineData(302, "{}", AddReply.Unclear)]
    [InlineData(400, "[{\"propertyName\":\"TvdbId\",\"errorCode\":\"SeriesExistsValidator\"}]", AddReply.Refused)]
    [InlineData(400, "[{\"propertyName\":\"Path\"}]", AddReply.Refused)]
    [InlineData(400, "{\"errors\":{}}", AddReply.Refused)]
    [InlineData(401, "{}", AddReply.NotAsked)]
    [InlineData(403, "{}", AddReply.NotAsked)]
    [InlineData(404, "{}", AddReply.NotAsked)]
    [InlineData(405, "{}", AddReply.NotAsked)]
    [InlineData(429, "{}", AddReply.NotAsked)]
    [InlineData(408, "{}", AddReply.Unclear)]
    [InlineData(409, "{}", AddReply.Unclear)]
    [InlineData(500, "{}", AddReply.Unclear)]
    [InlineData(502, "{}", AddReply.Unclear)]
    [InlineData(504, "{}", AddReply.Unclear)]
    public async Task EachAnswerToAnAddMeansWhatItMeans(int status, string body, AddReply reply)
    {
        var answer = await Add(_ => FakeServer.Json(body, status));
        Assert.Equal((reply, reply == AddReply.Added ? 9 : null), answer);
    }

    [Fact]
    public async Task ARefusalThatIsAWebPageIsUnclear() =>
        Assert.Equal(AddReply.Unclear, (await Add(_ => FakeServer.Raw("text/html", "no", 400))).Reply);

    [Theory]
    [InlineData("")]
    [InlineData("HTTP/1.1 201 Created\r\nContent-Type: application/json\r\nContent-Length: 500\r\n\r\n{\"id\":9")]
    public async Task AnAnswerThatDoesntComeIsUnclearAndNothingIsSentAgain(string raw)
    {
        var server = new FakeServer(_ => raw);
        var client = Client(server);

        // After a question, so that there may be a connection to use again.
        await client.FindAsync(_config, 100, CancellationToken.None);
        Assert.Equal((AddReply.Unclear, null), await client.AddAsync(_config, Request(), new LookedUpSeries(100, "a", 0, [1]), CancellationToken.None));
        await Task.Delay(100);
        Assert.Single(server.Heads, h => h.StartsWith("POST", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnAddUsesNoConnectionAgain()
    {
        // One kept open and closed at the other end at the wrong moment is why requests are sent twice.
        var connections = 0;
        var server = new FakeServer(async (_, stream, stop) =>
        {
            Interlocked.Increment(ref connections);
            await stream.WriteAsync(Encoding.UTF8.GetBytes("HTTP/1.1 500 X\r\nContent-Type: application/json\r\nContent-Length: 2\r\n\r\n{}"), stop);
            var buffer = new byte[16];
            while (await stream.ReadAsync(buffer, stop) > 0)
            {
                Interlocked.Add(ref connections, 100);
            }
        });
        var client = Client(server);
        for (var i = 0; i < 3; i++)
        {
            await client.AddAsync(_config, Request(), new LookedUpSeries(100, "a", 0, [1]), CancellationToken.None);
        }

        Assert.Equal(3, connections);
    }

    [Fact]
    public async Task ASlowAddIsUnclear() =>
        Assert.Equal(AddReply.Unclear, (await Client(new FakeServer((_, _, stop) => Task.Delay(8000, stop)), 0.3).AddAsync(_config, Request(), new LookedUpSeries(100, "a", 0, [1]), CancellationToken.None)).Reply);

    [Fact]
    public async Task AnAddThatIsStoppedThrows()
    {
        using var stop = new CancellationTokenSource(100);
        var client = Client(new FakeServer((_, _, halt) => Task.Delay(8000, halt)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.AddAsync(_config, Request(), new LookedUpSeries(100, "a", 0, [1]), stop.Token));
    }

    // --- Choices and the check -----------------------------------------------------------
    [Fact]
    public async Task TheChoicesAreRead()
    {
        var client = Client(h => FakeServer.Json(h.Contains("qualityprofile", StringComparison.Ordinal)
            ? "[{\"id\":4,\"name\":\"HD\\u202E\"},{\"id\":0,\"name\":\"x\"},{\"id\":5},{\"name\":\"y\"},null]"
            : "[{\"path\":\"/tv\",\"accessible\":true},{\"path\":\"/gone\",\"accessible\":false},{\"path\":\"/odd\"},{\"path\":\"\"},{\"path\":\"/a\\nb\"},{},null]"));
        var choices = (await client.ChoicesAsync(_config, CancellationToken.None)).Value!;
        Assert.Equal([new TargetProfile(4, "HD")], choices.Profiles);
        Assert.Equal([new TargetFolder("/tv", true), new TargetFolder("/gone", false), new TargetFolder("/odd", false)], choices.RootFolders);
    }

    [Theory]
    [InlineData("qualityprofile", 401, TargetReply.Refused)]
    [InlineData("rootfolder", 401, TargetReply.Refused)]
    [InlineData("qualityprofile", 500, TargetReply.Unavailable)]
    [InlineData("rootfolder", 500, TargetReply.Unavailable)]
    public async Task ChoicesThatCantBeHadAreNone(string which, int status, TargetReply reply) =>
        Assert.Equal((reply, null), (await Client(h => FakeServer.Json("[]", h.Contains(which, StringComparison.Ordinal) ? status : 200)).ChoicesAsync(_config, CancellationToken.None) is var a ? (a.Reply, a.Value) : default));

    [Theory]
    [InlineData(200, "{\"appName\":\"Sonarr\",\"version\":\"4.0.20.3014\"}", TargetReply.Ok)]
    [InlineData(200, "{\"appName\":\"Sonarr\",\"version\":\"5.0.0.1\"}", TargetReply.Ok)]
    [InlineData(200, "{\"appName\":\"Sonarr\",\"version\":\"3.0.10.1567\"}", TargetReply.NotOne)]
    [InlineData(200, "{\"appName\":\"Sonarr\",\"version\":\"four\"}", TargetReply.NotOne)]
    [InlineData(200, "{\"appName\":\"Sonarr\"}", TargetReply.NotOne)]
    [InlineData(200, "{\"appName\":\"Radarr\",\"version\":\"5.0.0.1\"}", TargetReply.NotOne)]
    [InlineData(200, "{\"version\":\"4.0.20.3014\"}", TargetReply.NotOne)]
    [InlineData(200, "[]", TargetReply.NotOne)]
    [InlineData(404, "{}", TargetReply.NotOne)]
    [InlineData(401, "{}", TargetReply.Refused)]
    [InlineData(403, "{}", TargetReply.Refused)]
    [InlineData(500, "{}", TargetReply.Unavailable)]
    [InlineData(302, "{}", TargetReply.Unavailable)]
    public async Task ACheckSaysWhetherItIsASonarrThatCanBeUsed(int status, string body, TargetReply reply)
    {
        var client = Client(_ => FakeServer.Json(body, status));
        Assert.Equal(reply, await client.CheckAsync(_config.SonarrUrl!, Key, CancellationToken.None));
    }
}

/// <summary>The desk: what a title and a request are made of, and what each side gets to see.</summary>
public sealed class RequestDeskTests : IDisposable
{
    private static readonly Guid Child = Guid.Parse("77777777-7777-7777-7777-777777777777");
    private readonly RequestWorld _world = new();
    private readonly FakeTarget _target;
    private readonly FakeLibrary _library = new();
    private readonly Dictionary<Guid, RequestProgress> _progress = [];
    private int _looked;
    private readonly FakeServer _server;
    private readonly TmdbClient _tmdb;
    private RequestConfig _config = new() { Target = Guid.NewGuid() };
    private string _ids = "{\"tvdb_id\":100}";
    private string _rating = "TV-MA";
    private string _seasons = "[]";
    private int _status = 200;

    public RequestDeskTests()
    {
        _target = new FakeTarget(_world.Clock);
        _world.People.People[Child] = new RequestPerson(false, false, false) { Limits = new ParentalLimits(10, null, false, false) };
        _world.People.People[Mika] = new RequestPerson(false, false, false) { Name = "Mika" };
        _world.People.People[Admin] = new RequestPerson(true, false, false) { Name = "Boss" };
        _server = new FakeServer(h => Slowly(h) ?? FakeServer.Json(
            $"{{\"id\":5,\"name\":\"{(h.Contains("language=es-ES", StringComparison.Ordinal) ? "Elfo en TMDB" : "Elf on TMDB")}\",\"adult\":false,\"external_ids\":{_ids},\"content_ratings\":{{\"results\":[{{\"iso_3166_1\":\"US\",\"rating\":\"{_rating}\"}}]}},\"seasons\":{_seasons}}}",
            _status));
        _tmdb = new TmdbClient(FakeServer.Outside(5), () => "a.b.c", _world.Clock, _server.Address);
        Desk = Open();
    }

    private RequestDesk Desk { get; }

    /// <summary>Gets or sets how long TMDB takes to answer in Spanish.</summary>
    private TimeSpan SpanishTakes { get; set; }

    private string? Slowly(string head)
    {
        if (head.Contains("language=es-ES", StringComparison.Ordinal) && SpanishTakes > TimeSpan.Zero)
        {
            Thread.Sleep(SpanishTakes);
        }

        return null;
    }

    public void Dispose()
    {
        _tmdb.Dispose();
        _server.Dispose();
    }

    private RequestDesk Open() => new(
        new RequestCatalogue(_tmdb, new RequestGate(_world.People), new FakeScale(), () => _world.Settings),
        _world.Service,
        _target,
        () => _config,
        _world.People,
        _library,
        id => _progress.GetValueOrDefault(id),
        () => _looked++,
        _world.Clock);

    private Task<RequestResult<TitleView>> Title(Guid who) => Desk.TitleAsync(who, 5, "en", CancellationToken.None);

    private Task<RequestResult<MyRequest>> Create(Guid who, params int[] seasons) => Desk.CreateAsync(who, 5, seasons, CancellationToken.None);

    [Fact]
    public async Task ATitleHasTheTargetsSeasons()
    {
        var title = (await Title(Mika)).Value!;
        Assert.Equal(("Elf on TMDB", true, "TV-MA", null), (title.Series.Name, title.Requestable, title.Rating, title.Mine));
        Assert.Equal([0, 1, 2, 3], title.Seasons);
        Assert.Equal(["lookup 100"], _target.Calls);
    }

    private static readonly Guid Ami = Guid.Parse("88888888-8888-8888-8888-888888888888");

    private static IEnumerable<(int, int?, string)> Rows(TitleView title) => title.SeasonDetails.Select(s => (s.Number, s.Episodes, s.Status));

    private void TmdbCounts(params (int Season, int Episodes)[] seasons) =>
        _seasons = "[" + string.Join(',', seasons.Select(s => $"{{\"season_number\":{s.Season},\"episode_count\":{s.Episodes}}}")) + "]";

    private void SonarrHas(params (int Season, int Total)[] seasons) =>
        _target.Has[100] = new TargetSeries(70, 4, SeriesType.Standard, [1]) { Progress = seasons.ToDictionary(s => s.Season, s => new SeasonProgress(0, 0, false, s.Total)) };

    [Fact]
    public async Task EachSeasonSaysHowFarOthersGotWithItNeverWho()
    {
        _world.People.People[Ami] = new RequestPerson(false, false, false) { Name = "Ami" };
        Assert.Equal([(0, null, "none"), (1, null, "none"), (2, null, "none"), (3, null, "none")], Rows((await Title(Mika)).Value!));
        Assert.Null((await Create(Rin, 1, 2)).Error);
        var approved = _world.Get((await Create(Admin, 2, 3)).Value!.Id);
        _world.Approve(approved);
        var title = (await Title(Mika)).Value!;
        Assert.Equal([(0, null, "none"), (1, null, "requested"), (2, null, "approved"), (3, null, "approved")], Rows(title));
        var told = System.Text.Json.JsonSerializer.Serialize(title);
        foreach (var never in new[] { "Rin", "Boss", Rin.ToString(), Admin.ToString(), "Requester" })
        {
            Assert.DoesNotContain(never, told, StringComparison.Ordinal);
        }

        // Their own aren't counted: Rin sees Admin's, and hers as hers.
        var theirs = (await Title(Rin)).Value!;
        Assert.Equal([(0, null, "none"), (1, null, "none"), (2, null, "approved"), (3, null, "approved")], Rows(theirs));
        Assert.NotNull(theirs.Mine);

        // What waits may be asked for too; what is on its way isn't.
        Assert.Equal(RequestError.SeasonsTaken, (await Create(Ami, 1, 3)).Error);
        Assert.Equal(RequestError.SeasonsTaken, _world.Service.Create(Ami, RequestWorld.Series(100), [2]).Error);
        Assert.Null((await Create(Ami, 0, 1)).Error);

        // Taken back, it no longer counts.
        Desk.Cancel(Rin, (await Title(Rin)).Value!.Mine!.Id);
        Desk.Cancel(Ami, (await Title(Ami)).Value!.Mine!.Id);
        Assert.Equal([(0, null, "none"), (1, null, "none"), (2, null, "approved"), (3, null, "approved")], Rows((await Title(Mika)).Value!));
    }

    [Fact]
    public async Task EpisodesComeFromSonarrOnlyForASeriesSomeonesApprovedRequestPutThere()
    {
        TmdbCounts((0, 3), (1, 12), (2, 10), (3, 8));
        SonarrHas((0, 4), (1, 12), (2, 11), (3, 8));
        Assert.Equal([(0, null, "none"), (1, null, "none"), (2, null, "none"), (3, null, "none")], Rows((await Title(Mika)).Value!));
        Assert.DoesNotContain("find 100", _target.Calls);

        // Pending isn't enough: Sonarr may have it for a library the member can't see.
        await Create(Rin, 1);
        Assert.All((await Title(Mika)).Value!.SeasonDetails, s => Assert.Null(s.Episodes));
        Assert.DoesNotContain("find 100", _target.Calls);

        _world.Approve(_world.Get((await Title(Rin)).Value!.Mine!.Id));
        Assert.Equal([(0, 4, "none"), (1, 12, "approved"), (2, 11, "none"), (3, 8, "none")], Rows((await Title(Mika)).Value!));

        // Sonarr can't be asked, or its connection breaks: unknown, and the title shows all the same.
        _target.FindFails = TargetReply.Unavailable;
        Assert.All((await Title(Mika)).Value!.SeasonDetails, s => Assert.Null(s.Episodes));
        _target.FindFails = null;
        _target.Before = what =>
        {
            if (what == "find")
            {
                throw new HttpRequestException("cut");
            }
        };
        Assert.All((await Title(Mika)).Value!.SeasonDetails, s => Assert.Null(s.Episodes));
    }

    [Fact]
    public async Task EpisodesFromTmdbAreTmdbsWhateverSonarrSays()
    {
        _config = _config with { EpisodeCounts = EpisodeCounts.Tmdb };
        TmdbCounts((1, 12), (2, 10), (7, 1), (1, 99));
        Assert.Equal([(0, null, "none"), (1, null, "none"), (2, 10, "none"), (3, null, "none")], Rows((await Title(Mika)).Value!));
        Assert.DoesNotContain("find 100", _target.Calls);
    }

    // TMDB's titles are cached: each case of agreeing is its own test.
    [Fact]
    public async Task EpisodesWhereTheyAgreeAreTmdbsWhenItListsTheSameSeasonsAsSonarrsLookup()
    {
        _config = _config with { EpisodeCounts = EpisodeCounts.Agree };
        TmdbCounts((1, 12), (2, 10), (3, 8));
        Assert.Equal([(0, null, "none"), (1, 12, "none"), (2, 10, "none"), (3, 8, "none")], Rows((await Title(Mika)).Value!));
    }

    [Fact]
    public async Task EpisodesWhereTheyAgreeAreNoneWhenTmdbListsOtherSeasons()
    {
        _config = _config with { EpisodeCounts = EpisodeCounts.Agree };
        TmdbCounts((0, 2), (1, 12), (2, 18));
        Assert.All((await Title(Mika)).Value!.SeasonDetails, s => Assert.Null(s.Episodes));
    }

    [Fact]
    public async Task EpisodesWhereTheyAgreeAreShownOnlyThere()
    {
        _config = _config with { EpisodeCounts = EpisodeCounts.Agree };

        // In Sonarr through an approved request: where the two counts are the same.
        TmdbCounts((0, 3), (1, 12), (2, 10), (3, 8));
        SonarrHas((0, 4), (1, 12), (2, 11), (3, 8));
        _world.Approve(_world.Get((await Create(Rin, 1)).Value!.Id));
        Assert.Equal([(0, null, "none"), (1, 12, "approved"), (2, null, "none"), (3, 8, "none")], Rows((await Title(Mika)).Value!));
    }

    [Fact]
    public async Task ARequestIsMadeOfWhatBothSay()
    {
        var mine = (await Create(Mika, 2, 1)).Value!;
        var made = Assert.Single(_world.Store.All());
        Assert.Equal((5, 100, "Series 100", 2023, Mika, RequestState.Pending), (made.TmdbId, made.TvdbId, made.Title, made.Year, made.RequesterId, made.State));
        Assert.Equal([1, 2], made.Seasons);
        Assert.Equal((made.Id, "pending"), (mine.Id, mine.State));
        Assert.Equal(made.Id, (await Title(Mika)).Value!.Mine!.Id);
        Assert.Null((await Title(Rin)).Value!.Mine);
    }

    [Fact]
    public async Task ATitleHasTheCallersOpenRequestForItAndNoOther()
    {
        // TMDB id 5 is the title's; the world's own requests have others.
        _world.Make(Mika, 300);
        Assert.Null((await Title(Mika)).Value!.Mine);
        var first = (await Create(Mika, 1)).Value!;
        Assert.Equal(first.Id, (await Title(Mika)).Value!.Mine!.Id);
        Desk.Cancel(Mika, first.Id);
        Assert.Null((await Title(Mika)).Value!.Mine);
        var second = (await Create(Mika, 2)).Value!;
        Assert.Equal(second.Id, (await Title(Mika)).Value!.Mine!.Id);
    }

    [Fact]
    public async Task EachSeriesHasItsOwnLookup()
    {
        var first = (await Title(Mika)).Value!.Seasons;
        Assert.Equal([0, 1, 2, 3], first);
        _ids = "{\"tvdb_id\":200}";
        _tmdb.Forget();
        var second = (await Title(Mika)).Value!.Seasons;
        Assert.Equal([1], second);
    }

    [Theory]
    [InlineData("{\"tvdb_id\":null}")]
    [InlineData("{\"tvdb_id\":0}")]
    [InlineData("{\"tvdb_id\":999}")]
    public async Task ATitleTheTargetCantHaveIsShownAndCantBeAskedFor(string ids)
    {
        _ids = ids;
        var title = (await Title(Mika)).Value!;
        Assert.False(title.Requestable);
        Assert.Empty(title.Seasons);
        Assert.Equal(RequestError.NotRequestable, (await Create(Mika, 1)).Error);
    }

    [Fact]
    public async Task ATitleWithoutSeasonsCantBeAskedFor()
    {
        _target.Knows[100] = _target.Knows[100] with { Seasons = [] };
        Assert.False((await Title(Mika)).Value!.Requestable);
        Assert.Equal(RequestError.NotRequestable, (await Create(Mika, 1)).Error);
    }

    [Theory]
    [InlineData(TargetReply.Unavailable)]
    [InlineData(TargetReply.Refused)]
    [InlineData(TargetReply.NotOne)]
    public async Task ATargetThatCantBeAskedIsSaidToBe(TargetReply reply)
    {
        _target.LookupFails = reply;
        Assert.Equal(RequestError.SonarrUnavailable, (await Title(Mika)).Error);
        Assert.Equal(RequestError.SonarrUnavailable, (await Create(Mika, 1)).Error);
        _target.LookupFails = null;
        Assert.True((await Title(Mika)).Value!.Requestable);
    }

    [Fact]
    public async Task TmdbThatCantBeAskedIsSaidToBeAndTheTargetIsntAsked()
    {
        _status = 500;
        Assert.Equal(RequestError.TmdbUnavailable, (await Title(Mika)).Error);
        Assert.Equal(RequestError.TmdbUnavailable, (await Create(Mika, 1)).Error);
        Assert.Empty(_target.Calls);
    }

    [Fact]
    public async Task ParentalControlHoldsForATitleAndForARequest()
    {
        Assert.Equal(RequestError.NotFound, (await Title(Child)).Error);
        Assert.Equal(RequestError.NotFound, (await Create(Child, 1)).Error);
        Assert.Empty(_target.Calls);
        Assert.Empty(_world.Store.All());
        Assert.True((await Create(Mika, 1)).Ok);
    }

    [Fact]
    public async Task ALimitLoweredBetweenATitleAndARequestCounts()
    {
        Assert.True((await Title(Mika)).Ok);
        _world.People.People[Mika] = _world.People.People[Child];
        Assert.Equal(RequestError.NotFound, (await Create(Mika, 1)).Error);
    }

    [Fact]
    public async Task WhatIsWithinALimitCanBeAskedFor()
    {
        _rating = "TV-PG";
        Assert.True((await Create(Child, 1)).Ok);
    }

    [Fact]
    public async Task WhoMayNotAskMakesAndSeesNothing()
    {
        foreach (var (who, error) in new[] { (Guid.Empty, RequestError.NoUser), (Nobody, RequestError.NoUser), (Disabled, RequestError.NoUser), (Guest, RequestError.Guest) })
        {
            Assert.Equal(error, (await Title(who)).Error);
            Assert.Equal(error, (await Create(who, 1)).Error);
            Assert.Equal(error, Desk.Mine(who).Error);
            Assert.Equal(error, Desk.Cancel(who, Guid.NewGuid()).Error);
            Assert.Equal(error, Desk.Queue(who, false, 0, 10).Error);
            Assert.Equal(error, (await Desk.ChoicesAsync(who, CancellationToken.None)).Error);
        }

        Assert.Equal(RequestError.NotAdmin, Desk.Queue(Mika, false, 0, 10).Error);
        Assert.Equal(RequestError.NotAdmin, (await Desk.ChoicesAsync(Mika, CancellationToken.None)).Error);
        _world.Settings = _world.Settings with { Enabled = false };
        Assert.Equal(RequestError.Off, (await Title(Mika)).Error);
        Assert.Equal(RequestError.Off, (await Create(Mika, 1)).Error);
        Assert.Empty(_target.Calls);
    }

    [Theory]
    [InlineData(new[] { 9 })]
    [InlineData(new int[0])]
    [InlineData(null)]
    public async Task SeasonsTheTargetDoesntHaveAreRefused(int[]? seasons) =>
        Assert.Equal(RequestError.BadSeasons, (await Desk.CreateAsync(Mika, 5, seasons, CancellationToken.None)).Error);

    [Fact]
    public async Task ALookupIsKeptAWhileAndOnlyForItsTarget()
    {
        await Title(Mika);
        await Title(Rin);
        await Create(Mika, 1);
        Assert.Single(_target.Calls);
        _config = _config with { Target = Guid.NewGuid() };
        await Title(Mika);
        Assert.Equal(2, _target.Calls.Count);
        _world.Clock.Advance(TimeSpan.FromMinutes(10));
        await Title(Mika);
        Assert.Equal(3, _target.Calls.Count);
    }

    [Fact]
    public async Task ACallerWhoLeavesStopsOnlyTheirOwnWait()
    {
        await Title(Mika);
        _config = _config with { Target = Guid.NewGuid() };
        using var left = new CancellationTokenSource();
        using var answered = new ManualResetEventSlim();

        // The target answers only once the caller has left.
        _target.Before = _ =>
        {
            left.Cancel();
            answered.Wait(TimeSpan.FromSeconds(5));
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Desk.TitleAsync(Mika, 5, "en", left.Token).WaitAsync(TimeSpan.FromSeconds(4)));
        _target.Before = _ => { };
        answered.Set();
        Assert.True((await Title(Rin)).Ok);
        Assert.Equal(2, _target.Calls.Count);
    }

    [Fact]
    public async Task SettingsThatCantBeReadAreSaidToBe()
    {
        var desk = new RequestDesk(new RequestCatalogue(_tmdb, new RequestGate(_world.People), new FakeScale(), () => _world.Settings), _world.Service, _target, () => throw new RequestStoreException("no"), _world.People, _library, _ => null, () => { }, _world.Clock);
        Assert.Equal(RequestError.StoreUnavailable, (await desk.TitleAsync(Mika, 5, "en", CancellationToken.None)).Error);
        Assert.Equal(RequestError.StoreUnavailable, (await desk.CreateAsync(Mika, 5, [1], CancellationToken.None)).Error);
    }

    // --- Names in the reader's language -----------------------------------------------
    [Fact]
    public async Task TheListsNameTheSeriesInTheReadersLanguage()
    {
        await Create(Mika, 1);
        Assert.Equal("Series 100", Desk.Mine(Mika).Value!.Single().Title);
        Assert.Equal("Elfo en TMDB", (await Desk.MineAsync(Mika, "es", CancellationToken.None)).Value!.Single().Title);
        Assert.Equal("Elfo en TMDB", (await Desk.QueueAsync(Admin, false, 0, 10, "es", CancellationToken.None)).Value!.Requests.Single().Title);

        // Without a language, TMDB isn't asked.
        var asked = _server.Heads.Count;
        Assert.Equal("Series 100", (await Desk.MineAsync(Mika, null, CancellationToken.None)).Value!.Single().Title);
        Assert.Equal("Series 100", (await Desk.QueueAsync(Admin, false, 0, 10, null, CancellationToken.None)).Value!.Requests.Single().Title);
        Assert.Equal(asked, _server.Heads.Count);
    }

    [Fact]
    public async Task WhenTmdbCantSayTheNameAskedForStays()
    {
        await Create(Mika, 1);
        _status = 404;
        Assert.Equal("Series 100", (await Desk.MineAsync(Mika, "es", CancellationToken.None)).Value!.Single().Title);
        Assert.Equal("Series 100", (await Desk.QueueAsync(Admin, false, 0, 10, "es", CancellationToken.None)).Value!.Requests.Single().Title);
    }

    [Fact]
    public async Task ASlowTmdbDoesntHoldTheListLong()
    {
        await Create(Mika, 1);
        SpanishTakes = TimeSpan.FromSeconds(7);
        var took = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal("Series 100", (await Desk.MineAsync(Mika, "es", CancellationToken.None)).Value!.Single().Title);
        Assert.InRange(took.Elapsed, RequestCatalogue.NamesWithin - TimeSpan.FromMilliseconds(200), RequestCatalogue.NamesWithin + TimeSpan.FromMilliseconds(800));
    }

    [Fact]
    public async Task RefusalsStayRefusalsInAnyLanguage()
    {
        Assert.Equal(RequestError.Guest, (await Desk.MineAsync(Guest, "es", CancellationToken.None)).Error);
        Assert.Equal(RequestError.NotAdmin, (await Desk.QueueAsync(Mika, false, 0, 10, "es", CancellationToken.None)).Error);
        Assert.Equal(RequestError.BadPage, (await Desk.QueueAsync(Admin, false, -1, 10, "es", CancellationToken.None)).Error);
        Assert.Empty((await Desk.MineAsync(Mika, "es", CancellationToken.None)).Value!);
    }

    // --- What each side sees ---------------------------------------------------------
    [Fact]
    public void ARequesterIsToldFewThingsAndNothingOfTheTarget() =>
        Assert.Equal(
            ["ChangedAt", "CreatedAt", "DeclineReason", "Id", "ItemId", "Seasons", "State", "Title", "TmdbId", "Year"],
            typeof(MyRequest).GetProperties().Select(p => p.Name).Where(n => n != "EqualityContract").Order());

    [Fact]
    public void ADeclinedOneSaysWhyAndWhen()
    {
        var other = _world.Make(Rin);
        _world.Clock.Advance(TimeSpan.FromHours(1));
        _world.Ok(_world.Service.Decline(Admin, other.Id, 1, "why not"));
        var told = Desk.Mine(Rin).Value!.Single();
        Assert.Equal((_world.Clock.Now, "why not", "declined"), (told.ChangedAt, told.DeclineReason, told.State));
    }

    // --- What is there already ----------------------------------------------------------
    [Fact]
    public async Task WhatTheCallerCanSeeIsThereAndCantBeAskedFor()
    {
        var there = _library.Put(100, (1, 1));
        var title = (await Title(Mika)).Value!;
        Assert.Equal((false, there.Id, "TV-MA"), (title.Requestable, title.InLibrary, title.Rating));
        Assert.Empty(title.Seasons);
        Assert.Equal(RequestError.AlreadyAvailable, (await Create(Mika, 1)).Error);
        Assert.Equal(RequestError.AlreadyAvailable, (await Create(Mika, 2)).Error);
        Assert.Empty(_world.Store.All());

        // Also while the target can't be asked.
        _target.LookupFails = TargetReply.Unavailable;
        Assert.Equal(there.Id, (await Title(Mika)).Value!.InLibrary);
    }

    [Fact]
    public async Task WhatTheCallerCantSeeLooksAsIfItWerentThere()
    {
        var before = (await Title(Mika)).Value!;
        var there = _library.Put(100, (1, 1));
        _library.Hide(Mika, there);
        var after = (await Title(Mika)).Value!;
        Assert.Equal(before with { Seasons = [], SeasonDetails = [] }, after with { Seasons = [], SeasonDetails = [] });
        Assert.Equal(before.Seasons, after.Seasons);
        Assert.Equal(before.SeasonDetails, after.SeasonDetails);
        Assert.Equal("pending", (await Create(Mika, 1)).Value!.State);
        Assert.Equal(RequestError.AlreadyAvailable, (await Create(Rin, 1)).Error);
    }

    [Fact]
    public async Task AFolderWithoutEpisodesIsntThere()
    {
        _library.Put(100);
        Assert.True((await Title(Mika)).Value!.Requestable);
        Assert.True((await Create(Mika, 1)).Ok);
    }

    [Fact]
    public async Task WhatIsThereIsStillShownWithTheCallersOwnRequest()
    {
        var made = (await Create(Mika, 1)).Value!;
        _library.Put(100, (1, 1));
        Assert.Equal(made.Id, (await Title(Mika)).Value!.Mine!.Id);
    }

    [Fact]
    public void ARequesterSeesWhatTheyCanSee()
    {
        var mine = _world.Reach(RequestState.Sent);
        _progress[mine.Id] = new RequestProgress(true, 0, 12, false, false, false);
        Assert.Equal(("downloading", null), (Desk.Mine(Mika).Value![0].State, Desk.Mine(Mika).Value![0].ItemId));
        var there = _library.Put(100, (1, 1));
        Assert.Equal(("partly-available", there.Id), (Desk.Mine(Mika).Value![0].State, Desk.Mine(Mika).Value![0].ItemId));
        _world.Service.Complete(mine.Id);
        Assert.Equal(("completed", there.Id), (Desk.Mine(Mika).Value![0].State, Desk.Mine(Mika).Value![0].ItemId));
        _library.Hide(Mika, there);
        Assert.Equal(("approved", null), (Desk.Mine(Mika).Value![0].State, Desk.Mine(Mika).Value![0].ItemId));
    }

    [Fact]
    public void TheLibraryIsAskedOnlyAboutWhatCouldBeThere()
    {
        foreach (var state in Enum.GetValues<RequestState>())
        {
            var test = new RequestDeskTests();
            test._world.Reach(state);
            test.Desk.Mine(Mika);
            Assert.Equal(state is RequestState.Sent or RequestState.Linked or RequestState.Completed ? 1 : 0, test._library.Finds);
            test.Dispose();
        }
    }

    [Fact]
    public void TheQueueSaysWhatIsThereAndWhoSeesIt()
    {
        var request = _world.Make(Mika);
        _progress[request.Id] = new RequestProgress(true, 1, 2, true, true, true);
        QueuedRequest Row() => Desk.Queue(Admin, false, 0, 10).Value!.Requests[0];
        Assert.Equal((false, false, _progress[request.Id]), (Row().InLibrary, Row().RequesterSees, Row().Progress));
        var other = _library.Put(100, (2, 5));
        Assert.Equal((false, false), (Row().InLibrary, Row().RequesterSees));
        var there = _library.Put(100, (1, 1));
        Assert.Equal((true, true), (Row().InLibrary, Row().RequesterSees));
        _library.Hide(Mika, there);
        Assert.Equal((true, false), (Row().InLibrary, Row().RequesterSees));
        _library.Hide(Mika, other);
        Assert.Equal((true, false), (Row().InLibrary, Row().RequesterSees));
    }

    [Fact]
    public async Task LookingIsTold()
    {
        Desk.Mine(Mika);
        Assert.Equal(1, _looked);
        Desk.Queue(Admin, false, 0, 10);
        Assert.Equal(2, _looked);
        Desk.Mine(Guest);
        Desk.Queue(Mika, false, 0, 10);
        Desk.Queue(Admin, false, -1, 10);
        await Title(Mika);
        Assert.Equal(2, _looked);
    }

    [Fact]
    public void AMemberSeesAndTakesBackOnlyTheirOwn()
    {
        var mine = _world.Make(Mika, 1);
        var rins = _world.Make(Rin, 2);
        Assert.Equal([mine.Id], Desk.Mine(Mika).Value!.Select(r => r.Id));
        Assert.Equal(RequestError.NotFound, Desk.Cancel(Mika, rins.Id).Error);
        Assert.Equal("cancelled", Desk.Cancel(Mika, mine.Id).Value!.State);
    }

    [Fact]
    public void TheQueueHasNamesAndPages()
    {
        var requests = Enumerable.Range(1, 5).Select(i => _world.Make(i % 2 == 0 ? Rin : Mika, i)).ToArray();
        _world.Approve(requests[1]);
        var page = Desk.Queue(Admin, false, 1, 2).Value!;
        Assert.Equal(5, page.Total);
        Assert.Equal([requests[1].Id, requests[2].Id], page.Requests.Select(r => r.Id));
        Assert.Equal((RequestState.Approved, 2, "Boss", null, Options), (page.Requests[0].State, page.Requests[0].Revision, page.Requests[0].DecidedByName, page.Requests[0].RequesterName, page.Requests[0].Options));
        Assert.Equal(("Mika", null), (page.Requests[1].RequesterName, page.Requests[1].DecidedByName));
        Assert.Equal((3, 1003, Mika), (page.Requests[1].TvdbId, page.Requests[1].TmdbId, page.Requests[1].RequesterId));
        Assert.Empty(Desk.Queue(Admin, false, 5, 10).Value!.Requests);
    }

    [Fact]
    public void TheClosedOnesAreBythemselvesNewestFirst()
    {
        var first = _world.Make(Mika, 1);
        var second = _world.Make(Mika, 2);
        _world.Make(Mika, 3);
        _world.Clock.Advance(TimeSpan.FromMinutes(1));
        _world.Service.Cancel(Mika, second.Id);
        _world.Clock.Advance(TimeSpan.FromMinutes(1));
        _world.Ok(_world.Service.Decline(Admin, first.Id, 1, "no"));
        var closed = Desk.Queue(Admin, true, 0, 10).Value!;
        Assert.Equal([first.Id, second.Id], closed.Requests.Select(r => r.Id));
        Assert.Equal((2, "no"), (closed.Total, closed.Requests[0].DeclineReason));
        Assert.Equal(1, Desk.Queue(Admin, false, 0, 10).Value!.Total);
    }

    [Theory]
    [InlineData(-1, 10)]
    [InlineData(0, 0)]
    [InlineData(0, -1)]
    [InlineData(0, 101)]
    public void APageThatCantBeIsRefused(int start, int limit) => Assert.Equal(RequestError.BadPage, Desk.Queue(Admin, false, start, limit).Error);

    [Fact]
    public void TheLargestPageIsFine() => Assert.True(Desk.Queue(Admin, false, 0, 100).Ok);

    [Fact]
    public void ADecisionIsShownAsTheQueueShowsIt()
    {
        var request = _world.Make(Mika);
        var seen = Desk.Seen(_world.Service.Approve(Admin, request.Id, 1, Options)).Value!;
        Assert.Equal((RequestState.Approved, 2, "Mika"), (seen.State, seen.Revision, seen.RequesterName));
        Assert.Equal(RequestError.Changed, Desk.Seen(_world.Service.Approve(Admin, request.Id, 1, Options)).Error);
    }

    [Fact]
    public async Task OnlyWhatTheTargetOffersIsApprovedWith()
    {
        var request = _world.Make(Mika);
        async Task<RequestError?> Approve(SendOptions options) =>
            (await Desk.ApproveAsync(Admin, request.Id, _world.Get(request.Id).Revision, options, CancellationToken.None)).Error;
        Assert.Equal(RequestError.BadOptions, await Approve(new SendOptions(99, "/tv", SeriesType.Standard)));
        Assert.Equal(RequestError.BadOptions, await Approve(new SendOptions(4, "/etc", SeriesType.Standard)));
        Assert.Equal(RequestError.BadOptions, await Approve(new SendOptions(4, "/TV", SeriesType.Standard)));
        _target.Choices = new TargetChoices([new(4, "HD")], [new("/tv", true), new("/gone", false)]);
        Assert.Equal(RequestError.BadOptions, await Approve(new SendOptions(4, "/gone", SeriesType.Standard)));
        Assert.Equal(RequestState.Pending, _world.Get(request.Id).State);
        Assert.Null(await Approve(new SendOptions(4, "/tv/", SeriesType.Anime)));
        Assert.Equal(RequestState.Approved, _world.Get(request.Id).State);
    }

    [Fact]
    public async Task ATargetThatCantBeAskedDoesntHoldAnApprovalUp()
    {
        var request = _world.Make(Mika);
        _target.FindFails = TargetReply.Unavailable;
        Assert.Null((await Desk.ApproveAsync(Admin, request.Id, request.Revision, new SendOptions(99, "/anywhere", SeriesType.Standard), CancellationToken.None)).Error);
        Assert.Equal(RequestState.Approved, _world.Get(request.Id).State);
    }

    [Fact]
    public async Task ARetryIsCheckedTooAndWithoutOptionsKeepsItsOwn()
    {
        var failed = _world.Reach(RequestState.Failed);
        Assert.Equal(RequestError.BadOptions, (await Desk.RetryAsync(Admin, failed.Id, failed.Revision, new SendOptions(99, "/tv", SeriesType.Standard), CancellationToken.None)).Error);
        Assert.Equal(RequestState.Failed, _world.Get(failed.Id).State);
        Assert.Null((await Desk.RetryAsync(Admin, failed.Id, failed.Revision, null, CancellationToken.None)).Error);
        Assert.Equal(RequestState.Approved, _world.Get(failed.Id).State);
    }

    [Fact]
    public async Task OnlyAdministratorsGetAsFarAsTheTarget()
    {
        var request = _world.Make(Mika);
        Assert.Equal(RequestError.NotAdmin, (await Desk.ApproveAsync(Mika, request.Id, request.Revision, RequestWorld.Options, CancellationToken.None)).Error);
        Assert.Equal(RequestError.NotAdmin, (await Desk.RetryAsync(Mika, request.Id, request.Revision, RequestWorld.Options, CancellationToken.None)).Error);
        Assert.Equal(RequestError.Guest, (await Desk.ApproveAsync(Guest, request.Id, request.Revision, RequestWorld.Options, CancellationToken.None)).Error);
        Assert.Equal(RequestState.Pending, _world.Get(request.Id).State);
        Assert.Equal(0, _target.ChoicesAsked);
    }

    [Fact]
    public async Task TheChoicesAreTheTargetsOrWhyNot()
    {
        Assert.Equal([new TargetProfile(4, "HD")], (await Desk.ChoicesAsync(Admin, CancellationToken.None)).Value!.Profiles);
        _target.FindFails = TargetReply.Refused;
        Assert.Equal(RequestError.SonarrUnavailable, (await Desk.ChoicesAsync(Admin, CancellationToken.None)).Error);
    }
}
