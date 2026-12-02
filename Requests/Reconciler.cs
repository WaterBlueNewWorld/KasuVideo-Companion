// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.KasuVideoCompanion.Requests;

/// <summary>How far a request that waits for its episodes is, as of the last look. Not saved: it is found out again.</summary>
/// <param name="Downloading">Whether the target is downloading some of them.</param>
/// <param name="Files">How many of its episodes the target has.</param>
/// <param name="Aired">How many have aired.</param>
/// <param name="StillAiring">Whether more are to come.</param>
/// <param name="NotInLibrary">Whether the target has had them all for a while, and the library hasn't: an administrator should look.</param>
/// <param name="Stale">Whether the target couldn't be asked at the last look.</param>
public sealed record RequestProgress(bool Downloading, int Files, int Aired, bool StillAiring, bool NotInLibrary, bool Stale)
{
    /// <summary>Nothing known yet.</summary>
    public static readonly RequestProgress Unknown = new(false, 0, 0, false, false, true);
}

/// <summary>
/// Finds out what became of the requests that wait for their episodes. One is completed when the
/// target has every episode that has aired of its seasons, none is to come, and the library has them
/// too. A target that can't be asked says nothing: nothing is completed or given up for that.
/// </summary>
public sealed class Reconciler
{
    /// <summary>How long the library is waited for before fewer episodes than the target has are enough.</summary>
    public static readonly TimeSpan LibraryWait = TimeSpan.FromHours(1);

    /// <summary>How long the target has to go on not having a series, or the server a user, before they are given up.</summary>
    public static readonly TimeSpan GoneWait = TimeSpan.FromMinutes(5);

    private readonly RequestService _requests;
    private readonly RequestGate _gate;
    private readonly Func<RequestConfig> _config;
    private readonly ISeriesTarget _target;
    private readonly IRequestLibrary _library;
    private readonly TimeProvider _clock;
    private readonly ILogger<Reconciler> _logger;
    private readonly ReportService? _reports;
    private readonly ConcurrentDictionary<Guid, RequestProgress> _progress = new();
    private readonly Dictionary<Guid, DateTimeOffset> _doneSince = [];
    private readonly Dictionary<Guid, DateTimeOffset> _goneSince = [];
    private readonly Dictionary<Guid, DateTimeOffset> _missingSince = [];

    /// <summary>Creates it.</summary>
    /// <param name="requests">The requests.</param>
    /// <param name="gate">Who still has an account.</param>
    /// <param name="config">The settings, keys included.</param>
    /// <param name="target">Where they went.</param>
    /// <param name="library">Where they arrive.</param>
    /// <param name="clock">The time.</param>
    /// <param name="logger">Where what happens is noted (ids and states only).</param>
    public Reconciler(
        RequestService requests,
        RequestGate gate,
        Func<RequestConfig> config,
        ISeriesTarget target,
        IRequestLibrary library,
        TimeProvider clock,
        ILogger<Reconciler> logger,
        ReportService? reports = null)
    {
        _requests = requests;
        _gate = gate;
        _config = config;
        _target = target;
        _library = library;
        _clock = clock;
        _logger = logger;
        _reports = reports;
    }

    /// <summary>How far a request is, as of the last look.</summary>
    /// <param name="id">The request.</param>
    /// <returns>Its progress, or null if it wasn't looked at.</returns>
    public RequestProgress? ProgressOf(Guid id) => _progress.GetValueOrDefault(id);

    /// <summary>Looks at every request that waits. Never run twice at once (<see cref="ReconcileService"/> sees to it).</summary>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>How many still wait.</returns>
    /// <exception cref="RequestStoreException">Something couldn't be read or saved.</exception>
    public async Task<int> PassAsync(CancellationToken cancellationToken)
    {
        ForgetDeletedUsers();
        _requests.Prune();
        TidyReports();
        var waiting = _requests.Waiting();
        ForgetOthers(waiting);
        var config = _config();
        var canAsk = config.ToSettings().Enabled;
        var left = 0;
        foreach (var request in waiting)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TargetAnswer<TargetSeries>? found = null;
            if (canAsk && AsksTarget(request, config))
            {
                found = await _target.FindAsync(config, request.TvdbId, cancellationToken).ConfigureAwait(false);

                // One that can't be asked isn't asked about the rest either.
                canAsk = found.Reply is TargetReply.Ok or TargetReply.None;
            }

            if (!await LookAsync(config, request, found, cancellationToken).ConfigureAwait(false))
            {
                left++;
            }
        }

        return left;
    }

    /// <summary>What was sent to another target isn't asked of this one; what nobody sent may be anywhere.</summary>
    private static bool AsksTarget(SeriesRequest request, RequestConfig config) =>
        request.State == RequestState.Linked || request.Target == config.Target;

    /// <summary>
    /// A deleted user's requests go, those under way once they've ended. Not at the first word that
    /// there is no such user: a server that said so of everyone for a moment would lose every request.
    /// </summary>
    private void ForgetDeletedUsers()
    {
        var missing = _requests.Requesters().Concat(ReportersOrNone()).Where(u => !_gate.Exists(u)).ToHashSet();
        foreach (var back in _missingSince.Keys.Where(u => !missing.Contains(u)).ToArray())
        {
            _missingSince.Remove(back);
        }

        foreach (var user in missing.Where(u => _clock.GetUtcNow() - Since(_missingSince, u) >= GoneWait))
        {
            _requests.Forget(user);
            Reports(r => r.Forget(user));
        }
    }

    /// <summary>Closed reports kept long enough go.</summary>
    private void TidyReports() => Reports(r => r.Prune());

    private IEnumerable<Guid> ReportersOrNone()
    {
        IReadOnlyCollection<Guid> reporters = [];
        Reports(r => reporters = r.Reporters());
        return reporters;
    }

    /// <summary>Reports that can't be read or saved don't hold up the requests.</summary>
    private void Reports(Action<ReportService> act)
    {
        if (_reports is null)
        {
            return;
        }

        try
        {
            act(_reports);
        }
        catch (RequestStoreException e)
        {
            _logger.LogError(e, "Series reports are unavailable");
        }
    }

    private async Task<bool> LookAsync(RequestConfig config, SeriesRequest request, TargetAnswer<TargetSeries>? found, CancellationToken cancellationToken)
    {
        IReadOnlyList<LibrarySeries> library;
        try
        {
            library = _library.Find(request.TvdbId, request.TmdbId);
        }
#pragma warning disable CA1031 // Whatever the server's database does, the other requests are looked at too.
        catch (Exception e)
#pragma warning restore CA1031
        {
            _logger.LogError(e, "The library couldn't be asked about series request {Request}", request.Id);
            return false;
        }

        var someOfEach = request.Seasons.All(s => library.CountOf(s) > 0);
        return found switch
        {
            { Reply: TargetReply.Ok, Value: { } series } => await HasItAsync(config, request, series, library, someOfEach, cancellationToken).ConfigureAwait(false),
            { Reply: TargetReply.None } => HasntIt(request, someOfEach),

            // Nobody can be asked: sent to a target that isn't there any more. The library alone decides.
            null when !AsksTarget(request, config) => someOfEach && Completed(request),
            _ => Stale(request),
        };
    }

    private async Task<bool> HasItAsync(
        RequestConfig config,
        SeriesRequest request,
        TargetSeries series,
        IReadOnlyList<LibrarySeries> library,
        bool someOfEach,
        CancellationToken cancellationToken)
    {
        _goneSince.Remove(request.Id);
        var seasons = request.Seasons.Select(s => series.Progress.GetValueOrDefault(s) ?? SeasonProgress.Nothing).ToArray();
        var done = seasons.All(s => s.Files > 0 && s.Files >= s.Aired && !s.MoreToCome);
        var since = done ? Since(_doneSince, request.Id) : default;
        if (!done)
        {
            _doneSince.Remove(request.Id);
        }

        var waited = done && _clock.GetUtcNow() - since >= LibraryWait;
        var all = request.Seasons.Zip(seasons, (number, season) => library.CountOf(number) >= season.Files).All(enough => enough);

        // After a while fewer will do: the two don't always count alike.
        if (done && someOfEach && (all || waited))
        {
            return Completed(request);
        }

        var downloading = !done
            && (await _target.DownloadingAsync(config, series.Id, cancellationToken).ConfigureAwait(false)).Value?.Any(request.Seasons.Contains) == true;
        _progress[request.Id] = new RequestProgress(
            downloading,
            seasons.Sum(s => s.Files),
            seasons.Sum(s => s.Aired),
            seasons.Any(s => s.MoreToCome),
            waited,
            false);
        return false;
    }

    private bool HasntIt(SeriesRequest request, bool someOfEach)
    {
        _doneSince.Remove(request.Id);

        // There by other means, or taken out of the target once it had arrived.
        if (someOfEach)
        {
            return Completed(request);
        }

        if (request.State != RequestState.Sent)
        {
            _progress[request.Id] = RequestProgress.Unknown with { Stale = false };
            return false;
        }

        // Not at its first word: it has to go on saying so.
        if (_clock.GetUtcNow() - Since(_goneSince, request.Id) < GoneWait)
        {
            return false;
        }

        _logger.LogInformation("Series request {Request}: the target hasn't got it any more", request.Id);
        Drop(request.Id);
        _requests.MarkGone(request.Id);
        return true;
    }

    private bool Completed(SeriesRequest request)
    {
        _logger.LogInformation("Series request {Request} is completed", request.Id);
        _requests.Complete(request.Id);
        Drop(request.Id);
        return true;
    }

    private bool Stale(SeriesRequest request)
    {
        _progress[request.Id] = (ProgressOf(request.Id) ?? RequestProgress.Unknown) with { Stale = true };
        return false;
    }

    private DateTimeOffset Since(Dictionary<Guid, DateTimeOffset> times, Guid id)
    {
        if (!times.TryGetValue(id, out var since))
        {
            times[id] = since = _clock.GetUtcNow();
        }

        return since;
    }

    private void Drop(Guid id)
    {
        _progress.TryRemove(id, out _);
        _doneSince.Remove(id);
        _goneSince.Remove(id);
    }

    private void ForgetOthers(IReadOnlyList<SeriesRequest> waiting)
    {
        var ids = waiting.Select(r => r.Id).ToHashSet();
        foreach (var id in _progress.Keys.Concat(_doneSince.Keys).Concat(_goneSince.Keys).Where(id => !ids.Contains(id)).ToArray())
        {
            Drop(id);
        }
    }
}
