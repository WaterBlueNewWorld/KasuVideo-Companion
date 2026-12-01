// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.KasuVideoCompanion.Requests;

/// <summary>
/// Sends approved requests, one at a time, and finds out what became of those without an answer. A
/// send goes: claim it (saved), ask the target whether it has the series, look the series up, save
/// that the add is about to be made, make it, save how it ended. Wherever that stops, what is saved
/// says what is known: before the add was saved, nothing was asked of the target, so it can wait its
/// turn again; after it, only the target can tell, and it is asked. It isn't believed at once when it
/// says no: an add whose answer was lost may still be on its way (<see cref="Settling"/>).
/// </summary>
public sealed class SendWorker
{
    /// <summary>How long after an unclear add the target's "no" isn't believed yet.</summary>
    public static readonly TimeSpan Settling = TimeSpan.FromMinutes(2);

    /// <summary>The longest pause while the target can't be asked.</summary>
    public static readonly TimeSpan LongestPause = TimeSpan.FromMinutes(5);

    /// <summary>The first pause; each one after it is twice as long.</summary>
    public static readonly TimeSpan FirstPause = TimeSpan.FromSeconds(15);

    /// <summary>After how many adds that came to nothing an administrator decides.</summary>
    public const int MostAdds = 3;

    private readonly RequestService _requests;
    private readonly Func<RequestConfig> _config;
    private readonly ISeriesTarget _target;
    private readonly TimeProvider _clock;
    private readonly ILogger<SendWorker> _logger;
    private readonly object _lock = new();
    private DateTimeOffset _pausedUntil;
    private TimeSpan _pause;
    private int _resumed;
    private int _resumedBefore;

    /// <summary>Creates the worker.</summary>
    /// <param name="requests">The requests.</param>
    /// <param name="config">The settings, keys included.</param>
    /// <param name="target">Where they go.</param>
    /// <param name="clock">The time.</param>
    /// <param name="logger">Where what happens is noted (ids and states only).</param>
    public SendWorker(RequestService requests, Func<RequestConfig> config, ISeriesTarget target, TimeProvider clock, ILogger<SendWorker> logger)
    {
        _requests = requests;
        _config = config;
        _target = target;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>The settings changed: what couldn't be asked may be now.</summary>
    public void Resume()
    {
        lock (_lock)
        {
            _pausedUntil = default;
            _pause = default;
            _resumed++;
        }
    }

    /// <summary>
    /// Finds out about the sends without a known end, then sends the next request. Never run twice
    /// at once (<see cref="SendService"/> sees to it): what is being sent here would be taken for lost.
    /// </summary>
    /// <param name="cancellationToken">Stops it; what it was doing is found out about the next time.</param>
    /// <returns>Whether there may be more to do at once.</returns>
    /// <exception cref="RequestStoreException">Something couldn't be read or saved.</exception>
    public async Task<bool> StepAsync(CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            _resumedBefore = _resumed;
        }

        var config = _config();
        foreach (var request in _requests.InFlight())
        {
            cancellationToken.ThrowIfCancellationRequested();
            await RecoverAsync(config, request, cancellationToken).ConfigureAwait(false);
        }

        if (Paused() || _requests.ClaimNext() is not { } claimed)
        {
            return false;
        }

        await SendAsync(config, claimed, cancellationToken).ConfigureAwait(false);
        return true;
    }

    private static bool LooksOurs(TargetSeries series, SeriesRequest request) =>
        request.Options is { } options
        && series.ProfileId == options.ProfileId
        && series.Type == options.Type
        && series.MonitoredSeasons.SequenceEqual(request.Seasons);

    private async Task RecoverAsync(RequestConfig config, SeriesRequest request, CancellationToken cancellationToken)
    {
        var attempt = request.AttemptId ?? Guid.Empty;
        if (request.Target != config.Target)
        {
            // The target it went to isn't the one that could be asked.
            _requests.FinishSend(request.Id, attempt, SendOutcome.TargetChanged);
            return;
        }

        if (!request.Asked)
        {
            _requests.ReleaseSend(request.Id, attempt);
            return;
        }

        if (Paused())
        {
            return;
        }

        var found = await _target.FindAsync(config, request.TvdbId, cancellationToken).ConfigureAwait(false);
        switch (found.Reply)
        {
            case TargetReply.Ok:
                Answered();
                Finish(request, attempt, found.Value!);
                break;
            case TargetReply.None:
                Answered();
                if (request.AttemptAt is { } at && _clock.GetUtcNow().UtcDateTime - at < Settling)
                {
                    break;
                }

                if (request.Attempts % MostAdds == 0)
                {
                    _requests.FinishSend(request.Id, attempt, SendOutcome.NoAnswer);
                }
                else
                {
                    _requests.ReleaseSend(request.Id, attempt);
                }

                break;
            default:
                Pause();
                break;
        }
    }

    private async Task SendAsync(RequestConfig config, SeriesRequest request, CancellationToken cancellationToken)
    {
        var attempt = request.AttemptId!.Value;
        if (request.Target != config.Target)
        {
            // Saved between reading the settings and the claim: the next step reads them anew.
            _requests.ReleaseSend(request.Id, attempt);
            return;
        }

        var found = await _target.FindAsync(config, request.TvdbId, cancellationToken).ConfigureAwait(false);
        if (found.Reply == TargetReply.Ok)
        {
            Answered();
            Finish(request, attempt, found.Value!);
            return;
        }

        if (found.Reply != TargetReply.None)
        {
            LetGo(request, attempt);
            return;
        }

        var looked = await _target.LookupAsync(config, request.TvdbId, cancellationToken).ConfigureAwait(false);
        if (looked.Reply == TargetReply.None)
        {
            Answered();
            _requests.FinishSend(request.Id, attempt, SendOutcome.Unknown);
            return;
        }

        if (looked.Value is not { } series)
        {
            LetGo(request, attempt);
            return;
        }

        Answered();
        if (request.Seasons.Except(series.Seasons).Any())
        {
            _requests.FinishSend(request.Id, attempt, SendOutcome.SeasonsGone);
            return;
        }

        // Saved before it is made. Null when the request isn't this send's any more (another target, say).
        if (_requests.MarkAsked(request.Id, attempt) is not { } asked)
        {
            return;
        }

        var (reply, id) = await _target.AddAsync(config, asked, series, cancellationToken).ConfigureAwait(false);
        switch (reply)
        {
            case AddReply.Added:
                _requests.FinishSend(request.Id, attempt, SendOutcome.Sent, id);
                break;
            case AddReply.NotAsked:
                LetGo(request, attempt);
                break;
            case AddReply.Refused:
                await RefusedAsync(config, asked, attempt, cancellationToken).ConfigureAwait(false);
                break;
            default:
                _logger.LogWarning("Series request {Request}: the target didn't say what became of it", request.Id);
                break;
        }
    }

    private async Task RefusedAsync(RequestConfig config, SeriesRequest request, Guid attempt, CancellationToken cancellationToken)
    {
        // It refuses what it has already, whichever way it says so: an earlier add may have arrived late.
        var found = await _target.FindAsync(config, request.TvdbId, cancellationToken).ConfigureAwait(false);
        if (found.Reply == TargetReply.Ok)
        {
            Finish(request, attempt, found.Value!);
        }
        else if (found.Reply == TargetReply.None)
        {
            _requests.FinishSend(request.Id, attempt, SendOutcome.Refused);
        }
    }

    /// <summary>
    /// The target has the series. It is this request's only if an add was ever made for it and the
    /// series looks as that add would have made it; else an administrator decides.
    /// </summary>
    private void Finish(SeriesRequest request, Guid attempt, TargetSeries series) =>
        _requests.FinishSend(
            request.Id,
            attempt,
            request.Attempts > 0 && LooksOurs(series, request) ? SendOutcome.Sent : SendOutcome.AlreadyThere,
            series.Id);

    private void LetGo(SeriesRequest request, Guid attempt)
    {
        _requests.ReleaseSend(request.Id, attempt);
        Pause();
    }

    private bool Paused()
    {
        lock (_lock)
        {
            return _clock.GetUtcNow() < _pausedUntil;
        }
    }

    private void Answered()
    {
        lock (_lock)
        {
            _pause = default;
        }
    }

    private void Pause()
    {
        lock (_lock)
        {
            // What failed was asked with settings that aren't these any more.
            if (_resumed != _resumedBefore)
            {
                return;
            }

            _pause = _pause == default ? FirstPause : _pause * 2 < LongestPause ? _pause * 2 : LongestPause;
            _pausedUntil = _clock.GetUtcNow() + _pause;
        }
    }
}
