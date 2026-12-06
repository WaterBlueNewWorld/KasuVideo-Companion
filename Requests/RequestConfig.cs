// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

namespace Jellyfin.Plugin.KasuVideoCompanion.Requests;

/// <summary>
/// The settings of series requests and subtitle requests, with their keys, in one file of their own
/// (<c>series-requests-settings.json</c>). Not in the plugin's configuration: Jellyfin hands that
/// to every administrator and API key, and takes it back changed, so someone could read the keys
/// or point the target's address (and with it the key) somewhere else.
/// </summary>
public sealed record RequestConfig
{
    /// <summary>The file's name in the plugin's data folder.</summary>
    public const string FileName = "series-requests-settings.json";

    /// <summary>The version this companion reads and writes.</summary>
    public const int Version = 1;

    /// <summary>The most pending requests one person may be allowed.</summary>
    public const int MostPending = 50;

    /// <summary>What applies until an administrator changes it: off, with nothing set.</summary>
    public static readonly RequestConfig Initial = new();

    /// <summary>Gets how often it was saved; an administrator's save names the one they saw.</summary>
    public int Revision { get; init; }

    /// <summary>Gets a value indicating whether series can be requested.</summary>
    public bool Enabled { get; init; }

    /// <summary>Gets how many pending requests one person may have.</summary>
    public int MaxPending { get; init; } = RequestSettings.DefaultMaxPending;

    /// <summary>Gets Sonarr's address, without a slash at its end.</summary>
    public string? SonarrUrl { get; init; }

    /// <summary>Gets Sonarr's API key. It can do anything to that Sonarr, and goes nowhere but its address.</summary>
    public string? SonarrKey { get; init; }

    /// <summary>Gets TMDB's read token.</summary>
    public string? TmdbToken { get; init; }

    /// <summary>Gets what an administrator's own request is approved with.</summary>
    public SendOptions? Defaults { get; init; }

    /// <summary>Gets where the seasons' episode counts that members see come from.</summary>
    public EpisodeCounts EpisodeCounts { get; init; }

    /// <summary>Gets which target this is: another id whenever the address changes.</summary>
    public Guid Target { get; init; }

    /// <summary>Gets Bazarr's address, without a slash at its end: where subtitle requests are searched for.</summary>
    public string? BazarrUrl { get; init; }

    /// <summary>Gets Bazarr's API key. It can change that Bazarr's settings, and goes nowhere but its address.</summary>
    public string? BazarrKey { get; init; }

    /// <summary>Gets a value indicating whether subtitles can be requested (once Bazarr and Sonarr are set).</summary>
    public bool SubtitlesEnabled { get; init; }

    /// <summary>Gets how many subtitle requests one person may have waiting for an administrator.</summary>
    public int MaxPendingSubtitles { get; init; } = SubtitleSettings.DefaultMaxPending;

    /// <summary>Gets a value indicating whether everything needed is set.</summary>
    public bool Complete() => SonarrUrl is not null && SonarrKey is not null && TmdbToken is not null;

    /// <summary>The settings the rules read.</summary>
    /// <returns>The settings; off while something needed isn't set.</returns>
    public RequestSettings ToSettings() => new(Enabled && Complete(), MaxPending, Defaults, Target);

    /// <summary>
    /// Gets a value indicating whether everything subtitle requests need is set: Bazarr's address and
    /// key, and Sonarr's (Bazarr knows series and episodes by Sonarr's ids). TMDB isn't needed.
    /// </summary>
    /// <returns>True when it is.</returns>
    public bool SubtitlesComplete() => BazarrUrl is not null && BazarrKey is not null && SonarrUrl is not null && SonarrKey is not null;

    /// <summary>The settings the rules of subtitle requests read.</summary>
    /// <returns>The settings; off while something needed isn't set.</returns>
    public SubtitleSettings ToSubtitleSettings() => new(SubtitlesEnabled && SubtitlesComplete(), MaxPendingSubtitles);

    /// <summary>Never its keys: a record would otherwise print them wherever it is logged.</summary>
    /// <returns>Its revision.</returns>
    public override string ToString() => $"RequestConfig {Revision}";
}

/// <summary>Where the seasons' episode counts that members see come from.</summary>
public enum EpisodeCounts
{
    /// <summary>
    /// Sonarr's, which it has only of a series it has; and only for a series someone's approved request
    /// put there, so that a count never tells a member what the server has in a library they can't see.
    /// </summary>
    Sonarr,

    /// <summary>TMDB's, which may number seasons otherwise than Sonarr does.</summary>
    Tmdb,

    /// <summary>
    /// Only where the two agree: Sonarr's and TMDB's count are the same (for a series Sonarr may be asked
    /// about, as for <see cref="Sonarr"/>), or else TMDB lists the same seasons as Sonarr's lookup.
    /// </summary>
    Agree,
}
