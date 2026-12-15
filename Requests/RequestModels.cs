// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

namespace Jellyfin.Plugin.KasuVideoCompanion.Requests;

/// <summary>Why a request, or a decision on one, was refused: the code the routes answer in <c>{"Error": …}</c>.</summary>
/// <param name="Code">The code.</param>
public sealed record RequestError(string Code)
{
    /// <summary>Series requests are off.</summary>
    public static readonly RequestError Off = new("off");

    /// <summary>A rating's stars aren't 0 to 5, or its review isn't 50 to 700 characters.</summary>
    public static readonly RequestError BadReview = new("bad-review");

    /// <summary>A review's report without a reason this companion knows.</summary>
    public static readonly RequestError BadReport = new("bad-report");

    /// <summary>That item can't be rated: only movies, series and seasons can.</summary>
    public static readonly RequestError NotRateable = new("not-rateable");

    /// <summary>A profile's About is too long, or its background isn't a movie or series they can see.</summary>
    public static readonly RequestError BadProfile = new("bad-profile");

    /// <summary>Not a JPEG, a PNG or a WebP the rules allow (too wide or too tall, or unreadable).</summary>
    public static readonly RequestError BadImage = new("bad-image");

    /// <summary>A picture heavier than the rules allow.</summary>
    public static readonly RequestError ImageTooLarge = new("image-too-large");

    /// <summary>A body over the route's limit (<see cref="Api.RequestControllerBase.TextBodyLimit"/>).</summary>
    public static readonly RequestError TooLarge = new("too-large");

    /// <summary>That profile's lists are kept private by its owner.</summary>
    public static readonly RequestError PrivateProfile = new("private-profile");

    /// <summary>The list holds as many as it may.</summary>
    public static readonly RequestError ListFull = new("list-full");

    /// <summary>No user is behind the call (an API key), or they're gone or disabled.</summary>
    public static readonly RequestError NoUser = new("no-user");

    /// <summary>Guests can't request.</summary>
    public static readonly RequestError Guest = new("guest-not-allowed");

    /// <summary>Only administrators decide.</summary>
    public static readonly RequestError NotAdmin = new("not-admin");

    /// <summary>The series isn't one that can be asked for.</summary>
    public static readonly RequestError NotRequestable = new("not-requestable");

    /// <summary>No seasons, too many, or one the series doesn't have.</summary>
    public static readonly RequestError BadSeasons = new("bad-seasons");

    /// <summary>They have an open request for this series.</summary>
    public static readonly RequestError AlreadyRequested = new("already-requested");

    /// <summary>Some of the seasons were approved for someone else: they are on their way.</summary>
    public static readonly RequestError SeasonsTaken = new("seasons-taken");

    /// <summary>It is in a library they can see.</summary>
    public static readonly RequestError AlreadyAvailable = new("already-available");

    /// <summary>They have as many pending requests as they may.</summary>
    public static readonly RequestError TooMany = new("too-many");

    /// <summary>The caller has reported this problem with this item already, and it is open.</summary>
    public static readonly RequestError AlreadyReported = new("already-reported");

    /// <summary>That problem can't be reported of that item (missing episodes of one episode).</summary>
    public static readonly RequestError NotReportable = new("not-reportable");

    /// <summary>There is nothing for that fix to do: nothing missing, a season looked for already, no file.</summary>
    public static readonly RequestError NothingToDo = new("nothing-to-do");

    /// <summary>Sonarr doesn't have the series, the season or the episode.</summary>
    public static readonly RequestError NotInTarget = new("not-in-sonarr");

    /// <summary>No such request, or not theirs (the answer never says which).</summary>
    public static readonly RequestError NotFound = new("not-found");

    /// <summary>It isn't where this can be done to it.</summary>
    public static readonly RequestError State = new("state");

    /// <summary>It changed since the administrator saw it.</summary>
    public static readonly RequestError Changed = new("changed");

    /// <summary>The profile, root folder or kind isn't one.</summary>
    public static readonly RequestError BadOptions = new("bad-options");

    /// <summary>Whoever asked has no account any more.</summary>
    public static readonly RequestError RequesterGone = new("requester-gone");

    /// <summary>The name is too short or too long.</summary>
    public static readonly RequestError BadQuery = new("bad-query");

    /// <summary>There is no such page.</summary>
    public static readonly RequestError BadPage = new("bad-page");

    /// <summary>TMDB can't be asked just now.</summary>
    public static readonly RequestError TmdbUnavailable = new("tmdb-unavailable");

    /// <summary>Sonarr can't be asked just now.</summary>
    public static readonly RequestError SonarrUnavailable = new("sonarr-unavailable");

    /// <summary>Only an address, only a key, or one that can't be one.</summary>
    public static readonly RequestError BadCheck = new("bad-check");

    /// <summary>They asked too often.</summary>
    public static readonly RequestError TooManyCalls = new("too-many-requests");

    /// <summary>The requests can't be read or saved just now.</summary>
    public static readonly RequestError StoreUnavailable = new("store-unavailable");

    /// <summary>The subtitles' language isn't one Bazarr offers (enabled in it).</summary>
    public static readonly RequestError UnknownLanguage = new("unknown-language");

    /// <summary>Nothing under the item can be asked for: no episode the caller can see that Sonarr has.</summary>
    public static readonly RequestError NoEpisodes = new("no-episodes");

    /// <summary>Bazarr can't be asked just now.</summary>
    public static readonly RequestError BazarrUnavailable = new("bazarr-unavailable");
}

/// <summary>A value, or why there isn't one.</summary>
/// <typeparam name="T">The value.</typeparam>
/// <param name="Value">The value, when it worked.</param>
/// <param name="Error">The refusal, when it didn't.</param>
public readonly record struct RequestResult<T>(T? Value, RequestError? Error)
    where T : class
{
    /// <summary>Gets a value indicating whether it worked.</summary>
    public bool Ok => Error is null;

    /// <summary>It worked.</summary>
    /// <param name="value">The value.</param>
    public static implicit operator RequestResult<T>(T value) => new(value, null);

    /// <summary>It didn't.</summary>
    /// <param name="error">Why.</param>
    public static implicit operator RequestResult<T>(RequestError error) => new(null, error);
}

/// <summary>The settings the rules read, fresh each time.</summary>
/// <param name="Enabled">Whether series can be requested. Off unless an administrator turns it on.</param>
/// <param name="MaxPending">How many pending requests one person may have.</param>
/// <param name="Defaults">What an administrator's own request is approved with; null leaves it pending.</param>
/// <param name="Target">Which target requests are sent to.</param>
public sealed record RequestSettings(bool Enabled, int MaxPending, SendOptions? Defaults, Guid Target = default)
{
    /// <summary>How many pending requests one person may have unless an administrator says otherwise.</summary>
    public const int DefaultMaxPending = 5;

    /// <summary>What applies until an administrator changes it: off.</summary>
    public static readonly RequestSettings Initial = new(false, DefaultMaxPending, null);
}

/// <summary>What the rules need to know about a user.</summary>
/// <param name="IsAdmin">Whether they're an administrator.</param>
/// <param name="IsGuest">Whether they're a guest (a guest pass's account).</param>
/// <param name="IsDisabled">Whether their account is disabled.</param>
public sealed record RequestPerson(bool IsAdmin, bool IsGuest, bool IsDisabled)
{
    /// <summary>Gets their name.</summary>
    public string? Name { get; init; }

    /// <summary>Gets their parental control.</summary>
    public ParentalLimits Limits { get; init; } = ParentalLimits.None;
}

/// <summary>What <c>GET /KasuVideo/Requests/Status</c> answers.</summary>
/// <param name="Enabled">Whether series can be requested.</param>
/// <param name="Pending">How many pending requests the caller has.</param>
/// <param name="MaxPending">How many they may have.</param>
public sealed record RequestStatus(bool Enabled, int Pending, int MaxPending);

/// <summary>Who's who, asked of Jellyfin each time: rights change between a request and its approval.</summary>
public interface IRequestPeople
{
    /// <summary>Who user <paramref name="userId"/> is.</summary>
    /// <param name="userId">The user.</param>
    /// <returns>What the rules need, or null if there's no such user.</returns>
    RequestPerson? Find(Guid userId);
}

/// <summary>A series as the target's own lookup names it: what a request is made from, never what a browser sent.</summary>
/// <param name="TmdbId">Its TMDB id.</param>
/// <param name="TvdbId">Its TVDB id.</param>
/// <param name="Title">Its title.</param>
/// <param name="Year">Its first year, or 0.</param>
/// <param name="Seasons">The seasons it has; 0 is the specials.</param>
public sealed record ResolvedSeries(int TmdbId, int TvdbId, string Title, int Year, IReadOnlyCollection<int> Seasons);

/// <summary>How a send ended, when it is known. An answer that never came isn't here: the request stays <see cref="RequestState.Sending"/>.</summary>
public enum SendOutcome
{
    /// <summary>The target has it.</summary>
    Sent,

    /// <summary>The target refused it.</summary>
    Refused,

    /// <summary>The target doesn't know the series.</summary>
    Unknown,

    /// <summary>The target had the series already, and not from this send.</summary>
    AlreadyThere,

    /// <summary>The series doesn't have those seasons any more.</summary>
    SeasonsGone,

    /// <summary>The target never said, and doesn't have it.</summary>
    NoAnswer,

    /// <summary>The target it went to isn't the one there is now.</summary>
    TargetChanged,
}

/// <summary>How far other people's requests have got with a season, as a member may be told.</summary>
public enum SeasonTaken
{
    /// <summary>Nobody else asked for it.</summary>
    None,

    /// <summary>Someone else asked for it, and waits for a decision (again, if it failed or needs an administrator): asking too is linked to it once approved.</summary>
    Requested,

    /// <summary>It is on its way for someone else (approved, being sent, sent, or linked): it isn't asked for again.</summary>
    Approved,
}
