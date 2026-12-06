// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.KasuVideoCompanion.Requests;

/// <summary>
/// Searches for approved subtitle requests, one at a time and one episode at a time: claim it (saved),
/// find the series and its episodes in Sonarr (Bazarr knows them by Sonarr's ids), then ask Bazarr for
/// each episode still pending, saving what became of each before the next. A found episode is
/// refreshed in Jellyfin, so the subtitles Bazarr saved beside it show. Wherever that stops, what is
/// saved says what is left: a restart puts what was being searched for back in line
/// (<see cref="SubtitleService.Restart"/>), and only its pending episodes are asked for again.
/// </summary>
public sealed class SubtitleWorker
{
    /// <summary>How long a deleted user's requests are kept before they go: an account may be gone only for a moment.</summary>
    public static readonly TimeSpan GoneWait = TimeSpan.FromMinutes(5);

    private readonly SubtitleService _subtitles;
    private readonly Func<RequestConfig> _config;
    private readonly IReportTarget _sonarr;
    private readonly ISubtitleSource _bazarr;
    private readonly ISubtitleLibrary _library;
    private readonly RequestGate _gate;
    private readonly TimeProvider _clock;
    private readonly ILogger<SubtitleWorker> _logger;
    private readonly Dictionary<Guid, DateTimeOffset> _missingSince = [];

    /// <summary>Creates the worker.</summary>
    /// <param name="subtitles">The requests.</param>
    /// <param name="config">The settings, keys included.</param>
    /// <param name="sonarr">Sonarr, for its ids of the series and episodes.</param>
    /// <param name="bazarr">Bazarr, which searches.</param>
    /// <param name="library">Jellyfin's libraries, to refresh what was found.</param>
    /// <param name="gate">Who still has an account.</param>
    /// <param name="clock">The time.</param>
    /// <param name="logger">Where what happens is noted (ids and states only).</param>
    public SubtitleWorker(
        SubtitleService subtitles,
        Func<RequestConfig> config,
        IReportTarget sonarr,
        ISubtitleSource bazarr,
        ISubtitleLibrary library,
        RequestGate gate,
        TimeProvider clock,
        ILogger<SubtitleWorker> logger)
    {
        _subtitles = subtitles;
        _config = config;
        _sonarr = sonarr;
        _bazarr = bazarr;
        _library = library;
        _gate = gate;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>
    /// Searches for the next approved request, all of it. Never run twice at once
    /// (<see cref="SubtitleSearchService"/> sees to it): one request at a time.
    /// </summary>
    /// <param name="cancellationToken">Stops it; the request is searched for again after the restart.</param>
    /// <returns>Whether there may be more to do at once.</returns>
    /// <exception cref="RequestStoreException">Something couldn't be read or saved.</exception>
    public async Task<bool> StepAsync(CancellationToken cancellationToken)
    {
        Tidy();
        if (_subtitles.ClaimNext() is not { } claimed)
        {
            return false;
        }

        var attempt = claimed.AttemptId!.Value;
        try
        {
            await SearchAsync(claimed, attempt, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Not left held by a search that ended: it waits for its turn again. A stop leaves it held
            // on purpose, for the restart to put back in line.
            try
            {
                _subtitles.Release(claimed.Id, attempt);
            }
            catch (RequestStoreException e)
            {
                _logger.LogError(e, "Subtitle request {Request} couldn't be put back in line; a restart will", claimed.Id);
            }

            throw;
        }

        return true;
    }

    private async Task SearchAsync(SubtitleRequest request, Guid attempt, CancellationToken cancellationToken)
    {
        var config = _config();
        if (request.TvdbId <= 0)
        {
            _subtitles.Finish(request.Id, attempt, SubtitleProblems.NotInSonarr);
            return;
        }

        var show = await _sonarr.ShowAsync(config, request.TvdbId, cancellationToken).ConfigureAwait(false);
        if (show.Value is not { } series)
        {
            _subtitles.Finish(request.Id, attempt, show.Reply == TargetReply.None ? SubtitleProblems.NotInSonarr : SubtitleProblems.SonarrUnavailable);
            return;
        }

        var pending = request.Episodes.Where(e => e.State == EpisodeSubtitleState.Pending).ToArray();
        var ids = new Dictionary<(int Season, int Episode), int>();
        foreach (var season in pending.Select(e => e.Season).Distinct())
        {
            var listed = await _sonarr.EpisodesAsync(config, series.Id, season, cancellationToken).ConfigureAwait(false);
            if (listed.Value is not { } episodes)
            {
                _subtitles.Finish(request.Id, attempt, SubtitleProblems.SonarrUnavailable);
                return;
            }

            foreach (var episode in episodes)
            {
                ids.TryAdd((season, episode.Number), episode.Id);
            }
        }

        foreach (var episode in pending)
        {
            // Turned off, or Bazarr changed, meanwhile: the rest waits for its turn again.
            config = _config();
            if (!config.ToSubtitleSettings().Enabled)
            {
                _subtitles.Release(request.Id, attempt);
                return;
            }

            if (!ids.TryGetValue((episode.Season, episode.Episode), out var episodeId))
            {
                if (_subtitles.Episode(request.Id, attempt, episode.ItemId, EpisodeSubtitleState.Failed, SubtitleProblems.NotInSonarr) is null)
                {
                    return;
                }

                continue;
            }

            var searched = await _bazarr.SearchAsync(config, series.Id, episodeId, request, cancellationToken).ConfigureAwait(false);
            var (state, problem, stop) = searched switch
            {
                SubtitleSearch.Found => (EpisodeSubtitleState.Found, null, false),
                SubtitleSearch.Nothing => (EpisodeSubtitleState.Nothing, null, false),
                SubtitleSearch.NotThere => (EpisodeSubtitleState.Failed, SubtitleProblems.NotInBazarr, false),
                SubtitleSearch.Refused => (EpisodeSubtitleState.Failed, SubtitleProblems.Refused, true),
                SubtitleSearch.CantSave => (EpisodeSubtitleState.Failed, SubtitleProblems.CantSave, true),
                _ => (EpisodeSubtitleState.Failed, (string?)SubtitleProblems.BazarrUnavailable, true),
            };
            if (_subtitles.Episode(request.Id, attempt, episode.ItemId, state, problem) is null)
            {
                return;
            }

            if (state == EpisodeSubtitleState.Found)
            {
                Refresh(episode.ItemId);
            }

            // Bazarr can't do anything for the others either: an administrator retries once it can.
            if (stop)
            {
                _subtitles.Finish(request.Id, attempt, problem);
                return;
            }
        }

        _subtitles.Finish(request.Id, attempt);
    }

    private void Refresh(Guid episodeId)
    {
        try
        {
            _library.Refresh(episodeId);
        }
#pragma warning disable CA1031 // The subtitles are there; Jellyfin finds them at its next scan anyway.
        catch (Exception e)
#pragma warning restore CA1031
        {
            _logger.LogWarning(e, "Jellyfin couldn't be asked to refresh episode {Episode}", episodeId);
        }
    }

    /// <summary>Drops closed requests kept long enough, and those of users deleted for <see cref="GoneWait"/>.</summary>
    private void Tidy()
    {
        _subtitles.Prune();
        var now = _clock.GetUtcNow();
        var missing = _subtitles.Requesters().Where(u => !_gate.Exists(u)).ToHashSet();
        foreach (var back in _missingSince.Keys.Where(u => !missing.Contains(u)).ToArray())
        {
            _missingSince.Remove(back);
        }

        foreach (var user in missing)
        {
            if (!_missingSince.TryGetValue(user, out var since))
            {
                _missingSince[user] = now;
            }
            else if (now - since >= GoneWait)
            {
                _subtitles.Forget(user);
                _missingSince.Remove(user);
            }
        }
    }
}

/// <summary>
/// Runs <see cref="SubtitleWorker"/> while the server does: at start (after putting back in line what a
/// stop cut short), when something is approved or the settings change, and every so often. Not a
/// scheduled task: an administrator can switch those off. Nothing that goes wrong in it reaches the server.
/// </summary>
public sealed class SubtitleSearchService : IHostedService, IDisposable
{
    /// <summary>How long it waits when nothing happens.</summary>
    public static readonly TimeSpan Idle = TimeSpan.FromSeconds(30);

    private readonly SubtitleWorker _worker;
    private readonly SubtitleService _subtitles;
    private readonly TimeProvider _clock;
    private readonly ILogger<SubtitleSearchService> _logger;
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly CancellationTokenSource _stop = new();
    private Task _running = Task.CompletedTask;

    /// <summary>Creates the service.</summary>
    /// <param name="worker">What it runs.</param>
    /// <param name="subtitles">The requests; tells when one is approved.</param>
    /// <param name="config">Tells when the settings change.</param>
    /// <param name="clock">The time.</param>
    /// <param name="logger">Where failures are noted.</param>
    public SubtitleSearchService(SubtitleWorker worker, SubtitleService subtitles, RequestConfigService config, TimeProvider clock, ILogger<SubtitleSearchService> logger)
    {
        _worker = worker;
        _subtitles = subtitles;
        _clock = clock;
        _logger = logger;
        subtitles.Approved += Wake;
        config.Changed += (_, _) => Wake();
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        // Off this thread, so a slow disk doesn't hold up the server's start.
        _running = Task.Run(RunAsync, CancellationToken.None);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        await _running.WaitAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _stop.Dispose();
        _wake.Dispose();
    }

    private void Wake()
    {
        try
        {
            _wake.Release();
        }
        catch (Exception e) when (e is SemaphoreFullException or ObjectDisposedException)
        {
            // It will look anyway, or the server is stopping.
        }
    }

    private async Task RunAsync()
    {
        var restarted = false;
        while (!_stop.IsCancellationRequested)
        {
            var more = false;
            try
            {
                // What the last stop cut short goes back in line, once, before anything is claimed.
                if (!restarted)
                {
                    var back = _subtitles.Restart();
                    restarted = true;
                    if (back > 0)
                    {
                        _logger.LogInformation("{Count} subtitle requests cut short by a stop will be searched for again", back);
                    }
                }

                more = await _worker.StepAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested)
            {
                return;
            }
            catch (RequestStoreException e)
            {
                _logger.LogError(e, "Subtitle requests can't be searched for: they can't be read or saved");
            }
#pragma warning disable CA1031 // Whatever it is, the next step tries again, and the server carries on.
            catch (Exception e)
#pragma warning restore CA1031
            {
                _logger.LogError(e, "Searching for subtitle requests failed; it will be tried again");
            }

            if (!more && !await WaitAsync().ConfigureAwait(false))
            {
                return;
            }
        }
    }

    private async Task<bool> WaitAsync()
    {
        using var idle = new CancellationTokenSource(Idle, _clock);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, idle.Token);
        try
        {
            await _wake.WaitAsync(either.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Its time, or the end.
        }

        return !_stop.IsCancellationRequested;
    }
}
