// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using System.Globalization;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Querying;

namespace Jellyfin.Plugin.KasuVideoCompanion.Requests;

/// <summary>
/// <see cref="IRequestLibrary"/> on Jellyfin's own libraries. It asks without a user and then, of
/// each item, whether a user may see it: a user's own query isn't confined to their libraries when it
/// names the series. Built against 10.11, with only what 12.x still has.
/// </summary>
public sealed class JellyfinRequestLibrary : IRequestLibrary
{
    private const string Tvdb = "Tvdb";
    private const string Tmdb = "Tmdb";

    private readonly ILibraryManager _libraries;

    /// <summary>Creates it (Jellyfin does, with its services).</summary>
    /// <param name="libraries">The libraries.</param>
    public JellyfinRequestLibrary(ILibraryManager libraries) => _libraries = libraries;

    /// <inheritdoc />
    public IReadOnlyList<LibrarySeries> Find(int tvdbId, int tmdbId)
    {
        var tvdb = tvdbId > 0 ? tvdbId.ToString(CultureInfo.InvariantCulture) : null;
        var tmdb = tmdbId > 0 ? tmdbId.ToString(CultureInfo.InvariantCulture) : null;
        var ids = new Dictionary<string, string>();
        if (tvdb is not null)
        {
            ids[Tvdb] = tvdb;
        }

        if (tmdb is not null)
        {
            ids[Tmdb] = tmdb;
        }

        // Without an id to look for, the query would give every series there is.
        if (ids.Count == 0)
        {
            return [];
        }

        return _libraries
            .GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = [BaseItemKind.Series],
                HasAnyProviderId = ids,
                Recursive = true,

                // Their ids are looked at below, and left out unless they're asked for.
                DtoOptions = new DtoOptions(false) { Fields = [ItemFields.ProviderIds] },
            })
            .Where(s => tvdb is not null && s.ProviderIds.TryGetValue(Tvdb, out var own) && !string.IsNullOrEmpty(own)
                ? own == tvdb
                : tmdb is not null && s.ProviderIds.TryGetValue(Tmdb, out var other) && other == tmdb)
            .Select(s => new LibrarySeries(s.Id, Seasons(s.Id)))
            .ToArray();
    }

    /// <inheritdoc />
    public bool CanSee(Guid userId, Guid itemId) =>
        userId != Guid.Empty && itemId != Guid.Empty && _libraries.GetItemById<BaseItem>(itemId, userId) is not null;

    private Dictionary<int, LibrarySeason> Seasons(Guid seriesId) => _libraries
        .GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.Episode],
            AncestorIds = [seriesId],
            IsVirtualItem = false,
            Recursive = true,
            DtoOptions = new DtoOptions(false),
        })
        .OfType<Episode>()
        .Where(e => !e.IsVirtualItem && e.ParentIndexNumber is not null)
        .GroupBy(e => e.ParentIndexNumber!.Value)
        .ToDictionary(g => g.Key, g => new LibrarySeason(g.Select(e => e.Id).ToArray(), Count(g)));

    /// <summary>How many episodes they are: each number once (there may be two versions of one), and those without a number each by itself.</summary>
    private static int Count(IEnumerable<Episode> episodes)
    {
        var numbers = new HashSet<int>();
        var others = 0;
        foreach (var episode in episodes)
        {
            if (episode.IndexNumber is not { } first)
            {
                others++;
                continue;
            }

            // A span that can't be one is taken for a single episode.
            var last = episode.IndexNumberEnd is { } end && end > first && end - first < 100 ? end : first;
            numbers.UnionWith(Enumerable.Range(first, last - first + 1));
        }

        return numbers.Count + others;
    }
}
