// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.KasuVideoCompanion.Requests;

/// <summary>
/// The settings as an administrator sees them: never a key, only whether there is one. Those of
/// subtitle requests are properties beside the positional ones, so that what was there before keeps
/// its shape; unset, they say what applies while nothing is.
/// </summary>
/// <param name="Revision">The revision, to save with.</param>
/// <param name="Enabled">Whether series can be requested.</param>
/// <param name="MaxPending">How many pending requests one person may have.</param>
/// <param name="SonarrUrl">Sonarr's address.</param>
/// <param name="HasSonarrKey">Whether its key is set.</param>
/// <param name="HasTmdbToken">Whether TMDB's token is set.</param>
/// <param name="Defaults">What an administrator's own request is approved with.</param>
/// <param name="EpisodeCounts">Where the seasons' episode counts come from: <c>sonarr</c>, <c>tmdb</c> or <c>agree</c>.</param>
public sealed record RequestConfigView(
    int Revision,
    bool Enabled,
    int MaxPending,
    string? SonarrUrl,
    bool HasSonarrKey,
    bool HasTmdbToken,
    SendOptions? Defaults,
    string EpisodeCounts)
{
    /// <summary>Gets Bazarr's address; empty when none is set.</summary>
    public string BazarrUrl { get; init; } = string.Empty;

    /// <summary>Gets a value indicating whether Bazarr's key is set (it is never given back).</summary>
    public bool HasBazarrKey { get; init; }

    /// <summary>Gets a value indicating whether subtitles can be requested, as the administrator set it.</summary>
    public bool SubtitlesEnabled { get; init; }

    /// <summary>Gets how many subtitle requests one person may have waiting.</summary>
    public int MaxPendingSubtitles { get; init; } = SubtitleSettings.DefaultMaxPending;
}

/// <summary>What an administrator saves.</summary>
public sealed class RequestConfigInput
{
    /// <summary>Gets or sets the revision they saw.</summary>
    public int Revision { get; set; }

    /// <summary>Gets or sets a value indicating whether series can be requested.</summary>
    public bool Enabled { get; set; }

    /// <summary>Gets or sets how many pending requests one person may have.</summary>
    public int MaxPending { get; set; }

    /// <summary>Gets or sets Sonarr's address; null or empty for none.</summary>
    public string? SonarrUrl { get; set; }

    /// <summary>Gets or sets Sonarr's key; null or empty keeps the saved one (which another address never gets).</summary>
    public string? SonarrKey { get; set; }

    /// <summary>Gets or sets TMDB's read token; null or empty keeps the saved one.</summary>
    public string? TmdbToken { get; set; }

    /// <summary>Gets or sets what an administrator's own request is approved with; null for nothing. Ignored with a new address.</summary>
    public SendOptions? Defaults { get; set; }

    /// <summary>Gets or sets where the seasons' episode counts come from: <c>sonarr</c>, <c>tmdb</c> or <c>agree</c>; null keeps it as it is.</summary>
    public string? EpisodeCounts { get; set; }

    /// <summary>
    /// Gets or sets Bazarr's address: null (a KasuVideo from before subtitle requests) keeps it and its
    /// key, empty clears both.
    /// </summary>
    public string? BazarrUrl { get; set; }

    /// <summary>Gets or sets Bazarr's key; null or empty keeps the saved one (which another address never gets).</summary>
    public string? BazarrKey { get; set; }

    /// <summary>Gets or sets whether subtitles can be requested; null keeps it as it is.</summary>
    public bool? SubtitlesEnabled { get; set; }

    /// <summary>Gets or sets how many subtitle requests one person may have waiting (1 to 50); null keeps it as it is.</summary>
    public int? MaxPendingSubtitles { get; set; }
}

/// <summary>How a save of the settings ended.</summary>
/// <param name="View">The settings as saved.</param>
/// <param name="Error">Why they weren't.</param>
/// <param name="Problems">What is wrong with them, by name.</param>
public sealed record RequestConfigSaved(RequestConfigView? View, RequestError? Error, IReadOnlyDictionary<string, string>? Problems);

/// <summary>Which of the keys.</summary>
public enum RequestKey
{
    /// <summary>Sonarr's.</summary>
    Sonarr,

    /// <summary>TMDB's.</summary>
    Tmdb,

    /// <summary>Bazarr's.</summary>
    Bazarr,
}

/// <summary>Reads and changes the settings of series and subtitle requests, for administrators who are users (never an API key).</summary>
public sealed class RequestConfigService
{
    private const int MaxUrl = 512;
    private const int MaxKey = 128;
    private const int MaxToken = 1024;

    private readonly SavedState<RequestConfig> _saved;
    private readonly RequestGate _gate;
    private readonly ILogger<RequestConfigService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="file">Where the settings are kept.</param>
    /// <param name="gate">Who may change them.</param>
    /// <param name="clock">The time.</param>
    /// <param name="logger">Where changes are noted (never a key or an address).</param>
    public RequestConfigService(IRequestFile file, RequestGate gate, TimeProvider clock, ILogger<RequestConfigService> logger)
    {
        _saved = new SavedState<RequestConfig>(file, clock, RequestConfig.Version, RequestConfig.Initial, config =>
            config.MaxPending is >= 0 and <= RequestConfig.MostPending
            && config.Defaults?.IsValid() != false
            && (config.SonarrUrl is null || Address(config.SonarrUrl) == config.SonarrUrl)
            && (config.SonarrKey is null || ValidKey(config.SonarrKey))
            && (config.TmdbToken is null || ValidToken(config.TmdbToken))
            && config.MaxPendingSubtitles is >= SubtitleSettings.FewestPending and <= RequestConfig.MostPending
            && (config.BazarrUrl is null || Address(config.BazarrUrl) == config.BazarrUrl)
            && (config.BazarrKey is null || ValidKey(config.BazarrKey)));
        _gate = gate;
        _logger = logger;
    }

    /// <summary>Told after the target or TMDB's token changed. A failure there doesn't undo the save.</summary>
    public event Action<RequestConfig, RequestConfig>? Changed;

    /// <summary>The settings, keys included: for the companion itself, never an answer.</summary>
    /// <returns>The settings.</returns>
    /// <exception cref="RequestStoreException">They can't be read.</exception>
    public RequestConfig Current() => _saved.Read();

    /// <summary>The settings, for an administrator.</summary>
    /// <param name="adminId">Who asks.</param>
    /// <returns>The settings, or why not.</returns>
    public RequestResult<RequestConfigView> Get(Guid adminId)
    {
        if (_gate.Admin(adminId).Error is { } refusal)
        {
            return refusal;
        }

        try
        {
            return View(_saved.Read());
        }
        catch (RequestStoreException e)
        {
            _logger.LogError(e, "The settings of series requests can't be read");
            return RequestError.StoreUnavailable;
        }
    }

    /// <summary>
    /// Saves the settings. A new address for Sonarr never gets the saved key (it can do anything, so
    /// it would be handed to whoever answers there) nor the old one's defaults; a new address for
    /// Bazarr never gets Bazarr's saved key either. What subtitle requests add and a save leaves out
    /// (a KasuVideo from before them) stays as it is.
    /// </summary>
    /// <param name="adminId">Who saves.</param>
    /// <param name="input">The settings.</param>
    /// <returns>The settings as saved, or why not.</returns>
    public RequestConfigSaved Save(Guid adminId, RequestConfigInput input) => Change(adminId, current =>
    {
        if (input.Revision != current.Revision)
        {
            return new RequestConfigSaved(null, RequestError.Changed, null);
        }

        var problems = new Dictionary<string, string>(StringComparer.Ordinal);
        if (input.MaxPending is < 0 or > RequestConfig.MostPending)
        {
            problems[nameof(input.MaxPending)] = $"must be from 0 to {RequestConfig.MostPending}";
        }

        var url = string.IsNullOrWhiteSpace(input.SonarrUrl) ? null : Address(input.SonarrUrl);
        if (url is null && !string.IsNullOrWhiteSpace(input.SonarrUrl))
        {
            problems[nameof(input.SonarrUrl)] = "must be an http or https address";
        }

        var sameTarget = url == current.SonarrUrl;
        if (!string.IsNullOrEmpty(input.SonarrKey) && !ValidKey(input.SonarrKey))
        {
            problems[nameof(input.SonarrKey)] = "isn't a key";
        }

        if (!string.IsNullOrEmpty(input.TmdbToken) && !ValidToken(input.TmdbToken))
        {
            problems[nameof(input.TmdbToken)] = "isn't a read access token";
        }

        if (sameTarget && input.Defaults is not null && !input.Defaults.IsValid())
        {
            problems[nameof(input.Defaults)] = "needs a profile, a root folder and a kind";
        }

        var counts = input.EpisodeCounts is null ? current.EpisodeCounts : CountsOf(input.EpisodeCounts);
        if (counts is null)
        {
            problems[nameof(input.EpisodeCounts)] = "must be sonarr, tmdb or agree";
        }

        var bazarr = input.BazarrUrl is null ? current.BazarrUrl : string.IsNullOrWhiteSpace(input.BazarrUrl) ? null : Address(input.BazarrUrl);
        if (bazarr is null && !string.IsNullOrWhiteSpace(input.BazarrUrl))
        {
            problems[nameof(input.BazarrUrl)] = "must be an http or https address";
        }

        if (!string.IsNullOrEmpty(input.BazarrKey) && !ValidKey(input.BazarrKey))
        {
            problems[nameof(input.BazarrKey)] = "isn't a key";
        }

        var maxSubtitles = input.MaxPendingSubtitles ?? current.MaxPendingSubtitles;
        if (maxSubtitles is < SubtitleSettings.FewestPending or > RequestConfig.MostPending)
        {
            problems[nameof(input.MaxPendingSubtitles)] = $"must be from {SubtitleSettings.FewestPending} to {RequestConfig.MostPending}";
        }

        var sameBazarr = bazarr == current.BazarrUrl;
        var next = new RequestConfig
        {
            Revision = current.Revision + 1,
            Enabled = input.Enabled,
            MaxPending = input.MaxPending,
            SonarrUrl = url,
            SonarrKey = url is null ? null : !string.IsNullOrEmpty(input.SonarrKey) ? input.SonarrKey : sameTarget ? current.SonarrKey : null,
            TmdbToken = !string.IsNullOrEmpty(input.TmdbToken) ? input.TmdbToken : current.TmdbToken,
            Defaults = sameTarget ? input.Defaults : null,
            EpisodeCounts = counts ?? current.EpisodeCounts,
            Target = sameTarget ? current.Target : Guid.NewGuid(),
            BazarrUrl = bazarr,
            BazarrKey = bazarr is null ? null : !string.IsNullOrEmpty(input.BazarrKey) ? input.BazarrKey : sameBazarr ? current.BazarrKey : null,
            SubtitlesEnabled = input.SubtitlesEnabled ?? current.SubtitlesEnabled,
            MaxPendingSubtitles = maxSubtitles,
        };
        if (problems.Count == 0 && next.Enabled && !next.Complete())
        {
            problems[nameof(input.Enabled)] = "needs Sonarr's address and key, and TMDB's token";
        }

        // Turned on by this save without what it needs: refused. Left on by a save that took what it
        // needs away (a KasuVideo from before subtitle requests changing Sonarr, say): off, so what is
        // saved says what applies.
        if (next.SubtitlesEnabled && !next.SubtitlesComplete())
        {
            if (input.SubtitlesEnabled != true)
            {
                next = next with { SubtitlesEnabled = false };
            }
            else if (problems.Count == 0)
            {
                problems[nameof(input.SubtitlesEnabled)] = "needs Bazarr's address and key, and Sonarr's";
            }
        }

        return problems.Count > 0 ? new RequestConfigSaved(null, null, problems) : next;
    });

    /// <summary>
    /// Forgets a key, which turns off what needs it: Sonarr's, both kinds of requests; TMDB's, series
    /// requests; Bazarr's, subtitle requests only.
    /// </summary>
    /// <param name="adminId">Who asks.</param>
    /// <param name="key">Which key.</param>
    /// <returns>The settings as saved, or why not.</returns>
    public RequestConfigSaved Forget(Guid adminId, RequestKey key) => Change(adminId, current => current with
    {
        Revision = current.Revision + 1,
        Enabled = key == RequestKey.Bazarr && current.Enabled,
        SonarrKey = key == RequestKey.Sonarr ? null : current.SonarrKey,
        TmdbToken = key == RequestKey.Tmdb ? null : current.TmdbToken,
        BazarrKey = key == RequestKey.Bazarr ? null : current.BazarrKey,
        SubtitlesEnabled = key == RequestKey.Tmdb && current.SubtitlesEnabled,
    });

    /// <summary>Whether <paramref name="token"/> looks like a TMDB read token (three parts of base64url): it goes in a header.</summary>
    /// <param name="token">The token.</param>
    /// <returns>True when it does.</returns>
    public static bool ValidToken(string token) =>
        token.Length <= MaxToken
        && token.Split('.') is { Length: 3 } parts
        && parts.All(p => p.Length > 0 && p.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'));

    /// <summary>
    /// Which address and key a check is about: both given, or both saved. Never one of each: an
    /// address given would get the saved key, whoever answers there.
    /// </summary>
    /// <param name="url">The address given, if one was.</param>
    /// <param name="key">The key given, if one was.</param>
    /// <param name="saved">The settings.</param>
    /// <param name="which">The address and key; null when none are saved.</param>
    /// <returns>False when only one was given, or one that can't be one.</returns>
    public static bool WhatToCheck(string? url, string? key, RequestConfig saved, out (string Url, string Key)? which) =>
        WhatToCheck(url, key, saved.SonarrUrl, saved.SonarrKey, out which);

    /// <summary>
    /// Which address and key a check of Bazarr is about, as <see cref="WhatToCheck(string?, string?, RequestConfig, out ValueTuple{string, string}?)"/>
    /// says for Sonarr: both given, or both saved, never one of each.
    /// </summary>
    /// <param name="url">The address given, if one was.</param>
    /// <param name="key">The key given, if one was.</param>
    /// <param name="saved">The settings.</param>
    /// <param name="which">The address and key; null when none are saved.</param>
    /// <returns>False when only one was given, or one that can't be one.</returns>
    public static bool WhatToCheckOfBazarr(string? url, string? key, RequestConfig saved, out (string Url, string Key)? which) =>
        WhatToCheck(url, key, saved.BazarrUrl, saved.BazarrKey, out which);

    private static bool WhatToCheck(string? url, string? key, string? savedUrl, string? savedKey, out (string Url, string Key)? which)
    {
        which = null;
        if (string.IsNullOrEmpty(url) && string.IsNullOrEmpty(key))
        {
            which = savedUrl is not null && savedKey is not null ? (savedUrl, savedKey) : null;
            return true;
        }

        if (string.IsNullOrEmpty(url) || string.IsNullOrEmpty(key) || Address(url) is not { } address || !ValidKey(key))
        {
            return false;
        }

        which = (address, key);
        return true;
    }

    private static bool ValidKey(string key) => key.Length is >= 16 and <= MaxKey && key.All(char.IsAsciiLetterOrDigit);

    /// <summary>
    /// <paramref name="raw"/> as the address to keep, or null if it isn't one: http or https,
    /// without a query, fragment or user info. Any host may be named, as Sonarr and Bazarr are usually
    /// on the server's own network: only an administrator sets it.
    /// </summary>
    private static string? Address(string raw) =>
        raw.Length <= MaxUrl
        && Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
        && uri.Host.Length > 0
        && !raw.AsSpan().ContainsAny('?', '#', '@')
            ? uri.AbsoluteUri.TrimEnd('/')
            : null;

    private static RequestConfigView View(RequestConfig config) => new(
        config.Revision,
        config.Enabled,
        config.MaxPending,
        config.SonarrUrl,
        config.SonarrKey is not null,
        config.TmdbToken is not null,
        config.Defaults,
        NameOf(config.EpisodeCounts))
    {
        BazarrUrl = config.BazarrUrl ?? string.Empty,
        HasBazarrKey = config.BazarrKey is not null,
        SubtitlesEnabled = config.SubtitlesEnabled,
        MaxPendingSubtitles = config.MaxPendingSubtitles,
    };

    /// <summary>A setting's name, as the routes say it.</summary>
    /// <param name="counts">The setting.</param>
    /// <returns>Its name.</returns>
    public static string NameOf(EpisodeCounts counts) => counts switch
    {
        EpisodeCounts.Tmdb => "tmdb",
        EpisodeCounts.Agree => "agree",
        _ => "sonarr",
    };

    private static EpisodeCounts? CountsOf(string name) => name switch
    {
        "sonarr" => EpisodeCounts.Sonarr,
        "tmdb" => EpisodeCounts.Tmdb,
        "agree" => EpisodeCounts.Agree,
        _ => null,
    };

    private RequestConfigSaved Change(Guid adminId, Func<RequestConfig, Outcome> change)
    {
        if (_gate.Admin(adminId).Error is { } refusal)
        {
            return new RequestConfigSaved(null, refusal, null);
        }

        RequestConfig? before = null;
        RequestConfig? after = null;
        RequestConfigSaved saved;
        try
        {
            saved = _saved.Update<RequestConfigSaved>(current =>
            {
                var outcome = change(current);
                before = current;
                after = outcome.Next;
                return (outcome.Refused ?? new RequestConfigSaved(View(outcome.Next!), null, null), outcome.Next);
            });
        }
        catch (RequestStoreException e)
        {
            _logger.LogError(e, "The settings of series requests can't be read or saved");
            return new RequestConfigSaved(null, RequestError.StoreUnavailable, null);
        }

        if (after is not null)
        {
            _logger.LogInformation("{Admin} saved the settings of series requests", adminId);
            try
            {
                Changed?.Invoke(before!, after);
            }
            catch (RequestStoreException e)
            {
                // Nothing is sent to the wrong target meanwhile: a claim compares the request's own.
                _logger.LogError(e, "The requests couldn't be told that the settings changed");
            }
        }

        return saved;
    }

    /// <summary>What a change made of the settings: new ones, or a refusal.</summary>
    private readonly record struct Outcome(RequestConfig? Next, RequestConfigSaved? Refused)
    {
        public static implicit operator Outcome(RequestConfig next) => new(next, null);

        public static implicit operator Outcome(RequestConfigSaved refused) => new(null, refused);
    }
}
