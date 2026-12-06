// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using System.Globalization;
using System.Text.Json;

namespace Jellyfin.Plugin.KasuVideoCompanion.Requests;

/// <summary>A language subtitles can be asked for in: one enabled in Bazarr.</summary>
/// <param name="Code">Its code, as Bazarr names it (<c>code2</c>: <c>es</c>, <c>pb</c>).</param>
/// <param name="Name">Its name, as Bazarr gives it (<c>Spanish</c>).</param>
public sealed record SubtitleLanguage(string Code, string Name)
{
    /// <summary>Whether <paramref name="code"/> could be a language's code: 2 to 8 lower-case letters, digits or dashes. It goes in an address.</summary>
    /// <param name="code">The code.</param>
    /// <returns>True when it could.</returns>
    public static bool ValidCode(string? code) =>
        code is { Length: >= 2 and <= 8 } && code.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-');
}

/// <summary>What a search for one episode's subtitles came to.</summary>
public enum SubtitleSearch
{
    /// <summary>Bazarr has subtitles for it as asked for: it had them already (a file, or a track inside the video), or the search downloaded them.</summary>
    Found,

    /// <summary>The search ended without them (Bazarr's providers had nothing, or were in trouble), or didn't end in time: another time may do.</summary>
    Nothing,

    /// <summary>Bazarr doesn't know the episode.</summary>
    NotThere,

    /// <summary>Bazarr doesn't take the key.</summary>
    Refused,

    /// <summary>Bazarr found them and couldn't save them: an older Bazarr, which searched before it answered, says so.</summary>
    CantSave,

    /// <summary>Bazarr couldn't be asked: no answer, not in time, or one it shouldn't give.</summary>
    Unavailable,
}

/// <summary>
/// Where subtitles are searched for (<see cref="BazarrClient"/>). Everything is asked of the Bazarr the
/// settings name, by Sonarr's ids for the series and the episode, which the companion read from Sonarr
/// itself: nothing a browser sent goes to it but the language, checked against its own list.
/// </summary>
public interface ISubtitleSource
{
    /// <summary>The languages Bazarr has enabled: only those can be asked for.</summary>
    /// <param name="to">The settings, with Bazarr's address and key.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>The languages, by name.</returns>
    Task<TargetAnswer<IReadOnlyList<SubtitleLanguage>>> LanguagesAsync(RequestConfig to, CancellationToken cancellationToken);

    /// <summary>
    /// Has Bazarr search its providers for an episode's subtitles and download the best, unless it has
    /// them already, and finds out what came of it. Bazarr 1.6 only queues the search and answers at
    /// once, so what came of it is read afterwards, from the episode and Bazarr's jobs, for up to
    /// <see cref="BazarrClient.SearchTimeout"/>. The search is asked for once, never again.
    /// </summary>
    /// <param name="to">The settings, with Bazarr's address and key.</param>
    /// <param name="seriesId">Sonarr's id for the series.</param>
    /// <param name="episodeId">Sonarr's id for the episode.</param>
    /// <param name="request">The request: its language, and whether forced or hearing-impaired ones are wanted.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>What it came to.</returns>
    Task<SubtitleSearch> SearchAsync(RequestConfig to, int seriesId, int episodeId, SubtitleRequest request, CancellationToken cancellationToken);

    /// <summary>Whether an address and key are a Bazarr's that takes them.</summary>
    /// <param name="url">The address.</param>
    /// <param name="key">The key.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns><see cref="TargetReply.Ok"/> when they are.</returns>
    Task<TargetReply> CheckAsync(string url, string key, CancellationToken cancellationToken);
}

/// <summary>
/// Bazarr, through its API (<c>/api/...</c>, the key in <c>X-API-KEY</c>). An address that isn't
/// Bazarr's may answer 200 with a web page: only JSON of the expected shape is an answer. Its
/// messages (its 500s carry its providers' errors, its jobs' progress what they found) are never
/// read, logged or passed on: its statuses, the subtitles its episodes have, and its jobs' names,
/// states and times say what happened, and a job's name is only matched, never kept.
/// </summary>
public sealed class BazarrClient : ISubtitleSource, IDisposable
{
    /// <summary>
    /// How long a search is followed, from when it is asked for: Bazarr asks each of its providers in
    /// turn. An older Bazarr searched before it answered, so its answer is waited for as long.
    /// </summary>
    public static readonly TimeSpan SearchTimeout = TimeSpan.FromSeconds(120);

    /// <summary>How often a search under way is looked at.</summary>
    public static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(3);

    /// <summary>
    /// How far behind the companion's Bazarr's clock may be: a search job that ended this long before
    /// the search was asked for may still be its.
    /// </summary>
    public static readonly TimeSpan ClockSkew = TimeSpan.FromSeconds(5);

    private const int MaxName = 100;
    private const int MostLanguages = 1000;
    private const int MostSubtitles = 1000;

    private readonly OutsideJson _reads;
    private readonly OutsideJson _searches;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _lookEvery;

    /// <summary>Creates the client.</summary>
    /// <param name="reads">Asks its questions, and what became of a search.</param>
    /// <param name="searches">Asks for searches: on connections of their own (one used again may be closed at the other end, and a search sent twice), waited for <see cref="SearchTimeout"/>.</param>
    /// <param name="clock">The time: how long a search is followed, and which of Bazarr's jobs ended after it was asked for.</param>
    /// <param name="lookEvery">How often a search under way is looked at: <see cref="LookEvery"/>.</param>
    public BazarrClient(OutsideJson reads, OutsideJson searches, TimeProvider clock, TimeSpan lookEvery)
    {
        _reads = reads;
        _searches = searches;
        _clock = clock;
        _lookEvery = lookEvery;
    }

    /// <summary>Whether a read of an episode found it.</summary>
    private enum EpisodeRead
    {
        /// <summary>It was read.</summary>
        Ok,

        /// <summary>Bazarr doesn't have it.</summary>
        Missing,

        /// <summary>Bazarr doesn't take the key.</summary>
        Refused,

        /// <summary>No answer, or none that can be read.</summary>
        Failed,
    }

    /// <summary>Where a search Bazarr queued is.</summary>
    private enum SearchProgress
    {
        /// <summary>Its jobs couldn't be read.</summary>
        Unknown,

        /// <summary>Bazarr has no jobs (<c>system/jobs</c> answers 404): an older one, which searched before it answered.</summary>
        NoJobs,

        /// <summary>Waiting in line, running, or not seen yet.</summary>
        UnderWay,

        /// <summary>Its job ended after it was asked for, and none of it waits or runs.</summary>
        Ended,
    }

    /// <inheritdoc />
    public async Task<TargetAnswer<IReadOnlyList<SubtitleLanguage>>> LanguagesAsync(RequestConfig to, CancellationToken cancellationToken)
    {
        if (to.BazarrUrl is null || to.BazarrKey is null)
        {
            return new TargetAnswer<IReadOnlyList<SubtitleLanguage>>(TargetReply.Unavailable, null);
        }

        using var message = Message(HttpMethod.Get, to.BazarrUrl, to.BazarrKey, "system/languages");
        var answer = await _reads.SendAsync(message, cancellationToken).ConfigureAwait(false);
        if (answer is not { Status: 200, Json: { ValueKind: JsonValueKind.Array } list })
        {
            return new TargetAnswer<IReadOnlyList<SubtitleLanguage>>(Why(answer), null);
        }

        // Only those enabled, and each once; one that can't be read isn't offered.
        IReadOnlyList<SubtitleLanguage> languages = list.EnumerateArray()
            .Take(MostLanguages)
            .Where(j => j.ValueKind == JsonValueKind.Object && j.TryGetProperty("enabled", out var on) && on.ValueKind == JsonValueKind.True)
            .Select(j => Text(j, "code2") is { } code && SubtitleLanguage.ValidCode(code) && PlainText.Line(Text(j, "name"), MaxName) is { } name
                ? new SubtitleLanguage(code, name)
                : null)
            .OfType<SubtitleLanguage>()
            .DistinctBy(l => l.Code)
            .OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return new TargetAnswer<IReadOnlyList<SubtitleLanguage>>(TargetReply.Ok, languages);
    }

    /// <inheritdoc />
    public async Task<SubtitleSearch> SearchAsync(RequestConfig to, int seriesId, int episodeId, SubtitleRequest request, CancellationToken cancellationToken)
    {
        if (to.BazarrUrl is null || to.BazarrKey is null || !SubtitleLanguage.ValidCode(request.Language))
        {
            return SubtitleSearch.Unavailable;
        }

        // What it has already: subtitles as asked for, in a file or a track inside the video, leave
        // nothing to look for. What is there is noted, so that what the search brings is told apart.
        var (read, before) = await EpisodeAsync(to, seriesId, episodeId, cancellationToken).ConfigureAwait(false);
        if (before is null)
        {
            return read switch
            {
                EpisodeRead.Missing => SubtitleSearch.NotThere,
                EpisodeRead.Refused => SubtitleSearch.Refused,
                _ => SubtitleSearch.Unavailable,
            };
        }

        if (before.Subtitles.Any(s => s.IsFor(request)))
        {
            return SubtitleSearch.Found;
        }

        var path = string.Create(
            CultureInfo.InvariantCulture,
            $"episodes/subtitles?seriesid={seriesId}&episodeid={episodeId}&language={Uri.EscapeDataString(request.Language)}&forced={Flag(request.Forced)}&hi={Flag(request.HearingImpaired)}");
        using var message = Message(HttpMethod.Patch, to.BazarrUrl, to.BazarrKey, path);

        // Empty, but there: a request without a body whose connection closes before an answer is sent
        // again by .NET (up to three times), and a search would be.
        message.Content = new ByteArrayContent([]);
        var asked = _clock.GetUtcNow();
        var answer = await _searches.SendAsync(message, cancellationToken).ConfigureAwait(false);
        return answer.Status switch
        {
            // Bazarr 1.6 puts the search in its jobs' line and answers 204 at once, whatever comes of it
            // (its API's own description of 409 and 500 is from before): what did is found out after.
            >= 200 and < 300 => await FollowAsync(to, seriesId, episodeId, request, before, asked, cancellationToken).ConfigureAwait(false),

            // An older Bazarr searched before it answered, and its status says what came of it.
            500 => SubtitleSearch.Nothing,
            404 => SubtitleSearch.NotThere,
            401 or 403 => SubtitleSearch.Refused,
            409 => SubtitleSearch.CantSave,
            _ => SubtitleSearch.Unavailable,
        };
    }

    /// <inheritdoc />
    public async Task<TargetReply> CheckAsync(string url, string key, CancellationToken cancellationToken)
    {
        using var message = Message(HttpMethod.Get, url, key, "system/status");
        var answer = await _reads.SendAsync(message, cancellationToken).ConfigureAwait(false);
        return answer switch
        {
            { Status: 401 or 403 } => TargetReply.Refused,
            { Status: 200, Json: { ValueKind: JsonValueKind.Object } json }
                when json.TryGetProperty("data", out var data) && Text(data, "bazarr_version") is { Length: > 0 } => TargetReply.Ok,

            // It answered, and not as Bazarr does: something else lives there.
            { Status: >= 200 and < 300, Json: not null } or { Status: 404 } => TargetReply.NotOne,
            _ => TargetReply.Unavailable,
        };
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _reads.Dispose();
        _searches.Dispose();
    }

    private static string Flag(bool value) => value ? "true" : "false";

    /// <summary>How Bazarr names a search's language in its jobs: <c>ES</c>, <c>ES:HI</c> (which wins when both are asked for) or <c>ES:FORCED</c>.</summary>
    private static string Label(SubtitleRequest request) =>
        request.Language.ToUpperInvariant() + (request.HearingImpaired ? ":HI" : request.Forced ? ":FORCED" : string.Empty);

    private static TargetReply Why(OutsideAnswer answer) => answer.Status is 401 or 403 ? TargetReply.Refused : TargetReply.Unavailable;

    private static string? Text(JsonElement json, string name) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? Number(JsonElement json, string name) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : null;

    private static bool? Truth(JsonElement json, string name) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => null,
            }
            : null;

    private static DateTimeOffset? Time(JsonElement json, string name) =>
        Text(json, name) is { } raw && DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;

    /// <summary>
    /// What came of a search Bazarr queued. Every <see cref="LookEvery"/>: its jobs for that episode and
    /// language, then the episode. Subtitles as asked for that weren't there before are found. A job of
    /// it that ended after the search was asked for, with none of it waiting or running, means the
    /// episode as read then is all the search brought; so does a Bazarr without jobs, which searched
    /// before it answered. Past <see cref="SearchTimeout"/> Bazarr may still be at it: nothing, for now.
    /// A read that fails is tried again at the next look; only a Bazarr that never answered one is
    /// unavailable. The search itself is never asked for again.
    /// </summary>
    private async Task<SubtitleSearch> FollowAsync(RequestConfig to, int seriesId, int episodeId, SubtitleRequest request, BazarrEpisode before, DateTimeOffset asked, CancellationToken cancellationToken)
    {
        var deadline = asked + SearchTimeout;
        var job = new SearchJob(Label(request), string.Create(CultureInfo.InvariantCulture, $"S{before.Season:00}E{before.Number:00}"), asked - ClockSkew);
        var answered = false;
        while (true)
        {
            await Task.Delay(_lookEvery, _clock, cancellationToken).ConfigureAwait(false);
            var progress = await JobsAsync(to, job, cancellationToken).ConfigureAwait(false);
            var (read, now) = await EpisodeAsync(to, seriesId, episodeId, cancellationToken).ConfigureAwait(false);
            answered |= progress != SearchProgress.Unknown || read is EpisodeRead.Ok or EpisodeRead.Missing;
            if (now is not null)
            {
                if (now.Subtitles.Any(s => s.IsFor(request) && !before.Subtitles.Contains(s)))
                {
                    return SubtitleSearch.Found;
                }

                if (progress is SearchProgress.Ended or SearchProgress.NoJobs)
                {
                    return SubtitleSearch.Nothing;
                }
            }

            if (_clock.GetUtcNow() >= deadline)
            {
                return answered ? SubtitleSearch.Nothing : SubtitleSearch.Unavailable;
            }
        }
    }

    /// <summary>Where Bazarr's jobs for a search are; only their names, states and times are looked at.</summary>
    private async Task<SearchProgress> JobsAsync(RequestConfig to, SearchJob job, CancellationToken cancellationToken)
    {
        using var message = Message(HttpMethod.Get, to.BazarrUrl!, to.BazarrKey!, "system/jobs");
        var answer = await _reads.SendAsync(message, cancellationToken).ConfigureAwait(false);
        if (answer.Status == 404)
        {
            return SearchProgress.NoJobs;
        }

        if (answer is not { Status: 200, Json: { ValueKind: JsonValueKind.Object } json }
            || !json.TryGetProperty("data", out var jobs) || jobs.ValueKind != JsonValueKind.Array)
        {
            return SearchProgress.Unknown;
        }

        var ended = false;
        foreach (var each in jobs.EnumerateArray().Where(j => job.Is(Text(j, "job_name"))))
        {
            switch (Text(each, "status"))
            {
                case "pending" or "running":
                    return SearchProgress.UnderWay;
                case "completed" or "failed" when Time(each, "last_run_time") >= job.Since:
                    ended = true;
                    break;
            }
        }

        // None of it yet: it waits in line under another name, or hasn't been seen.
        return ended ? SearchProgress.Ended : SearchProgress.UnderWay;
    }

    /// <summary>An episode as Bazarr has it (<c>GET /api/episodes?episodeid[]=</c>): its numbers and the subtitles it knows of.</summary>
    private async Task<(EpisodeRead Read, BazarrEpisode? Episode)> EpisodeAsync(RequestConfig to, int seriesId, int episodeId, CancellationToken cancellationToken)
    {
        using var message = Message(HttpMethod.Get, to.BazarrUrl!, to.BazarrKey!, string.Create(CultureInfo.InvariantCulture, $"episodes?episodeid[]={episodeId}"));
        var answer = await _reads.SendAsync(message, cancellationToken).ConfigureAwait(false);
        if (answer.Status is 401 or 403)
        {
            return (EpisodeRead.Refused, null);
        }

        if (answer is not { Status: 200, Json: { ValueKind: JsonValueKind.Object } json }
            || !json.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
        {
            return (EpisodeRead.Failed, null);
        }

        // Only that episode of that series is the one asked about.
        foreach (var episode in data.EnumerateArray().Where(e => Number(e, "sonarrEpisodeId") == episodeId && Number(e, "sonarrSeriesId") == seriesId))
        {
            if (Number(episode, "season") is not (>= 0 and var season) || Number(episode, "episode") is not (>= 0 and var number)
                || !episode.TryGetProperty("subtitles", out var subtitles) || subtitles.ValueKind != JsonValueKind.Array)
            {
                return (EpisodeRead.Failed, null);
            }

            // One that can't be read is none of those asked for.
            var known = subtitles.EnumerateArray()
                .Take(MostSubtitles)
                .Select(s => Text(s, "code2") is { } code && Truth(s, "forced") is { } forced && Truth(s, "hi") is { } hi
                    ? new BazarrSubtitle(code, forced, hi, Text(s, "path"), Number(s, "embedded_track_id"))
                    : null)
                .OfType<BazarrSubtitle>()
                .ToArray();
            return (EpisodeRead.Ok, new BazarrEpisode(season, number, known));
        }

        return (EpisodeRead.Missing, null);
    }

    private static HttpRequestMessage Message(HttpMethod method, string url, string key, string path)
    {
        var message = new HttpRequestMessage(method, new Uri($"{url}/api/{path}"));
        message.Headers.Add("X-API-KEY", key);
        return message;
    }

    /// <summary>An episode as Bazarr has it: its season and number, and the subtitles it knows of.</summary>
    private sealed record BazarrEpisode(int Season, int Number, IReadOnlyList<BazarrSubtitle> Subtitles);

    /// <summary>Subtitles Bazarr knows of for an episode: a file (its path) or a track inside the video (its id).</summary>
    private sealed record BazarrSubtitle(string Code, bool Forced, bool HearingImpaired, string? Path, int? Track)
    {
        /// <summary>Whether they are what a request asks for: its language, forced or not, for the deaf and hard of hearing or not.</summary>
        public bool IsFor(SubtitleRequest request) =>
            Code == request.Language && Forced == request.Forced && HearingImpaired == request.HearingImpaired;
    }

    /// <summary>
    /// Bazarr's job for one search, as Bazarr 1.6.2 names it (subtitles/mass_download/series.py,
    /// episode_download_specific_subtitles): "Searching subtitles" while it waits in line; once it runs,
    /// "Searching ES for {series} - S01E02 - {title}" (ES:HI, ES:FORCED); "Searched ES for ..." when it
    /// found something. Its states are pending, running, completed and failed (app/jobs_queue.py), and
    /// its time is when it last changed state.
    /// </summary>
    /// <param name="Label">The language as the name has it: <c>ES</c>, <c>ES:HI</c> or <c>ES:FORCED</c>.</param>
    /// <param name="Episode">The episode as the name has it: <c>S01E02</c>.</param>
    /// <param name="Since">How long ago one that ended may have ended and still be this search's.</param>
    private sealed record SearchJob(string Label, string Episode, DateTimeOffset Since)
    {
        /// <summary>Whether a job, by its name, searches for this episode in this language.</summary>
        public bool Is(string? name) =>
            name is not null
            && (name.StartsWith($"Searching {Label} ", StringComparison.Ordinal) || name.StartsWith($"Searched {Label} ", StringComparison.Ordinal))
            && name.Contains(Episode, StringComparison.Ordinal);
    }
}
