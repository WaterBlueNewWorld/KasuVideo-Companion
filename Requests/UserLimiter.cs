// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

namespace Jellyfin.Plugin.KasuVideoCompanion.Requests;

/// <summary>
/// How often one user may do something in a minute. Counted in memory, for users Jellyfin knows
/// (<see cref="RequestGate"/> comes first), so it can't be filled with made-up ones; a restart forgets it.
/// </summary>
public sealed class UserLimiter
{
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly TimeProvider _clock;
    private readonly object _lock = new();
    private readonly Dictionary<(Guid User, string What), Queue<DateTimeOffset>> _times = [];

    /// <summary>Creates the limiter.</summary>
    /// <param name="clock">The time.</param>
    public UserLimiter(TimeProvider clock) => _clock = clock;

    /// <summary>Counts one of <paramref name="what"/> for <paramref name="userId"/>, unless they've had their minute's worth.</summary>
    /// <param name="userId">The user.</param>
    /// <param name="what">What they do.</param>
    /// <param name="perMinute">How many a minute.</param>
    /// <returns>Zero when it may go on, else the seconds to wait.</returns>
    public int Wait(Guid userId, string what, int perMinute)
    {
        var now = _clock.GetUtcNow();
        lock (_lock)
        {
            foreach (var quiet in _times.Where(t => now - t.Value.Last() >= Window).Select(t => t.Key).ToArray())
            {
                _times.Remove(quiet);
            }

            var times = _times.GetValueOrDefault((userId, what)) ?? new Queue<DateTimeOffset>();
            while (times.Count > 0 && now - times.Peek() >= Window)
            {
                times.Dequeue();
            }

            if (times.Count >= perMinute)
            {
                return Math.Max(1, (int)Math.Ceiling((times.Peek() + Window - now).TotalSeconds));
            }

            times.Enqueue(now);
            _times[(userId, what)] = times;
            return 0;
        }
    }
}
