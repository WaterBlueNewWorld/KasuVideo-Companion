// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

namespace Jellyfin.Plugin.KasuVideoCompanion.Requests;

/// <summary>A series as the target has it, for a report about it.</summary>
/// <param name="Id">The target's id for it.</param>
/// <param name="Title">Its title there.</param>
/// <param name="Seasons">Its seasons, in order.</param>
public sealed record TargetShow(int Id, string Title, IReadOnlyList<TargetShowSeason> Seasons);

/// <summary>A season as the target has it.</summary>
/// <param name="Number">Its number; 0 is the specials.</param>
/// <param name="Monitored">Whether the target looks for its episodes.</param>
/// <param name="MoreToCome">Whether an episode of it is still to air.</param>
public sealed record TargetShowSeason(int Number, bool Monitored, bool MoreToCome);

/// <summary>An episode as the target has it.</summary>
/// <param name="Id">The target's id for it.</param>
/// <param name="Number">Its number in its season.</param>
/// <param name="Monitored">Whether the target looks for it.</param>
/// <param name="FileId">Its file's id, if it has one.</param>
/// <param name="AirsAt">When it airs or aired, if known.</param>
/// <param name="Title">Its title, if it has one.</param>
public sealed record TargetEpisode(int Id, int Number, bool Monitored, int? FileId, DateTime? AirsAt, string? Title = null);

/// <summary>An episode's file as the target describes it.</summary>
/// <param name="Id">The file's id there.</param>
/// <param name="Quality">Its quality's name (<c>WEBDL-1080p</c>).</param>
/// <param name="Languages">The languages the target takes it to be in.</param>
/// <param name="Audio">Its audio tracks' languages, as the file says.</param>
/// <param name="Subtitles">Its subtitles' languages, as the file says.</param>
/// <param name="Size">Its size in bytes.</param>
public sealed record TargetFile(int Id, string Quality, IReadOnlyList<string> Languages, IReadOnlyList<string> Audio, IReadOnlyList<string> Subtitles, long Size);

/// <summary>
/// What reports need of the target (Sonarr): what it has of a series, and the fixes an administrator
/// may ask for. Every id it is given was read from it by the companion, never taken from a browser.
/// </summary>
public interface IReportTarget
{
    /// <summary>The series with that TVDB id, as the target has it.</summary>
    /// <param name="to">The target's settings.</param>
    /// <param name="tvdbId">The series' TVDB id.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>The series; <see cref="TargetReply.None"/> when the target doesn't have it.</returns>
    Task<TargetAnswer<TargetShow>> ShowAsync(RequestConfig to, int tvdbId, CancellationToken cancellationToken);

    /// <summary>A season's episodes.</summary>
    /// <param name="to">The target's settings.</param>
    /// <param name="seriesId">The target's id for the series.</param>
    /// <param name="season">The season.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>Its episodes, in order.</returns>
    Task<TargetAnswer<IReadOnlyList<TargetEpisode>>> EpisodesAsync(RequestConfig to, int seriesId, int season, CancellationToken cancellationToken);

    /// <summary>An episode's file.</summary>
    /// <param name="to">The target's settings.</param>
    /// <param name="fileId">The file's id there.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>The file.</returns>
    Task<TargetAnswer<TargetFile>> FileAsync(RequestConfig to, int fileId, CancellationToken cancellationToken);

    /// <summary>Has the target look for these episodes now.</summary>
    /// <param name="to">The target's settings.</param>
    /// <param name="episodeIds">The episodes.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>Whether it took it.</returns>
    Task<TargetReply> SearchAsync(RequestConfig to, IReadOnlyList<int> episodeIds, CancellationToken cancellationToken);

    /// <summary>Has the target look for these episodes from now on: the season, and each of them.</summary>
    /// <param name="to">The target's settings.</param>
    /// <param name="seriesId">The target's id for the series.</param>
    /// <param name="season">The season, monitored from now on.</param>
    /// <param name="episodeIds">Its episodes, monitored from now on.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>Whether it took it.</returns>
    Task<TargetReply> MonitorAsync(RequestConfig to, int seriesId, int season, IReadOnlyList<int> episodeIds, CancellationToken cancellationToken);

    /// <summary>Has the target look for these episodes from now on, and nothing else of their series.</summary>
    /// <param name="to">The target's settings.</param>
    /// <param name="episodeIds">The episodes.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>Whether it took it.</returns>
    Task<TargetReply> MonitorEpisodesAsync(RequestConfig to, IReadOnlyList<int> episodeIds, CancellationToken cancellationToken);

    /// <summary>Deletes an episode's file, from the disk too.</summary>
    /// <param name="to">The target's settings.</param>
    /// <param name="fileId">The file's id there.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>Whether it did.</returns>
    Task<TargetReply> DeleteFileAsync(RequestConfig to, int fileId, CancellationToken cancellationToken);
}
