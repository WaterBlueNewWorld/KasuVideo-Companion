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
    /// <summary>Bazarr downloaded subtitles for it.</summary>
    Found,

    /// <summary>Bazarr's providers had nothing (or were in trouble): another time may do.</summary>
    Nothing,

    /// <summary>Bazarr doesn't know the episode.</summary>
    NotThere,

    /// <summary>Bazarr doesn't take the key.</summary>
    Refused,

    /// <summary>Bazarr found them and couldn't save them.</summary>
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

    /// <summary>Has Bazarr search its providers for an episode's subtitles and download the best. It can take a minute.</summary>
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
/// messages (its 500s carry its providers' errors) are never read, logged or passed on: only the
/// status says what happened.
/// </summary>
public sealed class BazarrClient : ISubtitleSource, IDisposable
{
    /// <summary>How long one episode's search may take: Bazarr asks each of its providers before it answers.</summary>
    public static readonly TimeSpan SearchTimeout = TimeSpan.FromSeconds(120);

    private const int MaxName = 100;
    private const int MostLanguages = 1000;

    private readonly OutsideJson _reads;
    private readonly OutsideJson _searches;

    /// <summary>Creates the client.</summary>
    /// <param name="reads">Asks its questions.</param>
    /// <param name="searches">Asks for searches: on connections of their own (one used again may be closed at the other end, and a search sent twice), waited for <see cref="SearchTimeout"/>.</param>
    public BazarrClient(OutsideJson reads, OutsideJson searches)
    {
        _reads = reads;
        _searches = searches;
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

        var path = string.Create(
            CultureInfo.InvariantCulture,
            $"episodes/subtitles?seriesid={seriesId}&episodeid={episodeId}&language={Uri.EscapeDataString(request.Language)}&forced={Flag(request.Forced)}&hi={Flag(request.HearingImpaired)}");
        using var message = Message(HttpMethod.Patch, to.BazarrUrl, to.BazarrKey, path);

        // Empty, but there: a request without a body whose connection closes before an answer is sent
        // again by .NET (up to three times), and a search would be.
        message.Content = new ByteArrayContent([]);
        var answer = await _searches.SendAsync(message, cancellationToken).ConfigureAwait(false);
        return answer.Status switch
        {
            >= 200 and < 300 => SubtitleSearch.Found,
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

    private static TargetReply Why(OutsideAnswer answer) => answer.Status is 401 or 403 ? TargetReply.Refused : TargetReply.Unavailable;

    private static string? Text(JsonElement json, string name) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static HttpRequestMessage Message(HttpMethod method, string url, string key, string path)
    {
        var message = new HttpRequestMessage(method, new Uri($"{url}/api/{path}"));
        message.Headers.Add("X-API-KEY", key);
        return message;
    }
}
