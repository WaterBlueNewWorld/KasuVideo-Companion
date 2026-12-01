// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.KasuVideoCompanion.Requests;

/// <summary>
/// Series requests' rules: who may ask, who decides, and which state follows which. It reaches
/// nothing outside: the series comes resolved (<see cref="ResolvedSeries"/>), people are asked of
/// <see cref="IRequestPeople"/> each time, and sending and watching the library are others' work,
/// told here through <see cref="ClaimNext"/>, <see cref="FinishSend"/>, <see cref="Complete"/> and
/// <see cref="MarkGone"/>. Every check that a limit or a duplicate depends on happens under the
/// store's lock, with the change itself.
/// </summary>
public sealed class RequestService
{
    /// <summary>The most seasons one request may name.</summary>
    public const int MaxSeasons = 100;

    /// <summary>The longest reason for declining, in characters.</summary>
    public const int MaxReason = 200;

    /// <summary>The most closed requests kept for one person; the oldest go first.</summary>
    public const int MaxClosedEach = 100;

    /// <summary>How long a closed request is kept.</summary>
    public static readonly TimeSpan ClosedKept = TimeSpan.FromDays(90);

    private const int MaxTitle = 300;
    private const int MaxRootFolder = 400;

    private readonly RequestStore _store;
    private readonly IRequestPeople _people;
    private readonly Func<RequestSettings> _settings;
    private readonly TimeProvider _clock;
    private readonly ILogger<RequestService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="store">Where the requests are kept.</param>
    /// <param name="people">Who's who.</param>
    /// <param name="settings">The current settings.</param>
    /// <param name="clock">The time.</param>
    /// <param name="logger">Where what happens is logged (ids and states only).</param>
    public RequestService(
        RequestStore store,
        IRequestPeople people,
        Func<RequestSettings> settings,
        TimeProvider clock,
        ILogger<RequestService> logger)
    {
        _store = store;
        _people = people;
        _settings = settings;
        _clock = clock;
        _logger = logger;
    }

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    /// <summary>
    /// Asks for <paramref name="seasons"/> of <paramref name="series"/>. An administrator's own
    /// request is approved at once, when there are defaults to approve it with.
    /// </summary>
    /// <param name="callerId">Who asks.</param>
    /// <param name="series">The series, as the target's lookup names it.</param>
    /// <param name="seasons">The seasons wanted.</param>
    /// <returns>The request, or why not.</returns>
    public RequestResult<SeriesRequest> Create(Guid callerId, ResolvedSeries series, IReadOnlyCollection<int>? seasons) => Guarded<SeriesRequest>(() =>
    {
        var settings = _settings();
        if (!settings.Enabled)
        {
            return RequestError.Off;
        }

        if (Refusal(callerId, out var caller) is { } refusal)
        {
            return refusal;
        }

        if (series.TmdbId <= 0 || series.TvdbId <= 0 || Clean(series.Title, MaxTitle) is not { } title)
        {
            return RequestError.NotRequestable;
        }

        var wanted = (seasons ?? []).Distinct().Order().ToArray();
        if (wanted.Length is 0 or > MaxSeasons || wanted.Any(s => s < 0 || !series.Seasons.Contains(s)))
        {
            return RequestError.BadSeasons;
        }

        var now = Now;
        return _store.Update<RequestResult<SeriesRequest>>(all =>
        {
            if (all.Any(r => r.RequesterId == callerId && r.TvdbId == series.TvdbId && r.IsOpen()))
            {
                return (RequestError.AlreadyRequested, false);
            }

            var options = caller.IsAdmin && ValidOptions(settings.Defaults) ? settings.Defaults : null;
            if (options is null && all.Count(r => r.RequesterId == callerId && r.State == RequestState.Pending) >= settings.MaxPending)
            {
                return (RequestError.TooMany, false);
            }

            var request = new SeriesRequest
            {
                Id = Guid.NewGuid(),
                Revision = 1,
                RequesterId = callerId,
                TmdbId = series.TmdbId,
                TvdbId = series.TvdbId,
                Title = title,
                Year = Math.Max(0, series.Year),
                Seasons = wanted,
                State = RequestState.Pending,
                CreatedAt = now,
                ChangedAt = now,
            };
            all.Add(request);
            if (options is not null)
            {
                request = Approve(all, request, callerId, options, now);
            }

            Trim(all, now);
            _logger.LogInformation("Series request {Request} made ({State})", request.Id, request.State);
            return (request, true);
        });
    });

    /// <summary>The requests user <paramref name="callerId"/> made.</summary>
    /// <param name="callerId">The user.</param>
    /// <returns>Their requests, newest first.</returns>
    public RequestResult<IReadOnlyList<SeriesRequest>> Mine(Guid callerId) => Guarded<IReadOnlyList<SeriesRequest>>(() =>
        Refusal(callerId, out _) is { } refusal
            ? refusal
            : new RequestResult<IReadOnlyList<SeriesRequest>>(_store.All().Where(r => r.RequesterId == callerId).Reverse().ToArray(), null));

    /// <summary>Takes back a request of one's own, while it is pending.</summary>
    /// <param name="callerId">Who takes it back.</param>
    /// <param name="id">The request.</param>
    /// <returns>The request, or why not.</returns>
    public RequestResult<SeriesRequest> Cancel(Guid callerId, Guid id) => Guarded<SeriesRequest>(() =>
        Refusal(callerId, out _) is { } refusal
            ? refusal
            : _store.Update<RequestResult<SeriesRequest>>(all =>
            {
                if (all.Find(r => r.Id == id && r.RequesterId == callerId) is not { } request)
                {
                    return (RequestError.NotFound, false);
                }

                if (request.State != RequestState.Pending)
                {
                    return (RequestError.State, false);
                }

                var now = Now;
                var cancelled = Put(all, request with { State = RequestState.Cancelled }, now);
                Trim(all, now);
                return (cancelled, true);
            }));

    /// <summary>Every request, for administrators.</summary>
    /// <param name="adminId">Who asks.</param>
    /// <returns>The requests, oldest first.</returns>
    public RequestResult<IReadOnlyList<SeriesRequest>> Queue(Guid adminId) => Guarded<IReadOnlyList<SeriesRequest>>(() =>
        AdminRefusal(adminId) is { } refusal ? refusal : new RequestResult<IReadOnlyList<SeriesRequest>>(_store.All(), null));

    /// <summary>
    /// Approves a pending request. When another request is already under way for the series, this
    /// one is linked to it (the same seasons) or left for the administrator (others). Pending
    /// requests for the same seasons are linked to this one.
    /// </summary>
    /// <param name="adminId">Who approves.</param>
    /// <param name="id">The request.</param>
    /// <param name="revision">The revision they saw.</param>
    /// <param name="options">What to send it with.</param>
    /// <returns>The request, or why not.</returns>
    public RequestResult<SeriesRequest> Approve(Guid adminId, Guid id, int revision, SendOptions? options) =>
        Decide(adminId, id, revision, [RequestState.Pending], (all, request, now) =>
            !ValidOptions(options) ? RequestError.BadOptions
            : _people.Find(request.RequesterId) is null ? RequestError.RequesterGone
            : Approve(all, request, adminId, options!, now));

    /// <summary>Says no to a request that isn't on its way.</summary>
    /// <param name="adminId">Who declines.</param>
    /// <param name="id">The request.</param>
    /// <param name="revision">The revision they saw.</param>
    /// <param name="reason">Why, for the requester; may be empty.</param>
    /// <returns>The request, or why not.</returns>
    public RequestResult<SeriesRequest> Decline(Guid adminId, Guid id, int revision, string? reason) =>
        Decide(adminId, id, revision, [RequestState.Pending, RequestState.Failed, RequestState.NeedsAdmin], (all, request, now) =>
        {
            var declined = Put(all, request with { State = RequestState.Declined, DecidedBy = adminId, DeclineReason = Clean(reason, MaxReason) }, now);
            Unlink(all, request.Id, now);
            Trim(all, now);
            return declined;
        });

    /// <summary>Sends a request again that failed or needed a decision, with the same or other options.</summary>
    /// <param name="adminId">Who tries again.</param>
    /// <param name="id">The request.</param>
    /// <param name="revision">The revision they saw.</param>
    /// <param name="options">What to send it with; null for what it was approved with.</param>
    /// <returns>The request, or why not.</returns>
    public RequestResult<SeriesRequest> Retry(Guid adminId, Guid id, int revision, SendOptions? options) =>
        Decide(adminId, id, revision, [RequestState.Failed, RequestState.NeedsAdmin], (all, request, now) =>
            !ValidOptions(options ?? request.Options) ? RequestError.BadOptions
            : _people.Find(request.RequesterId) is null ? RequestError.RequesterGone
            : Approve(all, request, adminId, (options ?? request.Options)!, now));

    /// <summary>
    /// Accepts that the series is (or will be) there by other means: nothing is sent, and the
    /// request waits for its episodes.
    /// </summary>
    /// <param name="adminId">Who accepts it.</param>
    /// <param name="id">The request.</param>
    /// <param name="revision">The revision they saw.</param>
    /// <returns>The request, or why not.</returns>
    public RequestResult<SeriesRequest> Link(Guid adminId, Guid id, int revision) =>
        Decide(adminId, id, revision, [RequestState.NeedsAdmin], (all, request, now) =>
            Put(all, request with { State = RequestState.Linked, DecidedBy = adminId, Problem = null }, now));

    /// <summary>
    /// Takes the next approved request to send. It is saved as <see cref="RequestState.Sending"/>
    /// before this answers, so a crash right after leaves a request that is asked about, never one
    /// sent twice unseen. One series is sent at a time. Nothing is taken while requests are off.
    /// </summary>
    /// <returns>The request, or null when there is none.</returns>
    /// <exception cref="RequestStoreException">The requests can't be read or saved; nothing was taken.</exception>
    public SeriesRequest? ClaimNext()
    {
        if (!_settings().Enabled)
        {
            return null;
        }

        return _store.Update<SeriesRequest?>(all =>
        {
            var busy = all.Where(r => r.State == RequestState.Sending).Select(r => r.TvdbId).ToHashSet();
            if (all.Find(r => r.State == RequestState.Approved && !busy.Contains(r.TvdbId)) is not { } request)
            {
                return (null, false);
            }

            var now = Now;
            var claimed = request with
            {
                State = RequestState.Sending,
                AttemptId = Guid.NewGuid(),
                Attempts = request.Attempts + 1,
                AttemptAt = now,
            };
            return (Put(all, claimed, now), true);
        });
    }

    /// <summary>The requests whose sends have no known end: after a crash or a lost answer, the target is asked about each before anything else.</summary>
    /// <returns>The requests.</returns>
    /// <exception cref="RequestStoreException">The requests can't be read.</exception>
    public IReadOnlyList<SeriesRequest> InFlight() => _store.All().Where(r => r.State == RequestState.Sending).ToArray();

    /// <summary>Tells how a send ended. Only the send that holds the request is heard.</summary>
    /// <param name="id">The request.</param>
    /// <param name="attemptId">The send (<see cref="SeriesRequest.AttemptId"/>).</param>
    /// <param name="outcome">How it ended.</param>
    /// <param name="targetSeriesId">The target's id for the series, when it has one.</param>
    /// <returns>The request, or null when that send doesn't hold it.</returns>
    /// <exception cref="RequestStoreException">The requests can't be read or saved; nothing changed.</exception>
    public SeriesRequest? FinishSend(Guid id, Guid attemptId, SendOutcome outcome, int? targetSeriesId = null) =>
        _store.Update<SeriesRequest?>(all =>
        {
            if (all.Find(r => r.Id == id && r.State == RequestState.Sending && r.AttemptId == attemptId) is not { } request)
            {
                return (null, false);
            }

            var (state, problem) = outcome switch
            {
                SendOutcome.Sent => (RequestState.Sent, null),
                SendOutcome.Refused => (RequestState.Failed, RequestProblems.Refused),
                SendOutcome.Unknown => (RequestState.Failed, RequestProblems.Unknown),
                SendOutcome.AlreadyThere => (RequestState.NeedsAdmin, RequestProblems.AlreadyThere),
                _ => throw new ArgumentOutOfRangeException(nameof(outcome)),
            };
            _logger.LogInformation("Series request {Request} is {State}", id, state);
            return (Put(all, request with { State = state, Problem = problem, AttemptId = null, TargetSeriesId = targetSeriesId }, Now), true);
        });

    /// <summary>
    /// Lets go of a send that is known not to have reached the target (it was asked, and doesn't
    /// have the series): the request waits its turn again.
    /// </summary>
    /// <param name="id">The request.</param>
    /// <param name="attemptId">The send.</param>
    /// <returns>The request, or null when that send doesn't hold it.</returns>
    /// <exception cref="RequestStoreException">The requests can't be read or saved; nothing changed.</exception>
    public SeriesRequest? ReleaseSend(Guid id, Guid attemptId) =>
        _store.Update<SeriesRequest?>(all =>
            all.Find(r => r.Id == id && r.State == RequestState.Sending && r.AttemptId == attemptId) is { } request
                ? (Put(all, request with { State = RequestState.Approved, AttemptId = null }, Now), true)
                : (null, false));

    /// <summary>The episodes are in the library.</summary>
    /// <param name="id">The request.</param>
    /// <returns>The request, or null when it wasn't waiting for them.</returns>
    /// <exception cref="RequestStoreException">The requests can't be read or saved; nothing changed.</exception>
    public SeriesRequest? Complete(Guid id) => EndWaiting(id, RequestState.Completed);

    /// <summary>The series was taken out of the target. Requests linked to this one are pending again.</summary>
    /// <param name="id">The request.</param>
    /// <returns>The request, or null when it wasn't waiting for its episodes.</returns>
    /// <exception cref="RequestStoreException">The requests can't be read or saved; nothing changed.</exception>
    public SeriesRequest? MarkGone(Guid id) => EndWaiting(id, RequestState.Gone);

    /// <summary>
    /// The target is another one now. Its ids, profiles and folders mean nothing any more, so no
    /// request keeps them. What was approved or being sent is left for an administrator: the one
    /// was approved with the old target's options, and the new one can't say what became of the other.
    /// </summary>
    /// <exception cref="RequestStoreException">The requests can't be read or saved; nothing changed.</exception>
    public void TargetChanged() =>
        _store.Update(all =>
        {
            var now = Now;
            var changed = false;
            foreach (var request in all.ToArray())
            {
                var next = request.State is RequestState.Approved or RequestState.Sending
                    ? request with { State = RequestState.NeedsAdmin, Problem = RequestProblems.TargetChanged, AttemptId = null }
                    : request;
                next = next with { Options = null, TargetSeriesId = null };
                if (next != request)
                {
                    Put(all, next, now);
                    changed = true;
                }
            }

            return (changed, changed);
        });

    /// <summary>
    /// Forgets a deleted user: their requests go, except one under way, whose outcome still has to
    /// be known. Requests linked to one that goes are pending again.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <exception cref="RequestStoreException">The requests can't be read or saved; nothing changed.</exception>
    public void Forget(Guid userId) =>
        _store.Update(all =>
        {
            var now = Now;
            var going = all.Where(r => r.RequesterId == userId && !r.IsUnderWay()).ToArray();
            foreach (var request in going)
            {
                all.RemoveAll(r => r.Id == request.Id);
                Unlink(all, request.Id, now);
            }

            return (going.Length, going.Length > 0);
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

    private static bool ValidOptions(SendOptions? options) =>
        options is { ProfileId: > 0, RootFolder: { Length: > 0 and <= MaxRootFolder } folder }
        && !string.IsNullOrWhiteSpace(folder)
        && !folder.Any(char.IsControl)
        && Enum.IsDefined(options.Type);

    /// <summary>
    /// <paramref name="raw"/> as plain text on one line: no control or direction characters, runs
    /// of spaces made one, at most <paramref name="max"/> characters (never half of a pair).
    /// </summary>
    private static string? Clean(string? raw, int max)
    {
        var kept = new StringBuilder();
        foreach (var rune in (raw ?? string.Empty).EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune) || Rune.IsControl(rune))
            {
                if (kept.Length > 0 && kept[^1] != ' ')
                {
                    kept.Append(' ');
                }

                continue;
            }

            // Direction marks and other invisible ones; the joiners that make up emoji and some scripts stay.
            if (Rune.GetUnicodeCategory(rune) == UnicodeCategory.Format && rune.Value is not (0x200C or 0x200D))
            {
                continue;
            }

            if (kept.Length + rune.Utf16SequenceLength > max)
            {
                break;
            }

            kept.Append(rune.ToString());
        }

        var text = kept.ToString().Trim();
        return text.Length == 0 ? null : text;
    }

    private static SeriesRequest Put(List<SeriesRequest> all, SeriesRequest changed, DateTime now)
    {
        var next = changed with { Revision = changed.Revision + 1, ChangedAt = now };
        all[all.FindIndex(r => r.Id == changed.Id)] = next;
        return next;
    }

    /// <summary>What waited for request <paramref name="id"/> is for an administrator to decide again.</summary>
    private static void Unlink(List<SeriesRequest> all, Guid id, DateTime now)
    {
        foreach (var linked in all.Where(r => r.State == RequestState.Linked && r.LinkedTo == id).ToArray())
        {
            Put(all, linked with { State = RequestState.Pending, LinkedTo = null, DecidedBy = null }, now);
        }
    }

    private static SeriesRequest Approve(List<SeriesRequest> all, SeriesRequest request, Guid adminId, SendOptions options, DateTime now)
    {
        var fresh = request with { DecidedBy = adminId, Problem = null, AttemptId = null, LinkedTo = null };
        var others = all.Where(r => r.Id != request.Id && r.TvdbId == request.TvdbId).ToArray();
        if (others.FirstOrDefault(r => r.IsUnderWay() && r.SameSeasons(request)) is { } same)
        {
            Follow(all, request, same.Id, now);
            return Put(all, fresh with { State = RequestState.Linked, LinkedTo = same.Id }, now);
        }

        if (others.Any(r => r.IsUnderWay()))
        {
            return Put(all, fresh with { State = RequestState.NeedsAdmin, Problem = RequestProblems.OtherSeasons, Options = options }, now);
        }

        foreach (var pending in others.Where(r => r.State == RequestState.Pending && r.SameSeasons(request)))
        {
            Put(all, pending with { State = RequestState.Linked, LinkedTo = request.Id, DecidedBy = adminId }, now);
        }

        return Put(all, fresh with { State = RequestState.Approved, Options = options }, now);
    }

    /// <summary>What waited for <paramref name="from"/> waits for <paramref name="to"/> instead, as it does now itself.</summary>
    private static void Follow(List<SeriesRequest> all, SeriesRequest from, Guid to, DateTime now)
    {
        foreach (var linked in all.Where(r => r.State == RequestState.Linked && r.LinkedTo == from.Id).ToArray())
        {
            Put(all, linked with { LinkedTo = to }, now);
        }
    }

    /// <summary>Closed requests go after <see cref="ClosedKept"/>, or when their person has more than <see cref="MaxClosedEach"/>.</summary>
    private static void Trim(List<SeriesRequest> all, DateTime now)
    {
        var going = all
            .Where(r => !r.IsOpen())
            .GroupBy(r => r.RequesterId)
            .SelectMany(g => g.OrderByDescending(r => r.ChangedAt).Where((r, i) => i >= MaxClosedEach || now - r.ChangedAt >= ClosedKept))
            .Select(r => r.Id)
            .ToHashSet();
        all.RemoveAll(r => going.Contains(r.Id));
    }

    private SeriesRequest? EndWaiting(Guid id, RequestState end) =>
        _store.Update<SeriesRequest?>(all =>
        {
            if (all.Find(r => r.Id == id && r.State is RequestState.Sent or RequestState.Linked) is not { } request)
            {
                return (null, false);
            }

            var now = Now;
            var ended = Put(all, request with { State = end }, now);
            if (end == RequestState.Gone)
            {
                Unlink(all, id, now);
            }

            Trim(all, now);
            return (ended, true);
        });

    private RequestResult<SeriesRequest> Decide(
        Guid adminId,
        Guid id,
        int revision,
        RequestState[] from,
        Func<List<SeriesRequest>, SeriesRequest, DateTime, RequestResult<SeriesRequest>> decide) => Guarded<SeriesRequest>(() =>
    {
        if (AdminRefusal(adminId) is { } refusal)
        {
            return refusal;
        }

        return _store.Update<RequestResult<SeriesRequest>>(all =>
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

            var result = decide(all, request, Now);
            if (result.Ok)
            {
                _logger.LogInformation("{Admin} decided on series request {Request}: {State}", adminId, id, result.Value!.State);
            }

            return (result, result.Ok);
        });
    });

    private RequestError? Refusal(Guid userId, out RequestPerson person)
    {
        person = null!;
        if (userId == Guid.Empty || _people.Find(userId) is not { IsDisabled: false } found)
        {
            return RequestError.NoUser;
        }

        person = found;
        return found.IsGuest ? RequestError.Guest : null;
    }

    private RequestError? AdminRefusal(Guid userId) =>
        Refusal(userId, out var person) ?? (person.IsAdmin ? null : RequestError.NotAdmin);

    private RequestResult<T> Guarded<T>(Func<RequestResult<T>> act)
        where T : class
    {
        try
        {
            return act();
        }
        catch (RequestStoreException e)
        {
            _logger.LogError(e, "Series requests are unavailable");
            return RequestError.StoreUnavailable;
        }
    }
}
