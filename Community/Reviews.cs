// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using Jellyfin.Plugin.KasuVideoCompanion.Requests;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.KasuVideoCompanion.Community;

/// <summary>
/// One member's rating of a movie, a series or a season: stars from 0 to 5, and a review if they
/// wrote one. Kept by the companion alone (<c>reviews.json</c>): it never reaches Jellyfin's
/// item metadata, nor TMDB, TheTVDB or any other service.
/// </summary>
/// <param name="Id">Its id.</param>
/// <param name="UserId">Whose it is.</param>
/// <param name="ItemId">What it rates.</param>
/// <param name="Stars">From 0 to 5.</param>
/// <param name="Text">The review, 50 to 700 characters, or null for a rating alone.</param>
/// <param name="Created">When it was first saved (UTC).</param>
/// <param name="Edited">When it last changed, if it did (UTC).</param>
public sealed record Review(Guid Id, Guid UserId, Guid ItemId, int Stars, string? Text, DateTime Created, DateTime? Edited);

/// <summary>What a member sends to rate: <c>{"Stars": 4, "Text": "…"}</c>.</summary>
/// <param name="Stars">From 0 to 5.</param>
/// <param name="Text">The review, or null or empty for none.</param>
public sealed record ReviewInput(int Stars, string? Text);

/// <summary>A review as KasuVideo shows it.</summary>
/// <param name="Id">Its id.</param>
/// <param name="UserId">Whose it is.</param>
/// <param name="UserName">Their name, as it is now.</param>
/// <param name="ItemId">What it rates.</param>
/// <param name="Stars">From 0 to 5.</param>
/// <param name="Text">The review, or null.</param>
/// <param name="Created">When it was first saved.</param>
/// <param name="Edited">When it last changed, if it did.</param>
public sealed record ReviewView(Guid Id, Guid UserId, string UserName, Guid ItemId, int Stars, string? Text, DateTime Created, DateTime? Edited);

/// <summary>What <c>GET /KasuVideo/Reviews/Items/{id}</c> answers: the item's ratings and a page of its reviews.</summary>
/// <param name="ItemId">The item.</param>
/// <param name="Average">The average of everyone's stars, to a tenth; null before anyone rated it.</param>
/// <param name="Count">How many rated it.</param>
/// <param name="Stars">How many gave 0, 1, 2, 3, 4 and 5 stars.</param>
/// <param name="Mine">The caller's own, if they rated it.</param>
/// <param name="Reviews">A page of everyone's ratings with a review, newest first (the caller's too).</param>
/// <param name="TotalReviews">How many ratings have a review.</param>
public sealed record ItemReviews(Guid ItemId, double? Average, int Count, int[] Stars, ReviewView? Mine, IReadOnlyList<ReviewView> Reviews, int TotalReviews);

/// <summary>A page of one member's reviews, for their profile.</summary>
/// <param name="Reviews">The page, newest first, with what each rates.</param>
/// <param name="Total">How many the viewer may see in all.</param>
public sealed record ReviewPage(IReadOnlyList<ReviewedItem> Reviews, int Total);

/// <summary>A review with what it rates, for a profile.</summary>
/// <param name="Review">The review.</param>
/// <param name="Item">What it rates.</param>
public sealed record ReviewedItem(ReviewView Review, CommunityItem Item);

/// <summary>What <c>GET /KasuVideo/Reviews/Status</c> answers.</summary>
/// <param name="Enabled">Whether ratings and reviews can be used.</param>
/// <param name="MinLength">The shortest review, in characters.</param>
/// <param name="MaxLength">The longest review, in characters.</param>
/// <param name="MaxStars">The most stars.</param>
public sealed record ReviewStatus(bool Enabled, int MinLength, int MaxLength, int MaxStars);

/// <summary>An answer that says nothing more than that it worked.</summary>
public sealed record Done
{
    /// <summary>The one answer.</summary>
    public static readonly Done Ok = new();
}

/// <summary>The rules of a rating: its stars and its review's length.</summary>
public static class ReviewRules
{
    /// <summary>The most stars.</summary>
    public const int MaxStars = 5;

    /// <summary>The shortest review, in characters (Unicode scalar values, as KasuVideo counts them).</summary>
    public const int MinLength = 50;

    /// <summary>The longest review, in characters.</summary>
    public const int MaxLength = 700;

    /// <summary>
    /// A review as it is kept: plain text whose lines stay (as <c>\n</c>), with no control or
    /// direction characters, no more than one empty line in a row, no spaces at a line's ends.
    /// </summary>
    /// <param name="raw">What was sent.</param>
    /// <returns>The text, or null when nothing is left.</returns>
    public static string? Clean(string? raw)
    {
        var lines = new List<string>();
        foreach (var line in (raw ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n'))
        {
            var text = PlainText.Line(line, MaxLength * 2) ?? string.Empty;

            // At most one empty line in a row, and none first.
            if (text.Length == 0 && (lines.Count == 0 || lines[^1].Length == 0))
            {
                continue;
            }

            lines.Add(text);
        }

        while (lines.Count > 0 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        return lines.Count == 0 ? null : string.Join('\n', lines);
    }

    /// <summary>How many characters <paramref name="text"/> is, as the rules count them.</summary>
    /// <param name="text">The text.</param>
    /// <returns>Its Unicode scalar values.</returns>
    public static int Length(string text) => text.EnumerateRunes().Count();

    /// <summary>Whether <paramref name="input"/> may be saved, and as what text.</summary>
    /// <param name="input">What was sent.</param>
    /// <param name="text">The review as it is kept, or null for none.</param>
    /// <returns>True when it may.</returns>
    public static bool Valid(ReviewInput? input, out string? text)
    {
        text = Clean(input?.Text);
        return input is { Stars: >= 0 and <= MaxStars }
            && (text is null || Length(text) is >= MinLength and <= MaxLength);
    }
}

/// <summary>Every rating, in one file (<c>reviews.json</c>), kept as <see cref="SavedState{T}"/> says.</summary>
public sealed class ReviewStore
{
    /// <summary>The file's name in the plugin's data folder.</summary>
    public const string FileName = "reviews.json";

    /// <summary>The version this companion reads and writes.</summary>
    public const int Version = 1;

    private readonly SavedState<Review[]> _saved;

    /// <summary>Creates the store; the file is read when it is first needed.</summary>
    /// <param name="file">Where the ratings are kept.</param>
    /// <param name="clock">The time.</param>
    public ReviewStore(IRequestFile file, TimeProvider clock) =>
        _saved = new SavedState<Review[]>(file, clock, Version, [], reviews =>
            reviews.All(r => r is not null && r.Stars is >= 0 and <= ReviewRules.MaxStars)
            && reviews.Select(r => r.Id).Distinct().Count() == reviews.Length
            && reviews.Select(r => (r.UserId, r.ItemId)).Distinct().Count() == reviews.Length);

    /// <summary>Every rating, as it stands. The list doesn't change afterwards.</summary>
    /// <returns>The ratings, oldest first.</returns>
    /// <exception cref="RequestStoreException">They can't be read.</exception>
    public IReadOnlyList<Review> All() => Array.AsReadOnly(_saved.Read());

    /// <summary>Changes the ratings: <paramref name="change"/> works on a copy, saved only if it says it changed something.</summary>
    /// <typeparam name="T">What the change answers.</typeparam>
    /// <param name="change">The change: what to answer, and whether it changed anything.</param>
    /// <returns>What <paramref name="change"/> answered.</returns>
    /// <exception cref="RequestStoreException">They can't be read or saved; nothing changed.</exception>
    public T Update<T>(Func<List<Review>, (T Answer, bool Changed)> change) =>
        _saved.Update<T>(reviews =>
        {
            var copy = reviews.ToList();
            var (answer, changed) = change(copy);
            return (answer, changed ? copy.ToArray() : null);
        });
}

/// <summary>
/// Ratings and reviews of movies, series and seasons: members rate what they can see, read
/// everyone's ratings of it, change or delete their own; administrators delete anyone's. Guests
/// and API keys can't. A rating whose author is gone counts no more and isn't shown.
/// </summary>
public sealed class ReviewService
{
    /// <summary>The most reviews one page holds.</summary>
    public const int MaxPage = 50;

    private readonly ReviewStore _store;
    private readonly RequestGate _gate;
    private readonly ICommunityLibrary _library;
    private readonly IRequestPeople _people;
    private readonly TimeProvider _clock;
    private readonly ILogger<ReviewService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="store">The ratings.</param>
    /// <param name="gate">Who may do what.</param>
    /// <param name="library">What can be seen and rated.</param>
    /// <param name="people">Who's who.</param>
    /// <param name="clock">The time.</param>
    /// <param name="logger">The log (never a review's text).</param>
    public ReviewService(ReviewStore store, RequestGate gate, ICommunityLibrary library, IRequestPeople people, TimeProvider clock, ILogger<ReviewService> logger)
    {
        _store = store;
        _gate = gate;
        _library = library;
        _people = people;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>For members: what ratings and reviews allow.</summary>
    /// <param name="caller">Who asks.</param>
    /// <returns>The status, or why not.</returns>
    public RequestResult<ReviewStatus> Status(Guid caller) =>
        _gate.Member(caller) is { Error: { } error } ? error : new ReviewStatus(true, ReviewRules.MinLength, ReviewRules.MaxLength, ReviewRules.MaxStars);

    /// <summary>For members: item <paramref name="itemId"/>'s ratings, and a page of its reviews.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="itemId">The item, which they must be able to see.</param>
    /// <param name="start">Where the page starts.</param>
    /// <param name="limit">How long it is, up to <see cref="MaxPage"/>.</param>
    /// <returns>The ratings, or why not.</returns>
    public RequestResult<ItemReviews> ForItem(Guid caller, Guid itemId, int start, int limit)
    {
        if (Rateable(caller, itemId) is { Error: { } error })
        {
            return error;
        }

        if (start < 0 || limit is < 1 or > MaxPage)
        {
            return RequestError.BadPage;
        }

        return Read(all =>
        {
            var names = new Dictionary<Guid, string?>();
            var ratings = all.Where(r => r.ItemId == itemId)
                .Select(r => (Review: r, Name: NameOf(r.UserId, names)))
                .Where(r => r.Name is not null)
                .ToArray();
            var stars = new int[ReviewRules.MaxStars + 1];
            foreach (var (review, _) in ratings)
            {
                stars[review.Stars]++;
            }

            var written = ratings.Where(r => r.Review.Text is not null)
                .OrderByDescending(r => r.Review.Created)
                .ThenBy(r => r.Review.Id)
                .ToArray();
            var mine = ratings.FirstOrDefault(r => r.Review.UserId == caller);
            return new ItemReviews(
                itemId,
                ratings.Length == 0 ? null : Math.Round(ratings.Average(r => r.Review.Stars), 1, MidpointRounding.AwayFromZero),
                ratings.Length,
                stars,
                mine.Review is null ? null : View(mine.Review, mine.Name!),
                written.Skip(start).Take(limit).Select(r => View(r.Review, r.Name!)).ToArray(),
                written.Length);
        });
    }

    /// <summary>For members: rates item <paramref name="itemId"/>, or changes their rating of it.</summary>
    /// <param name="caller">Who rates.</param>
    /// <param name="itemId">A movie, series or season they can see.</param>
    /// <param name="input">The stars and the review.</param>
    /// <returns>Their rating as saved, or why not.</returns>
    public RequestResult<ReviewView> Save(Guid caller, Guid itemId, ReviewInput? input)
    {
        var rateable = Rateable(caller, itemId);
        if (rateable.Error is { } error)
        {
            return error;
        }

        if (!ReviewRules.Valid(input, out var text))
        {
            return RequestError.BadReview;
        }

        var now = _clock.GetUtcNow().UtcDateTime;
        return Change(reviews =>
        {
            var index = reviews.FindIndex(r => r.UserId == caller && r.ItemId == itemId);
            if (index < 0)
            {
                var made = new Review(Guid.NewGuid(), caller, itemId, input!.Stars, text, now, null);
                reviews.Add(made);
                return (made, true);
            }

            var old = reviews[index];
            if (old.Stars == input!.Stars && old.Text == text)
            {
                return (old, false);
            }

            reviews[index] = old with { Stars = input.Stars, Text = text, Edited = now };
            return (reviews[index], true);
        }).Then(review => View(review, NameOf(caller)));
    }

    /// <summary>For members: deletes their rating of item <paramref name="itemId"/>. One already gone counts as deleted.</summary>
    /// <param name="caller">Who.</param>
    /// <param name="itemId">The item.</param>
    /// <returns>Done, or why not.</returns>
    public RequestResult<Done> DeleteMine(Guid caller, Guid itemId)
    {
        if (_gate.Member(caller) is { Error: { } error })
        {
            return error;
        }

        return Change(reviews => (Done.Ok, reviews.RemoveAll(r => r.UserId == caller && r.ItemId == itemId) > 0)).Then(done => done);
    }

    /// <summary>For administrators: deletes rating <paramref name="reviewId"/>, whoever's it is.</summary>
    /// <param name="caller">The administrator.</param>
    /// <param name="reviewId">The rating.</param>
    /// <returns>Done, or why not (not found when there's no such rating).</returns>
    public RequestResult<Done> Delete(Guid caller, Guid reviewId)
    {
        if (_gate.Admin(caller) is { Error: { } error })
        {
            return error;
        }

        return Change<RequestResult<Done>>(reviews =>
            reviews.RemoveAll(r => r.Id == reviewId) > 0 ? (Done.Ok, true) : (RequestError.NotFound, false))
            .Then(result => result);
    }

    /// <summary>
    /// For members (a profile): user <paramref name="ownerId"/>'s ratings with a review, newest
    /// first, of what <paramref name="caller"/> can see.
    /// </summary>
    /// <param name="caller">Who looks.</param>
    /// <param name="ownerId">Whose reviews.</param>
    /// <param name="start">Where the page starts.</param>
    /// <param name="limit">How long it is, up to <see cref="MaxPage"/>.</param>
    /// <returns>The page, or why not.</returns>
    public RequestResult<ReviewPage> ByUser(Guid caller, Guid ownerId, int start, int limit)
    {
        if (_gate.Member(caller) is { Error: { } error })
        {
            return error;
        }

        if (start < 0 || limit is < 1 or > MaxPage)
        {
            return RequestError.BadPage;
        }

        if (_people.Find(ownerId) is not { } owner || owner.Name is not { } name)
        {
            return RequestError.NotFound;
        }

        return Read(all =>
        {
            var seen = all.Where(r => r.UserId == ownerId && r.Text is not null)
                .OrderByDescending(r => r.Created)
                .ThenBy(r => r.Id)
                .Select(r => (Review: r, Item: _library.Find(r.ItemId, caller)))
                .Where(r => r.Item is { Rateable: true })
                .ToArray();
            return new ReviewPage(
                seen.Skip(start).Take(limit).Select(r => new ReviewedItem(View(r.Review, name), r.Item!)).ToArray(),
                seen.Length);
        });
    }

    /// <summary>How many ratings with a review user <paramref name="userId"/> has written, whatever they rate.</summary>
    /// <param name="userId">The user.</param>
    /// <returns>The count; null when they can't be read.</returns>
    public int? Written(Guid userId)
    {
        try
        {
            return _store.All().Count(r => r.UserId == userId && r.Text is not null);
        }
        catch (RequestStoreException e)
        {
            _logger.LogWarning(e, "The ratings couldn't be read");
            return null;
        }
    }

    private RequestResult<CommunityItem> Rateable(Guid caller, Guid itemId)
    {
        if (_gate.Member(caller) is { Error: { } error })
        {
            return error;
        }

        return _library.Find(itemId, caller) switch
        {
            null => RequestError.NotFound,
            { Rateable: false } => RequestError.NotRateable,
            var item => item,
        };
    }

    private string? NameOf(Guid userId, Dictionary<Guid, string?> names)
    {
        if (!names.TryGetValue(userId, out var name))
        {
            name = _people.Find(userId)?.Name;
            names[userId] = name;
        }

        return name;
    }

    private string NameOf(Guid userId) => _people.Find(userId)?.Name ?? string.Empty;

    private static ReviewView View(Review review, string name) =>
        new(review.Id, review.UserId, name, review.ItemId, review.Stars, review.Text, review.Created, review.Edited);

    private RequestResult<T> Read<T>(Func<IReadOnlyList<Review>, T> read)
        where T : class
    {
        try
        {
            return read(_store.All());
        }
        catch (RequestStoreException e)
        {
            _logger.LogWarning(e, "The ratings couldn't be read");
            return RequestError.StoreUnavailable;
        }
    }

    private Changed<T> Change<T>(Func<List<Review>, (T Answer, bool Changed)> change)
    {
        try
        {
            return new Changed<T>(_store.Update(change), null);
        }
        catch (RequestStoreException e)
        {
            _logger.LogWarning(e, "The ratings couldn't be saved");
            return new Changed<T>(default, RequestError.StoreUnavailable);
        }
    }

    /// <summary>What a change answered, or why it didn't happen.</summary>
    private readonly record struct Changed<T>(T? Answer, RequestError? Error)
    {
        public RequestResult<TResult> Then<TResult>(Func<T, TResult> map)
            where TResult : class => Error is { } error ? error : map(Answer!);

        public RequestResult<TResult> Then<TResult>(Func<T, RequestResult<TResult>> map)
            where TResult : class => Error is { } error ? error : map(Answer!);
    }
}
