// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.KasuVideoCompanion.Requests;

/// <summary>
/// Runs <see cref="SendWorker"/> while the server does: when something is approved or the settings
/// change, and every so often. Not a scheduled task: an administrator can switch those off, and
/// approved requests would then wait for good. Nothing that goes wrong in it reaches the server.
/// </summary>
public sealed class SendService : IHostedService, IDisposable
{
    /// <summary>How long it waits when nothing happens.</summary>
    public static readonly TimeSpan Idle = TimeSpan.FromSeconds(30);

    private readonly SendWorker _worker;
    private readonly TimeProvider _clock;
    private readonly ILogger<SendService> _logger;
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly CancellationTokenSource _stop = new();
    private Task _running = Task.CompletedTask;

    /// <summary>Creates the service.</summary>
    /// <param name="worker">What it runs.</param>
    /// <param name="requests">Tells when something is approved.</param>
    /// <param name="config">Tells when the settings change.</param>
    /// <param name="clock">The time.</param>
    /// <param name="logger">Where failures are noted.</param>
    public SendService(SendWorker worker, RequestService requests, RequestConfigService config, TimeProvider clock, ILogger<SendService> logger)
    {
        _worker = worker;
        _clock = clock;
        _logger = logger;
        requests.Approved += Wake;
        config.Changed += (_, _) =>
        {
            worker.Resume();
            Wake();
        };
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
        while (!_stop.IsCancellationRequested)
        {
            var more = false;
            try
            {
                more = await _worker.StepAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested)
            {
                return;
            }
            catch (RequestStoreException e)
            {
                _logger.LogError(e, "Series requests can't be sent: they can't be read or saved");
            }
#pragma warning disable CA1031 // Whatever it is, the next step tries again, and the server carries on.
            catch (Exception e)
#pragma warning restore CA1031
            {
                _logger.LogError(e, "Sending series requests failed; it will be tried again");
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
