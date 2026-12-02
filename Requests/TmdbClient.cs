// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Jellyfin.Plugin.KasuVideoCompanion.Requests;

/// <summary>Why TMDB gave nothing.</summary>
public enum TmdbFailure
{
    /// <summary>It did.</summary>
    None,

    /// <summary>There is no token.</summary>
    NotSet,

    /// <summary>It doesn't take the token.</summary>
    Refused,

    /// <summary>It has no such title.</summary>
    NotFound,

    /// <summary>It can't be reached, asked to be left alone, or answered something else.</summary>
    Unavailable,
}

/// <summary>What TMDB gave, or why not.</summary>
/// <typeparam name="T">What it gave.</typeparam>
/// <param name="Value">What it gave.</param>
/// <param name="Failure">Why not.</param>
public sealed record TmdbAnswer<T>(T? Value, TmdbFailure Failure)
    where T : class;

/// <summary>A series in a list.</summary>
/// <param name="Id">Its TMDB id.</param>
/// <param name="Name">Its name, in the language asked for if TMDB has it.</param>
/// <param name="OriginalName">Its original name.</param>
/// <param name="Year">The year it first aired, or 0.</param>
/// <param name="Overview">What it is about.</param>
/// <param name="Poster">Its poster's path on TMDB's picture server, or null.</param>
/// <param name="Adult">Marked as adult.</param>
/// <param name="Softcore">Marked as softcore.</param>
public sealed record TmdbSeries(int Id, string Name, string OriginalName, int Year, string Overview, string? Poster, bool Adult, bool Softcore);

/// <summary>A page of a list.</summary>
/// <param name="Series">The series on it.</param>
/// <param name="HasMore">Whether another page follows.</param>
public sealed record TmdbPage(IReadOnlyList<TmdbSeries> Series, bool HasMore);

/// <summary>A series by itself.</summary>
/// <param name="Series">What lists say of it.</param>
/// <param name="TvdbId">Its TVDB id, or null.</param>
/// <param name="Ratings">Who it is for.</param>
/// <param name="Episodes">How many episodes each season has, by TMDB's numbers; 0 is the specials.</param>
public sealed record TmdbTitle(TmdbSeries Series, int? TvdbId, TitleRatings Ratings, IReadOnlyDictionary<int, int>? Episodes = null);

/// <summary>
/// TMDB, where series are found (<see href="https://developer.themoviedb.org"/>). Its answers are
/// kept a short while, and forgotten with its token. Only a few calls run at a time, and none
/// while it asks to be left alone. Everything read is checked: it ends up in people's browsers.
/// </summary>
public sealed class TmdbClient : IDisposable
{
    /// <summary>The last page TMDB has of anything.</summary>
    public const int LastPage = 500;

    private const int MaxText = 2000;
    private const int MaxName = 300;

    private static readonly Uri Tmdb = new("https://api.themoviedb.org/3/");
    private static readonly TimeSpan LongestPause = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan DefaultPause = TimeSpan.FromSeconds(10);

    /// <summary>The app's languages, as TMDB names them.</summary>
    private static readonly Dictionary<string, string> Languages = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"] = "en-US",
        ["en-GB"] = "en-GB",
        ["es"] = "es-ES",
        ["es-MX"] = "es-MX",
        ["ja"] = "ja-JP",
        ["zh"] = "zh-CN",
    };

    private readonly OutsideJson _outside;
    private readonly Func<string?> _token;
    private readonly TimeProvider _clock;
    private readonly Uri _address;
    private readonly SemaphoreSlim _few = new(4);
    private readonly FreshCache<TmdbAnswer<TmdbPage>> _pages;
    private readonly FreshCache<TmdbAnswer<TmdbTitle>> _titles;
    private readonly FreshCache<TmdbAnswer<TitleRatings>> _ratings;
    private long _pausedUntil;

    /// <summary>Creates the client.</summary>
    /// <param name="outside">Asks other servers.</param>
    /// <param name="token">TMDB's read token, or null while there is none.</param>
    /// <param name="clock">The time.</param>
    /// <param name="address">Where TMDB is; the tests have their own.</param>
    public TmdbClient(OutsideJson outside, Func<string?> token, TimeProvider clock, Uri? address = null)
    {
        _outside = outside;
        _token = token;
        _clock = clock;
        _address = address ?? Tmdb;
        _pages = new FreshCache<TmdbAnswer<TmdbPage>>(clock, TimeSpan.FromMinutes(10), 200);
        _titles = new FreshCache<TmdbAnswer<TmdbTitle>>(clock, TimeSpan.FromMinutes(10), 200);
        _ratings = new FreshCache<TmdbAnswer<TitleRatings>>(clock, TimeSpan.FromHours(1), 2000);
    }

    /// <summary>TMDB's name for an app language; English for one it isn't.</summary>
    /// <param name="language">The app's language.</param>
    /// <returns>TMDB's.</returns>
    public static string LanguageOf(string? language) => Languages.GetValueOrDefault(language ?? string.Empty, "en-US");

    /// <summary>Series by name.</summary>
    /// <param name="query">The name.</param>
    /// <param name="page">Which page, from 1.</param>
    /// <param name="language">The app's language.</param>
    /// <param name="adult">Whether titles marked as adult are wanted.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <returns>The page.</returns>
    public Task<TmdbAnswer<TmdbPage>> SearchAsync(string query, int page, string? language, bool adult, CancellationToken cancellationToken)
    {
        var path = string.Create(
            CultureInfo.InvariantCulture,
            $"search/tv?query={Uri.EscapeDataString(query)}&include_adult={(adult ? "true" : "false")}&page={page}&language={LanguageOf(language)}");
        return _pages.GetAsync(path, () => AskAsync(path, json => Page(json, page)), Worth, cancellationToken);
    }

    /// <summary>The series people look at this week.</summary>
    /// <param name="page">Which page, from 1.</param>
    /// <param name="language">The app's language.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <returns>The page.</returns>
    public Task<TmdbAnswer<TmdbPage>> TrendingAsync(int page, string? language, CancellationToken cancellationToken)
    {
        var path = string.Create(CultureInfo.InvariantCulture, $"trending/tv/week?page={page}&language={LanguageOf(language)}");
        return _pages.GetAsync(path, () => AskAsync(path, json => Page(json, page)), Worth, cancellationToken);
    }

    /// <summary>One series, with its TVDB id and ratings.</summary>
    /// <param name="id">Its TMDB id.</param>
    /// <param name="language">The app's language.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <returns>The series.</returns>
    public Task<TmdbAnswer<TmdbTitle>> TitleAsync(int id, string? language, CancellationToken cancellationToken)
    {
        var path = string.Create(CultureInfo.InvariantCulture, $"tv/{id}?append_to_response=external_ids,content_ratings&language={LanguageOf(language)}");
        return _titles.GetAsync(path, () => AskAsync(path, json => Title(json, id)), Worth, cancellationToken);
    }

    /// <summary>A series' ratings.</summary>
    /// <param name="series">The series, from a list.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <returns>Who it is for.</returns>
    public Task<TmdbAnswer<TitleRatings>> RatingsAsync(TmdbSeries series, CancellationToken cancellationToken)
    {
        var path = string.Create(CultureInfo.InvariantCulture, $"tv/{series.Id}/content_ratings");
        var key = $"{path} {series.Adult} {series.Softcore}";
        return _ratings.GetAsync(
            key,
            () => AskAsync(path, json => Ratings(json) is { } ratings ? new TitleRatings(series.Adult, series.Softcore, ratings) : null),
            Worth,
            cancellationToken);
    }

    /// <summary>Whether TMDB takes <paramref name="token"/>.</summary>
    /// <param name="token">A token.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns><see cref="TmdbFailure.None"/> when it does.</returns>
    public async Task<TmdbFailure> CheckAsync(string token, CancellationToken cancellationToken)
    {
        var answer = await SendAsync("authentication", token, cancellationToken).ConfigureAwait(false);
        return answer switch
        {
            { Status: 200, Json: { ValueKind: JsonValueKind.Object } json } when Flag(json, "success") => TmdbFailure.None,
            { Status: 401 or 403 } => TmdbFailure.Refused,
            _ => TmdbFailure.Unavailable,
        };
    }

    /// <summary>Forgets everything TMDB gave: its token changed, or is gone.</summary>
    public void Forget()
    {
        _pages.Clear();
        _titles.Clear();
        _ratings.Clear();
        Interlocked.Exchange(ref _pausedUntil, 0);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _few.Dispose();
        _outside.Dispose();
    }

    private static bool Worth<T>(TmdbAnswer<T> answer)
        where T : class => answer.Failure is TmdbFailure.None or TmdbFailure.NotFound;

    private static TmdbPage? Page(JsonElement json, int page)
    {
        if (Number(json, "page") != page || !json.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var series = results.EnumerateArray().Select(Series).OfType<TmdbSeries>().DistinctBy(s => s.Id).ToArray();
        return new TmdbPage(series, page < Math.Min(LastPage, Number(json, "total_pages") ?? 0));
    }

    private static TmdbSeries? Series(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object || Number(json, "id") is not { } id || id <= 0)
        {
            return null;
        }

        var original = PlainText.Line(Text(json, "original_name"), MaxName);
        var name = PlainText.Line(Text(json, "name"), MaxName) ?? original;

        // A mark that isn't there, or isn't a yes or no, counts as a yes: limited accounts don't get it.
        return name is null ? null : new TmdbSeries(
            id,
            name,
            original ?? name,
            Year(Text(json, "first_air_date")),
            PlainText.Line(Text(json, "overview"), MaxText) ?? string.Empty,
            Poster(Text(json, "poster_path")),
            !json.TryGetProperty("adult", out var adult) || adult.ValueKind != JsonValueKind.False,
            json.TryGetProperty("softcore", out var softcore) && softcore.ValueKind != JsonValueKind.False);
    }

    private static TmdbTitle? Title(JsonElement json, int id)
    {
        if (Series(json) is not { } series || series.Id != id
            || !json.TryGetProperty("content_ratings", out var rated) || Ratings(rated) is not { } ratings)
        {
            return null;
        }

        var tvdb = json.TryGetProperty("external_ids", out var ids) ? Number(ids, "tvdb_id") : null;
        return new TmdbTitle(series, tvdb > 0 ? tvdb : null, new TitleRatings(series.Adult, series.Softcore, ratings), Episodes(json));
    }

    /// <summary>Each season's episode count; a season listed twice, or without numbers, isn't counted.</summary>
    private static Dictionary<int, int> Episodes(JsonElement json)
    {
        var counts = new Dictionary<int, int>();
        if (!json.TryGetProperty("seasons", out var seasons) || seasons.ValueKind != JsonValueKind.Array)
        {
            return counts;
        }

        var twice = new HashSet<int>();
        foreach (var season in seasons.EnumerateArray().Take(RequestService.MaxSeasons))
        {
            if (season.ValueKind == JsonValueKind.Object && Number(season, "season_number") is >= 0 and var number && Number(season, "episode_count") is >= 0 and var count)
            {
                if (!counts.TryAdd(number, count))
                {
                    twice.Add(number);
                }
            }
        }

        foreach (var number in twice)
        {
            counts.Remove(number);
        }

        return counts;
    }

    private static Dictionary<string, string>? Ratings(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var ratings = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var result in results.EnumerateArray())
        {
            if (Text(result, "iso_3166_1") is { Length: 2 } country && Text(result, "rating")?.Trim() is { Length: > 0 and <= 20 } rating)
            {
                // Two for one country: neither is trusted.
                ratings[country] = ratings.ContainsKey(country) && ratings[country] != rating ? "?" : rating;
            }
        }

        return ratings;
    }

    private static string? Poster(string? path) =>
        path is { Length: > 5 and <= 100 }
        && path[0] == '/'
        && (path.EndsWith(".jpg", StringComparison.Ordinal) || path.EndsWith(".png", StringComparison.Ordinal))
        && path[1..^4].All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            ? path
            : null;

    private static int Year(string? date) =>
        date is { Length: 10 } && DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day.Year : 0;

    private static string? Text(JsonElement json, string name) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? Number(JsonElement json, string name) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : null;

    private static bool Flag(JsonElement json, string name) => json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private async Task<TmdbAnswer<T>> AskAsync<T>(string path, Func<JsonElement, T?> read)
        where T : class
    {
        if (_token() is not { } token)
        {
            return new TmdbAnswer<T>(null, TmdbFailure.NotSet);
        }

        // Nobody's leaving stops it: others may be waiting for the same answer.
        await _few.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        OutsideAnswer answer;
        try
        {
            if (_clock.GetUtcNow().UtcTicks < Interlocked.Read(ref _pausedUntil))
            {
                return new TmdbAnswer<T>(null, TmdbFailure.Unavailable);
            }

            answer = await SendAsync(path, token, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _few.Release();
        }

        switch (answer)
        {
            case { Status: 200, Json: { ValueKind: JsonValueKind.Object } json }:
                // It has answered "not found" with a 200 before.
                return json.TryGetProperty("status_code", out _) || read(json) is not { } value
                    ? new TmdbAnswer<T>(null, TmdbFailure.Unavailable)
                    : new TmdbAnswer<T>(value, TmdbFailure.None);
            case { Status: 404, Json: { ValueKind: JsonValueKind.Object } json } when Number(json, "status_code") is 34 or 6:
                return new TmdbAnswer<T>(null, TmdbFailure.NotFound);
            case { Status: 401 or 403 }:
                return new TmdbAnswer<T>(null, TmdbFailure.Refused);
            case { Status: 429 }:
                var pause = answer.RetryAfter is { } asked && asked > TimeSpan.Zero ? asked : DefaultPause;
                Interlocked.Exchange(ref _pausedUntil, (_clock.GetUtcNow() + (pause < LongestPause ? pause : LongestPause)).UtcTicks);
                return new TmdbAnswer<T>(null, TmdbFailure.Unavailable);
            default:
                return new TmdbAnswer<T>(null, TmdbFailure.Unavailable);
        }
    }

    private async Task<OutsideAnswer> SendAsync(string path, string token, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_address, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await _outside.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }
}
