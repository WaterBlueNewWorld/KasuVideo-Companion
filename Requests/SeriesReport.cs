// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

namespace Jellyfin.Plugin.KasuVideoCompanion.Requests;

/// <summary>What is wrong, as a member says.</summary>
public enum ReportKind
{
    /// <summary>Episodes are missing: gaps, or a season that isn't there. Not for an episode.</summary>
    Missing,

    /// <summary>The picture or the sound is bad.</summary>
    Quality,

    /// <summary>The audio or the subtitles are in the wrong language.</summary>
    Language,

    /// <summary>It is another series than it says.</summary>
    WrongSeries,

    /// <summary>Something else; the note says what.</summary>
    Other,
}

/// <summary>What a report is about.</summary>
public enum ReportScope
{
    /// <summary>A whole series.</summary>
    Series,

    /// <summary>One season of it.</summary>
    Season,

    /// <summary>One episode.</summary>
    Episode,
}

/// <summary>Where a report is.</summary>
public enum ReportState
{
    /// <summary>Waiting for an administrator.</summary>
    Open,

    /// <summary>An administrator says it is fixed.</summary>
    Resolved,

    /// <summary>An administrator says there is nothing to fix.</summary>
    Dismissed,

    /// <summary>Everyone who made it took it back.</summary>
    Withdrawn,
}

/// <summary>
/// What a library item is, for a report about it: the companion finds it out itself from the item's
/// id, never from what a browser says.
/// </summary>
/// <param name="ItemId">The item reported on.</param>
/// <param name="Scope">A series, a season or an episode.</param>
/// <param name="SeriesId">Its series' item.</param>
/// <param name="SeriesName">Its series' name.</param>
/// <param name="TvdbId">Its series' TVDB id, or 0.</param>
/// <param name="TmdbId">Its series' TMDB id, or 0.</param>
/// <param name="Season">Its season's number, for a season or an episode.</param>
/// <param name="Episode">Its number, for an episode.</param>
/// <param name="EpisodeEnd">The last number, for a file with several episodes.</param>
/// <param name="EpisodeName">Its name, for an episode.</param>
public sealed record ReportedItem(
    Guid ItemId,
    ReportScope Scope,
    Guid SeriesId,
    string SeriesName,
    int TvdbId,
    int TmdbId,
    int? Season,
    int? Episode,
    int? EpisodeEnd,
    string? EpisodeName);

/// <summary>Someone who reports a problem, when, and what they said.</summary>
/// <param name="UserId">Who.</param>
/// <param name="At">When.</param>
/// <param name="Note">What they said, if anything.</param>
/// <param name="EditedAt">When they last changed what they said; null if never.</param>
public sealed record Reporter(Guid UserId, DateTime At, string? Note, DateTime? EditedAt = null);

/// <summary>Something an administrator did about a report, from KasuVideo.</summary>
/// <param name="At">When.</param>
/// <param name="By">Who.</param>
/// <param name="What">What: <c>search</c>, <c>add-season</c> or <c>replace</c>.</param>
/// <param name="Season">The season it was about, if one.</param>
/// <param name="Outcome">What the target said: <c>ok</c>, <c>refused</c> or <c>unavailable</c>.</param>
public sealed record ReportAction(DateTime At, Guid By, string What, int? Season, string Outcome);

/// <summary>
/// A problem with a series in the library, reported by one member or more: the same problem with the
/// same item is one report, with everyone who reported it.
/// </summary>
public sealed record SeriesReport
{
    /// <summary>Gets the report's id.</summary>
    public required Guid Id { get; init; }

    /// <summary>Gets how often it has changed, from 1; an administrator's decision names the one they saw.</summary>
    public required int Revision { get; init; }

    /// <summary>Gets what is wrong.</summary>
    public required ReportKind Kind { get; init; }

    /// <summary>Gets what it is about, as it was when it was reported (it may be gone since).</summary>
    public required ReportedItem Item { get; init; }

    /// <summary>Gets who reported it, first first.</summary>
    public required IReadOnlyList<Reporter> Reporters { get; init; }

    /// <summary>Gets where it is.</summary>
    public required ReportState State { get; init; }

    /// <summary>Gets who decided on it last.</summary>
    public Guid? DecidedBy { get; init; }

    /// <summary>Gets what an administrator told its reporters.</summary>
    public string? Answer { get; init; }

    /// <summary>Gets what administrators did about it from KasuVideo, oldest first.</summary>
    public IReadOnlyList<ReportAction> Actions { get; init; } = [];

    /// <summary>Gets when it was made.</summary>
    public required DateTime CreatedAt { get; init; }

    /// <summary>Gets when it last changed.</summary>
    public required DateTime ChangedAt { get; init; }

    /// <summary>Whether it waits for an administrator.</summary>
    /// <returns>Whether it is open.</returns>
    public bool IsOpen() => State == ReportState.Open;
}

/// <summary>Every report, in one file (<c>series-reports.json</c>), kept as <see cref="SavedState{T}"/> says.</summary>
public sealed class ReportStore
{
    /// <summary>The file's name in the plugin's data folder.</summary>
    public const string FileName = "series-reports.json";

    /// <summary>The version this companion reads and writes.</summary>
    public const int Version = 1;

    private readonly SavedState<SeriesReport[]> _saved;

    /// <summary>Creates the store; the file is read when it is first needed.</summary>
    /// <param name="file">Where the reports are kept.</param>
    /// <param name="clock">The time.</param>
    public ReportStore(IRequestFile file, TimeProvider clock) =>
        _saved = new SavedState<SeriesReport[]>(file, clock, Version, [], reports =>
            reports.All(r => r is not null && r.Item is not null && r.Reporters is not null && r.Actions is not null)
            && reports.Select(r => r.Id).Distinct().Count() == reports.Length);

    /// <summary>Every report, as it stands.</summary>
    /// <returns>The reports, oldest first.</returns>
    /// <exception cref="RequestStoreException">They can't be read.</exception>
    public IReadOnlyList<SeriesReport> All() => Array.AsReadOnly(_saved.Read());

    /// <summary>Changes the reports, as <see cref="RequestStore.Update{T}"/> does the requests.</summary>
    /// <typeparam name="T">What the change answers.</typeparam>
    /// <param name="change">The change: what to answer, and whether it changed anything.</param>
    /// <returns>What <paramref name="change"/> answered.</returns>
    /// <exception cref="RequestStoreException">They can't be read or saved; nothing changed.</exception>
    public T Update<T>(Func<List<SeriesReport>, (T Answer, bool Changed)> change) =>
        _saved.Update<T>(reports =>
        {
            var copy = reports.ToList();
            var (answer, changed) = change(copy);
            return (answer, changed ? copy.ToArray() : null);
        });
}
