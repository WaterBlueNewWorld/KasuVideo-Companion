// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

namespace Jellyfin.Plugin.KasuVideoCompanion.Requests;

/// <summary>Where a subtitle request is. Saved by name: never rename one.</summary>
public enum SubtitleState
{
    /// <summary>Waiting for an administrator.</summary>
    Waiting,

    /// <summary>Approved, and waiting for its turn to be searched for.</summary>
    Approved,

    /// <summary>Bazarr is being asked for its episodes, one by one.</summary>
    Searching,

    /// <summary>Subtitles were found for every episode.</summary>
    Done,

    /// <summary>Subtitles were found for some of the episodes.</summary>
    Partly,

    /// <summary>Bazarr found nothing for any episode.</summary>
    Nothing,

    /// <summary>An administrator said no.</summary>
    Declined,

    /// <summary>Bazarr or Sonarr couldn't be asked, or every episode failed: an administrator may try again.</summary>
    Failed,
}

/// <summary>What a subtitle request is about. Saved by name.</summary>
public enum SubtitleKind
{
    /// <summary>Every episode of a series the requester can see.</summary>
    Series,

    /// <summary>Every episode of one season.</summary>
    Season,

    /// <summary>One episode.</summary>
    Episode,
}

/// <summary>Where one episode of a subtitle request is. Saved by name.</summary>
public enum EpisodeSubtitleState
{
    /// <summary>Not asked for yet (or to be asked again).</summary>
    Pending,

    /// <summary>Bazarr downloaded subtitles for it.</summary>
    Found,

    /// <summary>Bazarr's providers had nothing for it.</summary>
    Nothing,

    /// <summary>It couldn't be asked for (<see cref="SubtitleEpisode.Problem"/> says why).</summary>
    Failed,
}

/// <summary>
/// One episode of a subtitle request: its item in the library and its numbers, by which Sonarr's id
/// for it is found when it is searched for (never stored: Sonarr's ids change when a series is added
/// to it again).
/// </summary>
/// <param name="ItemId">The episode's item.</param>
/// <param name="Season">Its season's number; 0 is the specials.</param>
/// <param name="Episode">Its number in its season.</param>
/// <param name="Name">Its name, if it has one.</param>
public sealed record SubtitleEpisode(Guid ItemId, int Season, int Episode, string? Name)
{
    /// <summary>Gets where it is.</summary>
    public EpisodeSubtitleState State { get; init; }

    /// <summary>Gets when Bazarr was last asked for it (UTC).</summary>
    public DateTime? Tried { get; init; }

    /// <summary>Gets why it failed (<see cref="SubtitleProblems"/>), for administrators.</summary>
    public string? Problem { get; init; }
}

/// <summary>
/// A member's request for subtitles in one language for a series, a season or an episode they can
/// see. Never changed in place: every change is a new record with the next <see cref="Revision"/>.
/// Its episodes are fixed when it is made: those of the item the requester could see then, that Sonarr
/// had.
/// </summary>
public sealed record SubtitleRequest
{
    /// <summary>Gets the request's id.</summary>
    public required Guid Id { get; init; }

    /// <summary>Gets how often it has changed, from 1; an administrator's decision names the one they saw.</summary>
    public required int Revision { get; init; }

    /// <summary>Gets who asked.</summary>
    public required Guid RequesterId { get; init; }

    /// <summary>Gets the item asked about: a series, a season or an episode.</summary>
    public required Guid ItemId { get; init; }

    /// <summary>Gets what the item is.</summary>
    public required SubtitleKind Kind { get; init; }

    /// <summary>Gets its series' item.</summary>
    public required Guid SeriesId { get; init; }

    /// <summary>Gets its series' name.</summary>
    public required string SeriesName { get; init; }

    /// <summary>Gets its series' TVDB id, by which Sonarr knows it.</summary>
    public required int TvdbId { get; init; }

    /// <summary>Gets what it is called: the series' name, <c>S2</c> for a season, <c>S2E5 · its name</c> for an episode.</summary>
    public required string Title { get; init; }

    /// <summary>Gets the language's code, as Bazarr names it (<c>code2</c>).</summary>
    public required string Language { get; init; }

    /// <summary>Gets the language's name, as Bazarr gave it.</summary>
    public required string LanguageName { get; init; }

    /// <summary>Gets a value indicating whether forced subtitles (only what isn't in the audio's language) are wanted.</summary>
    public required bool Forced { get; init; }

    /// <summary>Gets a value indicating whether subtitles for the deaf and hard of hearing are wanted.</summary>
    public required bool HearingImpaired { get; init; }

    /// <summary>Gets what the requester added, if anything.</summary>
    public string? Note { get; init; }

    /// <summary>Gets where it is.</summary>
    public required SubtitleState State { get; init; }

    /// <summary>Gets why it failed (<see cref="SubtitleProblems"/>): for administrators only.</summary>
    public string? Problem { get; init; }

    /// <summary>Gets why it was declined, as the administrator wrote it.</summary>
    public string? DeclineReason { get; init; }

    /// <summary>Gets the administrator who last decided on it.</summary>
    public Guid? DecidedBy { get; init; }

    /// <summary>Gets when they did (UTC).</summary>
    public DateTime? DecidedAt { get; init; }

    /// <summary>Gets the search that holds it, while <see cref="SubtitleState.Searching"/>.</summary>
    public Guid? AttemptId { get; init; }

    /// <summary>Gets when it was made (UTC).</summary>
    public required DateTime CreatedAt { get; init; }

    /// <summary>Gets when it last changed (UTC).</summary>
    public required DateTime ChangedAt { get; init; }

    /// <summary>Gets its episodes, in order.</summary>
    public required IReadOnlyList<SubtitleEpisode> Episodes { get; init; }

    /// <summary>Whether it is still under way: another request for the same item and language is the same then.</summary>
    /// <returns>True while it waits, is approved or is being searched for.</returns>
    public bool IsActive() => State is SubtitleState.Waiting or SubtitleState.Approved or SubtitleState.Searching;

    /// <summary>Whether it is in the administrators' open list: under way, or failed (they decide what next).</summary>
    /// <returns>True when it is.</returns>
    public bool IsOpen() => IsActive() || State == SubtitleState.Failed;
}

/// <summary>Why a subtitle request or one of its episodes failed: the codes administrators read, never Bazarr's or Sonarr's own words.</summary>
public static class SubtitleProblems
{
    /// <summary>Sonarr doesn't have the series, or the episode.</summary>
    public const string NotInSonarr = "not-in-sonarr";

    /// <summary>Sonarr couldn't be asked.</summary>
    public const string SonarrUnavailable = "sonarr-unavailable";

    /// <summary>Bazarr couldn't be asked (no answer, not in time, or one it shouldn't give).</summary>
    public const string BazarrUnavailable = "bazarr-unavailable";

    /// <summary>Bazarr doesn't take the key.</summary>
    public const string Refused = "refused";

    /// <summary>Bazarr doesn't know the episode (it may not have synced with Sonarr yet).</summary>
    public const string NotInBazarr = "not-in-bazarr";

    /// <summary>Bazarr found subtitles and couldn't save them (its rights, or its path mappings).</summary>
    public const string CantSave = "cant-save";
}

/// <summary>The settings the rules of subtitle requests read, fresh each time.</summary>
/// <param name="Enabled">Whether subtitles can be requested: turned on, with Bazarr and Sonarr set.</param>
/// <param name="MaxPending">How many requests one person may have waiting for an administrator.</param>
public sealed record SubtitleSettings(bool Enabled, int MaxPending)
{
    /// <summary>How many waiting requests one person may have unless an administrator says otherwise.</summary>
    public const int DefaultMaxPending = 5;

    /// <summary>The fewest an administrator may allow: they turn subtitle requests off instead.</summary>
    public const int FewestPending = 1;
}

/// <summary>Every subtitle request, in one file (<c>subtitle-requests.json</c>), kept as <see cref="SavedState{T}"/> says.</summary>
public sealed class SubtitleStore
{
    /// <summary>The file's name in the plugin's data folder.</summary>
    public const string FileName = "subtitle-requests.json";

    /// <summary>The version this companion reads and writes.</summary>
    public const int Version = 1;

    private readonly SavedState<SubtitleRequest[]> _saved;

    /// <summary>Creates the store; the file is read when it is first needed.</summary>
    /// <param name="file">Where the requests are kept.</param>
    /// <param name="clock">The time.</param>
    public SubtitleStore(IRequestFile file, TimeProvider clock) =>
        _saved = new SavedState<SubtitleRequest[]>(file, clock, Version, [], requests =>
            requests.All(r => r is not null && r.Episodes is not null && r.Episodes.All(e => e is not null)
                && SubtitleLanguage.ValidCode(r.Language) && Enum.IsDefined(r.State) && Enum.IsDefined(r.Kind))
            && requests.Select(r => r.Id).Distinct().Count() == requests.Length);

    /// <summary>Every request, as it stands.</summary>
    /// <returns>The requests, oldest first.</returns>
    /// <exception cref="RequestStoreException">They can't be read.</exception>
    public IReadOnlyList<SubtitleRequest> All() => Array.AsReadOnly(_saved.Read());

    /// <summary>Changes the requests, as <see cref="RequestStore.Update{T}"/> does series requests.</summary>
    /// <typeparam name="T">What the change answers.</typeparam>
    /// <param name="change">The change: what to answer, and whether it changed anything.</param>
    /// <returns>What <paramref name="change"/> answered.</returns>
    /// <exception cref="RequestStoreException">They can't be read or saved; nothing changed.</exception>
    public T Update<T>(Func<List<SubtitleRequest>, (T Answer, bool Changed)> change) =>
        _saved.Update<T>(requests =>
        {
            var copy = requests.ToList();
            var (answer, changed) = change(copy);
            return (answer, changed ? copy.ToArray() : null);
        });
}
