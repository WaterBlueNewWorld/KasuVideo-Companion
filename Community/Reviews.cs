// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using Jellyfin.Plugin.KasuVideoCompanion.Requests;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.KasuVideoCompanion.Community;

/// <summary>
/// One member's rating of a movie, a series or a season: stars from 0 to 5 in halves, and a review
/// if they wrote one. Kept by the companion alone (<c>reviews.json</c>): it never reaches Jellyfin's
/// item metadata, nor TMDB, TheTVDB or any other service.
/// </summary>
/// <param name="Id">Its id.</param>
/// <param name="UserId">Whose it is.</param>
/// <param name="ItemId">What it rates.</param>
/// <param name="Stars">From 0 to 5, in halves (3.5).</param>
/// <param name="Text">The review, 50 to 700 characters, or null for a rating alone.</param>
/// <param name="Created">When it was first saved (UTC).</param>
/// <param name="Edited">When it last changed, if it did (UTC).</param>
public sealed record Review(Guid Id, Guid UserId, Guid ItemId, double Stars, string? Text, DateTime Created, DateTime? Edited);

/// <summary>What a member sends to rate: <c>{"Stars": 4.5, "Text": "…"}</c>.</summary>
/// <param name="Stars">From 0 to 5, in halves.</param>
/// <param name="Text">The review, or null or empty for none.</param>
public sealed record ReviewInput(double Stars, string? Text);

/// <summary>
/// A review as KasuVideo shows it. The review of a member who keeps their profile private is
/// anonymous to everyone else: no id and no name, only <paramref name="Anonymous"/> (KasuVideo
/// says "Anonymous user"), so nothing ties it to them.
/// </summary>
/// <param name="Id">Its id.</param>
/// <param name="UserId">Whose it is; <see cref="Guid.Empty"/> when anonymous.</param>
/// <param name="UserName">Their name, as it is now; empty when anonymous.</param>
/// <param name="ItemId">What it rates.</param>
/// <param name="Stars">From 0 to 5, in halves.</param>
/// <param name="Text">The review, or null.</param>
/// <param name="Created">When it was first saved.</param>
/// <param name="Edited">When it last changed, if it did.</param>
/// <param name="Anonymous">Whether its author is hidden from the one looking.</param>
/// <param name="ReportedByMe">Whether the one looking has reported it.</param>
public sealed record ReviewView(Guid Id, Guid UserId, string UserName, Guid ItemId, double Stars, string? Text, DateTime Created, DateTime? Edited, bool Anonymous = false, bool ReportedByMe = false);

/// <summary>What <c>GET /KasuVideo/Reviews/Items/{id}</c> answers: the item's ratings and a page of its reviews.</summary>
/// <param name="ItemId">The item.</param>
/// <param name="Average">The average of everyone's stars, to a tenth; null before anyone rated it.</param>
/// <param name="Count">How many rated it.</param>
/// <param name="Stars">How many gave each number of stars, by halves: [0] gave 0, [1] gave ½, … [10] gave 5.</param>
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
/// <param name="StarStep">The smallest step between ratings: half a star.</param>
public sealed record ReviewStatus(bool Enabled, int MinLength, int MaxLength, int MaxStars, double StarStep);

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

    /// <summary>The smallest step between ratings: half a star.</summary>
    public const double StarStep = 0.5;

    /// <summary>The shortest review, in characters (Unicode scalar values, as KasuVideo counts them).</summary>
    public const int MinLength = 50;

    /// <summary>The longest review, in characters.</summary>
    public const int MaxLength = 700;

    /// <summary>
    /// How much longer than the longest text what was sent may be (in UTF-16 code units), for the
    /// spaces, empty lines and invisible characters cleaning drops. Anything longer is refused before
    /// it is cleaned, so a body of millions of empty lines never becomes millions of strings.
    /// </summary>
    public const int SentFactor = 8;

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

    /// <summary>Whether <paramref name="stars"/> is a rating: 0 to <see cref="MaxStars"/>, in halves.</summary>
    /// <param name="stars">The stars.</param>
    /// <returns>True when it is.</returns>
    public static bool ValidStars(double stars) =>
        double.IsFinite(stars) && stars is >= 0 and <= MaxStars && stars * 2 == Math.Floor(stars * 2);

    /// <summary>Where <paramref name="stars"/> counts in <see cref="ItemReviews.Stars"/>: its halves.</summary>
    /// <param name="stars">A valid rating.</param>
    /// <returns>0 to 10.</returns>
    public static int Bucket(double stars) => (int)Math.Round(stars * 2);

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
        if (input?.Text is { Length: > MaxLength * SentFactor })
        {
            text = null;
            return false;
        }

        text = Clean(input?.Text);
        return input is not null && ValidStars(input.Stars)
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
            reviews.All(r => r is not null && ReviewRules.ValidStars(r.Stars))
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
/// everyone's ratings of it, change or delete their own, and report someone else's review;
/// administrators delete anyone's, and read and dismiss the reports. Guests and API keys can't. A
/// rating whose author is gone counts no more and isn't shown; the review of a member who keeps
/// their profile private is anonymous to everyone but them.
/// </summary>
public sealed class ReviewService
{
    /// <summary>The most reviews one page holds.</summary>
    public const int MaxPage = 50;

    private readonly ReviewStore _store;
    private readonly ReviewReportStore _reports;
    private readonly ProfileStore _profiles;
    private readonly RequestGate _gate;
    private readonly ICommunityLibrary _library;
    private readonly IRequestPeople _people;
    private readonly TimeProvider _clock;
    private readonly ILogger<ReviewService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="store">The ratings.</param>
    /// <param name="reports">The reports of reviews.</param>
    /// <param name="profiles">The profiles, for whose are private.</param>
    /// <param name="gate">Who may do what.</param>
    /// <param name="library">What can be seen and rated.</param>
    /// <param name="people">Who's who.</param>
    /// <param name="clock">The time.</param>
    /// <param name="logger">The log (never a review's text, nor a report's note).</param>
    public ReviewService(ReviewStore store, ReviewReportStore reports, ProfileStore profiles, RequestGate gate, ICommunityLibrary library, IRequestPeople people, TimeProvider clock, ILogger<ReviewService> logger)
    {
        _store = store;
        _reports = reports;
        _profiles = profiles;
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
        _gate.Member(caller) is { Error: { } error } ? error : new ReviewStatus(true, ReviewRules.MinLength, ReviewRules.MaxLength, ReviewRules.MaxStars, ReviewRules.StarStep);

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
            var viewer = new Viewer(this, caller);
            var ratings = all.Where(r => r.ItemId == itemId)
                .Select(r => (Review: r, Name: NameOf(r.UserId, names)))
                .Where(r => r.Name is not null)
                .ToArray();
            var stars = new int[(ReviewRules.MaxStars * 2) + 1];
            foreach (var (review, _) in ratings)
            {
                stars[ReviewRules.Bucket(review.Stars)]++;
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
                mine.Review is null ? null : View(mine.Review, mine.Name!, viewer),
                written.Skip(start).Take(limit).Select(r => View(r.Review, r.Name!, viewer)).ToArray(),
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
        }).Then(review => View(review, NameOf(caller), new Viewer(this, caller)));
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

        var gone = new HashSet<Guid>();
        var result = Change(reviews =>
        {
            gone.Clear();
            gone.UnionWith(reviews.Where(r => r.UserId == caller && r.ItemId == itemId).Select(r => r.Id));
            return (Done.Ok, reviews.RemoveAll(r => gone.Contains(r.Id)) > 0);
        }).Then(done => done);
        if (result.Error is null)
        {
            ForgetReports(gone);
        }

        return result;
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

        var result = Change<RequestResult<Done>>(reviews =>
            reviews.RemoveAll(r => r.Id == reviewId) > 0 ? (Done.Ok, true) : (RequestError.NotFound, false))
            .Then(result => result);
        if (result.Error is null)
        {
            ForgetReports(new HashSet<Guid> { reviewId });
        }

        return result;
    }

    /// <summary>
    /// For members: reports someone else's review to the administrators, once. Only a written
    /// review of something they can see; their own, a rating alone or a review they can't see
    /// can't be.
    /// </summary>
    /// <param name="caller">Who reports.</param>
    /// <param name="reviewId">The review.</param>
    /// <param name="input">Why, and a note.</param>
    /// <returns>Done, or why not (already reported, when they did before).</returns>
    public RequestResult<Done> Report(Guid caller, Guid reviewId, ReviewReportInput? input)
    {
        if (_gate.Member(caller) is { Error: { } error })
        {
            return error;
        }

        if (!ReviewReportRules.Valid(input, out var reason, out var note))
        {
            return RequestError.BadReport;
        }

        Review? review;
        try
        {
            review = _store.All().FirstOrDefault(r => r.Id == reviewId);
        }
        catch (RequestStoreException e)
        {
            _logger.LogWarning(e, "The ratings couldn't be read");
            return RequestError.StoreUnavailable;
        }

        // One they can't see is as good as none, and so is one whose author is gone.
        if (review is null || NameOf(review.UserId).Length == 0 || _library.Find(review.ItemId, caller) is not { Rateable: true })
        {
            return RequestError.NotFound;
        }

        if (review.UserId == caller || review.Text is null)
        {
            return RequestError.NotReportable;
        }

        var now = _clock.GetUtcNow().UtcDateTime;
        try
        {
            return _reports.Update<RequestResult<Done>>(reports =>
            {
                if (reports.Any(r => r.ReviewId == reviewId && r.ReporterId == caller))
                {
                    return (RequestError.AlreadyReported, false);
                }

                reports.Add(new ReviewReport(Guid.NewGuid(), reviewId, caller, reason, note, now));
                return (Done.Ok, true);
            });
        }
        catch (RequestStoreException e)
        {
            _logger.LogWarning(e, "The reports of reviews couldn't be saved");
            return RequestError.StoreUnavailable;
        }
    }

    /// <summary>For administrators: the reported reviews, the last reported first, with who wrote each.</summary>
    /// <param name="caller">The administrator.</param>
    /// <returns>The reviews and their reports, or why not.</returns>
    public RequestResult<ReportedReviews> Reported(Guid caller)
    {
        if (_gate.Admin(caller) is { Error: { } error })
        {
            return error;
        }

        IReadOnlyList<ReviewReport> reports;
        IReadOnlyList<Review> reviews;
        try
        {
            reports = _reports.All();
            reviews = _store.All();
        }
        catch (RequestStoreException e)
        {
            _logger.LogWarning(e, "The reports of reviews couldn't be read");
            return RequestError.StoreUnavailable;
        }

        var byId = reviews.ToDictionary(r => r.Id);
        var names = new Dictionary<Guid, string?>();
        return new ReportedReviews(reports
            .GroupBy(r => r.ReviewId)
            .Where(g => byId.ContainsKey(g.Key))
            .Select(g =>
            {
                var review = byId[g.Key];
                var made = g.OrderByDescending(r => r.Created).ThenBy(r => r.Id).ToArray();
                return new ReportedReview(
                    View(review, NameOf(review.UserId, names) ?? string.Empty, null),
                    _library.Find(review.ItemId, caller),
                    made.Select(r => new ReviewReportView(r.ReporterId, NameOf(r.ReporterId, names) ?? string.Empty, r.Reason.ToString(), r.Note, r.Created)).ToArray(),
                    made[0].Created);
            })
            .OrderByDescending(r => r.Latest)
            .ThenBy(r => r.Review.Id)
            .ToArray());
    }

    /// <summary>For administrators: drops review <paramref name="reviewId"/>'s reports and keeps the review.</summary>
    /// <param name="caller">The administrator.</param>
    /// <param name="reviewId">The review.</param>
    /// <returns>Done, or why not (not found when it has no reports).</returns>
    public RequestResult<Done> Dismiss(Guid caller, Guid reviewId)
    {
        if (_gate.Admin(caller) is { Error: { } error })
        {
            return error;
        }

        try
        {
            return _reports.Update<RequestResult<Done>>(reports =>
                reports.RemoveAll(r => r.ReviewId == reviewId) > 0 ? (Done.Ok, true) : (RequestError.NotFound, false));
        }
        catch (RequestStoreException e)
        {
            _logger.LogWarning(e, "The reports of reviews couldn't be saved");
            return RequestError.StoreUnavailable;
        }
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

        // A private profile's reviews are anonymous: listing them under its name would undo that.
        if (ownerId != caller && KeepsPrivate(ownerId))
        {
            return RequestError.PrivateProfile;
        }

        var viewer = new Viewer(this, caller);
        return Read(all =>
        {
            var seen = all.Where(r => r.UserId == ownerId && r.Text is not null)
                .OrderByDescending(r => r.Created)
                .ThenBy(r => r.Id)
                .Select(r => (Review: r, Item: _library.Find(r.ItemId, caller)))
                .Where(r => r.Item is { Rateable: true })
                .ToArray();
            return new ReviewPage(
                seen.Skip(start).Take(limit).Select(r => new ReviewedItem(View(r.Review, name, viewer), r.Item!)).ToArray(),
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

    /// <summary>A review as one member sees it: anonymous when its author keeps their profile private. Without a viewer (an administrator's queue), as it is.</summary>
    private static ReviewView View(Review review, string name, Viewer? viewer)
    {
        var anonymous = viewer?.Hides(review.UserId) ?? false;
        return new(
            review.Id,
            anonymous ? Guid.Empty : review.UserId,
            anonymous ? string.Empty : name,
            review.ItemId,
            review.Stars,
            review.Text,
            review.Created,
            review.Edited,
            anonymous,
            viewer?.Reported(review.Id) ?? false);
    }

    /// <summary>Whether a user keeps their profile private. When the profiles can't be read, yes: a name is never shown by mistake.</summary>
    private bool KeepsPrivate(Guid userId)
    {
        try
        {
            return _profiles.Of(userId).Private;
        }
        catch (RequestStoreException e)
        {
            _logger.LogWarning(e, "The profiles couldn't be read; reviews show no names meanwhile");
            return true;
        }
    }

    /// <summary>The reviews a member has reported; none when the reports can't be read.</summary>
    private HashSet<Guid> ReportedBy(Guid caller)
    {
        try
        {
            return _reports.All().Where(r => r.ReporterId == caller).Select(r => r.ReviewId).ToHashSet();
        }
        catch (RequestStoreException e)
        {
            _logger.LogWarning(e, "The reports of reviews couldn't be read");
            return [];
        }
    }

    /// <summary>Drops the reports of reviews that are gone. A failure leaves them behind, unseen: the queue lists only reviews still there.</summary>
    private void ForgetReports(IReadOnlySet<Guid> reviewIds)
    {
        if (reviewIds.Count == 0)
        {
            return;
        }

        try
        {
            _reports.Update(reports => (true, reports.RemoveAll(r => reviewIds.Contains(r.ReviewId)) > 0));
        }
        catch (RequestStoreException e)
        {
            _logger.LogWarning(e, "The reports of deleted reviews couldn't be dropped");
        }
    }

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

    /// <summary>One member looking at reviews: whose names they may see and what they reported, each asked once.</summary>
    private sealed class Viewer
    {
        private readonly ReviewService _service;
        private readonly Guid _caller;
        private readonly Dictionary<Guid, bool> _hidden = [];
        private HashSet<Guid>? _reported;

        public Viewer(ReviewService service, Guid caller)
        {
            _service = service;
            _caller = caller;
        }

        public bool Hides(Guid author)
        {
            if (author == _caller)
            {
                return false;
            }

            if (!_hidden.TryGetValue(author, out var hidden))
            {
                hidden = _service.KeepsPrivate(author);
                _hidden[author] = hidden;
            }

            return hidden;
        }

        public bool Reported(Guid reviewId) => (_reported ??= _service.ReportedBy(_caller)).Contains(reviewId);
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
