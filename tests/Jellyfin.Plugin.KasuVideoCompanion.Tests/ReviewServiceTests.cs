// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using System.Text.Json;
using Jellyfin.Plugin.KasuVideoCompanion.Api;
using Jellyfin.Plugin.KasuVideoCompanion.Community;
using Jellyfin.Plugin.KasuVideoCompanion.Requests;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.KasuVideoCompanion.Tests;

/// <summary>The library as ratings see it, in memory: what exists, and who may see what.</summary>
public sealed class FakeCommunityLibrary : ICommunityLibrary
{
    public Dictionary<Guid, CommunityItem> Items { get; } = [];

    /// <summary>Items a user may not see, by user.</summary>
    public HashSet<(Guid User, Guid Item)> Hidden { get; } = [];

    public CommunityItem? Find(Guid itemId, Guid viewerId) =>
        Items.TryGetValue(itemId, out var item) && !Hidden.Contains((viewerId, itemId)) ? item : null;
}

/// <summary>Ratings and reviews: who may rate what, the rules of a review, and what everyone sees.</summary>
public sealed class ReviewServiceTests
{
    private static readonly Guid Mika = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Rin = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Admin = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Guest = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid Movie = Guid.NewGuid();
    private static readonly Guid Series = Guid.NewGuid();
    private static readonly Guid Season = Guid.NewGuid();
    private static readonly Guid Episode = Guid.NewGuid();
    private static readonly string Long = new('a', ReviewRules.MinLength);

    private readonly FakeClock _clock = new();
    private readonly FakeRequestFile _file = new();
    private readonly FakeRequestPeople _people = new();
    private readonly FakeCommunityLibrary _library = new();
    private readonly ReviewService _reviews;

    public ReviewServiceTests()
    {
        _people.People[Mika] = new RequestPerson(false, false, false) { Name = "Mika" };
        _people.People[Rin] = new RequestPerson(false, false, false) { Name = "Rin" };
        _people.People[Admin] = new RequestPerson(true, false, false) { Name = "Admin" };
        _people.People[Guest] = new RequestPerson(false, true, false) { Name = "Yui-G" };
        _library.Items[Movie] = new CommunityItem(Movie, CommunityKind.Movie, "Elf", null, null, null, 2003);
        _library.Items[Series] = new CommunityItem(Series, CommunityKind.Series, "Bocchi", null, null, null, 2022);
        _library.Items[Season] = new CommunityItem(Season, CommunityKind.Season, "Season 1", "Bocchi", Series, 1, 2022);
        _library.Items[Episode] = new CommunityItem(Episode, CommunityKind.Other, "Episode 1", null, null, null, 2022);
        _reviews = Open();
    }

    private ReviewService Open() => new(new ReviewStore(_file, _clock), new RequestGate(_people), _library, _people, _clock, NullLogger<ReviewService>.Instance);

    private static T Ok<T>(RequestResult<T> result)
        where T : class
    {
        Assert.Null(result.Error);
        return result.Value!;
    }

    private static string? Error<T>(RequestResult<T> result)
        where T : class => result.Error?.Code;

    [Fact]
    public void A_member_rates_movies_series_and_seasons_they_can_see()
    {
        foreach (var item in new[] { Movie, Series, Season })
        {
            var saved = Ok(_reviews.Save(Mika, item, new ReviewInput(4, null)));
            Assert.Equal((Mika, "Mika", item, 4), (saved.UserId, saved.UserName, saved.ItemId, saved.Stars));
            Assert.Null(saved.Text);
        }

        Assert.Equal("not-rateable", Error(_reviews.Save(Mika, Episode, new ReviewInput(4, null))));
        Assert.Equal("not-found", Error(_reviews.Save(Mika, Guid.NewGuid(), new ReviewInput(4, null))));

        // One they can't see is as good as none: nothing says it exists.
        _library.Hidden.Add((Rin, Movie));
        Assert.Equal("not-found", Error(_reviews.Save(Rin, Movie, new ReviewInput(4, null))));
        Assert.Equal("not-found", Error(_reviews.ForItem(Rin, Movie, 0, 20)));
    }

    [Fact]
    public void Guests_API_keys_and_unknown_users_can_t()
    {
        Assert.Equal("guest-not-allowed", Error(_reviews.Save(Guest, Movie, new ReviewInput(4, null))));
        Assert.Equal("guest-not-allowed", Error(_reviews.ForItem(Guest, Movie, 0, 20)));
        Assert.Equal("guest-not-allowed", Error(_reviews.Status(Guest)));
        Assert.Equal("no-user", Error(_reviews.Save(Guid.Empty, Movie, new ReviewInput(4, null))));
        Assert.Equal("no-user", Error(_reviews.ForItem(Guid.NewGuid(), Movie, 0, 20)));
        Assert.Null(_file.Content);
    }

    [Theory]
    [InlineData(-1, null)]
    [InlineData(6, null)]
    [InlineData(3, "Too short.")]
    public void Stars_from_0_to_5_and_a_review_of_50_to_700_characters(int stars, string? text)
    {
        Assert.Equal("bad-review", Error(_reviews.Save(Mika, Movie, new ReviewInput(stars, text))));
        Assert.Equal("bad-review", Error(_reviews.Save(Mika, Movie, null)));
        Assert.Null(_file.Content);
    }

    [Fact]
    public void The_lengths_count_characters_not_code_units()
    {
        // 49 emoji are 98 UTF-16 code units but 49 characters: too short.
        var emoji = string.Concat(Enumerable.Repeat("🍞", ReviewRules.MinLength - 1));
        Assert.Equal("bad-review", Error(_reviews.Save(Mika, Movie, new ReviewInput(5, emoji))));
        Assert.Equal(5, Ok(_reviews.Save(Mika, Movie, new ReviewInput(5, emoji + "🍞"))).Stars);

        Assert.Equal(0, Ok(_reviews.Save(Rin, Movie, new ReviewInput(0, new string('b', ReviewRules.MaxLength)))).Stars);
        Assert.Equal("bad-review", Error(_reviews.Save(Admin, Movie, new ReviewInput(3, new string('c', ReviewRules.MaxLength + 1)))));
    }

    [Fact]
    public void A_review_keeps_its_lines_and_nothing_invisible()
    {
        var text = "  First line‮ here.\r\n\r\n\r\n\tSecond\u0007 line  \n" + Long + "\n\n";
        var saved = Ok(_reviews.Save(Mika, Movie, new ReviewInput(3, text)));
        Assert.Equal("First line here.\n\nSecond line\n" + Long, saved.Text);

        // Nothing but spaces and lines is no review: a rating alone.
        Assert.Null(Ok(_reviews.Save(Mika, Movie, new ReviewInput(3, " \n \r\n "))).Text);
    }

    [Fact]
    public void One_rating_each_changed_in_place_with_when_it_changed()
    {
        var first = Ok(_reviews.Save(Mika, Movie, new ReviewInput(2, null)));
        _clock.Advance(TimeSpan.FromHours(1));
        var second = Ok(_reviews.Save(Mika, Movie, new ReviewInput(5, Long)));
        Assert.Equal(first.Id, second.Id);
        Assert.Equal(first.Created, second.Created);
        Assert.Equal(_clock.Now, second.Edited);
        var item = Ok(_reviews.ForItem(Rin, Movie, 0, 20));
        Assert.Equal(1, item.Count);

        // The same again changes nothing, and isn't saved again.
        var writes = _file.Writes;
        _clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(second.Edited, Ok(_reviews.Save(Mika, Movie, new ReviewInput(5, Long))).Edited);
        Assert.Equal(writes, _file.Writes);
    }

    [Fact]
    public void Everyone_sees_the_average_the_count_and_the_reviews_newest_first()
    {
        Ok(_reviews.Save(Mika, Series, new ReviewInput(5, Long + " Mika")));
        _clock.Advance(TimeSpan.FromMinutes(1));
        Ok(_reviews.Save(Rin, Series, new ReviewInput(2, null)));
        _clock.Advance(TimeSpan.FromMinutes(1));
        Ok(_reviews.Save(Admin, Series, new ReviewInput(4, Long + " Admin")));

        var seen = Ok(_reviews.ForItem(Rin, Series, 0, 20));
        Assert.Equal(3.7, seen.Average);
        Assert.Equal(3, seen.Count);
        Assert.Equal(new[] { 0, 0, 1, 0, 1, 1 }, seen.Stars);
        Assert.Equal(2, seen.Mine!.Stars);
        Assert.Equal(new[] { "Admin", "Mika" }, seen.Reviews.Select(r => r.UserName));
        Assert.Equal(2, seen.TotalReviews);

        // Pages.
        Assert.Equal(new[] { "Mika" }, Ok(_reviews.ForItem(Rin, Series, 1, 1)).Reviews.Select(r => r.UserName));
        Assert.Equal("bad-page", Error(_reviews.ForItem(Rin, Series, 0, 51)));
        Assert.Equal("bad-page", Error(_reviews.ForItem(Rin, Series, -1, 20)));

        // Nobody rated the season yet.
        var empty = Ok(_reviews.ForItem(Rin, Season, 0, 20));
        Assert.Null(empty.Average);
        Assert.Equal(0, empty.Count);
        Assert.Null(empty.Mine);
    }

    [Fact]
    public void Ratings_of_someone_gone_count_no_more()
    {
        Ok(_reviews.Save(Mika, Movie, new ReviewInput(5, Long)));
        Ok(_reviews.Save(Rin, Movie, new ReviewInput(1, null)));
        _people.People.Remove(Mika);
        var seen = Ok(_reviews.ForItem(Rin, Movie, 0, 20));
        Assert.Equal((1.0, 1, 0), (seen.Average, seen.Count, seen.TotalReviews));
    }

    [Fact]
    public void A_member_deletes_their_own_an_administrator_anyone_s()
    {
        var mika = Ok(_reviews.Save(Mika, Movie, new ReviewInput(5, Long)));
        var rin = Ok(_reviews.Save(Rin, Movie, new ReviewInput(3, null)));

        Assert.Equal("not-admin", Error(_reviews.Delete(Rin, mika.Id)));
        Assert.Equal("guest-not-allowed", Error(_reviews.Delete(Guest, mika.Id)));
        Ok(_reviews.Delete(Admin, mika.Id));
        Assert.Equal("not-found", Error(_reviews.Delete(Admin, mika.Id)));

        Ok(_reviews.DeleteMine(Rin, Movie));
        // Already gone: deleted all the same.
        Ok(_reviews.DeleteMine(Rin, Movie));
        Assert.Equal(0, Ok(_reviews.ForItem(Admin, Movie, 0, 20)).Count);
        Assert.NotEqual(mika.Id, rin.Id);
    }

    [Fact]
    public void A_profile_shows_someone_s_reviews_of_what_the_viewer_can_see()
    {
        Ok(_reviews.Save(Mika, Movie, new ReviewInput(5, Long + " movie")));
        _clock.Advance(TimeSpan.FromMinutes(1));
        Ok(_reviews.Save(Mika, Season, new ReviewInput(4, Long + " season")));
        _clock.Advance(TimeSpan.FromMinutes(1));
        Ok(_reviews.Save(Mika, Series, new ReviewInput(1, null)));

        var all = Ok(_reviews.ByUser(Rin, Mika, 0, 20));
        Assert.Equal(new[] { Season, Movie }, all.Reviews.Select(r => r.Item.Id));
        Assert.Equal("Bocchi", all.Reviews[0].Item.SeriesName);
        Assert.Equal(2, all.Total);
        Assert.Equal(2, _reviews.Written(Mika));

        _library.Hidden.Add((Rin, Movie));
        Assert.Equal(new[] { Season }, Ok(_reviews.ByUser(Rin, Mika, 0, 20)).Reviews.Select(r => r.Item.Id));
        Assert.Equal("not-found", Error(_reviews.ByUser(Rin, Guid.NewGuid(), 0, 20)));
        Assert.Equal("guest-not-allowed", Error(_reviews.ByUser(Guest, Mika, 0, 20)));
    }

    [Fact]
    public void A_file_that_can_t_be_read_is_never_written_over()
    {
        _file.Text = "{ not json";
        var reviews = Open();
        Assert.Equal("store-unavailable", Error(reviews.Save(Mika, Movie, new ReviewInput(5, null))));
        Assert.Equal("store-unavailable", Error(reviews.ForItem(Mika, Movie, 0, 20)));
        Assert.Null(reviews.Written(Mika));
        Assert.Equal("{ not json", _file.Text);
    }

    [Fact]
    public void Kept_as_written_and_read_back()
    {
        var saved = Ok(_reviews.Save(Mika, Movie, new ReviewInput(4, Long)));
        var again = Ok(Open().ForItem(Rin, Movie, 0, 20));
        Assert.Equal(saved.Id, again.Reviews.Single().Id);
        using var json = JsonDocument.Parse(_file.Text);
        Assert.Equal(ReviewStore.Version, json.RootElement.GetProperty("Version").GetInt32());
    }

    [Theory]
    [InlineData("bad-review", 400)]
    [InlineData("not-rateable", 422)]
    public void Refusals_have_their_status(string code, int status) =>
        Assert.Equal(status, RequestControllerBase.StatusOf(new RequestError(code)));
}
