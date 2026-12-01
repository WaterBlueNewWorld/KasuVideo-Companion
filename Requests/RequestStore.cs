// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

namespace Jellyfin.Plugin.KasuVideoCompanion.Requests;

/// <summary>Every series request, in one file (<c>series-requests.json</c>), kept as <see cref="SavedState{T}"/> says.</summary>
public sealed class RequestStore
{
    /// <summary>The file's name in the plugin's data folder.</summary>
    public const string FileName = "series-requests.json";

    /// <summary>The version this companion reads and writes.</summary>
    public const int Version = 1;

    private readonly SavedState<SeriesRequest[]> _saved;

    /// <summary>Creates the store; the file is read when it is first needed.</summary>
    /// <param name="file">Where the requests are kept.</param>
    /// <param name="clock">The time.</param>
    public RequestStore(IRequestFile file, TimeProvider clock) =>
        _saved = new SavedState<SeriesRequest[]>(file, clock, Version, [], requests =>
            requests.All(r => r is not null) && requests.Select(r => r.Id).Distinct().Count() == requests.Length);

    /// <summary>Every request, as it stands. The list doesn't change afterwards.</summary>
    /// <returns>The requests, oldest first.</returns>
    /// <exception cref="RequestStoreException">They can't be read.</exception>
    public IReadOnlyList<SeriesRequest> All() => Array.AsReadOnly(_saved.Read());

    /// <summary>
    /// Changes the requests: <paramref name="change"/> gets a copy to work on, which is saved and
    /// takes the old list's place only if <paramref name="change"/> says it changed something and
    /// the save works.
    /// </summary>
    /// <typeparam name="T">What the change answers.</typeparam>
    /// <param name="change">The change: what to answer, and whether it changed anything.</param>
    /// <returns>What <paramref name="change"/> answered.</returns>
    /// <exception cref="RequestStoreException">They can't be read or saved; nothing changed.</exception>
    public T Update<T>(Func<List<SeriesRequest>, (T Answer, bool Changed)> change) =>
        _saved.Update<T>(requests =>
        {
            var copy = requests.ToList();
            var (answer, changed) = change(copy);

            // Its own array: a change that kept the list can't touch what is stored.
            return (answer, changed ? copy.ToArray() : null);
        });
}
