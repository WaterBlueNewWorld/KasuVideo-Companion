// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Jellyfin.Plugin.KasuVideoCompanion.Requests;

/// <summary>
/// Sonarr 4, through its API's version 3. What it does with what is left out isn't harmless (an add
/// without seasons looks for all of them, one without options looks for nothing, and new seasons are
/// looked for by themselves), so an add says everything. An address that isn't Sonarr's may answer
/// 200 with a web page: only JSON of the expected shape is an answer. Its messages are never passed on.
/// </summary>
public sealed class SonarrClient : ISeriesTarget, IReportTarget, IDisposable
{
    private const int MaxTitle = 300;
    private const int MaxName = 100;
    private const int MaxPath = 400;
    private const int OldestVersion = 4;
    private const int MaxLanguages = 20;

    private readonly OutsideJson _reads;
    private readonly OutsideJson _adds;

    /// <summary>Creates the client.</summary>
    /// <param name="reads">Asks its questions.</param>
    /// <param name="adds">Sends its adds: on connections of their own, and waited for longer.</param>
    public SonarrClient(OutsideJson reads, OutsideJson adds)
    {
        _reads = reads;
        _adds = adds;
    }

    /// <inheritdoc />
    public async Task<TargetAnswer<LookedUpSeries>> LookupAsync(RequestConfig to, int tvdbId, CancellationToken cancellationToken)
    {
        var answer = await GetAsync(to.SonarrUrl, to.SonarrKey, string.Create(CultureInfo.InvariantCulture, $"series/lookup?term=tvdb:{tvdbId}"), cancellationToken).ConfigureAwait(false);
        if (answer is not { Status: 200, Json: { ValueKind: JsonValueKind.Array } list })
        {
            return new TargetAnswer<LookedUpSeries>(Why(answer), null);
        }

        // It is a search: only the one with that id is the one.
        foreach (var json in list.EnumerateArray().Where(j => Number(j, "tvdbId") == tvdbId))
        {
            return PlainText.Line(Text(json, "title"), MaxTitle) is { } title && Seasons(json, false) is { } seasons
                ? new TargetAnswer<LookedUpSeries>(TargetReply.Ok, new LookedUpSeries(tvdbId, title, Math.Max(0, Number(json, "year") ?? 0), seasons))
                : new TargetAnswer<LookedUpSeries>(TargetReply.Unavailable, null);
        }

        return new TargetAnswer<LookedUpSeries>(TargetReply.None, null);
    }

    /// <inheritdoc />
    public async Task<TargetAnswer<TargetSeries>> FindAsync(RequestConfig to, int tvdbId, CancellationToken cancellationToken)
    {
        var answer = await GetAsync(to.SonarrUrl, to.SonarrKey, string.Create(CultureInfo.InvariantCulture, $"series?tvdbId={tvdbId}"), cancellationToken).ConfigureAwait(false);
        if (answer is not { Status: 200, Json: { ValueKind: JsonValueKind.Array } list })
        {
            return new TargetAnswer<TargetSeries>(Why(answer), null);
        }

        // One that can't be read might be the one: that isn't an answer either.
        if (list.EnumerateArray().Any(j => Number(j, "tvdbId") is null or <= 0))
        {
            return new TargetAnswer<TargetSeries>(TargetReply.Unavailable, null);
        }

        foreach (var json in list.EnumerateArray().Where(j => Number(j, "tvdbId") == tvdbId))
        {
            return Number(json, "id") is > 0 and var id && Number(json, "qualityProfileId") is { } profile && Seasons(json, true) is { } monitored
                ? new TargetAnswer<TargetSeries>(TargetReply.Ok, new TargetSeries(id, profile, TypeOf(Text(json, "seriesType")), monitored) { Progress = Progress(json) })
                : new TargetAnswer<TargetSeries>(TargetReply.Unavailable, null);
        }

        return new TargetAnswer<TargetSeries>(TargetReply.None, null);
    }

    /// <inheritdoc />
    public async Task<(AddReply Reply, int? SeriesId)> AddAsync(RequestConfig to, SeriesRequest request, LookedUpSeries series, CancellationToken cancellationToken)
    {
        if (request.Options is not { } options)
        {
            return (AddReply.NotAsked, null);
        }

        // "monitor" is never among the add options: it overrides the seasons.
        var body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            tvdbId = request.TvdbId,
            title = series.Title,
            qualityProfileId = options.ProfileId,
            rootFolderPath = options.RootFolder,
            seriesType = NameOf(options.Type),
            monitored = true,
            monitorNewItems = "none",
            seasonFolder = true,
            seasons = series.Seasons.Select(s => new { seasonNumber = s, monitored = request.Seasons.Contains(s) }),
            addOptions = new { searchForMissingEpisodes = true },
        });
        using var message = Message(HttpMethod.Post, to.SonarrUrl, to.SonarrKey, "series");
        message.Content = new ByteArrayContent(body);
        message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        var answer = await _adds.SendAsync(message, cancellationToken).ConfigureAwait(false);
        return answer switch
        {
            { Status: 201, Json: { ValueKind: JsonValueKind.Object } json } when Number(json, "tvdbId") == request.TvdbId && Number(json, "id") is > 0 and var id => (AddReply.Added, id),
            { Status: 400, Json: not null } => (AddReply.Refused, null),

            // Its key wasn't taken, or something in front of it answered: it didn't get that far.
            { Status: 401 or 403 or 404 or 405 or 429 } => (AddReply.NotAsked, null),
            _ => (AddReply.Unclear, null),
        };
    }

    /// <inheritdoc />
    public async Task<TargetAnswer<TargetDownloads>> DownloadingAsync(RequestConfig to, int seriesId, CancellationToken cancellationToken)
    {
        var answer = await GetAsync(to.SonarrUrl, to.SonarrKey, string.Create(CultureInfo.InvariantCulture, $"queue/details?seriesId={seriesId}"), cancellationToken).ConfigureAwait(false);
        return answer is { Status: 200, Json: { ValueKind: JsonValueKind.Array } list }
            ? new TargetAnswer<TargetDownloads>(TargetReply.Ok, new TargetDownloads(list.EnumerateArray()
                .Where(j => Number(j, "seriesId") == seriesId)
                .Select(j => Number(j, "seasonNumber"))
                .OfType<int>()
                .Distinct()
                .Order()
                .ToArray()))
            : new TargetAnswer<TargetDownloads>(Why(answer), null);
    }

    /// <inheritdoc />
    public async Task<TargetAnswer<TargetChoices>> ChoicesAsync(RequestConfig to, CancellationToken cancellationToken)
    {
        var profiles = await GetAsync(to.SonarrUrl, to.SonarrKey, "qualityprofile", cancellationToken).ConfigureAwait(false);
        if (profiles is not { Status: 200, Json: { ValueKind: JsonValueKind.Array } profileList })
        {
            return new TargetAnswer<TargetChoices>(Why(profiles), null);
        }

        var folders = await GetAsync(to.SonarrUrl, to.SonarrKey, "rootfolder", cancellationToken).ConfigureAwait(false);
        if (folders is not { Status: 200, Json: { ValueKind: JsonValueKind.Array } folderList })
        {
            return new TargetAnswer<TargetChoices>(Why(folders), null);
        }

        return new TargetAnswer<TargetChoices>(TargetReply.Ok, new TargetChoices(
            profileList.EnumerateArray()
                .Select(j => Number(j, "id") is > 0 and var id && PlainText.Line(Text(j, "name"), MaxName) is { } name ? new TargetProfile(id, name) : null)
                .OfType<TargetProfile>()
                .ToArray(),
            folderList.EnumerateArray()
                .Where(j => new SendOptions(1, Text(j, "path")!, SeriesType.Standard).IsValid())
                .Select(j => new TargetFolder(Text(j, "path")!, j.TryGetProperty("accessible", out var ok) && ok.ValueKind == JsonValueKind.True))
                .ToArray()));
    }

    /// <inheritdoc />
    public async Task<TargetReply> CheckAsync(string url, string key, CancellationToken cancellationToken)
    {
        var answer = await GetAsync(url, key, "system/status", cancellationToken).ConfigureAwait(false);
        return answer switch
        {
            { Status: 200, Json: { ValueKind: JsonValueKind.Object } json } when Text(json, "appName") == "Sonarr"
                && Version.TryParse(Text(json, "version"), out var version)
                && version.Major >= OldestVersion => TargetReply.Ok,
            { Status: 200 } or { Status: 404 } => TargetReply.NotOne,
            _ => Why(answer),
        };
    }

    /// <inheritdoc />
    /// <inheritdoc/>
    public async Task<TargetAnswer<TargetShow>> ShowAsync(RequestConfig to, int tvdbId, CancellationToken cancellationToken)
    {
        var answer = await GetAsync(to.SonarrUrl, to.SonarrKey, string.Create(CultureInfo.InvariantCulture, $"series?tvdbId={tvdbId}"), cancellationToken).ConfigureAwait(false);
        if (answer is not { Status: 200, Json: { ValueKind: JsonValueKind.Array } list })
        {
            return new TargetAnswer<TargetShow>(Why(answer), null);
        }

        foreach (var json in list.EnumerateArray().Where(j => Number(j, "tvdbId") == tvdbId))
        {
            if (Number(json, "id") is not (> 0 and var id) || PlainText.Line(Text(json, "title"), MaxTitle) is not { } title
                || !json.TryGetProperty("seasons", out var seasons) || seasons.ValueKind != JsonValueKind.Array)
            {
                return new TargetAnswer<TargetShow>(TargetReply.Unavailable, null);
            }

            var read = seasons.EnumerateArray()
                .Select(x => Number(x, "seasonNumber") is >= 0 and var number && Flag(x, "monitored") is { } monitored
                    ? new TargetShowSeason(number, monitored, x.TryGetProperty("statistics", out var st) && st.TryGetProperty("nextAiring", out var next) && next.ValueKind == JsonValueKind.String)
                    : null)
                .ToArray();
            return read.Any(x => x is null)
                ? new TargetAnswer<TargetShow>(TargetReply.Unavailable, null)
                : new TargetAnswer<TargetShow>(TargetReply.Ok, new TargetShow(id, title, read.OfType<TargetShowSeason>().DistinctBy(x => x.Number).OrderBy(x => x.Number).ToArray()));
        }

        return new TargetAnswer<TargetShow>(TargetReply.None, null);
    }

    /// <inheritdoc/>
    public async Task<TargetAnswer<IReadOnlyList<TargetEpisode>>> EpisodesAsync(RequestConfig to, int seriesId, int season, CancellationToken cancellationToken)
    {
        var answer = await GetAsync(to.SonarrUrl, to.SonarrKey, string.Create(CultureInfo.InvariantCulture, $"episode?seriesId={seriesId}&seasonNumber={season}"), cancellationToken).ConfigureAwait(false);
        if (answer is not { Status: 200, Json: { ValueKind: JsonValueKind.Array } list })
        {
            return new TargetAnswer<IReadOnlyList<TargetEpisode>>(Why(answer), null);
        }

        // Only what is of that series and season, as asked: anything else isn't taken for it.
        var episodes = list.EnumerateArray()
            .Where(j => Number(j, "seriesId") == seriesId && Number(j, "seasonNumber") == season)
            .Select(j => Number(j, "id") is > 0 and var id && Number(j, "episodeNumber") is >= 0 and var number && Flag(j, "monitored") is { } monitored
                ? new TargetEpisode(id, number, monitored, Flag(j, "hasFile") == true && Number(j, "episodeFileId") is > 0 and var file ? file : null, Time(j, "airDateUtc"), PlainText.Line(Text(j, "title"), MaxTitle))
                : null)
            .OfType<TargetEpisode>()
            .DistinctBy(e => e.Id)
            .OrderBy(e => e.Number)
            .ToArray();
        return new TargetAnswer<IReadOnlyList<TargetEpisode>>(TargetReply.Ok, episodes);
    }

    /// <inheritdoc/>
    public async Task<TargetAnswer<TargetFile>> FileAsync(RequestConfig to, int fileId, CancellationToken cancellationToken)
    {
        var answer = await GetAsync(to.SonarrUrl, to.SonarrKey, string.Create(CultureInfo.InvariantCulture, $"episodefile/{fileId}"), cancellationToken).ConfigureAwait(false);
        if (answer is not { Status: 200, Json: { ValueKind: JsonValueKind.Object } json } || Number(json, "id") != fileId)
        {
            return new TargetAnswer<TargetFile>(answer.Status == 404 ? TargetReply.None : Why(answer), null);
        }

        var quality = json.TryGetProperty("quality", out var q) && q.TryGetProperty("quality", out var inner) ? PlainText.Line(Text(inner, "name"), MaxName) : null;
        var languages = json.TryGetProperty("languages", out var l) && l.ValueKind == JsonValueKind.Array
            ? l.EnumerateArray().Select(x => PlainText.Line(Text(x, "name"), MaxName)).OfType<string>().Distinct().Take(MaxLanguages).ToArray()
            : [];
        var media = json.TryGetProperty("mediaInfo", out var m) ? m : default;
        var size = json.TryGetProperty("size", out var z) && z.ValueKind == JsonValueKind.Number && z.TryGetInt64(out var bytes) && bytes >= 0 ? bytes : 0;
        return new TargetAnswer<TargetFile>(TargetReply.Ok, new TargetFile(fileId, quality ?? "Unknown", languages, Split(Text(media, "audioLanguages")), Split(Text(media, "subtitles")), size));
    }

    /// <inheritdoc/>
    public Task<TargetReply> SearchAsync(RequestConfig to, IReadOnlyList<int> episodeIds, CancellationToken cancellationToken) =>
        SendAsync(to, HttpMethod.Post, "command", new { name = "EpisodeSearch", episodeIds }, cancellationToken);

    /// <inheritdoc/>
    public Task<TargetReply> MonitorEpisodesAsync(RequestConfig to, IReadOnlyList<int> episodeIds, CancellationToken cancellationToken) =>
        SendAsync(to, HttpMethod.Put, "episode/monitor", new { episodeIds, monitored = true }, cancellationToken);

    /// <inheritdoc/>
    public async Task<TargetReply> MonitorAsync(RequestConfig to, int seriesId, int season, IReadOnlyList<int> episodeIds, CancellationToken cancellationToken)
    {
        // Only that season is named: the rest are left as they are.
        var passed = await SendAsync(to, HttpMethod.Post, "seasonpass", new { series = new[] { new { id = seriesId, seasons = new[] { new { seasonNumber = season, monitored = true } } } } }, cancellationToken).ConfigureAwait(false);
        return passed != TargetReply.Ok || episodeIds.Count == 0
            ? passed
            : await SendAsync(to, HttpMethod.Put, "episode/monitor", new { episodeIds, monitored = true }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task<TargetReply> DeleteFileAsync(RequestConfig to, int fileId, CancellationToken cancellationToken) =>
        SendAsync(to, HttpMethod.Delete, string.Create(CultureInfo.InvariantCulture, $"episodefile/{fileId}"), null, cancellationToken);

    public void Dispose()
    {
        _reads.Dispose();
        _adds.Dispose();
    }

    private static IReadOnlyList<string> Split(string? languages) =>
        (languages ?? string.Empty).Split('/', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(x => PlainText.Line(x, MaxName)).OfType<string>().Distinct().Take(MaxLanguages).ToArray();

    private static DateTime? Time(JsonElement json, string name) =>
        Text(json, name) is { } raw && DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at) ? at : null;

    private async Task<TargetReply> SendAsync(RequestConfig to, HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        if (to.SonarrUrl is null || to.SonarrKey is null)
        {
            return TargetReply.Unavailable;
        }

        using var message = Message(method, to.SonarrUrl, to.SonarrKey, path);
        if (body is not null)
        {
            message.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body));
            message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }

        var answer = await _reads.SendAsync(message, cancellationToken).ConfigureAwait(false);
        return answer.Status switch
        {
            >= 200 and < 300 => TargetReply.Ok,
            404 when method == HttpMethod.Delete => TargetReply.None,
            400 or 409 or 422 => TargetReply.NotOne,
            _ => Why(answer),
        };
    }

    private static TargetReply Why(OutsideAnswer answer) => answer.Status is 401 or 403 ? TargetReply.Refused : TargetReply.Unavailable;

    /// <summary>The seasons of a series, ascending, each once (all, or only those looked for), or null if they can't be read.</summary>
    private static int[]? Seasons(JsonElement json, bool monitoredOnly)
    {
        if (!json.TryGetProperty("seasons", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var seasons = list.EnumerateArray()
            .Select(j => (Number: Number(j, "seasonNumber"), Monitored: Flag(j, "monitored")))
            .ToArray();
        return seasons.Any(s => s.Number is null or < 0 || s.Monitored is null)
            ? null
            : seasons.Where(s => !monitoredOnly || s.Monitored == true).Select(s => s.Number!.Value).Distinct().Order().ToArray();
    }

    private static Dictionary<int, SeasonProgress> Progress(JsonElement json)
    {
        var progress = new Dictionary<int, SeasonProgress>();
        foreach (var season in json.GetProperty("seasons").EnumerateArray())
        {
            // Without numbers nothing is known to be there.
            progress[Number(season, "seasonNumber")!.Value] =
                season.TryGetProperty("statistics", out var statistics)
                && Number(statistics, "episodeFileCount") is >= 0 and var files
                && Number(statistics, "episodeCount") is >= 0 and var aired
                    ? new SeasonProgress(files, aired, statistics.TryGetProperty("nextAiring", out var next) && next.ValueKind != JsonValueKind.Null, Number(statistics, "totalEpisodeCount") is >= 0 and var total ? total : null)
                    : SeasonProgress.Nothing;
        }

        return progress;
    }

    private static string NameOf(SeriesType type) => type switch
    {
        SeriesType.Anime => "anime",
        SeriesType.Daily => "daily",
        _ => "standard",
    };

    private static SeriesType? TypeOf(string? name) => name switch
    {
        "anime" => SeriesType.Anime,
        "daily" => SeriesType.Daily,
        "standard" => SeriesType.Standard,
        _ => null,
    };

    private static string? Text(JsonElement json, string name) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? Number(JsonElement json, string name) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : null;

    private static bool? Flag(JsonElement json, string name) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => null,
            }
            : null;

    private static HttpRequestMessage Message(HttpMethod method, string? url, string? key, string path)
    {
        var message = new HttpRequestMessage(method, new Uri($"{url}/api/v3/{path}"));
        message.Headers.Add("X-Api-Key", key);
        return message;
    }

    private async Task<OutsideAnswer> GetAsync(string? url, string? key, string path, CancellationToken cancellationToken)
    {
        if (url is null || key is null)
        {
            return OutsideAnswer.None;
        }

        using var message = Message(HttpMethod.Get, url, key, path);
        return await _reads.SendAsync(message, cancellationToken).ConfigureAwait(false);
    }
}
