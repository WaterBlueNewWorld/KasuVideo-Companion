// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

namespace Jellyfin.Plugin.KasuVideoCompanion.Requests;

/// <summary>
/// Answers kept in memory for a short while, so many: the least recently used go first. Several
/// asking for one at once share one fetch, which none of them can cancel for the others.
/// </summary>
/// <typeparam name="T">The answers.</typeparam>
public sealed class FreshCache<T>
    where T : class
{
    private readonly TimeProvider _clock;
    private readonly TimeSpan _kept;
    private readonly int _most;
    private readonly object _lock = new();
    private readonly LinkedList<Entry> _byUse = new();
    private readonly Dictionary<string, LinkedListNode<Entry>> _byKey = new(StringComparer.Ordinal);

    /// <summary>Creates the cache.</summary>
    /// <param name="clock">The time.</param>
    /// <param name="kept">How long an answer is kept.</param>
    /// <param name="most">How many are.</param>
    public FreshCache(TimeProvider clock, TimeSpan kept, int most)
    {
        _clock = clock;
        _kept = kept;
        _most = most;
    }

    /// <summary>The answer for <paramref name="key"/>, fetched if it isn't here.</summary>
    /// <param name="key">What is asked.</param>
    /// <param name="fetch">Fetches it.</param>
    /// <param name="keep">Whether an answer is worth keeping (a failure isn't).</param>
    /// <param name="cancellationToken">Stops waiting for it (not the fetch).</param>
    /// <returns>The answer.</returns>
    public Task<T> GetAsync(string key, Func<Task<T>> fetch, Func<T, bool> keep, CancellationToken cancellationToken)
    {
        Task<T> task;
        lock (_lock)
        {
            if (_byKey.TryGetValue(key, out var node))
            {
                if (!node.Value.Task.IsCompleted || _clock.GetUtcNow() - node.Value.At < _kept)
                {
                    _byUse.Remove(node);
                    _byUse.AddFirst(node);
                    return node.Value.Task.WaitAsync(cancellationToken);
                }

                Drop(node);
            }

            while (_byKey.Count >= _most)
            {
                Drop(_byUse.Last!);
            }

            node = new LinkedListNode<Entry>(new Entry(key, _clock.GetUtcNow()));
            task = node.Value.Task = FetchAsync(node, fetch, keep);
            if (!task.IsCompleted || (task.IsCompletedSuccessfully && keep(task.Result)))
            {
                _byKey[key] = node;
                _byUse.AddFirst(node);
            }
        }

        return task.WaitAsync(cancellationToken);
    }

    /// <summary>Forgets everything. What is being fetched isn't kept either.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            _byUse.Clear();
            _byKey.Clear();
        }
    }

    private async Task<T> FetchAsync(LinkedListNode<Entry> node, Func<Task<T>> fetch, Func<T, bool> keep)
    {
        var worth = false;
        try
        {
            var answer = await fetch().ConfigureAwait(false);
            worth = keep(answer);
            return answer;
        }
        finally
        {
            if (!worth)
            {
                lock (_lock)
                {
                    if (node.List is not null)
                    {
                        Drop(node);
                    }
                }
            }
        }
    }

    private void Drop(LinkedListNode<Entry> node)
    {
        _byUse.Remove(node);
        _byKey.Remove(node.Value.Key);
    }

    private sealed class Entry(string key, DateTimeOffset at)
    {
        public string Key { get; } = key;

        public DateTimeOffset At { get; } = at;

        public Task<T> Task { get; set; } = null!;
    }
}
