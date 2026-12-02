// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

namespace Jellyfin.Plugin.KasuVideoCompanion.Requests;

/// <summary>A title a member looks at, with what can be asked for of it.</summary>
/// <param name="Series">What TMDB says of it.</param>
/// <param name="Requestable">Whether it can be asked for: TMDB knows its TVDB id, and the target knows that.</param>
/// <param name="Seasons">The seasons that can be, as the target numbers them; 0 is the specials.</param>
/// <param name="Rating">Its US rating, as TMDB has it.</param>
/// <param name="InLibrary">The series' item, when the caller can see it in a library: it can't be asked for then.</param>
/// <param name="Mine">The caller's own open request for it, if they have one.</param>
/// <param name="SeasonDetails">Each of <paramref name="Seasons"/>, with its episode count and how far other people's requests got with it.</param>
public sealed record TitleView(TmdbSeries Series, bool Requestable, IReadOnlyList<int> Seasons, string? Rating, Guid? InLibrary, MyRequest? Mine, IReadOnlyList<TitleSeason> SeasonDetails);

/// <summary>A season of a title, as a member may be told of it.</summary>
/// <param name="Number">Its number; 0 is the specials.</param>
/// <param name="Episodes">How many episodes it has, as the administrator chose to count them; null when that isn't known.</param>
/// <param name="Status">How far other people's requests got with it: <c>none</c>, <c>requested</c> or <c>approved</c>. Never who.</param>
public sealed record TitleSeason(int Number, int? Episodes, string Status);

/// <summary>
/// A request as the one who made it sees it. Where it is, is told in few words: whether the target
/// has the series already, or why a send failed, is for administrators, and could give away what is in
/// a library they can't see.
/// </summary>
/// <param name="Id">The request.</param>
/// <param name="TmdbId">The series' TMDB id.</param>
/// <param name="Title">Its title.</param>
/// <param name="Year">Its first year, or 0.</param>
/// <param name="Seasons">The seasons asked for.</param>
/// <param name="State">
/// <c>pending</c>, <c>approved</c>, <c>downloading</c>, <c>partly-available</c>, <c>completed</c>,
/// <c>declined</c>, <c>cancelled</c> or <c>gone</c>.
/// </param>
/// <param name="DeclineReason">Why it was declined, if an administrator said.</param>
/// <param name="CreatedAt">When it was made.</param>
/// <param name="ChangedAt">When what is told here last changed, as far as it is known: when it was made or ended.</param>
/// <param name="ItemId">The series' item, once they can see some of it.</param>
public sealed record MyRequest(
    Guid Id,
    int TmdbId,
    string Title,
    int Year,
    IReadOnlyList<int> Seasons,
    string State,
    string? DeclineReason,
    DateTime CreatedAt,
    DateTime ChangedAt,
    Guid? ItemId)
{
    /// <summary>
    /// <paramref name="request"/> as its requester sees it. That it is there, in part or in all, is
    /// told only of what they can see; till then it is approved, also when it was completed for
    /// everyone else. That it is being downloaded is told only of what was sent for them.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="seen">What they can see of it in the libraries.</param>
    /// <param name="progress">How far it is.</param>
    /// <returns>What they see.</returns>
    public static MyRequest Of(SeriesRequest request, SeenSeries? seen, RequestProgress? progress)
    {
        var some = seen is not null && request.Seasons.Any(seen.Seasons.Contains);
        var state = request.State switch
        {
            RequestState.Pending => "pending",
            RequestState.Declined => "declined",
            RequestState.Cancelled => "cancelled",
            RequestState.Gone => "gone",
            RequestState.Completed when some => "completed",
            RequestState.Sent or RequestState.Linked when some => "partly-available",
            RequestState.Sent when progress is { Downloading: true } => "downloading",
            _ => "approved",
        };
        return new MyRequest(
            request.Id,
            request.TmdbId,
            request.Title,
            request.Year,
            request.Seasons,
            state,
            request.DeclineReason,
            request.CreatedAt,
            state is "declined" or "cancelled" or "gone" or "completed" ? request.ChangedAt : request.CreatedAt,
            some ? seen!.ItemId : null);
    }
}
/// <summary>A request as administrators see it.</summary>
/// <param name="Id">The request.</param>
/// <param name="Revision">Its revision, to decide with.</param>
/// <param name="RequesterId">Who asked.</param>
/// <param name="RequesterName">Their name; null when they're gone.</param>
/// <param name="TmdbId">The series' TMDB id.</param>
/// <param name="TvdbId">Its TVDB id.</param>
/// <param name="Title">Its title.</param>
/// <param name="Year">Its first year, or 0.</param>
/// <param name="Seasons">The seasons asked for.</param>
/// <param name="State">Where it is.</param>
/// <param name="Problem">Why it failed or needs a decision (<see cref="RequestProblems"/>).</param>
/// <param name="Options">What it was approved with.</param>
/// <param name="Attempts">How often it was sent.</param>
/// <param name="LinkedTo">The request it waits for.</param>
/// <param name="DecidedByName">Who decided on it last.</param>
/// <param name="DeclineReason">Why it was declined.</param>
/// <param name="CreatedAt">When it was made.</param>
/// <param name="ChangedAt">When it last changed.</param>
/// <param name="InLibrary">Whether some of its seasons are in a library, whoever can see them.</param>
/// <param name="RequesterSees">Whether the one who asked can see some of them.</param>
/// <param name="Progress">How far it is, while it waits for its episodes.</param>
public sealed record QueuedRequest(
    Guid Id,
    int Revision,
    Guid RequesterId,
    string? RequesterName,
    int TmdbId,
    int TvdbId,
    string Title,
    int Year,
    IReadOnlyList<int> Seasons,
    RequestState State,
    string? Problem,
    SendOptions? Options,
    int Attempts,
    Guid? LinkedTo,
    string? DecidedByName,
    string? DeclineReason,
    DateTime CreatedAt,
    DateTime ChangedAt,
    bool InLibrary,
    bool RequesterSees,
    RequestProgress? Progress);

/// <summary>A page of the administrators' queue.</summary>
/// <param name="Total">How many there are in all.</param>
/// <param name="Requests">Those on this page.</param>
public sealed record QueuePage(int Total, IReadOnlyList<QueuedRequest> Requests);

/// <summary>
/// Where the parts meet: a title is found (<see cref="RequestCatalogue"/>, parental control
/// included), its seasons come from the target, and a request is made of what both say. Nothing a
/// browser sent goes into a request but the title's id and the numbers of the seasons.
/// </summary>
public sealed class RequestDesk
{
    /// <summary>The most requests on a page of the queue.</summary>
    public const int LargestPage = 100;

    private readonly RequestCatalogue _catalogue;
    private readonly RequestService _requests;
    private readonly ISeriesTarget _target;
    private readonly Func<RequestConfig> _config;
    private readonly IRequestPeople _people;
    private readonly IRequestLibrary _library;
    private readonly Func<Guid, RequestProgress?> _progress;
    private readonly Action _looked;
    private readonly FreshCache<TargetAnswer<LookedUpSeries>> _lookups;

    /// <summary>Creates the desk.</summary>
    /// <param name="catalogue">What members find.</param>
    /// <param name="requests">The requests.</param>
    /// <param name="target">Where they go.</param>
    /// <param name="config">The settings, keys included.</param>
    /// <param name="people">Who's who.</param>
    /// <param name="library">The libraries.</param>
    /// <param name="progress">How far a request is.</param>
    /// <param name="looked">Told when someone looks at their requests, or at the queue.</param>
    /// <param name="clock">The time.</param>
    public RequestDesk(
        RequestCatalogue catalogue,
        RequestService requests,
        ISeriesTarget target,
        Func<RequestConfig> config,
        IRequestPeople people,
        IRequestLibrary library,
        Func<Guid, RequestProgress?> progress,
        Action looked,
        TimeProvider clock)
    {
        _catalogue = catalogue;
        _requests = requests;
        _target = target;
        _config = config;
        _people = people;
        _library = library;
        _progress = progress;
        _looked = looked;
        _lookups = new FreshCache<TargetAnswer<LookedUpSeries>>(clock, TimeSpan.FromMinutes(10), 200);
    }

    /// <summary>A title, with what can be asked for of it.</summary>
    /// <param name="callerId">Who looks.</param>
    /// <param name="tmdbId">Its TMDB id.</param>
    /// <param name="language">The app's language.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>The title, or why not.</returns>
    public async Task<RequestResult<TitleView>> TitleAsync(Guid callerId, int tmdbId, string? language, CancellationToken cancellationToken)
    {
        var found = await _catalogue.FindAsync(callerId, tmdbId, language, cancellationToken).ConfigureAwait(false);
        if (found.Value is not { } title)
        {
            return found.Error!;
        }

        var mine = _requests.Mine(callerId);
        if (mine.Value is not { } requests)
        {
            return mine.Error!;
        }

        var open = requests.FirstOrDefault(r => r.TmdbId == tmdbId && r.IsOpen());
        var rating = title.Ratings.Ratings.GetValueOrDefault("US");
        var own = open is null ? null : Told(open);
        if (SeenBy(callerId, title) is { } seen)
        {
            return new TitleView(title.Series, false, [], rating, seen.ItemId, own, []);
        }

        var resolved = await ResolveAsync(title, cancellationToken).ConfigureAwait(false);
        if (resolved.Value is null && resolved.Error != RequestError.NotRequestable)
        {
            return resolved.Error!;
        }

        var seasons = resolved.Value?.Seasons.ToArray() ?? [];
        IReadOnlyDictionary<int, SeasonTaken> taken = new Dictionary<int, SeasonTaken>();
        if (resolved.Value is { } series)
        {
            var others = _requests.Taken(callerId, series.TvdbId);
            if (others.Value is not { } known)
            {
                return others.Error!;
            }

            taken = known;
        }

        var counts = resolved.Value is { } asked ? await CountsAsync(title, asked, cancellationToken).ConfigureAwait(false) : new Dictionary<int, int>();
        return new TitleView(
            title.Series,
            resolved.Ok,
            seasons,
            rating,
            null,
            own,
            seasons.Select(n => new TitleSeason(
                n,
                counts.TryGetValue(n, out var count) ? count : null,
                taken.GetValueOrDefault(n) switch { SeasonTaken.Approved => "approved", SeasonTaken.Requested => "requested", _ => "none" })).ToArray());
    }

    /// <summary>
    /// Each season's episode count, as the administrator chose to count them (<see cref="EpisodeCounts"/>).
    /// Sonarr is asked only about a series someone's approved request put there; when it can't answer, its
    /// counts are unknown, never a reason for the title not to show.
    /// </summary>
    private async Task<IReadOnlyDictionary<int, int>> CountsAsync(TmdbTitle title, ResolvedSeries series, CancellationToken cancellationToken)
    {
        var config = _config();
        var tmdb = title.Episodes ?? new Dictionary<int, int>();
        if (config.EpisodeCounts == EpisodeCounts.Tmdb)
        {
            return tmdb;
        }

        Dictionary<int, int>? sonarr = null;
        if (_requests.ApprovedForSomeone(series.TvdbId))
        {
            try
            {
                var found = await _target.FindAsync(config, series.TvdbId, cancellationToken).ConfigureAwait(false);
                if (found is { Reply: TargetReply.Ok, Value: { } there })
                {
                    sonarr = there.Progress.Where(p => p.Value.Total is not null).ToDictionary(p => p.Key, p => p.Value.Total!.Value);
                }
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException && !cancellationToken.IsCancellationRequested)
            {
                // Unknown, then: a dash, not an error.
            }
        }

        if (config.EpisodeCounts == EpisodeCounts.Sonarr)
        {
            return sonarr ?? new Dictionary<int, int>();
        }

        if (sonarr is not null)
        {
            return sonarr.Where(p => tmdb.TryGetValue(p.Key, out var other) && other == p.Value).ToDictionary(p => p.Key, p => p.Value);
        }

        // Not one Sonarr may be asked about: TMDB's, where it lists the same seasons as Sonarr's lookup.
        var regular = series.Seasons.Where(s => s > 0).Order();
        return regular.SequenceEqual(tmdb.Keys.Where(s => s > 0).Order())
            ? tmdb.Where(p => series.Seasons.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value)
            : new Dictionary<int, int>();
    }

    /// <summary>Asks for seasons of a title. What may be found and what there is, is asked again.</summary>
    /// <param name="callerId">Who asks.</param>
    /// <param name="tmdbId">The title's TMDB id.</param>
    /// <param name="seasons">The seasons.</param>
    /// <param name="cancellationToken">Stops it, before anything is made.</param>
    /// <returns>The request, or why not.</returns>
    public async Task<RequestResult<MyRequest>> CreateAsync(Guid callerId, int tmdbId, IReadOnlyCollection<int>? seasons, CancellationToken cancellationToken)
    {
        var found = await _catalogue.FindAsync(callerId, tmdbId, null, cancellationToken).ConfigureAwait(false);
        if (found.Value is not { } title)
        {
            return found.Error!;
        }

        // Only what they can see: else the refusal would give away what is in the other libraries.
        if (SeenBy(callerId, title) is not null)
        {
            return RequestError.AlreadyAvailable;
        }

        var resolved = await ResolveAsync(title, cancellationToken).ConfigureAwait(false);
        if (resolved.Value is not { } series)
        {
            return resolved.Error!;
        }

        var made = _requests.Create(callerId, series, seasons);
        return made.Value is { } request ? Told(request) : made.Error!;
    }

    /// <summary>The caller's own requests, newest first.</summary>
    /// <param name="callerId">Who asks.</param>
    /// <returns>Their requests, or why not.</returns>
    public RequestResult<IReadOnlyList<MyRequest>> Mine(Guid callerId)
    {
        var mine = _requests.Mine(callerId);
        if (mine.Value is not { } requests)
        {
            return mine.Error!;
        }

        _looked();
        return new RequestResult<IReadOnlyList<MyRequest>>(requests.Select(Told).ToArray(), null);
    }

    /// <summary>
    /// The caller's own requests, newest first, with their series' names in <paramref name="language"/>
    /// where TMDB gives them in time (<see cref="RequestCatalogue.NamesAsync"/>); else as asked for.
    /// </summary>
    /// <param name="callerId">Who asks.</param>
    /// <param name="language">The app's language; null keeps the names as asked for.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>Their requests, or why not.</returns>
    public async Task<RequestResult<IReadOnlyList<MyRequest>>> MineAsync(Guid callerId, string? language, CancellationToken cancellationToken)
    {
        var mine = Mine(callerId);
        if (mine.Value is not { Count: > 0 } requests || language is null)
        {
            return mine;
        }

        var names = await _catalogue.NamesAsync(requests.Select(r => r.TmdbId), language, cancellationToken).ConfigureAwait(false);
        return new RequestResult<IReadOnlyList<MyRequest>>(requests.Select(r => names.TryGetValue(r.TmdbId, out var name) ? r with { Title = name } : r).ToArray(), null);
    }

    /// <summary>Takes back a request of one's own.</summary>
    /// <param name="callerId">Who takes it back.</param>
    /// <param name="id">The request.</param>
    /// <returns>The request, or why not.</returns>
    public RequestResult<MyRequest> Cancel(Guid callerId, Guid id)
    {
        var cancelled = _requests.Cancel(callerId, id);
        return cancelled.Value is { } request ? Told(request) : cancelled.Error!;
    }

    /// <summary>A page of the requests, for administrators: the open ones oldest first, the closed ones newest first.</summary>
    /// <param name="adminId">Who asks.</param>
    /// <param name="closed">Whether the closed ones are wanted.</param>
    /// <param name="start">How many to pass over.</param>
    /// <param name="limit">How many at most.</param>
    /// <returns>The page, or why not.</returns>
    public RequestResult<QueuePage> Queue(Guid adminId, bool closed, int start, int limit)
    {
        var queue = _requests.Queue(adminId);
        if (queue.Value is not { } all)
        {
            return queue.Error!;
        }

        if (start < 0 || limit is < 1 or > LargestPage)
        {
            return RequestError.BadPage;
        }

        _looked();
        var wanted = closed ? all.Where(r => !r.IsOpen()).OrderByDescending(r => r.ChangedAt).ToArray() : all.Where(r => r.IsOpen()).ToArray();
        return new QueuePage(wanted.Length, wanted.Skip(start).Take(limit).Select(Seen).ToArray());
    }

    /// <summary>
    /// A page of the requests, for administrators, with their series' names in
    /// <paramref name="language"/> where TMDB gives them in time; else as asked for.
    /// </summary>
    /// <param name="adminId">Who asks.</param>
    /// <param name="closed">Whether the closed ones are wanted.</param>
    /// <param name="start">How many to pass over.</param>
    /// <param name="limit">How many at most.</param>
    /// <param name="language">The app's language; null keeps the names as asked for.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>The page, or why not.</returns>
    public async Task<RequestResult<QueuePage>> QueueAsync(Guid adminId, bool closed, int start, int limit, string? language, CancellationToken cancellationToken)
    {
        var queue = Queue(adminId, closed, start, limit);
        if (queue.Value is not { Requests.Count: > 0 } page || language is null)
        {
            return queue;
        }

        var names = await _catalogue.NamesAsync(page.Requests.Select(r => r.TmdbId), language, cancellationToken).ConfigureAwait(false);
        return page with { Requests = page.Requests.Select(r => names.TryGetValue(r.TmdbId, out var name) ? r with { Title = name } : r).ToArray() };
    }

    /// <summary>A decision's request, as administrators see it.</summary>
    /// <param name="decided">What the decision gave.</param>
    /// <returns>The request, or why not.</returns>
    public RequestResult<QueuedRequest> Seen(RequestResult<SeriesRequest> decided) => decided.Value is { } request ? Seen(request) : decided.Error!;

    /// <summary>
    /// Approves a pending request with <paramref name="options"/>, if they are among what the target
    /// offers (<see cref="NotOfferedAsync"/>).
    /// </summary>
    /// <param name="adminId">Who approves.</param>
    /// <param name="id">The request.</param>
    /// <param name="revision">The revision it was seen at.</param>
    /// <param name="options">What to send it with.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>The request, or why not.</returns>
    public async Task<RequestResult<QueuedRequest>> ApproveAsync(Guid adminId, Guid id, int revision, SendOptions? options, CancellationToken cancellationToken) =>
        _requests.Queue(adminId).Error ?? await NotOfferedAsync(options, cancellationToken).ConfigureAwait(false)
        ?? Seen(_requests.Approve(adminId, id, revision, options));

    /// <summary>
    /// Sends a request again, with <paramref name="options"/> (if any) among what the target offers.
    /// </summary>
    /// <param name="adminId">Who sends it.</param>
    /// <param name="id">The request.</param>
    /// <param name="revision">The revision it was seen at.</param>
    /// <param name="options">What to send it with; null for what it was approved with.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>The request, or why not.</returns>
    public async Task<RequestResult<QueuedRequest>> RetryAsync(Guid adminId, Guid id, int revision, SendOptions? options, CancellationToken cancellationToken) =>
        _requests.Queue(adminId).Error ?? await NotOfferedAsync(options, cancellationToken).ConfigureAwait(false)
        ?? Seen(_requests.Retry(adminId, id, revision, options));

    /// <summary>
    /// Whether <paramref name="options"/> are among what the target offers: one of its quality
    /// profiles and a root folder it can use. KasuVideo offers only those, but a request to the
    /// companion could name any. When the target can't be asked just now, they are taken as they are,
    /// so that approving doesn't wait for it: sending says what it thinks of them.
    /// </summary>
    /// <param name="options">The options; null passes.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns><see cref="RequestError.BadOptions"/>, or null.</returns>
    public async Task<RequestError?> NotOfferedAsync(SendOptions? options, CancellationToken cancellationToken)
    {
        if (options is null)
        {
            return null;
        }

        var choices = await _target.ChoicesAsync(_config(), cancellationToken).ConfigureAwait(false);
        if (choices.Value is not { } offered)
        {
            return null;
        }

        var folder = options.RootFolder.TrimEnd('/');
        return offered.Profiles.Any(p => p.Id == options.ProfileId)
            && offered.RootFolders.Any(f => f.Accessible && string.Equals(f.Path.TrimEnd('/'), folder, StringComparison.Ordinal))
            ? null
            : RequestError.BadOptions;
    }

    /// <summary>What a request can be approved with, for administrators.</summary>
    /// <param name="adminId">Who asks.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>The choices, or why not.</returns>
    public async Task<RequestResult<TargetChoices>> ChoicesAsync(Guid adminId, CancellationToken cancellationToken)
    {
        if (_requests.Queue(adminId).Error is { } refusal)
        {
            return refusal;
        }

        var choices = await _target.ChoicesAsync(_config(), cancellationToken).ConfigureAwait(false);
        return choices.Value is { } value ? value : RequestError.SonarrUnavailable;
    }

    private async Task<RequestResult<ResolvedSeries>> ResolveAsync(TmdbTitle title, CancellationToken cancellationToken)
    {
        if (title.TvdbId is not { } tvdbId)
        {
            return RequestError.NotRequestable;
        }

        try
        {
            var config = _config();
            var looked = await _lookups.GetAsync(
                $"{config.Target} {tvdbId}",
                () => _target.LookupAsync(config, tvdbId, CancellationToken.None),
                a => a.Reply is TargetReply.Ok or TargetReply.None,
                cancellationToken).ConfigureAwait(false);
            return looked switch
            {
                { Reply: TargetReply.None } => RequestError.NotRequestable,
                { Value.Seasons.Count: 0 } => RequestError.NotRequestable,
                { Value: { } series } => new ResolvedSeries(title.Series.Id, tvdbId, series.Title, series.Year, series.Seasons),
                _ => RequestError.SonarrUnavailable,
            };
        }
        catch (RequestStoreException)
        {
            return RequestError.StoreUnavailable;
        }
    }

    private SeenSeries? SeenBy(Guid userId, TmdbTitle title) => _library.SeenBy(userId, title.TvdbId ?? 0, title.Series.Id);

    /// <summary>A request as its requester sees it. The libraries are asked only about those that could be there.</summary>
    private MyRequest Told(SeriesRequest request) => MyRequest.Of(
        request,
        request.State is RequestState.Sent or RequestState.Linked or RequestState.Completed
            ? _library.SeenBy(request.RequesterId, request.TvdbId, request.TmdbId)
            : null,
        _progress(request.Id));

    private QueuedRequest Seen(SeriesRequest request) => Seen(request, _library.Find(request.TvdbId, request.TmdbId));

    private QueuedRequest Seen(SeriesRequest request, IReadOnlyList<LibrarySeries> there) => new(
        request.Id,
        request.Revision,
        request.RequesterId,
        _people.Find(request.RequesterId)?.Name,
        request.TmdbId,
        request.TvdbId,
        request.Title,
        request.Year,
        request.Seasons,
        request.State,
        request.Problem,
        request.Options,
        request.Attempts,
        request.LinkedTo,
        request.DecidedBy is { } by ? _people.Find(by)?.Name : null,
        request.DeclineReason,
        request.CreatedAt,
        request.ChangedAt,
        request.Seasons.Any(s => there.CountOf(s) > 0),
        _library.SeenBy(request.RequesterId, there) is { } seen && request.Seasons.Any(seen.Seasons.Contains),
        _progress(request.Id));
}
