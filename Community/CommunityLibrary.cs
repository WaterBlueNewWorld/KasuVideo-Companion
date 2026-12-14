// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using Jellyfin.Plugin.KasuVideoCompanion.Requests;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.KasuVideoCompanion.Community;

/// <summary>What kind of item something in the library is, as ratings see it.</summary>
public enum CommunityKind
{
    /// <summary>A movie: can be rated.</summary>
    Movie,

    /// <summary>A series: can be rated.</summary>
    Series,

    /// <summary>A season of a series: can be rated.</summary>
    Season,

    /// <summary>Anything else (an episode, a video, a folder): can't be rated.</summary>
    Other,
}

/// <summary>An item of the library, as KasuVideo shows it beside a rating or in a profile.</summary>
/// <param name="Id">Its id.</param>
/// <param name="Kind">What it is.</param>
/// <param name="Name">Its name.</param>
/// <param name="SeriesName">For a season, its series' name.</param>
/// <param name="SeriesId">For a season, its series' id.</param>
/// <param name="SeasonNumber">For a season, its number.</param>
/// <param name="Year">The year it came out, if known.</param>
public sealed record CommunityItem(Guid Id, CommunityKind Kind, string Name, string? SeriesName, Guid? SeriesId, int? SeasonNumber, int? Year)
{
    /// <summary>Gets a value indicating whether it can be rated: a movie, a series or a season.</summary>
    public bool Rateable => Kind is not CommunityKind.Other;
}

/// <summary>The library as ratings and profiles need it. Tests use a fake.</summary>
public interface ICommunityLibrary
{
    /// <summary>Item <paramref name="itemId"/>, if user <paramref name="viewerId"/> may see it.</summary>
    /// <param name="itemId">The item.</param>
    /// <param name="viewerId">Who looks.</param>
    /// <returns>The item, or null when there is none or they may not see it.</returns>
    CommunityItem? Find(Guid itemId, Guid viewerId);
}

/// <summary><see cref="ICommunityLibrary"/> on Jellyfin's own libraries. Built against 10.11, with only what 12.x still has.</summary>
public sealed class JellyfinCommunityLibrary : ICommunityLibrary
{
    private const int MaxName = 300;

    private readonly ILibraryManager _libraries;

    /// <summary>Creates it (Jellyfin does, with its services).</summary>
    /// <param name="libraries">The libraries.</param>
    public JellyfinCommunityLibrary(ILibraryManager libraries) => _libraries = libraries;

    /// <inheritdoc />
    public CommunityItem? Find(Guid itemId, Guid viewerId) =>
        itemId == Guid.Empty || viewerId == Guid.Empty ? null : Of(_libraries.GetItemById<BaseItem>(itemId, viewerId));

    /// <summary>What KasuVideo shows of <paramref name="item"/>.</summary>
    /// <param name="item">The item, or null.</param>
    /// <returns>It, or null.</returns>
    internal static CommunityItem? Of(BaseItem? item) => item switch
    {
        null => null,
        Movie movie => new(movie.Id, CommunityKind.Movie, NameOf(movie), null, null, null, movie.ProductionYear),
        Series series => new(series.Id, CommunityKind.Series, NameOf(series), null, null, null, series.ProductionYear),
        Season season => new(
            season.Id,
            CommunityKind.Season,
            NameOf(season),
            season.Series is { } series ? NameOf(series) : PlainText.Line(season.SeriesName, MaxName),
            season.Series?.Id ?? (season.SeriesId == Guid.Empty ? null : season.SeriesId),
            season.IndexNumber,
            season.ProductionYear),
        _ => new(item.Id, CommunityKind.Other, NameOf(item), null, null, null, item.ProductionYear),
    };

    private static string NameOf(BaseItem item) => PlainText.Line(item.Name, MaxName) ?? string.Empty;
}
