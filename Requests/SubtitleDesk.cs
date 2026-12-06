// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

namespace Jellyfin.Plugin.KasuVideoCompanion.Requests;

/// <summary>What <c>GET /KasuVideo/Subtitles/Status</c> answers.</summary>
/// <param name="Enabled">Whether subtitles can be requested: turned on, with Bazarr and Sonarr set.</param>
/// <param name="Languages">The languages they can be requested in (those Bazarr has enabled); empty while it can't be asked.</param>
public sealed record SubtitleStatus(bool Enabled, IReadOnlyList<SubtitleLanguage> Languages);

/// <summary>An episode of a subtitle request, as it is told.</summary>
/// <param name="ItemId">The episode's item.</param>
/// <param name="Season">Its season's number; 0 is the specials.</param>
/// <param name="Episode">Its number in its season.</param>
/// <param name="Name">Its name, if it has one.</param>
/// <param name="State"><c>pending</c>, <c>found</c>, <c>nothing</c> or <c>failed</c>.</param>
/// <param name="Tried">When Bazarr was last asked for it.</param>
/// <param name="Problem">Why it failed: for administrators only, never told to its requester.</param>
public sealed record SubtitleEpisodeView(Guid ItemId, int Season, int Episode, string? Name, string State, DateTime? Tried, string? Problem);

/// <summary>A subtitle request as the one who made it sees it: never why it failed, nor who decided.</summary>
/// <param name="Id">The request.</param>
/// <param name="Revision">Its revision.</param>
/// <param name="ItemId">The series, season or episode asked about.</param>
/// <param name="Kind"><c>series</c>, <c>season</c> or <c>episode</c>.</param>
/// <param name="SeriesName">Its series' name.</param>
/// <param name="Title">The series' name, <c>S2</c> for a season, or <c>S2E5 · its name</c> for an episode.</param>
/// <param name="Language">The language's code, as Bazarr names it.</param>
/// <param name="LanguageName">Its name.</param>
/// <param name="Forced">Whether forced subtitles were asked for.</param>
/// <param name="HearingImpaired">Whether subtitles for the deaf and hard of hearing were asked for.</param>
/// <param name="Note">What they added.</param>
/// <param name="State"><c>waiting</c>, <c>approved</c>, <c>searching</c>, <c>done</c>, <c>partly</c>, <c>nothing</c>, <c>declined</c> or <c>failed</c>.</param>
/// <param name="DeclineReason">Why it was declined, if an administrator said.</param>
/// <param name="DecidedAt">When an administrator last decided on it.</param>
/// <param name="CreatedAt">When it was made.</param>
/// <param name="ChangedAt">When it last changed.</param>
/// <param name="Episodes">Its episodes, without why any failed.</param>
public sealed record MySubtitleRequest(
    Guid Id,
    int Revision,
    Guid ItemId,
    string Kind,
    string SeriesName,
    string Title,
    string Language,
    string LanguageName,
    bool Forced,
    bool HearingImpaired,
    string? Note,
    string State,
    string? DeclineReason,
    DateTime? DecidedAt,
    DateTime CreatedAt,
    DateTime ChangedAt,
    IReadOnlyList<SubtitleEpisodeView> Episodes)
{
    /// <summary><paramref name="request"/> as its requester sees it.</summary>
    /// <param name="request">The request.</param>
    /// <returns>What they see.</returns>
    public static MySubtitleRequest Of(SubtitleRequest request) => new(
        request.Id,
        request.Revision,
        request.ItemId,
        SubtitleNames.Of(request.Kind),
        request.SeriesName,
        request.Title,
        request.Language,
        request.LanguageName,
        request.Forced,
        request.HearingImpaired,
        request.Note,
        SubtitleNames.Of(request.State),
        request.DeclineReason,
        request.DecidedAt,
        request.CreatedAt,
        request.ChangedAt,
        request.Episodes.Select(e => SubtitleNames.Of(e, false)).ToArray());
}

/// <summary>What <c>GET /KasuVideo/Subtitles/Requests/Mine</c> answers.</summary>
/// <param name="Requests">The caller's requests, newest first.</param>
public sealed record MySubtitleRequests(IReadOnlyList<MySubtitleRequest> Requests);

/// <summary>A subtitle request as administrators see it.</summary>
/// <param name="Id">The request.</param>
/// <param name="Revision">Its revision, to decide with.</param>
/// <param name="RequesterId">Who asked.</param>
/// <param name="RequesterName">Their name; null when they're gone.</param>
/// <param name="ItemId">The series, season or episode asked about.</param>
/// <param name="Kind"><c>series</c>, <c>season</c> or <c>episode</c>.</param>
/// <param name="SeriesName">Its series' name.</param>
/// <param name="Title">What it is called.</param>
/// <param name="Language">The language's code.</param>
/// <param name="LanguageName">Its name.</param>
/// <param name="Forced">Whether forced subtitles were asked for.</param>
/// <param name="HearingImpaired">Whether subtitles for the deaf and hard of hearing were asked for.</param>
/// <param name="Note">What the requester added.</param>
/// <param name="State">Where it is, as <see cref="MySubtitleRequest.State"/>.</param>
/// <param name="Problem">Why it failed (<see cref="SubtitleProblems"/>).</param>
/// <param name="DeclineReason">Why it was declined.</param>
/// <param name="DecidedByName">Who decided on it last.</param>
/// <param name="DecidedAt">When.</param>
/// <param name="CreatedAt">When it was made.</param>
/// <param name="ChangedAt">When it last changed.</param>
/// <param name="Episodes">Its episodes, with why any failed.</param>
public sealed record QueuedSubtitleRequest(
    Guid Id,
    int Revision,
    Guid RequesterId,
    string? RequesterName,
    Guid ItemId,
    string Kind,
    string SeriesName,
    string Title,
    string Language,
    string LanguageName,
    bool Forced,
    bool HearingImpaired,
    string? Note,
    string State,
    string? Problem,
    string? DeclineReason,
    string? DecidedByName,
    DateTime? DecidedAt,
    DateTime CreatedAt,
    DateTime ChangedAt,
    IReadOnlyList<SubtitleEpisodeView> Episodes);

/// <summary>A page of the administrators' queue of subtitle requests.</summary>
/// <param name="Total">How many there are in all.</param>
/// <param name="Requests">Those on this page.</param>
public sealed record SubtitleQueuePage(int Total, IReadOnlyList<QueuedSubtitleRequest> Requests);

/// <summary>How the states and kinds of subtitle requests are named in the routes.</summary>
public static class SubtitleNames
{
    /// <summary>A request's state, as the routes say it.</summary>
    /// <param name="state">The state.</param>
    /// <returns>Its name.</returns>
    public static string Of(SubtitleState state) => state switch
    {
        SubtitleState.Waiting => "waiting",
        SubtitleState.Approved => "approved",
        SubtitleState.Searching => "searching",
        SubtitleState.Done => "done",
        SubtitleState.Partly => "partly",
        SubtitleState.Nothing => "nothing",
        SubtitleState.Declined => "declined",
        _ => "failed",
    };

    /// <summary>What a request is about, as the routes say it.</summary>
    /// <param name="kind">The kind.</param>
    /// <returns>Its name.</returns>
    public static string Of(SubtitleKind kind) => kind switch
    {
        SubtitleKind.Season => "season",
        SubtitleKind.Episode => "episode",
        _ => "series",
    };

    /// <summary>An episode, as the routes tell it.</summary>
    /// <param name="episode">The episode.</param>
    /// <param name="forAdministrators">Whether why it failed may be told.</param>
    /// <returns>The episode.</returns>
    public static SubtitleEpisodeView Of(SubtitleEpisode episode, bool forAdministrators) => new(
        episode.ItemId,
        episode.Season,
        episode.Episode,
        episode.Name,
        episode.State switch
        {
            EpisodeSubtitleState.Found => "found",
            EpisodeSubtitleState.Nothing => "nothing",
            EpisodeSubtitleState.Failed => "failed",
            _ => "pending",
        },
        episode.Tried,
        forAdministrators ? episode.Problem : null);
}

/// <summary>
/// Where the parts of subtitle requests meet: the item comes from the library (what the caller can see,
/// parental control included), the language from Bazarr's own list, and the episodes from the library
/// matched to Sonarr's. Nothing a browser sent goes into a request but the item's id, the language's
/// code (one Bazarr offers), the two choices and the note.
/// </summary>
public sealed class SubtitleDesk
{
    /// <summary>How long Bazarr's languages are kept.</summary>
    public static readonly TimeSpan LanguagesKept = TimeSpan.FromMinutes(10);

    private const int MaxName = 300;

    private readonly SubtitleService _subtitles;
    private readonly IRequestLibrary _library;
    private readonly ISubtitleLibrary _episodes;
    private readonly IReportTarget _sonarr;
    private readonly ISubtitleSource _bazarr;
    private readonly Func<RequestConfig> _config;
    private readonly IRequestPeople _people;
    private readonly RequestGate _gate;
    private readonly FreshCache<TargetAnswer<IReadOnlyList<SubtitleLanguage>>> _languages;

    /// <summary>Creates the desk.</summary>
    /// <param name="subtitles">The requests.</param>
    /// <param name="library">What items are, and who can see them.</param>
    /// <param name="episodes">A series' episodes.</param>
    /// <param name="sonarr">Sonarr, which has the series and episodes Bazarr knows.</param>
    /// <param name="bazarr">Bazarr, for its languages.</param>
    /// <param name="config">The settings, keys included.</param>
    /// <param name="people">Who's who.</param>
    /// <param name="gate">Who may do what.</param>
    /// <param name="clock">The time.</param>
    public SubtitleDesk(
        SubtitleService subtitles,
        IRequestLibrary library,
        ISubtitleLibrary episodes,
        IReportTarget sonarr,
        ISubtitleSource bazarr,
        Func<RequestConfig> config,
        IRequestPeople people,
        RequestGate gate,
        TimeProvider clock)
    {
        _subtitles = subtitles;
        _library = library;
        _episodes = episodes;
        _sonarr = sonarr;
        _bazarr = bazarr;
        _config = config;
        _people = people;
        _gate = gate;
        _languages = new FreshCache<TargetAnswer<IReadOnlyList<SubtitleLanguage>>>(clock, LanguagesKept, 4);
    }

    /// <summary>Forgets Bazarr's languages: its address or key changed.</summary>
    public void ForgetLanguages() => _languages.Clear();

    /// <summary>Whether subtitles can be requested, and in which languages. Off or incomplete, none.</summary>
    /// <param name="callerId">Who asks.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>The status, or why not.</returns>
    public async Task<RequestResult<SubtitleStatus>> StatusAsync(Guid callerId, CancellationToken cancellationToken)
    {
        if (_gate.Member(callerId).Error is { } refusal)
        {
            return refusal;
        }

        RequestConfig config;
        try
        {
            config = _config();
        }
        catch (RequestStoreException)
        {
            return RequestError.StoreUnavailable;
        }

        if (!config.ToSubtitleSettings().Enabled)
        {
            return new SubtitleStatus(false, []);
        }

        var languages = await LanguagesAsync(config, cancellationToken).ConfigureAwait(false);
        return new SubtitleStatus(true, languages.Value ?? []);
    }

    /// <summary>Asks for subtitles for an item the caller can see. What the item is, and its episodes, is found out here.</summary>
    /// <param name="callerId">Who asks.</param>
    /// <param name="itemId">The series, season or episode.</param>
    /// <param name="language">The language's code.</param>
    /// <param name="forced">Whether forced subtitles are wanted.</param>
    /// <param name="hearingImpaired">Whether subtitles for the deaf and hard of hearing are wanted.</param>
    /// <param name="note">What they add.</param>
    /// <param name="cancellationToken">Stops it, before anything is made.</param>
    /// <returns>The request, or why not.</returns>
    public async Task<RequestResult<MySubtitleRequest>> CreateAsync(Guid callerId, Guid itemId, string? language, bool forced, bool hearingImpaired, string? note, CancellationToken cancellationToken)
    {
        RequestConfig config;
        try
        {
            config = _config();
        }
        catch (RequestStoreException)
        {
            return RequestError.StoreUnavailable;
        }

        if (!config.ToSubtitleSettings().Enabled)
        {
            return RequestError.Off;
        }

        if (_gate.Member(callerId).Error is { } refusal)
        {
            return refusal;
        }

        // What can't be seen is answered as what isn't there.
        if (itemId == Guid.Empty || !_library.CanSee(callerId, itemId) || _library.Describe(itemId) is not { } item)
        {
            return RequestError.NotFound;
        }

        var offered = await LanguagesAsync(config, cancellationToken).ConfigureAwait(false);
        if (offered.Value is not { } languages)
        {
            return RequestError.BazarrUnavailable;
        }

        if (languages.FirstOrDefault(l => string.Equals(l.Code, language, StringComparison.Ordinal)) is not { } wanted)
        {
            return RequestError.UnknownLanguage;
        }

        if (item.TvdbId <= 0)
        {
            return RequestError.NotInTarget;
        }

        // Only the episodes they can see: what they can't isn't theirs to ask for.
        var episodes = _episodes.Episodes(item.SeriesId)
            .Where(e => item.Scope switch
            {
                ReportScope.Season => e.Season == item.Season,
                ReportScope.Episode => e.ItemId == item.ItemId,
                _ => true,
            })
            .Where(e => _library.CanSee(callerId, e.ItemId))
            .DistinctBy(e => (e.Season, e.Episode))
            .ToArray();
        if (episodes.Length == 0)
        {
            return RequestError.NoEpisodes;
        }

        var show = await _sonarr.ShowAsync(config, item.TvdbId, cancellationToken).ConfigureAwait(false);
        if (show.Reply == TargetReply.None)
        {
            return RequestError.NotInTarget;
        }

        if (show.Value is not { } series)
        {
            return RequestError.SonarrUnavailable;
        }

        var there = new HashSet<(int Season, int Episode)>();
        foreach (var season in episodes.Select(e => e.Season).Distinct())
        {
            var listed = await _sonarr.EpisodesAsync(config, series.Id, season, cancellationToken).ConfigureAwait(false);
            if (listed.Value is not { } inSonarr)
            {
                return RequestError.SonarrUnavailable;
            }

            there.UnionWith(inSonarr.Select(e => (season, e.Number)));
        }

        var matched = episodes.Where(e => there.Contains((e.Season, e.Episode))).ToArray();
        var made = _subtitles.Create(
            callerId,
            new SubtitleAsk(item.ItemId, KindOf(item.Scope), item.SeriesId, item.SeriesName, item.TvdbId, TitleOf(item), wanted, matched),
            forced,
            hearingImpaired,
            note);
        return made.Value is { } request ? MySubtitleRequest.Of(request) : made.Error!;
    }

    /// <summary>The caller's own requests, newest first.</summary>
    /// <param name="callerId">Who asks.</param>
    /// <returns>Their requests, or why not.</returns>
    public RequestResult<MySubtitleRequests> Mine(Guid callerId)
    {
        var mine = _subtitles.Mine(callerId);
        return mine.Value is { } requests ? new MySubtitleRequests(requests.Select(MySubtitleRequest.Of).ToArray()) : mine.Error!;
    }

    /// <summary>A page of the requests, for administrators: the open ones (failed included) oldest first, the closed ones newest first.</summary>
    /// <param name="adminId">Who asks.</param>
    /// <param name="closed">Whether the closed ones are wanted.</param>
    /// <param name="start">How many to pass over.</param>
    /// <param name="limit">How many at most, up to <see cref="RequestDesk.LargestPage"/>.</param>
    /// <returns>The page, or why not.</returns>
    public RequestResult<SubtitleQueuePage> Queue(Guid adminId, bool closed, int start, int limit)
    {
        var queue = _subtitles.Queue(adminId);
        if (queue.Value is not { } all)
        {
            return queue.Error!;
        }

        if (start < 0 || limit is < 1 or > RequestDesk.LargestPage)
        {
            return RequestError.BadPage;
        }

        var wanted = closed ? all.Where(r => !r.IsOpen()).OrderByDescending(r => r.ChangedAt).ToArray() : all.Where(r => r.IsOpen()).ToArray();
        return new SubtitleQueuePage(wanted.Length, wanted.Skip(start).Take(limit).Select(Seen).ToArray());
    }

    /// <summary>A decision's request, as administrators see it.</summary>
    /// <param name="decided">What the decision gave.</param>
    /// <returns>The request, or why not.</returns>
    public RequestResult<QueuedSubtitleRequest> Seen(RequestResult<SubtitleRequest> decided) => decided.Value is { } request ? Seen(request) : decided.Error!;

    private static SubtitleKind KindOf(ReportScope scope) => scope switch
    {
        ReportScope.Season => SubtitleKind.Season,
        ReportScope.Episode => SubtitleKind.Episode,
        _ => SubtitleKind.Series,
    };

    private static string TitleOf(ReportedItem item) => item.Scope switch
    {
        ReportScope.Season => $"S{item.Season}",
        ReportScope.Episode when PlainText.Line(item.EpisodeName, MaxName) is { } name => $"S{item.Season}E{item.Episode} · {name}",
        ReportScope.Episode => $"S{item.Season}E{item.Episode}",
        _ => item.SeriesName,
    };

    private Task<TargetAnswer<IReadOnlyList<SubtitleLanguage>>> LanguagesAsync(RequestConfig config, CancellationToken cancellationToken) =>
        _languages.GetAsync(
            config.BazarrUrl ?? string.Empty,
            () => _bazarr.LanguagesAsync(config, CancellationToken.None),
            a => a.Reply == TargetReply.Ok,
            cancellationToken);

    private QueuedSubtitleRequest Seen(SubtitleRequest request) => new(
        request.Id,
        request.Revision,
        request.RequesterId,
        _people.Find(request.RequesterId)?.Name,
        request.ItemId,
        SubtitleNames.Of(request.Kind),
        request.SeriesName,
        request.Title,
        request.Language,
        request.LanguageName,
        request.Forced,
        request.HearingImpaired,
        request.Note,
        SubtitleNames.Of(request.State),
        request.Problem,
        request.DeclineReason,
        request.DecidedBy is { } by ? _people.Find(by)?.Name : null,
        request.DecidedAt,
        request.CreatedAt,
        request.ChangedAt,
        request.Episodes.Select(e => SubtitleNames.Of(e, true)).ToArray());
}
