// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.KasuVideoCompanion.Requests;

/// <summary>What a new subtitle request is made of, worked out by <see cref="SubtitleDesk"/> from the library, Sonarr and Bazarr: never what a browser said.</summary>
/// <param name="ItemId">The item asked about.</param>
/// <param name="Kind">What it is.</param>
/// <param name="SeriesId">Its series' item.</param>
/// <param name="SeriesName">Its series' name.</param>
/// <param name="TvdbId">Its series' TVDB id.</param>
/// <param name="Title">What it is called.</param>
/// <param name="Language">The language, as Bazarr offers it.</param>
/// <param name="Episodes">The episodes: those the requester can see that Sonarr has.</param>
public sealed record SubtitleAsk(Guid ItemId, SubtitleKind Kind, Guid SeriesId, string SeriesName, int TvdbId, string Title, SubtitleLanguage Language, IReadOnlyList<LibraryEpisode> Episodes);

/// <summary>
/// Subtitle requests' rules: who may ask, who decides, and which state follows which. It reaches
/// nothing outside: what is asked for comes worked out (<see cref="SubtitleAsk"/>), people are asked of
/// <see cref="RequestGate"/> each time, and searching is <see cref="SubtitleWorker"/>'s, told here
/// through <see cref="ClaimNext"/>, <see cref="Episode"/>, <see cref="Finish"/> and <see cref="Release"/>.
/// Every check that a limit or a duplicate depends on happens under the store's lock, with the change itself.
/// </summary>
public sealed class SubtitleService
{
    /// <summary>The longest note a member may add.</summary>
    public const int MaxNote = 500;

    private const int MaxTitle = 300;

    private readonly SubtitleStore _store;
    private readonly RequestGate _gate;
    private readonly Func<SubtitleSettings> _settings;
    private readonly TimeProvider _clock;
    private readonly ILogger<SubtitleService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="store">Where the requests are kept.</param>
    /// <param name="gate">Who may do what.</param>
    /// <param name="settings">The current settings.</param>
    /// <param name="clock">The time.</param>
    /// <param name="logger">Where what happens is logged (ids and states only, never a note).</param>
    public SubtitleService(SubtitleStore store, RequestGate gate, Func<SubtitleSettings> settings, TimeProvider clock, ILogger<SubtitleService> logger)
    {
        _store = store;
        _gate = gate;
        _settings = settings;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>Told when a request was approved and can be searched for.</summary>
    public event Action? Approved;

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    /// <summary>
    /// Asks for subtitles. One open request (waiting, approved or being searched for) per person, item and
    /// language; <see cref="SubtitleSettings.MaxPending"/> waiting ones each. An administrator's own is
    /// approved at once, and isn't counted.
    /// </summary>
    /// <param name="callerId">Who asks.</param>
    /// <param name="ask">What is asked for.</param>
    /// <param name="forced">Whether forced subtitles are wanted.</param>
    /// <param name="hearingImpaired">Whether subtitles for the deaf and hard of hearing are wanted.</param>
    /// <param name="note">What they add, if anything.</param>
    /// <returns>The request, or why not.</returns>
    public RequestResult<SubtitleRequest> Create(Guid callerId, SubtitleAsk ask, bool forced, bool hearingImpaired, string? note) => Told(Guarded<SubtitleRequest>(() =>
    {
        var settings = _settings();
        if (!settings.Enabled)
        {
            return RequestError.Off;
        }

        var caller = _gate.Member(callerId);
        if (caller.Value is not { } person)
        {
            return caller.Error!;
        }

        if (ask.Episodes.Count == 0)
        {
            return RequestError.NoEpisodes;
        }

        var now = Now;
        return _store.Update<RequestResult<SubtitleRequest>>(all =>
        {
            if (all.Any(r => r.RequesterId == callerId && r.ItemId == ask.ItemId && r.Language == ask.Language.Code && r.IsActive()))
            {
                return (RequestError.AlreadyRequested, false);
            }

            if (!person.IsAdmin && all.Count(r => r.RequesterId == callerId && r.State == SubtitleState.Waiting) >= settings.MaxPending)
            {
                return (RequestError.TooMany, false);
            }

            var request = new SubtitleRequest
            {
                Id = Guid.NewGuid(),
                Revision = 1,
                RequesterId = callerId,
                ItemId = ask.ItemId,
                Kind = ask.Kind,
                SeriesId = ask.SeriesId,
                SeriesName = PlainText.Line(ask.SeriesName, MaxTitle) ?? string.Empty,
                TvdbId = ask.TvdbId,
                Title = PlainText.Line(ask.Title, MaxTitle) ?? string.Empty,
                Language = ask.Language.Code,
                LanguageName = ask.Language.Name,
                Forced = forced,
                HearingImpaired = hearingImpaired,
                Note = PlainText.Line(note, MaxNote),
                State = person.IsAdmin ? SubtitleState.Approved : SubtitleState.Waiting,
                DecidedBy = person.IsAdmin ? callerId : null,
                DecidedAt = person.IsAdmin ? now : null,
                CreatedAt = now,
                ChangedAt = now,
                Episodes = ask.Episodes.Select(e => new SubtitleEpisode(e.ItemId, e.Season, e.Episode, e.Name)).ToArray(),
            };
            all.Add(request);
            Trim(all, now);
            _logger.LogInformation("Subtitle request {Request} made ({State}, {Episodes} episodes)", request.Id, request.State, request.Episodes.Count);
            return (request, true);
        });
    }));

    /// <summary>The requests user <paramref name="callerId"/> made.</summary>
    /// <param name="callerId">The user.</param>
    /// <returns>Their requests, newest first.</returns>
    public RequestResult<IReadOnlyList<SubtitleRequest>> Mine(Guid callerId) => Guarded<IReadOnlyList<SubtitleRequest>>(() =>
        _gate.Member(callerId).Error is { } refusal
            ? refusal
            : new RequestResult<IReadOnlyList<SubtitleRequest>>(_store.All().Where(r => r.RequesterId == callerId).Reverse().ToArray(), null));

    /// <summary>Takes back a request of one's own while it waits for an administrator: it is gone then.</summary>
    /// <param name="callerId">Who takes it back.</param>
    /// <param name="id">The request.</param>
    /// <returns>The request as it was, or why not.</returns>
    public RequestResult<SubtitleRequest> Withdraw(Guid callerId, Guid id) => Guarded<SubtitleRequest>(() =>
        _gate.Member(callerId).Error is { } refusal
            ? refusal
            : _store.Update<RequestResult<SubtitleRequest>>(all =>
            {
                if (all.Find(r => r.Id == id && r.RequesterId == callerId) is not { } request)
                {
                    return (RequestError.NotFound, false);
                }

                if (request.State != SubtitleState.Waiting)
                {
                    return (RequestError.State, false);
                }

                all.Remove(request);
                _logger.LogInformation("Subtitle request {Request} taken back", id);
                return (request, true);
            }));

    /// <summary>Every request, for administrators.</summary>
    /// <param name="adminId">Who asks.</param>
    /// <returns>The requests, oldest first.</returns>
    public RequestResult<IReadOnlyList<SubtitleRequest>> Queue(Guid adminId) => Guarded<IReadOnlyList<SubtitleRequest>>(() =>
        _gate.Admin(adminId).Error is { } refusal ? refusal : new RequestResult<IReadOnlyList<SubtitleRequest>>(_store.All(), null));

    /// <summary>Approves a waiting request: it is searched for in its turn.</summary>
    /// <param name="adminId">Who approves.</param>
    /// <param name="id">The request.</param>
    /// <param name="revision">The revision they saw.</param>
    /// <returns>The request, or why not.</returns>
    public RequestResult<SubtitleRequest> Approve(Guid adminId, Guid id, int revision) =>
        Decide(adminId, id, revision, [SubtitleState.Waiting], (request, now) =>
            !_gate.Exists(request.RequesterId) ? RequestError.RequesterGone
            : request with { State = SubtitleState.Approved, DecidedBy = adminId, DecidedAt = now, Problem = null });

    /// <summary>Says no to a request that waits, or that failed.</summary>
    /// <param name="adminId">Who declines.</param>
    /// <param name="id">The request.</param>
    /// <param name="revision">The revision they saw.</param>
    /// <param name="reason">Why, for the requester; may be empty.</param>
    /// <returns>The request, or why not.</returns>
    public RequestResult<SubtitleRequest> Decline(Guid adminId, Guid id, int revision, string? reason) =>
        Decide(adminId, id, revision, [SubtitleState.Waiting, SubtitleState.Failed], (request, now) =>
            request with { State = SubtitleState.Declined, DecidedBy = adminId, DecidedAt = now, DeclineReason = PlainText.Line(reason, RequestService.MaxReason) });

    /// <summary>
    /// Searches again for what wasn't found: the episodes with nothing or that failed are pending again,
    /// and the request waits for its turn. Those found stay found.
    /// </summary>
    /// <param name="adminId">Who tries again.</param>
    /// <param name="id">The request.</param>
    /// <param name="revision">The revision they saw.</param>
    /// <returns>The request, or why not.</returns>
    public RequestResult<SubtitleRequest> Retry(Guid adminId, Guid id, int revision) =>
        Decide(adminId, id, revision, [SubtitleState.Failed, SubtitleState.Partly, SubtitleState.Nothing], (request, now) =>
            !_gate.Exists(request.RequesterId) ? RequestError.RequesterGone
            : request with
            {
                State = SubtitleState.Approved,
                Problem = null,
                DecidedBy = adminId,
                DecidedAt = now,
                Episodes = request.Episodes.Select(e => e.State == EpisodeSubtitleState.Found ? e : e with { State = EpisodeSubtitleState.Pending, Problem = null }).ToArray(),
            });

    /// <summary>
    /// After a restart: what was being searched for when the server stopped waits for its turn again.
    /// The episodes it had done stay done.
    /// </summary>
    /// <returns>How many there were.</returns>
    /// <exception cref="RequestStoreException">The requests can't be read or saved; nothing changed.</exception>
    public int Restart() =>
        _store.Update(all =>
        {
            var now = Now;
            var cut = all.Where(r => r.State == SubtitleState.Searching).ToArray();
            foreach (var request in cut)
            {
                Put(all, request with { State = SubtitleState.Approved, AttemptId = null }, now);
            }

            return (cut.Length, cut.Length > 0);
        });

    /// <summary>
    /// Takes the next approved request to search for, saved as <see cref="SubtitleState.Searching"/>
    /// before this answers. Nothing is taken while subtitle requests are off.
    /// </summary>
    /// <returns>The request, or null when there is none.</returns>
    /// <exception cref="RequestStoreException">The requests can't be read or saved; nothing was taken.</exception>
    public SubtitleRequest? ClaimNext()
    {
        if (!_settings().Enabled)
        {
            return null;
        }

        return _store.Update<SubtitleRequest?>(all =>
            all.Find(r => r.State == SubtitleState.Approved) is { } request
                ? (Put(all, request with { State = SubtitleState.Searching, AttemptId = Guid.NewGuid() }, Now), true)
                : (null, false));
    }

    /// <summary>Notes what became of one episode. Only the search that holds the request is heard.</summary>
    /// <param name="id">The request.</param>
    /// <param name="attemptId">The search.</param>
    /// <param name="episodeId">The episode's item.</param>
    /// <param name="state">What became of it.</param>
    /// <param name="problem">Why it failed, if it did.</param>
    /// <returns>The request, or null when that search doesn't hold it.</returns>
    /// <exception cref="RequestStoreException">The requests can't be read or saved; nothing changed.</exception>
    public SubtitleRequest? Episode(Guid id, Guid attemptId, Guid episodeId, EpisodeSubtitleState state, string? problem = null) =>
        Held(id, attemptId, request => request with
        {
            Episodes = request.Episodes.Select(e => e.ItemId == episodeId ? e with { State = state, Problem = problem, Tried = Now } : e).ToArray(),
        });

    /// <summary>
    /// Ends a search. With a problem (Bazarr or Sonarr couldn't be asked), it failed. Else by what its
    /// episodes came to: all found, done; some, partly; none and all failed, failed; none, nothing.
    /// </summary>
    /// <param name="id">The request.</param>
    /// <param name="attemptId">The search.</param>
    /// <param name="problem">Why it stopped, if it did.</param>
    /// <returns>The request, or null when that search doesn't hold it.</returns>
    /// <exception cref="RequestStoreException">The requests can't be read or saved; nothing changed.</exception>
    public SubtitleRequest? Finish(Guid id, Guid attemptId, string? problem = null)
    {
        var finished = Held(id, attemptId, request =>
        {
            var found = request.Episodes.Count(e => e.State == EpisodeSubtitleState.Found);
            var failed = request.Episodes.Where(e => e.State == EpisodeSubtitleState.Failed).ToArray();
            var (state, why) = problem is not null ? (SubtitleState.Failed, problem)
                : found == request.Episodes.Count ? (SubtitleState.Done, null)
                : found > 0 ? (SubtitleState.Partly, null)
                : failed.Length == request.Episodes.Count ? (SubtitleState.Failed, failed[0].Problem ?? SubtitleProblems.BazarrUnavailable)
                : (SubtitleState.Nothing, (string?)null);
            return request with { State = state, Problem = why, AttemptId = null };
        });
        if (finished is not null)
        {
            _logger.LogInformation("Subtitle request {Request} is {State}", id, finished.State);
        }

        return finished;
    }

    /// <summary>Lets go of a search that was cut short (subtitle requests turned off): the request waits for its turn again.</summary>
    /// <param name="id">The request.</param>
    /// <param name="attemptId">The search.</param>
    /// <returns>The request, or null when that search doesn't hold it.</returns>
    /// <exception cref="RequestStoreException">The requests can't be read or saved; nothing changed.</exception>
    public SubtitleRequest? Release(Guid id, Guid attemptId) =>
        Held(id, attemptId, request => request with { State = SubtitleState.Approved, AttemptId = null });

    /// <summary>Everyone who has a request.</summary>
    /// <returns>Their ids.</returns>
    /// <exception cref="RequestStoreException">The requests can't be read.</exception>
    public IReadOnlyCollection<Guid> Requesters() => _store.All().Select(r => r.RequesterId).ToHashSet();

    /// <summary>Forgets a deleted user: their requests go, except one being searched for, which goes once it ends.</summary>
    /// <param name="userId">The user.</param>
    /// <exception cref="RequestStoreException">The requests can't be read or saved; nothing changed.</exception>
    public void Forget(Guid userId) =>
        _store.Update(all =>
        {
            var gone = all.RemoveAll(r => r.RequesterId == userId && r.State != SubtitleState.Searching);
            return (gone, gone > 0);
        });

    /// <summary>Drops closed requests kept long enough.</summary>
    /// <exception cref="RequestStoreException">The requests can't be read or saved; nothing changed.</exception>
    public void Prune() =>
        _store.Update(all =>
        {
            var before = all.Count;
            Trim(all, Now);
            return (before, all.Count != before);
        });

    private static SubtitleRequest Put(List<SubtitleRequest> all, SubtitleRequest changed, DateTime now)
    {
        var next = changed with { Revision = changed.Revision + 1, ChangedAt = now };
        all[all.FindIndex(r => r.Id == changed.Id)] = next;
        return next;
    }

    /// <summary>Closed requests go after <see cref="RequestService.ClosedKept"/>, or when their person has more than <see cref="RequestService.MaxClosedEach"/>.</summary>
    private static void Trim(List<SubtitleRequest> all, DateTime now)
    {
        var going = all
            .Where(r => !r.IsOpen())
            .GroupBy(r => r.RequesterId)
            .SelectMany(g => g.OrderByDescending(r => r.ChangedAt).Where((r, i) => i >= RequestService.MaxClosedEach || now - r.ChangedAt >= RequestService.ClosedKept))
            .Select(r => r.Id)
            .ToHashSet();
        all.RemoveAll(r => going.Contains(r.Id));
    }

    private SubtitleRequest? Held(Guid id, Guid attemptId, Func<SubtitleRequest, SubtitleRequest> change) =>
        _store.Update<SubtitleRequest?>(all =>
        {
            if (all.Find(r => r.Id == id && r.State == SubtitleState.Searching && r.AttemptId == attemptId) is not { } request)
            {
                return (null, false);
            }

            var now = Now;
            var next = Put(all, change(request), now);
            Trim(all, now);
            return (next, true);
        });

    private RequestResult<SubtitleRequest> Decide(
        Guid adminId,
        Guid id,
        int revision,
        SubtitleState[] from,
        Func<SubtitleRequest, DateTime, RequestResult<SubtitleRequest>> decide) => Told(Guarded<SubtitleRequest>(() =>
    {
        if (_gate.Admin(adminId).Error is { } refusal)
        {
            return refusal;
        }

        return _store.Update<RequestResult<SubtitleRequest>>(all =>
        {
            if (all.Find(r => r.Id == id) is not { } request)
            {
                return (RequestError.NotFound, false);
            }

            if (request.Revision != revision)
            {
                return (RequestError.Changed, false);
            }

            if (!from.Contains(request.State))
            {
                return (RequestError.State, false);
            }

            var now = Now;
            var decided = decide(request, now);
            if (decided.Value is not { } next)
            {
                return (decided, false);
            }

            var saved = Put(all, next, now);
            Trim(all, now);
            _logger.LogInformation("{Admin} decided on subtitle request {Request}: {State}", adminId, id, saved.State);
            return (saved, true);
        });
    }));

    private RequestResult<SubtitleRequest> Told(RequestResult<SubtitleRequest> result)
    {
        if (result.Value is { State: SubtitleState.Approved })
        {
            Approved?.Invoke();
        }

        return result;
    }

    private RequestResult<T> Guarded<T>(Func<RequestResult<T>> act)
        where T : class
    {
        try
        {
            return act();
        }
        catch (RequestStoreException e)
        {
            _logger.LogError(e, "Subtitle requests are unavailable");
            return RequestError.StoreUnavailable;
        }
    }
}
