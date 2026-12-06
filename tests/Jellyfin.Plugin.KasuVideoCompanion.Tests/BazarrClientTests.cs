// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using System.Text;
using Jellyfin.Plugin.KasuVideoCompanion.Requests;
using static Jellyfin.Plugin.KasuVideoCompanion.Tests.RequestWorld;

namespace Jellyfin.Plugin.KasuVideoCompanion.Tests;

/// <summary>Bazarr's client, against a server in memory that answers as Bazarr 1.6.2 does (shortened).</summary>
public sealed class BazarrClientTests : IDisposable
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    private const string Status = "{\"data\":{\"bazarr_version\":\"1.6.2\",\"sonarr_version\":\"4.0.15\",\"python_version\":\"3.12\"}}";
    private const string Languages = "[{\"name\":\"Spanish\",\"code2\":\"es\",\"code3\":\"spa\",\"enabled\":true},"
        + "{\"name\":\"English\",\"code2\":\"en\",\"code3\":\"eng\",\"enabled\":true},"
        + "{\"name\":\"Japanese\",\"code2\":\"ja\",\"code3\":\"jpn\",\"enabled\":false},"
        + "{\"name\":\"Portuguese (Brazil)\",\"code2\":\"pb\",\"code3\":\"pob\",\"enabled\":true}]";

    private readonly List<IDisposable> _used = [];
    private RequestConfig _config = new();

    public void Dispose() => _used.ForEach(u => u.Dispose());

    private BazarrClient Client(FakeServer server, double seconds = 5)
    {
        var client = new BazarrClient(FakeServer.Outside(seconds), FakeServer.Outside(seconds, true));
        _used.Add(client);
        _used.Add(server);
        _config = new RequestConfig { BazarrUrl = server.Address.AbsoluteUri.Replace("/3/", string.Empty, StringComparison.Ordinal) + "/bazarr", BazarrKey = Key };
        return client;
    }

    private BazarrClient Client(Func<string, string> answer, double seconds = 5) => Client(new FakeServer(answer), seconds);

    private static SubtitleRequest Request(string language = "es", bool forced = false, bool hearingImpaired = true) => new()
    {
        Id = Guid.NewGuid(),
        Revision = 1,
        RequesterId = Mika,
        ItemId = Guid.NewGuid(),
        Kind = SubtitleKind.Episode,
        SeriesId = Guid.NewGuid(),
        SeriesName = "Elf",
        TvdbId = 100,
        Title = "S1E2",
        Language = language,
        LanguageName = "Spanish",
        Forced = forced,
        HearingImpaired = hearingImpaired,
        State = SubtitleState.Searching,
        CreatedAt = DateTime.UnixEpoch,
        ChangedAt = DateTime.UnixEpoch,
        Episodes = [],
    };

    private Task<SubtitleSearch> Search(string raw) => Client(_ => raw).SearchAsync(_config, 3, 7, Request(), CancellationToken.None);

    // --- Asking ---------------------------------------------------------------------
    [Fact]
    public async Task TheKeyIsInAHeaderAndNeverInTheAddress()
    {
        var server = new FakeServer(h => h.StartsWith("PATCH", StringComparison.Ordinal) ? FakeServer.Raw("text/plain", string.Empty, 204) : FakeServer.Json(h.Contains("languages", StringComparison.Ordinal) ? Languages : Status));
        var client = Client(server);
        await client.LanguagesAsync(_config, CancellationToken.None);
        await client.CheckAsync(_config.BazarrUrl!, Key, CancellationToken.None);
        await client.SearchAsync(_config, 3, 7, Request(forced: true, hearingImpaired: false), CancellationToken.None);
        Assert.Equal(
            ["/bazarr/api/system/languages", "/bazarr/api/system/status", "/bazarr/api/episodes/subtitles?seriesid=3&episodeid=7&language=es&forced=true&hi=false"],
            server.Paths);
        Assert.Equal(["GET", "GET", "PATCH"], server.Heads.Select(h => h.Split(' ')[0]));
        Assert.All(server.Heads, h =>
        {
            Assert.Contains($"X-API-KEY: {Key}\r\n", h, StringComparison.Ordinal);
            Assert.DoesNotContain(Key, h.Split("\r\n")[0], StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task WithoutAnAddressOrAKeyNothingIsAsked()
    {
        var server = new FakeServer(_ => FakeServer.Json(Languages));
        var client = Client(server);
        foreach (var config in new[] { _config with { BazarrUrl = null }, _config with { BazarrKey = null } })
        {
            Assert.Equal(TargetReply.Unavailable, (await client.LanguagesAsync(config, CancellationToken.None)).Reply);
            Assert.Equal(SubtitleSearch.Unavailable, await client.SearchAsync(config, 3, 7, Request(), CancellationToken.None));
        }

        Assert.Empty(server.Heads);
    }

    [Theory]
    [InlineData("ES")]
    [InlineData("e")]
    [InlineData("es&hi=true")]
    [InlineData("es\r\nX: 1")]
    [InlineData("toolonglanguage")]
    public async Task ALanguageThatCantBeOneIsNeverSent(string language)
    {
        var server = new FakeServer(_ => FakeServer.Raw("text/plain", string.Empty, 204));
        Assert.Equal(SubtitleSearch.Unavailable, await Client(server).SearchAsync(_config, 3, 7, Request(language), CancellationToken.None));
        Assert.Empty(server.Heads);
    }

    [Fact]
    public async Task NoRedirectIsFollowed()
    {
        using var elsewhere = new FakeServer(_ => FakeServer.Json(Status));
        var client = Client(_ => FakeServer.Json("[]", 302, $"Location: {elsewhere.Address}\r\n"));
        Assert.Equal(TargetReply.Unavailable, (await client.LanguagesAsync(_config, CancellationToken.None)).Reply);
        Assert.Equal(SubtitleSearch.Unavailable, await client.SearchAsync(_config, 3, 7, Request(), CancellationToken.None));
        Assert.Equal(TargetReply.Unavailable, await client.CheckAsync(_config.BazarrUrl!, Key, CancellationToken.None));
        Assert.Empty(elsewhere.Heads);
    }

    // --- Languages ------------------------------------------------------------------------
    [Fact]
    public async Task OnlyTheEnabledLanguagesAreOfferedByName()
    {
        var answer = await Client(_ => FakeServer.Json(Languages)).LanguagesAsync(_config, CancellationToken.None);
        Assert.Equal(TargetReply.Ok, answer.Reply);
        Assert.Equal([new SubtitleLanguage("en", "English"), new SubtitleLanguage("pb", "Portuguese (Brazil)"), new SubtitleLanguage("es", "Spanish")], answer.Value);
    }

    [Fact]
    public async Task AFreshBazarrOffersNone() =>
        Assert.Empty((await Client(_ => FakeServer.Json(Languages.Replace("true", "false", StringComparison.Ordinal))).LanguagesAsync(_config, CancellationToken.None)).Value!);

    [Fact]
    public async Task ALanguageThatCantBeReadIsLeftOut()
    {
        var body = "[{\"name\":\"Spanish\",\"code2\":\"es\",\"enabled\":true},{\"name\":\"A\",\"code2\":\"ES\",\"enabled\":true},{\"name\":\"B\",\"code2\":\"x&y\",\"enabled\":true},"
            + "{\"code2\":\"fr\",\"enabled\":true},{\"name\":\"   \",\"code2\":\"de\",\"enabled\":true},{\"name\":\"C\",\"code2\":12,\"enabled\":true},{\"name\":\"D\",\"code2\":\"it\",\"enabled\":\"true\"},"
            + "{\"name\":\"Spanish again\",\"code2\":\"es\",\"enabled\":true},null,1,{\"name\":\"Kor\\u202Eean\\u0000\",\"code2\":\"ko\",\"enabled\":true}]";
        var answer = await Client(_ => FakeServer.Json(body)).LanguagesAsync(_config, CancellationToken.None);
        Assert.Equal([new SubtitleLanguage("ko", "Korean"), new SubtitleLanguage("es", "Spanish")], answer.Value);
    }

    [Theory]
    [InlineData("{\"data\":[]}", 200, TargetReply.Unavailable)]
    [InlineData("null", 200, TargetReply.Unavailable)]
    [InlineData("[]", 500, TargetReply.Unavailable)]
    [InlineData("{}", 401, TargetReply.Refused)]
    [InlineData("{}", 403, TargetReply.Refused)]
    public async Task LanguagesThatCantBeHadAreNone(string body, int status, TargetReply reply)
    {
        var answer = await Client(_ => FakeServer.Json(body, status)).LanguagesAsync(_config, CancellationToken.None);
        Assert.Equal((reply, null), (answer.Reply, answer.Value));
    }

    [Fact]
    public async Task AWebPageIsNoListOfLanguages() =>
        Assert.Equal(TargetReply.Unavailable, (await Client(_ => FakeServer.Raw("text/html", "[]")).LanguagesAsync(_config, CancellationToken.None)).Reply);

    // --- Searching ---------------------------------------------------------------------------
    [Theory]
    [InlineData(204, SubtitleSearch.Found)]
    [InlineData(200, SubtitleSearch.Found)]
    [InlineData(500, SubtitleSearch.Nothing)]
    [InlineData(404, SubtitleSearch.NotThere)]
    [InlineData(401, SubtitleSearch.Refused)]
    [InlineData(403, SubtitleSearch.Refused)]
    [InlineData(409, SubtitleSearch.CantSave)]
    [InlineData(400, SubtitleSearch.Unavailable)]
    [InlineData(502, SubtitleSearch.Unavailable)]
    [InlineData(302, SubtitleSearch.Unavailable)]
    public async Task EachAnswerToASearchMeansWhatItMeans(int status, SubtitleSearch search)
    {
        // Bazarr's own words (its providers' errors) are never what decides. A 204 has none.
        Assert.Equal(search, await Search(FakeServer.Raw("text/plain", status == 204 ? string.Empty : "Traceback: KeyError", status)));
        if (status != 204)
        {
            Assert.Equal(search, await Search(FakeServer.Json("{\"message\":\"No subtitles found\"}", status)));
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: 500\r\n\r\n{")]
    public async Task ASearchWithoutAnAnswerIsUnavailableAndNotSentAgain(string raw)
    {
        var server = new FakeServer(h => h.StartsWith("PATCH", StringComparison.Ordinal) ? raw : FakeServer.Json(Languages));
        var client = Client(server);

        // After a question, so that there may be a connection to use again.
        await client.LanguagesAsync(_config, CancellationToken.None);
        Assert.Equal(SubtitleSearch.Unavailable, await client.SearchAsync(_config, 3, 7, Request(), CancellationToken.None));
        await Task.Delay(100);
        Assert.Single(server.Heads, h => h.StartsWith("PATCH", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ASearchUsesNoConnectionAgain()
    {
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
            Assert.Equal(SubtitleSearch.Nothing, await client.SearchAsync(_config, 3, 7, Request(), CancellationToken.None));
        }

        Assert.Equal(3, connections);
    }

    [Fact]
    public void ASearchIsWaitedForTwoMinutes() => Assert.Equal(TimeSpan.FromSeconds(120), BazarrClient.SearchTimeout);

    [Fact]
    public async Task ASlowSearchIsUnavailable() =>
        Assert.Equal(SubtitleSearch.Unavailable, await Client(new FakeServer((_, _, stop) => Task.Delay(8000, stop)), 0.3).SearchAsync(_config, 3, 7, Request(), CancellationToken.None));

    [Fact]
    public async Task ASearchThatIsStoppedThrows()
    {
        using var stop = new CancellationTokenSource(100);
        var client = Client(new FakeServer((_, _, halt) => Task.Delay(8000, halt)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.SearchAsync(_config, 3, 7, Request(), stop.Token));
    }

    // --- The check ---------------------------------------------------------------------------
    [Theory]
    [InlineData(200, "application/json", Status, TargetReply.Ok)]
    [InlineData(401, "application/json", "{\"message\":\"Unauthorized\"}", TargetReply.Refused)]
    [InlineData(401, "text/html", "no", TargetReply.Refused)]
    [InlineData(403, "text/html", "no", TargetReply.Refused)]
    [InlineData(200, "application/json", "{\"appName\":\"Sonarr\",\"version\":\"4.0.0\"}", TargetReply.NotOne)]
    [InlineData(200, "application/json", "{\"data\":{\"bazarr_version\":\"\"}}", TargetReply.NotOne)]
    [InlineData(200, "application/json", "{\"data\":{\"bazarr_version\":1}}", TargetReply.NotOne)]
    [InlineData(200, "application/json", "[]", TargetReply.NotOne)]
    [InlineData(404, "text/html", "Not Found", TargetReply.NotOne)]
    [InlineData(500, "application/json", "{}", TargetReply.Unavailable)]
    [InlineData(200, "text/html", "<html>Bazarr</html>", TargetReply.Unavailable)]
    [InlineData(502, "text/html", "Bad gateway", TargetReply.Unavailable)]
    public async Task TheCheckSaysWhatAnswers(int status, string type, string body, TargetReply reply) =>
        Assert.Equal(reply, await Client(_ => FakeServer.Raw(type, body, status)).CheckAsync(_config.BazarrUrl!, Key, CancellationToken.None));

    [Fact]
    public async Task ACheckOfNobodyIsUnavailable()
    {
        var gone = new FakeServer(_ => FakeServer.Json(Status));
        var client = Client(gone);
        gone.Dispose();
        Assert.Equal(TargetReply.Unavailable, await client.CheckAsync(_config.BazarrUrl!, Key, CancellationToken.None));
    }
}
