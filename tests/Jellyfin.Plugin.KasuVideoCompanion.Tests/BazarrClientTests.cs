// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using System.Globalization;
using System.Text;
using System.Text.Json;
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

    /// <summary>Bazarr 1.6.2's answer to a search, as it was captured: it queued it, and says so in JSON with nothing in it.</summary>
    private const string Queued = "HTTP/1.1 204 NO CONTENT\r\nContent-Type: application/json\r\nConnection: close\r\n\r\n";

    private readonly List<IDisposable> _used = [];
    private readonly FakeClock _clock = new();
    private RequestConfig _config = new();

    public void Dispose() => _used.ForEach(u => u.Dispose());

    private DateTimeOffset Now => _clock.GetUtcNow();

    private BazarrClient Client(FakeServer server, double seconds = 5)
    {
        // Looked at again at once: the tests' clock says when time is up.
        var client = new BazarrClient(FakeServer.Outside(seconds), FakeServer.Outside(seconds, true), _clock, TimeSpan.Zero);
        _used.Add(client);
        _used.Add(server);
        _config = new RequestConfig { BazarrUrl = server.Address.AbsoluteUri.Replace("/3/", string.Empty, StringComparison.Ordinal) + "/bazarr", BazarrKey = Key };
        return client;
    }

    private BazarrClient Client(Func<string, string> answer, double seconds = 5) => Client(new FakeServer(answer), seconds);

    private static SubtitleRequest Request(string language = "es", bool forced = false, bool hearingImpaired = false) => new()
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

    private static string Bool(bool value) => value ? "true" : "false";

    /// <summary>Bazarr's episode 7 (Sonarr's), S01E02 of Sonarr's series 3, with these subtitles.</summary>
    private static string Episode(IEnumerable<string> subtitles, int series = 3, string numbers = "\"season\":1,\"episode\":2") =>
        "{\"data\":[{\"audio_language\":[{\"name\":\"Japanese\",\"code2\":\"ja\",\"code3\":\"jpn\"}]," + numbers + ","
        + "\"missing_subtitles\":[{\"name\":\"Spanish\",\"code2\":\"es\",\"code3\":\"spa\",\"forced\":false,\"hi\":false}],\"monitored\":true,"
        + "\"path\":\"/tv/Elf/Season 01/Elf - S01E02.mkv\",\"sonarrEpisodeId\":7,\"sonarrSeriesId\":" + series.ToString(CultureInfo.InvariantCulture) + ","
        + "\"subtitles\":[" + string.Join(",", subtitles) + "],\"title\":\"The second\",\"sceneName\":null}]}";

    /// <summary>Subtitles inside the video, as Bazarr lists them: no path, a track.</summary>
    private static string Track(string code, bool forced = false, bool hi = false) =>
        "{\"name\":\"X\",\"code2\":\"" + code + "\",\"code3\":\"xxx\",\"path\":null,\"forced\":" + Bool(forced) + ",\"hi\":" + Bool(hi) + ",\"file_size\":null,\"embedded_track_id\":4,\"id\":2}";

    /// <summary>Subtitles in a file beside the video, as Bazarr lists them: a path, no track.</summary>
    private static string File(string code, bool forced = false, bool hi = false) =>
        "{\"name\":\"X\",\"code2\":\"" + code + "\",\"code3\":\"xxx\",\"path\":\"/tv/Elf/Season 01/Elf - S01E02." + code + (hi ? ".hi" : string.Empty) + (forced ? ".forced" : string.Empty)
        + ".srt\",\"forced\":" + Bool(forced) + ",\"hi\":" + Bool(hi) + ",\"file_size\":2345,\"embedded_track_id\":null,\"id\":9}";

    /// <summary>A job, as Bazarr lists it; its time is when it last changed state.</summary>
    private static string Job(int id, string name, string status, DateTimeOffset at) =>
        "{\"job_id\":" + id.ToString(CultureInfo.InvariantCulture) + ",\"job_name\":" + JsonSerializer.Serialize(name) + ",\"status\":\"" + status + "\","
        + "\"last_run_time\":\"" + at.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffffzzz", CultureInfo.InvariantCulture) + "\","
        + "\"is_progress\":false,\"is_signalr\":false,\"progress_value\":1,\"progress_max\":1,\"progress_message\":\"No subtitles found\"}";

    /// <summary>The name Bazarr 1.6.2 gives a search once it runs (or, with <c>Searched</c>, once it found something).</summary>
    private static string Searching(string label = "ES", string episode = "S01E02", string word = "Searching") => $"{word} {label} for Elf - {episode} - The second";

    /// <summary>What was asked, in order: the episode, the search, the jobs, or another path.</summary>
    private static string[] Asked(FakeServer server) => server.Heads.Select(h => h.Split(' ') switch
    {
        ["PATCH", ..] => "search",
        [_, var path, ..] when path.Contains("/api/system/jobs", StringComparison.Ordinal) => "jobs",
        [_, var path, ..] when path.Contains("/api/episodes?", StringComparison.Ordinal) => "episode",
        [_, var path, ..] => path,
        _ => "?",
    }).ToArray();

    private async Task<(SubtitleSearch Search, FakeServer Server, Bazarr Bazarr)> SearchAsync(Action<Bazarr> setUp, SubtitleRequest? request = null)
    {
        var bazarr = new Bazarr();
        setUp(bazarr);
        var server = new FakeServer(bazarr.Answer);

        // A search that would be followed for ever (the tests' clock stands still) fails instead.
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var search = await Client(server).SearchAsync(_config, 3, 7, request ?? Request(), limit.Token);
        return (search, server, bazarr);
    }

    // --- Asking ---------------------------------------------------------------------
    [Fact]
    public async Task TheKeyIsInAHeaderAndNeverInTheAddress()
    {
        var bazarr = new Bazarr();
        bazarr.Jobs.Add(Job(9, Searching("ES:FORCED"), "completed", Now));
        var server = new FakeServer(bazarr.Answer);
        var client = Client(server);
        await client.LanguagesAsync(_config, CancellationToken.None);
        await client.CheckAsync(_config.BazarrUrl!, Key, CancellationToken.None);
        await client.SearchAsync(_config, 3, 7, Request(forced: true, hearingImpaired: false), CancellationToken.None);
        Assert.Equal(
            [
                "/bazarr/api/system/languages", "/bazarr/api/system/status", "/bazarr/api/episodes?episodeid[]=7",
                "/bazarr/api/episodes/subtitles?seriesid=3&episodeid=7&language=es&forced=true&hi=false", "/bazarr/api/system/jobs", "/bazarr/api/episodes?episodeid[]=7",
            ],
            server.Paths);
        Assert.Equal(["GET", "GET", "GET", "PATCH", "GET", "GET"], server.Heads.Select(h => h.Split(' ')[0]));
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
        var server = new FakeServer(new Bazarr().Answer);
        Assert.Equal(SubtitleSearch.Unavailable, await Client(server).SearchAsync(_config, 3, 7, Request(language), CancellationToken.None));
        Assert.Empty(server.Heads);
    }

    [Fact]
    public async Task NoRedirectIsFollowed()
    {
        using var elsewhere = new FakeServer(_ => FakeServer.Json(Status));
        var redirect = FakeServer.Json("[]", 302, $"Location: {elsewhere.Address}\r\n");
        var client = Client(_ => redirect);
        Assert.Equal(TargetReply.Unavailable, (await client.LanguagesAsync(_config, CancellationToken.None)).Reply);
        Assert.Equal(SubtitleSearch.Unavailable, await client.SearchAsync(_config, 3, 7, Request(), CancellationToken.None));
        Assert.Equal(TargetReply.Unavailable, await client.CheckAsync(_config.BazarrUrl!, Key, CancellationToken.None));

        // The search itself, sent elsewhere.
        var (search, _, _) = await SearchAsync(b => b.Search = redirect);
        Assert.Equal(SubtitleSearch.Unavailable, search);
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

    // --- Before searching: what Bazarr has already ----------------------------------------
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public async Task SubtitlesItHasAlreadyAreFoundWithoutASearch(bool inAFile, bool forced, bool hi)
    {
        // As asked for, in a track inside the video or in a file: nothing to look for.
        var subtitles = inAFile ? File("es", forced, hi) : Track("es", forced, hi);
        var (search, server, _) = await SearchAsync(b => b.Subtitles.Add(subtitles), Request(forced: forced, hearingImpaired: hi));
        Assert.Equal(SubtitleSearch.Found, search);
        Assert.Equal(["episode"], Asked(server));
    }

    [Theory]
    [InlineData("{\"name\":\"English\",\"code2\":\"en\",\"path\":null,\"forced\":false,\"hi\":false,\"embedded_track_id\":4}", false, false)]
    [InlineData("{\"name\":\"Spanish\",\"code2\":\"es\",\"path\":null,\"forced\":true,\"hi\":false,\"embedded_track_id\":4}", false, false)]
    [InlineData("{\"name\":\"Spanish\",\"code2\":\"es\",\"path\":\"/tv/a.es.hi.srt\",\"forced\":false,\"hi\":true,\"embedded_track_id\":null}", false, false)]
    [InlineData("{\"name\":\"Spanish\",\"code2\":\"es\",\"path\":\"/tv/a.es.srt\",\"forced\":false,\"hi\":false,\"embedded_track_id\":null}", false, true)]
    [InlineData("{\"name\":\"Spanish\",\"code2\":\"es\",\"path\":\"/tv/a.es.srt\",\"forced\":false,\"hi\":false,\"embedded_track_id\":null}", true, false)]
    [InlineData("{\"name\":\"Spanish\",\"code2\":\"es\",\"path\":null,\"forced\":\"no\",\"hi\":false,\"embedded_track_id\":4}", false, false)]
    [InlineData("{\"name\":\"Spanish\",\"code2\":\"ES\",\"path\":null,\"forced\":false,\"hi\":false,\"embedded_track_id\":4}", false, false)]
    [InlineData("{\"name\":\"Spanish\",\"path\":null,\"forced\":false,\"hi\":false,\"embedded_track_id\":4}", false, false)]
    [InlineData("null", false, false)]
    public async Task OtherSubtitlesLeaveSomethingToLookFor(string subtitles, bool forced, bool hi)
    {
        var (search, server, _) = await SearchAsync(
            b =>
            {
                b.Subtitles.Add(subtitles);
                b.Jobs.AddRange(new[] { "ES", "ES:FORCED", "ES:HI" }.Select((label, i) => Job(i + 1, Searching(label), "completed", Now)));
            },
            Request(forced: forced, hearingImpaired: hi));
        Assert.Equal(SubtitleSearch.Nothing, search);
        Assert.Equal(["episode", "search", "jobs", "episode"], Asked(server));
    }

    [Theory]
    [InlineData("{\"data\":[]}", 200, SubtitleSearch.NotThere)]
    [InlineData("{\"data\":[{\"sonarrEpisodeId\":8,\"sonarrSeriesId\":3,\"season\":1,\"episode\":3,\"subtitles\":[]}]}", 200, SubtitleSearch.NotThere)]
    [InlineData("{\"data\":[{\"sonarrEpisodeId\":7,\"sonarrSeriesId\":4,\"season\":1,\"episode\":2,\"subtitles\":[]}]}", 200, SubtitleSearch.NotThere)]
    [InlineData("{}", 401, SubtitleSearch.Refused)]
    [InlineData("{}", 403, SubtitleSearch.Refused)]
    [InlineData("{}", 500, SubtitleSearch.Unavailable)]
    [InlineData("\"Series or Episode ID not provided\"", 404, SubtitleSearch.Unavailable)]
    [InlineData("{\"data\":{}}", 200, SubtitleSearch.Unavailable)]
    [InlineData("[]", 200, SubtitleSearch.Unavailable)]
    [InlineData("{\"data\":[{\"sonarrEpisodeId\":7,\"sonarrSeriesId\":3,\"episode\":2,\"subtitles\":[]}]}", 200, SubtitleSearch.Unavailable)]
    [InlineData("{\"data\":[{\"sonarrEpisodeId\":7,\"sonarrSeriesId\":3,\"season\":1,\"episode\":\"2\",\"subtitles\":[]}]}", 200, SubtitleSearch.Unavailable)]
    [InlineData("{\"data\":[{\"sonarrEpisodeId\":7,\"sonarrSeriesId\":3,\"season\":1,\"episode\":2}]}", 200, SubtitleSearch.Unavailable)]
    [InlineData("{\"data\":[{\"sonarrEpisodeId\":7,\"sonarrSeriesId\":3,\"season\":1,\"episode\":2,\"subtitles\":null}]}", 200, SubtitleSearch.Unavailable)]
    public async Task WhatItHasOfTheEpisodeDecidesBeforeASearch(string body, int status, SubtitleSearch expected)
    {
        var (search, server, _) = await SearchAsync(b => b.EpisodeAnswer = FakeServer.Json(body, status));
        Assert.Equal(expected, search);
        Assert.Equal(["episode"], Asked(server));
    }

    [Theory]
    [InlineData("")]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nContent-Length: 2\r\nConnection: close\r\n\r\nno")]
    public async Task AnEpisodeThatCantBeReadIsNoSearch(string raw)
    {
        // A read cut short may be sent again by .NET itself (it changes nothing); a search never is.
        var (search, server, _) = await SearchAsync(b => b.EpisodeAnswer = raw);
        Assert.Equal(SubtitleSearch.Unavailable, search);
        Assert.All(Asked(server), a => Assert.Equal("episode", a));
    }

    // --- The search ---------------------------------------------------------------------------
    [Theory]
    [InlineData(500, SubtitleSearch.Nothing)]
    [InlineData(404, SubtitleSearch.NotThere)]
    [InlineData(401, SubtitleSearch.Refused)]
    [InlineData(403, SubtitleSearch.Refused)]
    [InlineData(409, SubtitleSearch.CantSave)]
    [InlineData(400, SubtitleSearch.Unavailable)]
    [InlineData(502, SubtitleSearch.Unavailable)]
    [InlineData(302, SubtitleSearch.Unavailable)]
    public async Task AnOlderBazarrsAnswerSaysWhatCameOfIt(int status, SubtitleSearch expected)
    {
        // Older Bazarrs searched before they answered. Their own words (their providers' errors) are
        // never what decides, and nothing is followed.
        foreach (var answer in new[] { FakeServer.Raw("text/plain", "Traceback: KeyError", status), FakeServer.Json("{\"message\":\"No subtitles found\"}", status) })
        {
            var (search, server, _) = await SearchAsync(b => b.Search = answer);
            Assert.Equal(expected, search);
            Assert.Equal(["episode", "search"], Asked(server));
        }
    }

    [Theory]
    [InlineData(Queued)]
    [InlineData("HTTP/1.1 204 NO CONTENT\r\nContent-Type: text/plain\r\nConnection: close\r\n\r\n")]
    [InlineData("HTTP/1.1 204 NO CONTENT\r\nConnection: close\r\n\r\n")]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: 0\r\nConnection: close\r\n\r\n")]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: 2\r\nConnection: close\r\n\r\n{}")]
    [InlineData("HTTP/1.1 202 Accepted\r\nContent-Type: text/plain\r\nContent-Length: 6\r\nConnection: close\r\n\r\nqueued")]
    public async Task AnyAnswerThatTookItIsFollowed(string answer)
    {
        // Bazarr 1.6.2 answers 204 as soon as it has queued the search, found or not: never taken for found.
        var (search, server, _) = await SearchAsync(b =>
        {
            b.Search = answer;
            b.Jobs.Add(Job(9, Searching(), "completed", Now));
        });
        Assert.Equal(SubtitleSearch.Nothing, search);
        Assert.Equal(["episode", "search", "jobs", "episode"], Asked(server));
    }

    [Theory]
    [InlineData("")]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: 500\r\n\r\n{")]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: 1\r\nConnection: close\r\n\r\n{")]
    public async Task ASearchWithoutAnAnswerIsUnavailableAndNotSentAgain(string raw)
    {
        var bazarr = new Bazarr { Search = raw };
        var server = new FakeServer(bazarr.Answer);
        var client = Client(server);

        // After a question, so that there may be a connection to use again.
        await client.LanguagesAsync(_config, CancellationToken.None);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        Assert.Equal(SubtitleSearch.Unavailable, await client.SearchAsync(_config, 3, 7, Request(), limit.Token));
        await Task.Delay(100);
        Assert.Single(server.Heads, h => h.StartsWith("PATCH", StringComparison.Ordinal));
        Assert.Equal(0, bazarr.Looks);
    }

    [Fact]
    public async Task ASearchUsesNoConnectionAgain()
    {
        var connections = 0;
        var server = new FakeServer(async (head, stream, stop) =>
        {
            if (!head.StartsWith("PATCH", StringComparison.Ordinal))
            {
                await stream.WriteAsync(Encoding.UTF8.GetBytes(FakeServer.Json(Episode([]))), stop);
                return;
            }

            // A search's connection is kept open at this end: nothing more may come on it.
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
    public void ASearchIsFollowedForTwoMinutesLookedAtEveryThreeSeconds()
    {
        Assert.Equal(TimeSpan.FromSeconds(120), BazarrClient.SearchTimeout);
        Assert.Equal(TimeSpan.FromSeconds(3), BazarrClient.LookEvery);
        Assert.Equal(TimeSpan.FromSeconds(5), BazarrClient.ClockSkew);
    }

    [Fact]
    public async Task ASlowSearchIsUnavailable()
    {
        var server = new FakeServer((head, stream, stop) => head.StartsWith("PATCH", StringComparison.Ordinal)
            ? Task.Delay(8000, stop)
            : stream.WriteAsync(Encoding.UTF8.GetBytes(FakeServer.Json(Episode([]))), stop).AsTask());
        Assert.Equal(SubtitleSearch.Unavailable, await Client(server, 0.3).SearchAsync(_config, 3, 7, Request(), CancellationToken.None));
        Assert.Single(server.Heads, h => h.StartsWith("PATCH", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ASearchThatIsStoppedThrows()
    {
        using var stop = new CancellationTokenSource(100);
        var client = Client(new FakeServer((_, _, halt) => Task.Delay(8000, halt)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.SearchAsync(_config, 3, 7, Request(), stop.Token));
    }

    // --- Following it ---------------------------------------------------------------------------
    [Fact]
    public async Task SubtitlesTheSearchBringsAreFound()
    {
        var (search, server, bazarr) = await SearchAsync(b => b.Looked = look =>
        {
            switch (look)
            {
                case 1:
                    b.Jobs.Add(Job(9, "Searching subtitles", "pending", Now));
                    break;
                case 2:
                    b.Jobs[0] = Job(9, Searching(), "running", Now);
                    break;
                case 3:
                    // Still running: the file decides.
                    b.Subtitles.Add(File("es"));
                    break;
            }
        });
        Assert.Equal(SubtitleSearch.Found, search);
        Assert.Equal(3, bazarr.Looks);
        Assert.Equal(["episode", "search", "jobs", "episode", "jobs", "episode", "jobs", "episode"], Asked(server));
        Assert.Single(server.Heads, h => h.StartsWith("PATCH", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task OnlySubtitlesAsAskedForAreFound(bool forced, bool hi)
    {
        // Bazarr downloaded Spanish, but not as asked for: the search found nothing of what was.
        var (search, _, _) = await SearchAsync(
            b => b.Looked = _ =>
            {
                b.Subtitles.Add(File("es", !forced && !hi, false));
                b.Jobs.Add(Job(9, Searching(hi ? "ES:HI" : forced ? "ES:FORCED" : "ES", word: "Searched"), "completed", Now));
            },
            Request(forced: forced, hearingImpaired: hi));
        Assert.Equal(SubtitleSearch.Nothing, search);
    }

    [Theory]
    [InlineData("completed")]
    [InlineData("failed")]
    public async Task ASearchThatEndsWithoutSubtitlesFoundNothing(string status)
    {
        var (search, server, _) = await SearchAsync(b => b.Looked = look =>
        {
            if (look == 1)
            {
                b.Jobs.Add(Job(9, "Searching subtitles", "pending", Now));
            }
            else
            {
                b.Jobs[0] = Job(9, Searching(), status, Now);
            }
        });
        Assert.Equal(SubtitleSearch.Nothing, search);
        Assert.Equal(["episode", "search", "jobs", "episode", "jobs", "episode"], Asked(server));
    }

    [Theory]
    [InlineData(false, false, "ES", "Searching")]
    [InlineData(false, false, "ES", "Searched")]
    [InlineData(true, false, "ES:FORCED", "Searching")]
    [InlineData(false, true, "ES:HI", "Searching")]
    [InlineData(true, true, "ES:HI", "Searched")]
    public async Task ItsJobIsKnownByTheNameBazarrGivesIt(bool forced, bool hi, string label, string word)
    {
        var (search, _, bazarr) = await SearchAsync(b => b.Jobs.Add(Job(9, Searching(label, word: word), "completed", Now)), Request(forced: forced, hearingImpaired: hi));
        Assert.Equal(SubtitleSearch.Nothing, search);
        Assert.Equal(1, bazarr.Looks);
    }

    [Fact]
    public async Task JobsThatArentItsDontEndIt()
    {
        var (search, _, bazarr) = await SearchAsync(b =>
        {
            b.Jobs.AddRange(
            [
                Job(1, Searching(episode: "S01E03"), "completed", Now),
                Job(2, Searching("EN"), "completed", Now),
                Job(3, Searching("ES:HI"), "completed", Now),
                Job(4, Searching("ES:FORCED"), "failed", Now),
                Job(5, "Searching ESP for Elf - S01E02 - The second", "completed", Now),
                Job(6, "searching ES for Elf - S01E02 - The second", "completed", Now),
                Job(7, Searching(), "completed", Now.AddSeconds(-6)),
                Job(8, Searching(), "completed", Now.AddMinutes(-1)),
                Job(10, Searching(), "done", Now),
                Job(11, "Searching subtitles", "pending", Now),
                Job(12, "Downloaded missing subtitles for Elf", "completed", Now),
                "{\"job_id\":13,\"job_name\":\"" + Searching() + "\",\"status\":\"completed\",\"last_run_time\":\"yesterday\"}",
                "{\"job_id\":14,\"job_name\":\"" + Searching() + "\",\"status\":\"completed\"}",
            ]);

            // Bazarr's clock a little behind the companion's.
            b.Looked = look =>
            {
                if (look == 2)
                {
                    b.Jobs.Add(Job(15, Searching(), "completed", Now.AddSeconds(-4)));
                }
            };
        });
        Assert.Equal(SubtitleSearch.Nothing, search);
        Assert.Equal(2, bazarr.Looks);
    }

    [Fact]
    public async Task OneOfItStillRunningKeepsItWaiting()
    {
        var (search, _, bazarr) = await SearchAsync(b =>
        {
            b.Jobs.Add(Job(8, Searching(), "completed", Now));
            b.Jobs.Add(Job(9, Searching(), "running", Now));
            b.Looked = look =>
            {
                if (look == 3)
                {
                    b.Jobs.RemoveAt(1);
                }
            };
        });
        Assert.Equal(SubtitleSearch.Nothing, search);
        Assert.Equal(3, bazarr.Looks);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnOlderBazarrWithoutJobsIsReadOnce(bool brought)
    {
        // It searched before it answered: what the episode has then is what it brought.
        var (search, server, _) = await SearchAsync(b =>
        {
            b.JobsAnswer = FakeServer.Raw("text/html", "<h1>Not Found</h1>", 404);
            b.Looked = _ =>
            {
                if (brought)
                {
                    b.Subtitles.Add(File("es"));
                }
            };
        });
        Assert.Equal(brought ? SubtitleSearch.Found : SubtitleSearch.Nothing, search);
        Assert.Equal(["episode", "search", "jobs", "episode"], Asked(server));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AReadThatFailsIsTriedAgain(bool brought)
    {
        var (search, server, _) = await SearchAsync(b => b.Looked = look =>
        {
            switch (look)
            {
                case 1:
                    // Its jobs, then the episode, can't be read: neither decides.
                    b.JobsAnswer = FakeServer.Json("{}", 500);
                    b.EpisodeAnswer = FakeServer.Json("{}", 500);
                    break;
                case 2:
                    b.JobsAnswer = null;
                    b.Jobs.Add(Job(9, Searching(), "completed", Now));
                    break;
                case 3:
                    b.EpisodeAnswer = null;
                    if (brought)
                    {
                        b.Subtitles.Add(File("es"));
                    }

                    break;
            }
        });
        Assert.Equal(brought ? SubtitleSearch.Found : SubtitleSearch.Nothing, search);
        Assert.Equal(["episode", "search", "jobs", "episode", "jobs", "episode", "jobs", "episode"], Asked(server));
    }

    [Fact]
    public async Task ASearchIsFollowedForTwoMinutesAtMost()
    {
        // Bazarr may still be at it: nothing for now, and an administrator can look again.
        var (search, _, bazarr) = await SearchAsync(b =>
        {
            b.Jobs.Add(Job(9, Searching(), "running", Now));
            b.Looked = _ => _clock.Advance(TimeSpan.FromSeconds(10));
        });
        Assert.Equal(SubtitleSearch.Nothing, search);
        Assert.Equal(12, bazarr.Looks);
    }

    [Theory]
    [InlineData(0, SubtitleSearch.Unavailable)]
    [InlineData(5, SubtitleSearch.Nothing)]
    [InlineData(12, SubtitleSearch.Nothing)]
    public async Task OnlyABazarrThatNeverAnswersAgainIsUnavailable(int answersAt, SubtitleSearch expected)
    {
        var (search, _, bazarr) = await SearchAsync(b =>
        {
            b.JobsAnswer = FakeServer.Json("{}", 500);
            b.Looked = look =>
            {
                _clock.Advance(TimeSpan.FromSeconds(10));
                b.EpisodeAnswer = look == answersAt ? null : "";
            };
        });
        Assert.Equal(expected, search);
        Assert.Equal(12, bazarr.Looks);
    }

    [Fact]
    public async Task AStopWhileFollowingThrows()
    {
        using var stop = new CancellationTokenSource();
        var bazarr = new Bazarr();
        bazarr.Jobs.Add(Job(9, Searching(), "running", Now));
        bazarr.Looked = look =>
        {
            if (look == 2)
            {
                stop.Cancel();
            }
        };
        var server = new FakeServer(bazarr.Answer);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Client(server).SearchAsync(_config, 3, 7, Request(), stop.Token));
        await Task.Delay(100);
        Assert.Equal(2, bazarr.Looks);
        Assert.Single(server.Heads, h => h.StartsWith("PATCH", StringComparison.Ordinal));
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

    /// <summary>
    /// Bazarr 1.6.2 in memory: its languages and status, the episode it knows (<see cref="Episode"/>)
    /// with the subtitles it has, its jobs, and a search, which it queues (<see cref="Queued"/>).
    /// </summary>
    private sealed class Bazarr
    {
        private int _looks;

        /// <summary>Gets the episode's subtitles, as Bazarr lists them: English inside the video, at first.</summary>
        public List<string> Subtitles { get; } = [Track("en")];

        /// <summary>Gets its jobs, as Bazarr lists them.</summary>
        public List<string> Jobs { get; } = [];

        /// <summary>Gets or sets what it answers a search.</summary>
        public string Search { get; set; } = Queued;

        /// <summary>Gets or sets what it answers for the episode instead, if anything.</summary>
        public string? EpisodeAnswer { get; set; }

        /// <summary>Gets or sets what it answers for its jobs instead, if anything.</summary>
        public string? JobsAnswer { get; set; }

        /// <summary>Gets or sets what runs as its jobs are read, with how many times they have been: the search going on.</summary>
        public Action<int> Looked { get; set; } = _ => { };

        /// <summary>Gets how many times its jobs were read.</summary>
        public int Looks => _looks;

        public string Answer(string head)
        {
            if (head.StartsWith("PATCH ", StringComparison.Ordinal))
            {
                return Search;
            }

            if (head.StartsWith("GET /bazarr/api/system/jobs ", StringComparison.Ordinal))
            {
                Looked(Interlocked.Increment(ref _looks));
                return JobsAnswer ?? FakeServer.Json("{\"data\":[" + string.Join(",", Jobs) + "]}");
            }

            if (head.StartsWith("GET /bazarr/api/episodes?", StringComparison.Ordinal))
            {
                return EpisodeAnswer ?? FakeServer.Json(Episode(Subtitles));
            }

            return head.StartsWith("GET /bazarr/api/system/languages ", StringComparison.Ordinal) ? FakeServer.Json(Languages)
                : head.StartsWith("GET /bazarr/api/system/status ", StringComparison.Ordinal) ? FakeServer.Json(Status)
                : FakeServer.Json("{}", 404);
        }
    }
}
