// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

namespace Jellyfin.Plugin.KasuVideoCompanion.Requests;

/// <summary>A series in the library, with the episodes that are really there.</summary>
/// <param name="Id">The series' item.</param>
/// <param name="Seasons">By season, its episodes' items and how many episodes they are (a file may hold two).</param>
public sealed record LibrarySeries(Guid Id, IReadOnlyDictionary<int, LibrarySeason> Seasons);

/// <summary>What is there of a season.</summary>
/// <param name="Episodes">Its episodes' items.</param>
/// <param name="Count">How many episodes they are.</param>
public sealed record LibrarySeason(IReadOnlyList<Guid> Episodes, int Count);

/// <summary>The server's libraries. <see cref="JellyfinRequestLibrary"/> is the real one.</summary>
public interface IRequestLibrary
{
    /// <summary>Every series with these ids, whoever may see it: one may be in several libraries.</summary>
    /// <param name="tvdbId">The TVDB id; 0 for none.</param>
    /// <param name="tmdbId">The TMDB id; with a TVDB id it counts only for a series that has none of its own (they split some series otherwise).</param>
    /// <returns>The series.</returns>
    IReadOnlyList<LibrarySeries> Find(int tvdbId, int tmdbId);

    /// <summary>Whether a user may see an item.</summary>
    /// <param name="userId">The user.</param>
    /// <param name="itemId">The item.</param>
    /// <returns>True when they may.</returns>
    bool CanSee(Guid userId, Guid itemId);

    /// <summary>
    /// What an item is, for a report about it: a series, one of its seasons or one of its episodes,
    /// with its series' ids; null for anything else, or nothing.
    /// </summary>
    /// <param name="itemId">The item.</param>
    /// <returns>What it is, or null.</returns>
    ReportedItem? Describe(Guid itemId);
}

/// <summary>What one user can see of a series in the libraries.</summary>
/// <param name="ItemId">The series' item they can see.</param>
/// <param name="Seasons">The seasons of which they can see at least one episode.</param>
public sealed record SeenSeries(Guid ItemId, IReadOnlySet<int> Seasons);

/// <summary>The questions asked of the library.</summary>
public static class RequestLibraryQuestions
{
    /// <summary>
    /// What a user can see of a series. A series without an episode they can see isn't there for
    /// them: an empty folder, or one whose episodes are kept from them.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="userId">The user.</param>
    /// <param name="tvdbId">The series' TVDB id.</param>
    /// <param name="tmdbId">Its TMDB id.</param>
    /// <returns>What they can see, or null for nothing.</returns>
    public static SeenSeries? SeenBy(this IRequestLibrary library, Guid userId, int tvdbId, int tmdbId) =>
        library.SeenBy(userId, library.Find(tvdbId, tmdbId));

    /// <summary>What a user can see of a series that was found.</summary>
    /// <param name="library">The library.</param>
    /// <param name="userId">The user.</param>
    /// <param name="found">The series, in each library.</param>
    /// <returns>What they can see, or null for nothing.</returns>
    public static SeenSeries? SeenBy(this IRequestLibrary library, Guid userId, IReadOnlyList<LibrarySeries> found)
    {
        Guid? item = null;
        var seasons = new HashSet<int>();
        foreach (var series in found.Where(s => library.CanSee(userId, s.Id)))
        {
            var seen = series.Seasons.Where(s => s.Value.Episodes.Any(e => library.CanSee(userId, e))).Select(s => s.Key).ToArray();
            if (seen.Length > 0)
            {
                item ??= series.Id;
                seasons.UnionWith(seen);
            }
        }

        return item is { } id ? new SeenSeries(id, seasons) : null;
    }

    /// <summary>How many episodes of a season there are, in the library that has the most of them.</summary>
    /// <param name="series">The series, in each library.</param>
    /// <param name="season">The season.</param>
    /// <returns>How many.</returns>
    public static int CountOf(this IReadOnlyList<LibrarySeries> series, int season) =>
        series.Select(s => s.Seasons.TryGetValue(season, out var there) ? there.Count : 0).DefaultIfEmpty(0).Max();
}
