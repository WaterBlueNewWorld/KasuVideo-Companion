// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

namespace Jellyfin.Plugin.KasuVideoCompanion.Requests;

/// <summary>Where a series request is. Saved by name: never rename one.</summary>
public enum RequestState
{
    /// <summary>Waiting for an administrator.</summary>
    Pending,

    /// <summary>An administrator said no.</summary>
    Declined,

    /// <summary>Its requester took it back while it was pending.</summary>
    Cancelled,

    /// <summary>Approved, and waiting to be sent.</summary>
    Approved,

    /// <summary>
    /// Being sent, or sent without an answer. Whether the target has it isn't known until it is
    /// asked: a lost answer leaves a request here, never in <see cref="Failed"/>.
    /// </summary>
    Sending,

    /// <summary>The target has it; waiting for the episodes.</summary>
    Sent,

    /// <summary>The target refused it, and an administrator may try again.</summary>
    Failed,

    /// <summary>An administrator has to decide (the target already has the series, say).</summary>
    NeedsAdmin,

    /// <summary>
    /// Waiting for episodes that another request (<see cref="SeriesRequest.LinkedTo"/>) or an
    /// administrator asked for.
    /// </summary>
    Linked,

    /// <summary>The episodes are in the library.</summary>
    Completed,

    /// <summary>The series was taken out of the target before its episodes came. Never added again by itself.</summary>
    Gone,
}

/// <summary>How the target names and looks for a series' episodes. Saved by name.</summary>
public enum SeriesType
{
    /// <summary>Seasons and episodes.</summary>
    Standard,

    /// <summary>Absolute numbers.</summary>
    Anime,

    /// <summary>By date.</summary>
    Daily,
}

/// <summary>What an administrator approves a request with.</summary>
/// <param name="ProfileId">The target's quality profile.</param>
/// <param name="RootFolder">The target's root folder.</param>
/// <param name="Type">The kind of series.</param>
public sealed record SendOptions(int ProfileId, string RootFolder, SeriesType Type)
{
    private const int MaxRootFolder = 400;

    /// <summary>Whether they could be a target's options (whether they are, only it knows).</summary>
    /// <returns>True when they could.</returns>
    public bool IsValid() =>
        ProfileId > 0
        && RootFolder is { Length: <= MaxRootFolder }
        && !string.IsNullOrWhiteSpace(RootFolder)
        && !RootFolder.Any(char.IsControl)
        && Enum.IsDefined(Type);
}

/// <summary>
/// A member's request for seasons of a series. Never changed in place: every change is a new
/// record with the next <see cref="Revision"/>, so a failed save leaves the old one as it was.
/// What will be sent (the ids, title and seasons) is fixed when it is made: what an
/// administrator approves is what they saw.
/// </summary>
public sealed record SeriesRequest
{
    /// <summary>Gets the request's id.</summary>
    public required Guid Id { get; init; }

    /// <summary>Gets how often it has changed, from 1; an administrator's decision names the one they saw.</summary>
    public required int Revision { get; init; }

    /// <summary>Gets who asked.</summary>
    public required Guid RequesterId { get; init; }

    /// <summary>Gets the series' TMDB id (what it was found by).</summary>
    public required int TmdbId { get; init; }

    /// <summary>Gets the series' TVDB id (what it is sent by).</summary>
    public required int TvdbId { get; init; }

    /// <summary>Gets its title, as the target names it.</summary>
    public required string Title { get; init; }

    /// <summary>Gets its first year, or 0.</summary>
    public required int Year { get; init; }

    /// <summary>Gets the seasons asked for, ascending, each once; 0 is the specials.</summary>
    public required IReadOnlyList<int> Seasons { get; init; }

    /// <summary>Gets where it is.</summary>
    public required RequestState State { get; init; }

    /// <summary>Gets why it is <see cref="RequestState.Failed"/> or <see cref="RequestState.NeedsAdmin"/> (<see cref="RequestProblems"/>).</summary>
    public string? Problem { get; init; }

    /// <summary>Gets when it was made (UTC).</summary>
    public required DateTime CreatedAt { get; init; }

    /// <summary>Gets when it last changed (UTC).</summary>
    public required DateTime ChangedAt { get; init; }

    /// <summary>Gets the administrator who last decided on it.</summary>
    public Guid? DecidedBy { get; init; }

    /// <summary>Gets why it was declined, as the administrator wrote it.</summary>
    public string? DeclineReason { get; init; }

    /// <summary>Gets what it was approved with.</summary>
    public SendOptions? Options { get; init; }

    /// <summary>Gets the target it was approved for (<see cref="RequestSettings.Target"/>): it is never sent to another.</summary>
    public Guid? Target { get; init; }

    /// <summary>Gets the send that holds it, while <see cref="RequestState.Sending"/>.</summary>
    public Guid? AttemptId { get; init; }

    /// <summary>Gets a value indicating whether that send asked the target to add it (or was about to): only the target knows what became of it.</summary>
    public bool Asked { get; init; }

    /// <summary>Gets how often the target was asked to add it.</summary>
    public int Attempts { get; init; }

    /// <summary>Gets when it was last asked (UTC).</summary>
    public DateTime? AttemptAt { get; init; }

    /// <summary>Gets the target's own id for the series, once known.</summary>
    public int? TargetSeriesId { get; init; }

    /// <summary>Gets the request whose episodes this one waits for, when <see cref="RequestState.Linked"/> to one.</summary>
    public Guid? LinkedTo { get; init; }

    /// <summary>Whether it is still going somewhere.</summary>
    /// <returns>False once it is declined, cancelled, completed or gone.</returns>
    public bool IsOpen() => State is not (RequestState.Declined or RequestState.Cancelled or RequestState.Completed or RequestState.Gone);

    /// <summary>Whether the target was, or is about to be, asked for it.</summary>
    /// <returns>True from its approval until it ends.</returns>
    public bool IsUnderWay() => State is RequestState.Approved or RequestState.Sending or RequestState.Sent;

    /// <summary>Whether it asks for exactly the seasons <paramref name="other"/> does, of the same series.</summary>
    /// <param name="other">Another request.</param>
    /// <returns>True when it does.</returns>
    public bool SameSeasons(SeriesRequest other) => TvdbId == other.TvdbId && Seasons.SequenceEqual(other.Seasons);
}

/// <summary>
/// Why a request is <see cref="RequestState.Failed"/> or <see cref="RequestState.NeedsAdmin"/>:
/// the codes the routes answer, never the target's own words.
/// </summary>
public static class RequestProblems
{
    /// <summary>The target refused it (a profile or root folder that went away, say).</summary>
    public const string Refused = "refused";

    /// <summary>The target doesn't know the series.</summary>
    public const string Unknown = "unknown-series";

    /// <summary>The target has the series already, and not from this request.</summary>
    public const string AlreadyThere = "already-there";

    /// <summary>Other seasons of the series are on their way for another request.</summary>
    public const string OtherSeasons = "other-seasons";

    /// <summary>The series doesn't have those seasons any more.</summary>
    public const string SeasonsGone = "seasons-gone";

    /// <summary>The target never said what became of it, and doesn't have it.</summary>
    public const string NoAnswer = "no-answer";

    /// <summary>The target was changed while it was being sent.</summary>
    public const string TargetChanged = "target-changed";
}
