// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.KasuVideoCompanion.Guests;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.KasuVideoCompanion.Community;

/// <summary>A user as profiles show them.</summary>
/// <param name="Id">Their id.</param>
/// <param name="Name">Their name.</param>
/// <param name="ImageTag">Their picture's tag, or null when they have none.</param>
/// <param name="IsGuest">Whether they're a guest (a pass's account).</param>
/// <param name="IsDisabled">Whether their account is disabled.</param>
public sealed record ProfilePerson(Guid Id, string Name, string? ImageTag, bool IsGuest, bool IsDisabled)
{
    /// <summary>Gets a value indicating whether they have a profile others may look at: a member whose account works.</summary>
    public bool Listed => !IsGuest && !IsDisabled;
}

/// <summary>What a user has watched, is watching and keeps as favourites, as they see their libraries.</summary>
/// <param name="Watched">Movies they played, and series whose every episode they played (specials aside).</param>
/// <param name="Watching">Series they played some of, but not all.</param>
/// <param name="Favorites">Movies and series they marked as favourites.</param>
public sealed record ProfileLists(IReadOnlyList<CommunityItem> Watched, IReadOnlyList<CommunityItem> Watching, IReadOnlyList<CommunityItem> Favorites)
{
    /// <summary>Gets how many series they have watched.</summary>
    public int SeriesWatched => Watched.Count(i => i.Kind == CommunityKind.Series);
}

/// <summary>The users and their lists, as profiles need them. Tests use a fake.</summary>
public interface IProfileLibrary
{
    /// <summary>User <paramref name="userId"/>, if there is one.</summary>
    /// <param name="userId">The user.</param>
    /// <returns>Who they are, or null.</returns>
    ProfilePerson? Person(Guid userId);

    /// <summary>Every user.</summary>
    /// <returns>The users.</returns>
    IReadOnlyList<ProfilePerson> People();

    /// <summary>What user <paramref name="ownerId"/> watched, is watching and likes, of what they can see.</summary>
    /// <param name="ownerId">The user.</param>
    /// <returns>The lists, by name; null when there's no such user.</returns>
    ProfileLists? Lists(Guid ownerId);
}

/// <summary>One episode, as the watched lists count them.</summary>
/// <param name="SeriesId">Its series.</param>
/// <param name="EpisodeId">The episode.</param>
/// <param name="Special">Whether it's a special (season 0), which a series can be watched without.</param>
public readonly record struct EpisodeMark(Guid SeriesId, Guid EpisodeId, bool Special);

/// <summary>Which series are watched and which are being watched, from their episodes.</summary>
public static class SeriesProgress
{
    /// <summary>
    /// Sorts series out: watched when every episode outside the specials is played (every
    /// episode, for a series that has only specials), being watched when some are.
    /// </summary>
    /// <param name="episodes">Every episode of the series in question, there in the library.</param>
    /// <param name="played">The episodes the user played.</param>
    /// <returns>The series watched, and those being watched.</returns>
    public static (HashSet<Guid> Watched, HashSet<Guid> Watching) Sort(IEnumerable<EpisodeMark> episodes, IReadOnlySet<Guid> played)
    {
        var watched = new HashSet<Guid>();
        var watching = new HashSet<Guid>();
        foreach (var series in episodes.GroupBy(e => e.SeriesId))
        {
            var all = series.ToArray();
            var counted = all.Any(e => !e.Special) ? all.Where(e => !e.Special).ToArray() : all;
            if (counted.All(e => played.Contains(e.EpisodeId)))
            {
                watched.Add(series.Key);
            }
            else if (all.Any(e => played.Contains(e.EpisodeId)))
            {
                watching.Add(series.Key);
            }
        }

        return (watched, watching);
    }
}

/// <summary><see cref="IProfileLibrary"/> on Jellyfin's own users and libraries. Built against 10.11, with only what 12.x still has.</summary>
public sealed class JellyfinProfileLibrary : IProfileLibrary
{
    private readonly IUserManager _users;
    private readonly ILibraryManager _libraries;

    /// <summary>Creates it (Jellyfin does, with its services).</summary>
    /// <param name="users">The users.</param>
    /// <param name="libraries">The libraries.</param>
    public JellyfinProfileLibrary(IUserManager users, ILibraryManager libraries)
    {
        _users = users;
        _libraries = libraries;
    }

    /// <inheritdoc />
    public ProfilePerson? Person(Guid userId) =>
        userId == Guid.Empty || _users.GetUserById(userId) is not { } user ? null : Of(user);

    /// <inheritdoc />
    public IReadOnlyList<ProfilePerson> People() => AllUsers().Select(Of).ToArray();

    /// <inheritdoc />
    public ProfileLists? Lists(Guid ownerId)
    {
        if (ownerId == Guid.Empty || _users.GetUserById(ownerId) is not { } owner)
        {
            return null;
        }

        var movies = Query(owner, [BaseItemKind.Movie], played: true);
        var playedEpisodes = Query(owner, [BaseItemKind.Episode], played: true).OfType<Episode>().ToArray();
        var seriesIds = playedEpisodes.Select(e => e.SeriesId).Where(id => id != Guid.Empty).Distinct().ToArray();
        var (watched, watching) = seriesIds.Length == 0
            ? ([], [])
            : SeriesProgress.Sort(
                _libraries.GetItemList(new InternalItemsQuery
                {
                    IncludeItemTypes = [BaseItemKind.Episode],
                    AncestorIds = seriesIds,
                    IsVirtualItem = false,
                    Recursive = true,
                    DtoOptions = new DtoOptions(false),
                })
                .OfType<Episode>()
                .Where(e => !e.IsVirtualItem)
                .Select(e => new EpisodeMark(e.SeriesId, e.Id, e.ParentIndexNumber == 0)),
                playedEpisodes.Select(e => e.Id).ToHashSet());
        var series = seriesIds.Select(id => _libraries.GetItemById(id)).OfType<Series>().ToArray();
        var favorites = Query(owner, [BaseItemKind.Movie, BaseItemKind.Series], favorite: true);
        return new ProfileLists(
            Sorted(movies.Concat(series.Where(s => watched.Contains(s.Id)))),
            Sorted(series.Where(s => watching.Contains(s.Id))),
            Sorted(favorites));
    }

    private ProfilePerson Of(User user)
    {
        var dto = _users.GetUserDto(user, null);
        return new ProfilePerson(
            user.Id,
            user.Username,
            dto.PrimaryImageTag,
            dto.Policy.AuthenticationProviderId == GuestAuthenticationProvider.ProviderId,
            dto.Policy.IsDisabled);
    }

    private static CommunityItem[] Sorted(IEnumerable<BaseItem> items) => items
        .DistinctBy(i => i.Id)
        .OrderBy(i => i.SortName ?? i.Name, StringComparer.OrdinalIgnoreCase)
        .Select(i => JellyfinCommunityLibrary.Of(i)!)
        .ToArray();

    private IReadOnlyList<BaseItem> Query(User user, BaseItemKind[] kinds, bool? played = null, bool? favorite = null) =>
        _libraries.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = kinds,
            IsPlayed = played,
            IsFavorite = favorite,
            IsVirtualItem = false,
            Recursive = true,
            DtoOptions = new DtoOptions(false),
        });

    /// <summary>
    /// Every user: <c>IUserManager.Users</c> on 10.11, <c>GetUsers()</c> on 12.4 and later. Asked by
    /// reflection, so this build doesn't fail to load on a server that has only the other (as
    /// <see cref="JellyfinGuestAccounts"/> does).
    /// </summary>
    private IEnumerable<User> AllUsers()
    {
        var type = _users.GetType();
        if (type.GetProperty("Users")?.GetValue(_users) is IEnumerable<User> users)
        {
            return users;
        }

        if (type.GetMethod("GetUsers", Type.EmptyTypes)?.Invoke(_users, null) is IEnumerable<User> listed)
        {
            return listed;
        }

        return [];
    }
}
