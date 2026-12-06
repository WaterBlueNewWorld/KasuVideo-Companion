// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using Jellyfin.Plugin.KasuVideoCompanion.Requests;

namespace Jellyfin.Plugin.KasuVideoCompanion.Tests;

/// <summary>What reports ask of Sonarr, and what is made of its answers.</summary>
public sealed class SonarrReportTests : IDisposable
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    private const string Show = "{\"id\":3,\"tvdbId\":100,\"title\":\"Elf\",\"seasons\":[{\"seasonNumber\":2,\"monitored\":false,\"statistics\":{\"nextAiring\":\"2027-01-01T00:00:00Z\"}},{\"seasonNumber\":1,\"monitored\":true,\"statistics\":{}}]}";
    private readonly List<IDisposable> _used = [];
    private RequestConfig _config = new();
    private FakeServer? _server;

    public void Dispose() => _used.ForEach(u => u.Dispose());

    private SonarrClient Client(Func<string, string> answer)
    {
        _server = new FakeServer(answer);
        var client = new SonarrClient(FakeServer.Outside(5), FakeServer.Outside(5, true));
        _used.Add(client);
        _used.Add(_server);
        _config = new RequestConfig { SonarrUrl = _server.Address.AbsoluteUri.Replace("/3/", string.Empty, StringComparison.Ordinal) + "/base", SonarrKey = Key };
        return client;
    }

    private string Sent => _server!.Heads.Last();

    [Fact]
    public async Task AShowIsItsSeasonsInOrder()
    {
        var show = (await Client(_ => FakeServer.Json("[" + Show + "]")).ShowAsync(_config, 100, CancellationToken.None)).Value!;
        Assert.Equal((3, "Elf"), (show.Id, show.Title));
        Assert.Equal([new TargetShowSeason(1, true, false), new TargetShowSeason(2, false, true)], show.Seasons);
        Assert.StartsWith("GET /base/api/v3/series?tvdbId=100 ", Sent, StringComparison.Ordinal);
        Assert.Contains("X-Api-Key: " + Key, Sent, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task NothingToAirIsNothingToCome()
    {
        const string body = "[{\"id\":3,\"tvdbId\":100,\"title\":\"Elf\",\"seasons\":[{\"seasonNumber\":1,\"monitored\":true,\"statistics\":{\"nextAiring\":null}},{\"seasonNumber\":2,\"monitored\":true,\"statistics\":{\"nextAiring\":5}}]}]";
        var show = (await Client(_ => FakeServer.Json(body)).ShowAsync(_config, 100, CancellationToken.None)).Value!;
        Assert.Equal([false, false], show.Seasons.Select(x => x.MoreToCome));
    }

    [Theory]
    [InlineData("[]", TargetReply.None)]
    [InlineData("[{\"id\":3,\"tvdbId\":999,\"title\":\"Other\",\"seasons\":[]}]", TargetReply.None)]
    [InlineData("[{\"id\":0,\"tvdbId\":100,\"title\":\"Elf\",\"seasons\":[]}]", TargetReply.Unavailable)]
    [InlineData("[{\"id\":3,\"tvdbId\":100,\"title\":\"Elf\"}]", TargetReply.Unavailable)]
    [InlineData("[{\"id\":3,\"tvdbId\":100,\"title\":\"Elf\",\"seasons\":[{\"seasonNumber\":-1,\"monitored\":true}]}]", TargetReply.Unavailable)]
    [InlineData("[{\"id\":3,\"tvdbId\":100,\"title\":\"Elf\",\"seasons\":[{\"seasonNumber\":1}]}]", TargetReply.Unavailable)]
    [InlineData("{}", TargetReply.Unavailable)]
    public async Task AShowThatCantBeReadIsntOne(string body, TargetReply reply) =>
        Assert.Equal(reply, (await Client(_ => FakeServer.Json(body)).ShowAsync(_config, 100, CancellationToken.None)).Reply);

    [Theory]
    [InlineData(401, TargetReply.Refused)]
    [InlineData(500, TargetReply.Unavailable)]
    public async Task ARefusalIsSaid(int status, TargetReply reply) =>
        Assert.Equal(reply, (await Client(_ => FakeServer.Json("{}", status)).ShowAsync(_config, 100, CancellationToken.None)).Reply);

    [Fact]
    public async Task ASeasonsEpisodesAreOnlyItsOwn()
    {
        const string body = "[" +
            "{\"id\":12,\"seriesId\":3,\"seasonNumber\":1,\"episodeNumber\":2,\"monitored\":true,\"hasFile\":true,\"episodeFileId\":102,\"airDateUtc\":\"2026-01-02T00:00:00Z\",\"title\":\"  The\\nSecond \"}," +
            "{\"id\":11,\"seriesId\":3,\"seasonNumber\":1,\"episodeNumber\":1,\"monitored\":false,\"hasFile\":false,\"episodeFileId\":0}," +
            "{\"id\":13,\"seriesId\":3,\"seasonNumber\":2,\"episodeNumber\":1,\"monitored\":true,\"hasFile\":false}," +
            "{\"id\":14,\"seriesId\":4,\"seasonNumber\":1,\"episodeNumber\":3,\"monitored\":true,\"hasFile\":false}," +
            "{\"id\":0,\"seriesId\":3,\"seasonNumber\":1,\"episodeNumber\":4,\"monitored\":true}," +
            "{\"id\":15,\"seriesId\":3,\"seasonNumber\":1,\"episodeNumber\":5,\"hasFile\":true,\"episodeFileId\":105}," +
            "{\"id\":16,\"seriesId\":3,\"seasonNumber\":1,\"episodeNumber\":6,\"monitored\":true,\"hasFile\":false,\"episodeFileId\":106}]";
        var episodes = (await Client(_ => FakeServer.Json(body)).EpisodesAsync(_config, 3, 1, CancellationToken.None)).Value!;
        Assert.Equal(
            [new TargetEpisode(11, 1, false, null, null), new TargetEpisode(12, 2, true, 102, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc), "The Second"), new TargetEpisode(16, 6, true, null, null)],
            episodes);
        Assert.StartsWith("GET /base/api/v3/episode?seriesId=3&seasonNumber=1 ", Sent, StringComparison.Ordinal);
        Assert.Equal(DateTimeKind.Utc, episodes[1].AirsAt!.Value.Kind);
    }

    [Fact]
    public async Task AFileSaysItsQualityAndLanguages()
    {
        const string body = "{\"id\":102,\"size\":123456,\"quality\":{\"quality\":{\"name\":\"HDTV-720p\"}},\"languages\":[{\"name\":\"Japanese\"},{\"name\":\"Japanese\"},{\"name\":\"\\u202EEnglish\"}],\"mediaInfo\":{\"audioLanguages\":\"jpn/eng\",\"subtitles\":\" eng / spa / \"}}";
        var file = (await Client(_ => FakeServer.Json(body)).FileAsync(_config, 102, CancellationToken.None)).Value!;
        Assert.Equal((102, "HDTV-720p", 123456L), (file.Id, file.Quality, file.Size));
        Assert.Equal(["Japanese", "English"], file.Languages);
        Assert.Equal(["jpn", "eng"], file.Audio);
        Assert.Equal(["eng", "spa"], file.Subtitles);
        Assert.StartsWith("GET /base/api/v3/episodefile/102 ", Sent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFileWithLittleSaidIsStillOne()
    {
        var file = (await Client(_ => FakeServer.Json("{\"id\":102}")).FileAsync(_config, 102, CancellationToken.None)).Value!;
        Assert.Equal(("Unknown", 0L), (file.Quality, file.Size));
        Assert.Empty(file.Languages);
        Assert.Empty(file.Audio);
    }

    [Theory]
    [InlineData("{\"id\":103}", 200, TargetReply.Unavailable)]
    [InlineData("{}", 404, TargetReply.None)]
    [InlineData("[]", 200, TargetReply.Unavailable)]
    public async Task AnotherFileIsntThatOne(string body, int status, TargetReply reply) =>
        Assert.Equal(reply, (await Client(_ => FakeServer.Json(body, status)).FileAsync(_config, 102, CancellationToken.None)).Reply);

    [Fact]
    public async Task ASearchNamesItsEpisodes()
    {
        Assert.Equal(TargetReply.Ok, await Client(_ => FakeServer.Json("{\"id\":1}", 201)).SearchAsync(_config, [12, 13], CancellationToken.None));
        Assert.StartsWith("POST /base/api/v3/command ", Sent, StringComparison.Ordinal);
        Assert.EndsWith("{\"name\":\"EpisodeSearch\",\"episodeIds\":[12,13]}", Sent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MonitoringNamesOnlyThatSeasonThenItsEpisodes()
    {
        var client = Client(_ => FakeServer.Json("{}", 202));
        Assert.Equal(TargetReply.Ok, await client.MonitorAsync(_config, 3, 2, [21, 22], CancellationToken.None));
        var heads = _server!.Heads.ToArray();
        Assert.Equal(2, heads.Length);
        Assert.StartsWith("POST /base/api/v3/seasonpass ", heads[0], StringComparison.Ordinal);
        Assert.EndsWith("{\"series\":[{\"id\":3,\"seasons\":[{\"seasonNumber\":2,\"monitored\":true}]}]}", heads[0], StringComparison.Ordinal);
        Assert.StartsWith("PUT /base/api/v3/episode/monitor ", heads[1], StringComparison.Ordinal);
        Assert.EndsWith("{\"episodeIds\":[21,22],\"monitored\":true}", heads[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task MonitoringEpisodesNamesThemAndNothingElse()
    {
        var client = Client(_ => FakeServer.Json("{}", 202));
        Assert.Equal(TargetReply.Ok, await client.MonitorEpisodesAsync(_config, [13, 15], CancellationToken.None));
        var head = Assert.Single(_server!.Heads);
        Assert.StartsWith("PUT /base/api/v3/episode/monitor ", head, StringComparison.Ordinal);
        Assert.EndsWith("{\"episodeIds\":[13,15],\"monitored\":true}", head, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ASeasonPassThatFailsGoesNoFurther()
    {
        var client = Client(_ => FakeServer.Json("{}", 500));
        Assert.Equal(TargetReply.Unavailable, await client.MonitorAsync(_config, 3, 2, [21], CancellationToken.None));
        Assert.Single(_server!.Heads);
    }

    [Fact]
    public async Task ASeasonWithoutEpisodesIsOnlyPassed()
    {
        var client = Client(_ => FakeServer.Json("{}", 202));
        Assert.Equal(TargetReply.Ok, await client.MonitorAsync(_config, 3, 4, [], CancellationToken.None));
        Assert.Single(_server!.Heads);
    }

    [Theory]
    [InlineData(200, TargetReply.Ok)]
    [InlineData(404, TargetReply.None)]
    [InlineData(400, TargetReply.NotOne)]
    [InlineData(401, TargetReply.Refused)]
    [InlineData(503, TargetReply.Unavailable)]
    public async Task DeletingAFile(int status, TargetReply reply)
    {
        Assert.Equal(reply, await Client(_ => FakeServer.Json("{}", status)).DeleteFileAsync(_config, 102, CancellationToken.None));
        Assert.StartsWith("DELETE /base/api/v3/episodefile/102 ", Sent, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(200, TargetReply.Ok)]
    [InlineData(202, TargetReply.Ok)]
    [InlineData(204, TargetReply.Ok)]
    [InlineData(404, TargetReply.None)]
    [InlineData(409, TargetReply.NotOne)]
    [InlineData(401, TargetReply.Refused)]
    [InlineData(503, TargetReply.Unavailable)]
    public async Task AnAnswerSaidToBeJsonWithNothingInItIsStillOne(int status, TargetReply reply)
    {
        // Its status says what happened, as with JSON in it.
        var empty = $"HTTP/1.1 {status} X\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
        Assert.Equal(reply, await Client(_ => empty).DeleteFileAsync(_config, 102, CancellationToken.None));
        if (status / 100 == 2)
        {
            Assert.Equal(reply, await Client(_ => empty).SearchAsync(_config, [12], CancellationToken.None));
            Assert.Equal(reply, await Client(_ => empty).MonitorEpisodesAsync(_config, [12], CancellationToken.None));
            Assert.Equal(reply, await Client(_ => empty).MonitorAsync(_config, 3, 1, [12], CancellationToken.None));
            Assert.Equal(2, _server!.Heads.Count);
        }
    }

    [Fact]
    public async Task A404ElsewhereIsntGone() =>
        Assert.Equal(TargetReply.Unavailable, await Client(_ => FakeServer.Json("{}", 404)).SearchAsync(_config, [1], CancellationToken.None));

    [Fact]
    public async Task WithoutAnAddressNothingIsSent()
    {
        var client = Client(_ => FakeServer.Json("{}", 201));
        var none = new RequestConfig();
        Assert.Equal(TargetReply.Unavailable, await client.SearchAsync(none, [1], CancellationToken.None));
        Assert.Equal(TargetReply.Unavailable, await client.DeleteFileAsync(none, 1, CancellationToken.None));
        Assert.Equal(TargetReply.Unavailable, (await client.ShowAsync(none, 100, CancellationToken.None)).Reply);
        Assert.Empty(_server!.Heads);
    }

    [Fact]
    public async Task ARedirectIsNotFollowedWithTheKey()
    {
        var client = Client(_ => FakeServer.Json("{}", 302, "Location: http://elsewhere.test/x\r\n"));
        Assert.NotEqual(TargetReply.Ok, await client.DeleteFileAsync(_config, 102, CancellationToken.None));
        Assert.Single(_server!.Heads);
    }
}
