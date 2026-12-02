// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

namespace Jellyfin.Plugin.KasuVideoCompanion.Requests;

/// <summary>What the target said to a question.</summary>
public enum TargetReply
{
    /// <summary>It answered.</summary>
    Ok,

    /// <summary>It answered that there is no such thing.</summary>
    None,

    /// <summary>It doesn't take the key.</summary>
    Refused,

    /// <summary>It answered, and isn't one this companion can use (something else, or too old).</summary>
    NotOne,

    /// <summary>It can't be asked just now.</summary>
    Unavailable,
}

/// <summary>An answer, or why there isn't one.</summary>
/// <typeparam name="T">The answer.</typeparam>
/// <param name="Reply">What it said.</param>
/// <param name="Value">The answer, when it is <see cref="TargetReply.Ok"/>.</param>
public sealed record TargetAnswer<T>(TargetReply Reply, T? Value)
    where T : class;

/// <summary>A series as the target's lookup names it.</summary>
/// <param name="TvdbId">Its TVDB id.</param>
/// <param name="Title">Its title.</param>
/// <param name="Year">Its first year, or 0.</param>
/// <param name="Seasons">The seasons it has, ascending; 0 is the specials.</param>
public sealed record LookedUpSeries(int TvdbId, string Title, int Year, IReadOnlyList<int> Seasons);

/// <summary>A series the target has.</summary>
/// <param name="Id">The target's own id for it.</param>
/// <param name="ProfileId">Its quality profile.</param>
/// <param name="Type">What kind it is, if that is known here.</param>
/// <param name="MonitoredSeasons">The seasons it looks for, ascending.</param>
public sealed record TargetSeries(int Id, int ProfileId, SeriesType? Type, IReadOnlyList<int> MonitoredSeasons)
{
    /// <summary>Gets how far it is, by season.</summary>
    public IReadOnlyDictionary<int, SeasonProgress> Progress { get; init; } = new Dictionary<int, SeasonProgress>();
}

/// <summary>How far the target is with a season.</summary>
/// <param name="Files">How many of its episodes it has (a file with two counts as two).</param>
/// <param name="Aired">How many it looks for that have aired, and what it has besides.</param>
/// <param name="MoreToCome">Whether an episode it looks for is yet to air.</param>
/// <param name="Total">How many episodes the season has, aired or not, looked for or not; null when it didn't say.</param>
public sealed record SeasonProgress(int Files, int Aired, bool MoreToCome, int? Total = null)
{
    /// <summary>Nothing.</summary>
    public static readonly SeasonProgress Nothing = new(0, 0, false);
}

/// <summary>What the target is downloading of a series.</summary>
/// <param name="Seasons">The seasons, each once.</param>
public sealed record TargetDownloads(IReadOnlyList<int> Seasons)
{
    /// <summary>Whether it downloads something of a season that passes.</summary>
    /// <param name="wanted">Which seasons count.</param>
    /// <returns>True when it does.</returns>
    public bool Any(Func<int, bool> wanted) => Seasons.Any(wanted);
}

/// <summary>What a request can be approved with.</summary>
/// <param name="Profiles">The quality profiles.</param>
/// <param name="RootFolders">The root folders.</param>
public sealed record TargetChoices(IReadOnlyList<TargetProfile> Profiles, IReadOnlyList<TargetFolder> RootFolders);

/// <summary>A quality profile.</summary>
/// <param name="Id">Its id.</param>
/// <param name="Name">Its name.</param>
public sealed record TargetProfile(int Id, string Name);

/// <summary>A root folder.</summary>
/// <param name="Path">Its path.</param>
/// <param name="Accessible">Whether the target can use it.</param>
public sealed record TargetFolder(string Path, bool Accessible);

/// <summary>What became of an add.</summary>
public enum AddReply
{
    /// <summary>It has the series now.</summary>
    Added,

    /// <summary>It refused it, and changed nothing.</summary>
    Refused,

    /// <summary>It was never asked: the question didn't get past the key, or past what is in front of it.</summary>
    NotAsked,

    /// <summary>It may have it or not. Only asking it can tell.</summary>
    Unclear,
}

/// <summary>
/// Where approved requests go (<see cref="SonarrClient"/>). Everything is asked of the target one
/// names, so what is done for one request is all done at one place, whatever is saved meanwhile.
/// </summary>
public interface ISeriesTarget
{
    /// <summary>The series with a TVDB id, as it would be added.</summary>
    /// <param name="to">The target.</param>
    /// <param name="tvdbId">The id.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>The series; <see cref="TargetReply.None"/> when it knows no such series.</returns>
    Task<TargetAnswer<LookedUpSeries>> LookupAsync(RequestConfig to, int tvdbId, CancellationToken cancellationToken);

    /// <summary>The series with a TVDB id, if the target has it.</summary>
    /// <param name="to">The target.</param>
    /// <param name="tvdbId">The id.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>The series; <see cref="TargetReply.None"/> only when it answered that it doesn't have it.</returns>
    Task<TargetAnswer<TargetSeries>> FindAsync(RequestConfig to, int tvdbId, CancellationToken cancellationToken);

    /// <summary>Adds a series with the request's seasons and options, and has it looked for.</summary>
    /// <param name="to">The target.</param>
    /// <param name="request">The request.</param>
    /// <param name="series">The series, as the lookup names it.</param>
    /// <param name="cancellationToken">Stops it, which leaves it unclear.</param>
    /// <returns>What became of it, and the target's own id for it when it was added.</returns>
    Task<(AddReply Reply, int? SeriesId)> AddAsync(RequestConfig to, SeriesRequest request, LookedUpSeries series, CancellationToken cancellationToken);

    /// <summary>What the target is downloading of a series it has.</summary>
    /// <param name="to">The target.</param>
    /// <param name="seriesId">The target's own id for it.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>The seasons.</returns>
    Task<TargetAnswer<TargetDownloads>> DownloadingAsync(RequestConfig to, int seriesId, CancellationToken cancellationToken);

    /// <summary>What a request can be approved with.</summary>
    /// <param name="to">The target.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>The choices.</returns>
    Task<TargetAnswer<TargetChoices>> ChoicesAsync(RequestConfig to, CancellationToken cancellationToken);

    /// <summary>Whether an address and key are a target's that can be used.</summary>
    /// <param name="url">The address.</param>
    /// <param name="key">The key.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns><see cref="TargetReply.Ok"/> when they are.</returns>
    Task<TargetReply> CheckAsync(string url, string key, CancellationToken cancellationToken);
}
