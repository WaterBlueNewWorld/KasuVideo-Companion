// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using System.Collections.Concurrent;
using Jellyfin.Plugin.KasuVideoCompanion.Requests;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.KasuVideoCompanion.Community;

/// <summary>Something a member wants to watch, and since when.</summary>
/// <param name="ItemId">A movie or a series.</param>
/// <param name="Added">When they listed it (UTC).</param>
public sealed record WantedItem(Guid ItemId, DateTime Added);

/// <summary>What a member says of themselves, kept by the companion.</summary>
/// <param name="UserId">Whose.</param>
/// <param name="About">Their About me, or null.</param>
/// <param name="BackgroundItemId">The movie or series whose backdrop is their profile's background, or null.</param>
/// <param name="Private">Whether their lists are for them alone.</param>
/// <param name="WantToWatch">What they want to watch, newest first.</param>
/// <param name="Upload">The tag of a picture of their own as the background (<see cref="IBackgroundFiles"/>), or null. Never with <paramref name="BackgroundItemId"/>.</param>
public sealed record Profile(Guid UserId, string? About, Guid? BackgroundItemId, bool Private, WantedItem[] WantToWatch, string? Upload = null)
{
    /// <summary>An empty profile for <paramref name="userId"/>.</summary>
    /// <param name="userId">Whose.</param>
    /// <returns>The profile.</returns>
    public static Profile Empty(Guid userId) => new(userId, null, null, false, []);
}

/// <summary>What a member changes of their profile.</summary>
/// <param name="About">Their About me (up to <see cref="ProfileRules.MaxAbout"/> characters), or null.</param>
/// <param name="BackgroundItemId">A movie or series they can see, or null for none. One replaces their own picture.</param>
/// <param name="Private">Whether their lists are for them alone; left out (null), as it was, so an app that doesn't send it never signs a private member's reviews again.</param>
/// <param name="KeepUpload">Without a <paramref name="BackgroundItemId"/>: whether their own picture stays the background (the default, so an app that doesn't know of pictures never deletes one) or goes (false: no background at all).</param>
public sealed record ProfileInput(string? About, Guid? BackgroundItemId, bool? Private = null, bool KeepUpload = true);

/// <summary>What profiles allow on this server.</summary>
/// <param name="Enabled">Always true: profiles are there with the companion.</param>
/// <param name="MaxAbout">The longest an About me may be.</param>
/// <param name="MaxWantToWatch">The most a Want to watch list holds.</param>
public sealed record ProfileStatus(bool Enabled, int MaxAbout, int MaxWantToWatch);

/// <summary>A member in a few words: the card Watch together shows, guests' too.</summary>
/// <param name="UserId">Who.</param>
/// <param name="UserName">Their name.</param>
/// <param name="ImageTag">Their picture's tag, or null.</param>
/// <param name="SeriesWatched">How many series they've watched; null when their lists are private.</param>
/// <param name="ReviewsWritten">How many reviews they've written; null when they can't be read, or their profile is private (their reviews are anonymous).</param>
public sealed record ProfileCard(Guid UserId, string UserName, string? ImageTag, int? SeriesWatched, int? ReviewsWritten);

/// <summary>How many each list holds, as the one looking sees them; null for a private one.</summary>
/// <param name="Watched">Movies and series watched.</param>
/// <param name="Watching">Series being watched.</param>
/// <param name="WantToWatch">Movies and series they want to watch.</param>
/// <param name="Favorites">Their favourites.</param>
/// <param name="Reviews">Their reviews; null for a private profile too (its reviews are anonymous).</param>
/// <param name="SeriesWatched">The series among the watched.</param>
public sealed record ProfileCounts(int? Watched, int? Watching, int? WantToWatch, int? Favorites, int? Reviews, int? SeriesWatched);

/// <summary>A member's whole profile, as one member sees it.</summary>
/// <param name="UserId">Whose.</param>
/// <param name="UserName">Their name.</param>
/// <param name="ImageTag">Their picture's tag, or null.</param>
/// <param name="About">Their About me, or null.</param>
/// <param name="Background">The movie or series behind it, when the one looking can see it.</param>
/// <param name="Private">Whether their lists are for them alone.</param>
/// <param name="IsMe">Whether it's the one looking's own.</param>
/// <param name="Counts">How many each list holds.</param>
/// <param name="BackgroundImage">The tag of their own picture behind it (<c>GET …/{UserId}/Background?tag=</c>), or null.</param>
public sealed record ProfileView(Guid UserId, string UserName, string? ImageTag, string? About, CommunityItem? Background, bool Private, bool IsMe, ProfileCounts Counts, string? BackgroundImage = null);

/// <summary>A page of one of a profile's lists.</summary>
/// <param name="Items">The page.</param>
/// <param name="Total">How many the list holds.</param>
public sealed record ProfileItemPage(IReadOnlyList<CommunityItem> Items, int Total);

/// <summary>Whether something is on the caller's Want to watch.</summary>
/// <param name="Listed">True when it is.</param>
public sealed record WantToWatchState(bool Listed);

/// <summary>A member found by name.</summary>
/// <param name="UserId">Who.</param>
/// <param name="UserName">Their name.</param>
/// <param name="ImageTag">Their picture's tag, or null.</param>
public sealed record ProfileMatch(Guid UserId, string UserName, string? ImageTag);

/// <summary>Members found by name.</summary>
/// <param name="Users">The best matches first.</param>
public sealed record ProfileMatches(IReadOnlyList<ProfileMatch> Users);

/// <summary>A profile's lists, by the names the routes take.</summary>
public enum ProfileList
{
    /// <summary>Movies and series watched.</summary>
    Watched,

    /// <summary>Series being watched.</summary>
    Watching,

    /// <summary>What they want to watch.</summary>
    WantToWatch,

    /// <summary>Their favourites.</summary>
    Favorites,
}

/// <summary>The rules of a profile.</summary>
public static class ProfileRules
{
    /// <summary>The longest an About me may be, in characters as people count them.</summary>
    public const int MaxAbout = 1000;

    /// <summary>The most a Want to watch list holds.</summary>
    public const int MaxWantToWatch = 500;

    /// <summary>The most members a search by name answers.</summary>
    public const int MaxMatches = 20;

    /// <summary>The longest name searched for.</summary>
    public const int MaxQuery = 100;

    /// <summary>Whether <paramref name="input"/>'s About may be saved, and as what.</summary>
    /// <param name="input">What was sent.</param>
    /// <param name="about">The About as it is kept, or null for none.</param>
    /// <returns>True when it may.</returns>
    public static bool ValidAbout(ProfileInput? input, out string? about)
    {
        if (input?.About is { Length: > MaxAbout * ReviewRules.SentFactor })
        {
            about = null;
            return false;
        }

        about = ReviewRules.Clean(input?.About);
        return input is not null && (about is null || ReviewRules.Length(about) <= MaxAbout);
    }
}

/// <summary>Every profile, in one file (<c>profiles.json</c>), kept as <see cref="SavedState{T}"/> says.</summary>
public sealed class ProfileStore
{
    /// <summary>The file's name in the plugin's data folder.</summary>
    public const string FileName = "profiles.json";

    /// <summary>The version this companion reads and writes.</summary>
    public const int Version = 1;

    private readonly SavedState<Profile[]> _saved;

    /// <summary>Creates the store; the file is read when it is first needed.</summary>
    /// <param name="file">Where the profiles are kept.</param>
    /// <param name="clock">The time.</param>
    public ProfileStore(IRequestFile file, TimeProvider clock) =>
        _saved = new SavedState<Profile[]>(file, clock, Version, [], profiles =>
            profiles.All(p => p is not null && p.WantToWatch is not null && p.WantToWatch.All(w => w is not null)
                && (p.Upload is null || BackgroundImage.ValidTag(p.Upload)))
            && profiles.Select(p => p.UserId).Distinct().Count() == profiles.Length);

    /// <summary>User <paramref name="userId"/>'s profile, or an empty one.</summary>
    /// <param name="userId">Whose.</param>
    /// <returns>The profile.</returns>
    /// <exception cref="RequestStoreException">They can't be read.</exception>
    public Profile Of(Guid userId) => _saved.Read().FirstOrDefault(p => p.UserId == userId) ?? Profile.Empty(userId);

    /// <summary>Changes user <paramref name="userId"/>'s profile: <paramref name="change"/> answers it changed, or null to leave it.</summary>
    /// <param name="userId">Whose.</param>
    /// <param name="change">The change.</param>
    /// <returns>The profile as it is now.</returns>
    /// <exception cref="RequestStoreException">They can't be read or saved; nothing changed.</exception>
    public Profile Update(Guid userId, Func<Profile, Profile?> change) =>
        _saved.Update<Profile>(profiles =>
        {
            var old = profiles.FirstOrDefault(p => p.UserId == userId) ?? Profile.Empty(userId);
            if (change(old) is not { } changed || changed == old)
            {
                return (old, null);
            }

            return (changed, profiles.Where(p => p.UserId != userId).Append(changed).ToArray());
        });
}

/// <summary>
/// Members' profiles: what they've watched, are watching, want to watch and like, their reviews,
/// their About me and a background (a movie's or series' backdrop, or a picture of their own).
/// Members see each other's (the lists only when their owner hasn't kept them private); a guest
/// sees only the card. Nothing here leaves the server.
/// </summary>
public sealed class ProfileService
{
    /// <summary>The most one page of a list holds.</summary>
    public const int MaxPage = 50;

    /// <summary>How long a user's lists are kept before they're worked out again.</summary>
    public static readonly TimeSpan ListsFresh = TimeSpan.FromSeconds(60);

    private readonly ProfileStore _store;
    private readonly RequestGate _gate;
    private readonly ICommunityLibrary _library;
    private readonly IProfileLibrary _profiles;
    private readonly ReviewService _reviews;
    private readonly IBackgroundFiles _backgrounds;
    private readonly TimeProvider _clock;
    private readonly ILogger<ProfileService> _logger;
    private readonly ConcurrentDictionary<Guid, (DateTime At, ProfileLists Lists)> _lists = new();

    /// <summary>Creates the service.</summary>
    /// <param name="store">The profiles.</param>
    /// <param name="gate">Who may do what.</param>
    /// <param name="library">What can be seen.</param>
    /// <param name="profiles">The users and their lists.</param>
    /// <param name="reviews">The ratings.</param>
    /// <param name="backgrounds">Members' own background pictures.</param>
    /// <param name="clock">The time.</param>
    /// <param name="logger">The log (never a profile's text).</param>
    public ProfileService(ProfileStore store, RequestGate gate, ICommunityLibrary library, IProfileLibrary profiles, ReviewService reviews, IBackgroundFiles backgrounds, TimeProvider clock, ILogger<ProfileService> logger)
    {
        _store = store;
        _gate = gate;
        _library = library;
        _profiles = profiles;
        _reviews = reviews;
        _backgrounds = backgrounds;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>For members: what profiles allow.</summary>
    /// <param name="caller">Who asks.</param>
    /// <returns>The status, or why not.</returns>
    public RequestResult<ProfileStatus> Status(Guid caller) =>
        _gate.Member(caller) is { Error: { } error } ? error : new ProfileStatus(true, ProfileRules.MaxAbout, ProfileRules.MaxWantToWatch);

    /// <summary>For anyone signed in, guests too: member <paramref name="userId"/>'s card.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="userId">Whose card.</param>
    /// <returns>The card, or why not.</returns>
    public RequestResult<ProfileCard> Card(Guid caller, Guid userId)
    {
        if (_profiles.Person(caller) is not { IsDisabled: false })
        {
            return RequestError.NoUser;
        }

        if (_profiles.Person(userId) is not { Listed: true } person)
        {
            return RequestError.NotFound;
        }

        return Read(() =>
        {
            var profile = _store.Of(userId);
            var open = !profile.Private || caller == userId;
            return new ProfileCard(person.Id, person.Name, person.ImageTag, open ? ListsOf(userId)?.SeriesWatched : null, open ? _reviews.Written(userId) : null);
        });
    }

    /// <summary>For members: member <paramref name="userId"/>'s profile.</summary>
    /// <param name="caller">Who looks.</param>
    /// <param name="userId">Whose.</param>
    /// <returns>The profile, or why not.</returns>
    public RequestResult<ProfileView> View(Guid caller, Guid userId)
    {
        if (_gate.Member(caller) is { Error: { } error })
        {
            return error;
        }

        if (_profiles.Person(userId) is not { Listed: true } person)
        {
            return RequestError.NotFound;
        }

        return Read(() => ViewOf(caller, person, _store.Of(userId)));
    }

    /// <summary>For members: a page of one of member <paramref name="userId"/>'s lists, of what <paramref name="caller"/> can see.</summary>
    /// <param name="caller">Who looks.</param>
    /// <param name="userId">Whose.</param>
    /// <param name="list">Which list.</param>
    /// <param name="start">Where the page starts.</param>
    /// <param name="limit">How long it is, up to <see cref="MaxPage"/>.</param>
    /// <returns>The page, or why not.</returns>
    public RequestResult<ProfileItemPage> Items(Guid caller, Guid userId, ProfileList list, int start, int limit)
    {
        if (_gate.Member(caller) is { Error: { } error })
        {
            return error;
        }

        if (start < 0 || limit is < 1 or > MaxPage)
        {
            return RequestError.BadPage;
        }

        if (_profiles.Person(userId) is not { Listed: true })
        {
            return RequestError.NotFound;
        }

        return Read<ProfileItemPage>(() =>
        {
            var profile = _store.Of(userId);
            if (profile.Private && caller != userId)
            {
                return RequestError.PrivateProfile;
            }

            var seen = ItemsOf(caller, userId, profile, list);
            return new ProfileItemPage(seen.Skip(start).Take(limit).ToArray(), seen.Count);
        });
    }

    /// <summary>For members: a page of member <paramref name="userId"/>'s reviews.</summary>
    /// <param name="caller">Who looks.</param>
    /// <param name="userId">Whose.</param>
    /// <param name="start">Where the page starts.</param>
    /// <param name="limit">How long it is.</param>
    /// <returns>The page, or why not.</returns>
    public RequestResult<ReviewPage> Reviews(Guid caller, Guid userId, int start, int limit) =>
        _profiles.Person(userId) is not { Listed: true } ? (_gate.Member(caller) is { Error: { } error } ? error : RequestError.NotFound)
        : _reviews.ByUser(caller, userId, start, limit);

    /// <summary>For members: changes their own profile. A movie or series as the background, or none, deletes their own picture.</summary>
    /// <param name="caller">Whose.</param>
    /// <param name="input">The About, the background and whether the lists are private.</param>
    /// <returns>Their profile as it is now, or why not.</returns>
    public RequestResult<ProfileView> Save(Guid caller, ProfileInput? input)
    {
        if (_gate.Member(caller) is { Error: { } error })
        {
            return error;
        }

        if (_profiles.Person(caller) is not { } person)
        {
            return RequestError.NoUser;
        }

        if (!ProfileRules.ValidAbout(input, out var about))
        {
            return RequestError.BadProfile;
        }

        if (input!.BackgroundItemId is { } background && background != Guid.Empty
            && _library.Find(background, caller) is not { Kind: CommunityKind.Movie or CommunityKind.Series })
        {
            return RequestError.BadProfile;
        }

        var backgroundId = input.BackgroundItemId is { } id && id != Guid.Empty ? id : (Guid?)null;
        var keep = backgroundId is null && input.KeepUpload;
        string? dropped = null;
        return Write(() => _store.Update(caller, old =>
            {
                dropped = keep ? null : old.Upload;
                return old with { About = about, BackgroundItemId = backgroundId, Private = input.Private ?? old.Private, Upload = keep ? old.Upload : null };
            }))
            .Then(profile =>
            {
                Forget(dropped);
                return ViewOf(caller, person, profile);
            });
    }

    /// <summary>For members: a picture of their own as their profile's background, in place of the movie or series, or the picture, they had.</summary>
    /// <param name="caller">Whose.</param>
    /// <param name="content">The picture's bytes: a JPEG, a PNG or a WebP the rules allow (<see cref="BackgroundImage"/>).</param>
    /// <returns>Their profile as it is now, or why not.</returns>
    public RequestResult<ProfileView> Upload(Guid caller, byte[]? content)
    {
        if (_gate.Member(caller) is { Error: { } error })
        {
            return error;
        }

        if (_profiles.Person(caller) is not { } person)
        {
            return RequestError.NoUser;
        }

        if (content is { Length: > BackgroundImage.MaxBytes })
        {
            return RequestError.ImageTooLarge;
        }

        if (content is null || BackgroundImage.Allowed(content) is null)
        {
            return RequestError.BadImage;
        }

        var tag = BackgroundImage.NewTag();
        try
        {
            _backgrounds.Save(tag, content);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(e, "A profile's background couldn't be saved");
            return RequestError.StoreUnavailable;
        }

        string? previous = null;
        var saved = Write(() => _store.Update(caller, old =>
        {
            previous = old.Upload;
            return old with { BackgroundItemId = null, Upload = tag };
        }));
        if (saved.Error is { } failed)
        {
            Forget(tag);
            return failed;
        }

        Forget(previous);
        return ViewOf(caller, person, saved.Value!);
    }

    /// <summary>For members: member <paramref name="userId"/>'s own background picture, whether or not their lists are private (as their About me).</summary>
    /// <param name="caller">Who looks.</param>
    /// <param name="userId">Whose.</param>
    /// <param name="tag">The picture's tag, when asked for by it: a picture since replaced is then not found.</param>
    /// <returns>The picture, or why not.</returns>
    public RequestResult<ProfileBackground> Background(Guid caller, Guid userId, string? tag)
    {
        if (_gate.Member(caller) is { Error: { } error })
        {
            return error;
        }

        if (_profiles.Person(userId) is not { Listed: true })
        {
            return RequestError.NotFound;
        }

        return Read<ProfileBackground>(() =>
        {
            var upload = _store.Of(userId).Upload;
            if (upload is null || (tag is not null && tag != upload))
            {
                return RequestError.NotFound;
            }

            byte[]? content;
            try
            {
                content = _backgrounds.Read(upload);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(e, "A profile's background couldn't be read");
                return RequestError.StoreUnavailable;
            }

            return content is not null && BackgroundImage.Allowed(content) is { } shape
                ? new ProfileBackground(content, BackgroundImage.ContentType(shape.Format), upload)
                : RequestError.NotFound;
        });
    }

    /// <summary>For members: whether <paramref name="itemId"/> is on their Want to watch.</summary>
    /// <param name="caller">Whose list.</param>
    /// <param name="itemId">The item.</param>
    /// <returns>Whether it is, or why not.</returns>
    public RequestResult<WantToWatchState> Wanted(Guid caller, Guid itemId)
    {
        if (_gate.Member(caller) is { Error: { } error })
        {
            return error;
        }

        return Read(() => new WantToWatchState(_store.Of(caller).WantToWatch.Any(w => w.ItemId == itemId)));
    }

    /// <summary>For members: puts a movie or series they can see on their Want to watch, first. Already there stays where it is.</summary>
    /// <param name="caller">Whose list.</param>
    /// <param name="itemId">The item.</param>
    /// <returns>Whether it's listed now, or why not.</returns>
    public RequestResult<WantToWatchState> Want(Guid caller, Guid itemId)
    {
        if (_gate.Member(caller) is { Error: { } error })
        {
            return error;
        }

        switch (_library.Find(itemId, caller))
        {
            case null:
                return RequestError.NotFound;
            case { Kind: not (CommunityKind.Movie or CommunityKind.Series) }:
                return RequestError.NotRateable;
        }

        var full = false;
        var now = _clock.GetUtcNow().UtcDateTime;
        var result = Write(() => _store.Update(caller, old =>
        {
            if (old.WantToWatch.Any(w => w.ItemId == itemId))
            {
                return null;
            }

            if (old.WantToWatch.Length >= ProfileRules.MaxWantToWatch)
            {
                full = true;
                return null;
            }

            return old with { WantToWatch = [new WantedItem(itemId, now), .. old.WantToWatch] };
        }));
        return result.Error is { } failed ? failed
            : full ? RequestError.ListFull
            : new WantToWatchState(true);
    }

    /// <summary>For members: takes something off their Want to watch. Not there counts as taken off.</summary>
    /// <param name="caller">Whose list.</param>
    /// <param name="itemId">The item.</param>
    /// <returns>Whether it's listed now (no), or why not.</returns>
    public RequestResult<WantToWatchState> Unwant(Guid caller, Guid itemId)
    {
        if (_gate.Member(caller) is { Error: { } error })
        {
            return error;
        }

        return Write(() => _store.Update(caller, old =>
                old.WantToWatch.Any(w => w.ItemId == itemId)
                    ? old with { WantToWatch = old.WantToWatch.Where(w => w.ItemId != itemId).ToArray() }
                    : null))
            .Then(_ => new WantToWatchState(false));
    }

    /// <summary>For members: members whose name holds <paramref name="name"/>, the closest first; never a guest or a disabled account.</summary>
    /// <param name="caller">Who looks.</param>
    /// <param name="name">Part of a name.</param>
    /// <returns>Up to <see cref="ProfileRules.MaxMatches"/> members, or why not.</returns>
    public RequestResult<ProfileMatches> Find(Guid caller, string? name)
    {
        if (_gate.Member(caller) is { Error: { } error })
        {
            return error;
        }

        var wanted = PlainText.Line(name, ProfileRules.MaxQuery);
        if (wanted is null)
        {
            return RequestError.BadQuery;
        }

        var found = _profiles.People()
            .Where(p => p.Listed && p.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => string.Equals(p.Name, wanted, StringComparison.OrdinalIgnoreCase) ? 0 : p.Name.StartsWith(wanted, StringComparison.OrdinalIgnoreCase) ? 1 : 2)
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Take(ProfileRules.MaxMatches)
            .Select(p => new ProfileMatch(p.Id, p.Name, p.ImageTag))
            .ToArray();
        return new ProfileMatches(found);
    }

    private ProfileView ViewOf(Guid caller, ProfilePerson person, Profile profile)
    {
        var me = caller == person.Id;
        var open = !profile.Private || me;
        var lists = open ? ListsOf(person.Id) : null;
        int? Count(ProfileList list) => open ? ItemsOf(caller, person.Id, profile, list, lists).Count : null;
        var watched = open ? ItemsOf(caller, person.Id, profile, ProfileList.Watched, lists) : null;
        var background = profile.BackgroundItemId is { } id ? _library.Find(id, caller) : null;
        var reviews = _reviews.ByUser(caller, person.Id, 0, 1);
        return new ProfileView(
            person.Id,
            person.Name,
            person.ImageTag,
            profile.About,
            background,
            profile.Private,
            me,
            new ProfileCounts(
                watched?.Count,
                Count(ProfileList.Watching),
                Count(ProfileList.WantToWatch),
                Count(ProfileList.Favorites),
                reviews.Value?.Total,
                watched?.Count(i => i.Kind == CommunityKind.Series)),
            profile.Upload);
    }

    /// <summary>Deletes picture <paramref name="tag"/>, when there is one; a file left behind is only logged.</summary>
    private void Forget(string? tag)
    {
        if (tag is null)
        {
            return;
        }

        try
        {
            _backgrounds.Delete(tag);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(e, "An old profile background couldn't be deleted");
        }
    }

    /// <summary>One of user <paramref name="ownerId"/>'s lists, of what <paramref name="viewerId"/> can see.</summary>
    private List<CommunityItem> ItemsOf(Guid viewerId, Guid ownerId, Profile profile, ProfileList list, ProfileLists? lists = null)
    {
        if (list == ProfileList.WantToWatch)
        {
            return profile.WantToWatch
                .Select(w => _library.Find(w.ItemId, viewerId))
                .OfType<CommunityItem>()
                .Where(i => i.Kind is CommunityKind.Movie or CommunityKind.Series)
                .ToList();
        }

        lists ??= ListsOf(ownerId);
        IReadOnlyList<CommunityItem> all = list switch
        {
            ProfileList.Watched => lists?.Watched ?? [],
            ProfileList.Watching => lists?.Watching ?? [],
            _ => lists?.Favorites ?? [],
        };

        // The owner's lists come from what they can see; the one looking sees only what they can.
        return viewerId == ownerId ? all.ToList() : all.Where(i => _library.Find(i.Id, viewerId) is not null).ToList();
    }

    private ProfileLists? ListsOf(Guid userId)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        if (_lists.TryGetValue(userId, out var kept) && now - kept.At < ListsFresh)
        {
            return kept.Lists;
        }

        if (_profiles.Lists(userId) is not { } lists)
        {
            return null;
        }

        _lists[userId] = (now, lists);
        return lists;
    }

    private RequestResult<T> Read<T>(Func<RequestResult<T>> read)
        where T : class
    {
        try
        {
            return read();
        }
        catch (RequestStoreException e)
        {
            _logger.LogWarning(e, "The profiles couldn't be read");
            return RequestError.StoreUnavailable;
        }
    }

    private RequestResult<T> Read<T>(Func<T> read)
        where T : class => Read<T>(() => (RequestResult<T>)read());

    private RequestResult<Profile> Write(Func<Profile> write)
    {
        try
        {
            return write();
        }
        catch (RequestStoreException e)
        {
            _logger.LogWarning(e, "The profiles couldn't be saved");
            return RequestError.StoreUnavailable;
        }
    }
}

/// <summary>What the profiles' results can be mapped to.</summary>
internal static class ProfileResults
{
    /// <summary>The value mapped by <paramref name="map"/>, or the refusal.</summary>
    public static RequestResult<TResult> Then<T, TResult>(this RequestResult<T> result, Func<T, TResult> map)
        where T : class
        where TResult : class => result.Error is { } error ? error : map(result.Value!);
}
