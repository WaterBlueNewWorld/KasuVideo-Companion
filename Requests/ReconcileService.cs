// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.KasuVideoCompanion.Requests;

/// <summary>When <see cref="Reconciler"/> should look next.</summary>
public sealed class ReconcileClock
{
    /// <summary>How long it waits when nothing happens.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(5);

    /// <summary>How long the library has to have been quiet after something arrived in it.</summary>
    public static readonly TimeSpan Quiet = TimeSpan.FromSeconds(10);

    /// <summary>How long it waits for the library to be quiet at most: a scan may go on for hours.</summary>
    public static readonly TimeSpan LongestQuiet = TimeSpan.FromMinutes(1);

    /// <summary>How old the last look may be when someone looks at their requests.</summary>
    public static readonly TimeSpan Fresh = TimeSpan.FromSeconds(30);

    private readonly TimeProvider _clock;
    private readonly object _lock = new();
    private DateTimeOffset _last;
    private DateTimeOffset? _firstHint;
    private DateTimeOffset? _lastHint;
    private bool _asked;

    /// <summary>Creates it.</summary>
    /// <param name="clock">The time.</param>
    public ReconcileClock(TimeProvider clock)
    {
        _clock = clock;
        _last = clock.GetUtcNow();
    }

    /// <summary>Something arrived in the library. Only noted: it is told on the scan's own thread.</summary>
    public void Hint()
    {
        lock (_lock)
        {
            _lastHint = _clock.GetUtcNow();
            _firstHint ??= _lastHint;
        }
    }

    /// <summary>Someone looks at their requests, or at the queue.</summary>
    public void Ask()
    {
        lock (_lock)
        {
            _asked |= _clock.GetUtcNow() - _last >= Fresh;
        }
    }

    /// <summary>Whether it is time, which starts the wait for the next.</summary>
    /// <returns>True when it should look now.</returns>
    public bool Due()
    {
        lock (_lock)
        {
            var now = _clock.GetUtcNow();
            var due = _asked
                || now - _last >= Every
                || (_lastHint is { } last && (now - last >= Quiet || now - _firstHint >= LongestQuiet));
            if (due)
            {
                (_last, _asked, _firstHint, _lastHint) = (now, false, null, null);
            }

            return due;
        }
    }
}

/// <summary>
/// Runs <see cref="Reconciler"/> while the server does: every few minutes, soon after something
/// arrived in the library, and when someone looks. The library's events are only hints (an item may
/// be told of before its ids are known), so nothing depends on them. Nothing that goes wrong in it
/// reaches the server, least of all a library scan.
/// </summary>
public sealed class ReconcileService : IHostedService, IDisposable
{
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(1);

    private readonly Reconciler _reconciler;
    private readonly ReconcileClock _when;
    private readonly ILibraryManager _libraries;
    private readonly ILogger<ReconcileService> _logger;
    private readonly CancellationTokenSource _stop = new();
    private Task _running = Task.CompletedTask;

    /// <summary>Creates the service.</summary>
    /// <param name="reconciler">What it runs.</param>
    /// <param name="when">When.</param>
    /// <param name="libraries">Tells when something arrives.</param>
    /// <param name="logger">Where failures are noted.</param>
    public ReconcileService(Reconciler reconciler, ReconcileClock when, ILibraryManager libraries, ILogger<ReconcileService> logger)
    {
        _reconciler = reconciler;
        _when = when;
        _libraries = libraries;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _libraries.ItemAdded += OnItem;
        _libraries.ItemUpdated += OnItem;
        _running = Task.Run(RunAsync, CancellationToken.None);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _libraries.ItemAdded -= OnItem;
        _libraries.ItemUpdated -= OnItem;
        await _stop.CancelAsync().ConfigureAwait(false);
        await _running.WaitAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    /// <inheritdoc />
    public void Dispose() => _stop.Dispose();

    private void OnItem(object? sender, ItemChangeEventArgs e)
    {
        if (e.Item is Episode or Series)
        {
            _when.Hint();
        }
    }

    private async Task RunAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                if (_when.Due())
                {
                    await _reconciler.PassAsync(_stop.Token).ConfigureAwait(false);
                }

                await Task.Delay(Tick, _stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested)
            {
                return;
            }
            catch (RequestStoreException e)
            {
                _logger.LogError(e, "Series requests can't be looked at: they can't be read or saved");
            }
#pragma warning disable CA1031 // Whatever it is, the next look tries again, and the server carries on.
            catch (Exception e)
#pragma warning restore CA1031
            {
                _logger.LogError(e, "Looking at series requests failed; it will be tried again");
            }
        }
    }
}
