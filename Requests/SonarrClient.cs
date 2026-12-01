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
public sealed class SonarrClient : ISeriesTarget, IDisposable
{
    private const int MaxTitle = 300;
    private const int MaxName = 100;
    private const int MaxPath = 400;
    private const int OldestVersion = 4;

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
    public void Dispose()
    {
        _reads.Dispose();
        _adds.Dispose();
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
                    ? new SeasonProgress(files, aired, statistics.TryGetProperty("nextAiring", out var next) && next.ValueKind != JsonValueKind.Null)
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
