// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using System.Reflection;
using System.Text.Json;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.KasuVideoCompanion.Api;
using Jellyfin.Plugin.KasuVideoCompanion.Community;
using Jellyfin.Plugin.KasuVideoCompanion.Requests;
using MediaBrowser.Controller.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.KasuVideoCompanion.Tests;

/// <summary>The users and their lists, in memory.</summary>
public sealed class FakeProfileLibrary : IProfileLibrary
{
    public Dictionary<Guid, ProfilePerson> People { get; } = [];

    public Dictionary<Guid, ProfileLists> Lists { get; } = [];

    public int ListReads { get; private set; }

    public ProfilePerson? Person(Guid userId) => People.GetValueOrDefault(userId);

    IReadOnlyList<ProfilePerson> IProfileLibrary.People() => People.Values.ToArray();

    ProfileLists? IProfileLibrary.Lists(Guid ownerId)
    {
        ListReads++;
        return People.ContainsKey(ownerId) ? Lists.GetValueOrDefault(ownerId) ?? new ProfileLists([], [], []) : null;
    }
}

/// <summary>Profiles: who sees what, private lists, Want to watch, the card guests see, and finding members.</summary>
public sealed class ProfileServiceTests
{
    private static readonly Guid Mika = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Rin = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Admin = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Guest = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid Off = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid Movie = Guid.NewGuid();
    private static readonly Guid Series = Guid.NewGuid();
    private static readonly Guid Other = Guid.NewGuid();
    private static readonly Guid Season = Guid.NewGuid();
    private static readonly Guid Secret = Guid.NewGuid();

    private readonly FakeClock _clock = new();
    private readonly FakeRequestFile _file = new();
    private readonly FakeRequestPeople _people = new();
    private readonly FakeCommunityLibrary _library = new();
    private readonly FakeProfileLibrary _profiles = new();
    private readonly FakeRequestFile _reviewFile = new();
    private readonly FakeBackgroundFiles _backgrounds = new();
    private readonly ProfileService _service;
    private ReviewService _reviews = null!;

    public ProfileServiceTests()
    {
        foreach (var (id, name, admin, guest, off) in new[]
        {
            (Mika, "Mika", false, false, false), (Rin, "Rin", false, false, false), (Admin, "Admin", true, false, false),
            (Guest, "Mika-guest", false, true, false), (Off, "Mikan", false, false, true),
        })
        {
            _people.People[id] = new RequestPerson(admin, guest, off) { Name = name };
            _profiles.People[id] = new ProfilePerson(id, name, name == "Mika" ? "tag1" : null, guest, off);
        }

        _library.Items[Movie] = new CommunityItem(Movie, CommunityKind.Movie, "Elf", null, null, null, 2003);
        _library.Items[Series] = new CommunityItem(Series, CommunityKind.Series, "Bocchi", null, null, null, 2022);
        _library.Items[Other] = new CommunityItem(Other, CommunityKind.Series, "Kaguya", null, null, null, 2019);
        _library.Items[Season] = new CommunityItem(Season, CommunityKind.Season, "Season 1", "Bocchi", Series, 1, 2022);
        _library.Items[Secret] = new CommunityItem(Secret, CommunityKind.Movie, "Adults only", null, null, null, 2020);
        _library.Hidden.Add((Rin, Secret));
        _profiles.Lists[Mika] = new ProfileLists(
            [_library.Items[Movie], _library.Items[Series], _library.Items[Secret]],
            [_library.Items[Other]],
            [_library.Items[Series], _library.Items[Secret]]);
        _service = Open();
    }

    /// <summary>The services as the plugin makes them: one profile store, read by ratings too.</summary>
    private ProfileService Open()
    {
        var store = new ProfileStore(_file, _clock);
        _reviews = new ReviewService(new ReviewStore(_reviewFile, _clock), new ReviewReportStore(new FakeRequestFile(), _clock), store, new RequestGate(_people), _library, _people, _clock, NullLogger<ReviewService>.Instance);
        return new(store, new RequestGate(_people), _library, _profiles, _reviews, _backgrounds, _clock, NullLogger<ProfileService>.Instance);
    }

    private static T Ok<T>(RequestResult<T> result)
        where T : class
    {
        Assert.Null(result.Error);
        return result.Value!;
    }

    private static string? Error<T>(RequestResult<T> result)
        where T : class => result.Error?.Code;

    [Fact]
    public void A_member_sees_their_own_profile_whole()
    {
        var me = Ok(_service.View(Mika, Mika));
        Assert.True(me.IsMe);
        Assert.Equal(("Mika", "tag1"), (me.UserName, me.ImageTag));
        Assert.Equal(new ProfileCounts(3, 1, 0, 2, 0, 1), me.Counts);
    }

    [Fact]
    public void Another_member_sees_only_what_they_can_see()
    {
        var seen = Ok(_service.View(Rin, Mika));
        Assert.False(seen.IsMe);
        Assert.Equal(new ProfileCounts(2, 1, 0, 1, 0, 1), seen.Counts);
        var watched = Ok(_service.Items(Rin, Mika, ProfileList.Watched, 0, 50));
        Assert.Equal([Movie, Series], watched.Items.Select(i => i.Id));
        Assert.Equal(2, watched.Total);
    }

    [Fact]
    public void Lists_come_a_page_at_a_time()
    {
        var page = Ok(_service.Items(Mika, Mika, ProfileList.Watched, 1, 1));
        Assert.Equal([Series], page.Items.Select(i => i.Id));
        Assert.Equal(3, page.Total);
        Assert.Equal("bad-page", Error(_service.Items(Mika, Mika, ProfileList.Watched, 0, 51)));
        Assert.Equal("bad-page", Error(_service.Items(Mika, Mika, ProfileList.Watched, -1, 5)));
    }

    [Fact]
    public void Private_lists_are_for_their_owner_alone()
    {
        Ok(_service.Save(Mika, new ProfileInput("Hi!", null, true)));
        var seen = Ok(_service.View(Rin, Mika));
        Assert.True(seen.Private);
        Assert.Equal("Hi!", seen.About);
        Assert.Equal(new ProfileCounts(null, null, null, null, null, null), seen.Counts);
        Assert.Equal("private-profile", Error(_service.Items(Rin, Mika, ProfileList.Favorites, 0, 10)));
        Assert.Equal("private-profile", Error(_service.Items(Admin, Mika, ProfileList.WantToWatch, 0, 10)));
        Assert.Equal(new ProfileCard(Mika, "Mika", "tag1", null, null), Ok(_service.Card(Rin, Mika)));

        // Their reviews are anonymous (the owner, 2026-12-14): neither listed nor counted under their name.
        Assert.Equal("private-profile", Error(_service.Reviews(Rin, Mika, 0, 10)));
        Assert.Null(Ok(_service.Card(Guest, Mika)).ReviewsWritten);

        // Their own: everything still.
        Assert.Equal(3, Ok(_service.Items(Mika, Mika, ProfileList.Watched, 0, 10)).Total);
        Assert.Equal(new ProfileCard(Mika, "Mika", "tag1", 1, 0), Ok(_service.Card(Mika, Mika)));
        Assert.Equal(0, Ok(_service.View(Mika, Mika)).Counts.Reviews);
        Assert.Empty(Ok(_service.Reviews(Mika, Mika, 0, 10)).Reviews);
    }

    [Fact]
    public void A_guest_sees_a_members_card_but_nothing_else()
    {
        var card = Ok(_service.Card(Guest, Mika));
        Assert.Equal(new ProfileCard(Mika, "Mika", "tag1", 1, 0), card);
        Assert.Equal("guest-not-allowed", Error(_service.View(Guest, Mika)));
        Assert.Equal("guest-not-allowed", Error(_service.Items(Guest, Mika, ProfileList.Watched, 0, 10)));
        Assert.Equal("guest-not-allowed", Error(_service.Reviews(Guest, Mika, 0, 10)));
        Assert.Equal("guest-not-allowed", Error(_service.Want(Guest, Movie)));
        Assert.Equal("guest-not-allowed", Error(_service.Find(Guest, "Mi")));
        Assert.Equal("guest-not-allowed", Error(_service.Save(Guest, new ProfileInput(null, null, false))));
    }

    [Fact]
    public void Guests_and_disabled_accounts_have_no_profile()
    {
        foreach (var who in new[] { Guest, Off, Guid.NewGuid() })
        {
            Assert.Equal("not-found", Error(_service.View(Mika, who)));
            Assert.Equal("not-found", Error(_service.Card(Mika, who)));
            Assert.Equal("not-found", Error(_service.Items(Mika, who, ProfileList.Watched, 0, 10)));
            Assert.Equal("not-found", Error(_service.Reviews(Mika, who, 0, 10)));
        }

        Assert.Equal("no-user", Error(_service.Card(Off, Mika)));
        Assert.Equal("no-user", Error(_service.Card(Guid.Empty, Mika)));
    }

    [Fact]
    public void The_card_counts_written_reviews()
    {
        Ok(_reviews.Save(Mika, Movie, new ReviewInput(5, new string('a', ReviewRules.MinLength))));
        Ok(_reviews.Save(Mika, Series, new ReviewInput(3, null)));
        Assert.Equal(1, Ok(_service.Card(Guest, Mika)).ReviewsWritten);
        Assert.Equal(1, Ok(_service.View(Rin, Mika)).Counts.Reviews);
        Assert.Single(Ok(_service.Reviews(Rin, Mika, 0, 10)).Reviews);
    }

    [Fact]
    public void About_and_background_follow_the_rules()
    {
        var saved = Ok(_service.Save(Mika, new ProfileInput("  Line one  \n\n\n  Line   two ", Series, false)));
        Assert.Equal("Line one\n\nLine two", saved.About);
        Assert.Equal(Series, saved.Background?.Id);

        Assert.Equal("bad-profile", Error(_service.Save(Mika, new ProfileInput(new string('a', ProfileRules.MaxAbout + 1), null, false))));
        Assert.Equal("bad-profile", Error(_service.Save(Mika, new ProfileInput(null, Season, false))));
        Assert.Equal("bad-profile", Error(_service.Save(Rin, new ProfileInput(null, Secret, false))));
        Assert.Equal("bad-profile", Error(_service.Save(Mika, new ProfileInput(null, Guid.NewGuid(), false))));
        Assert.Equal("bad-profile", Error(_service.Save(Mika, null)));
        Ok(_service.Save(Mika, new ProfileInput(string.Concat(Enumerable.Repeat("🍞", ProfileRules.MaxAbout)), null, false)));

        // Nothing in it: none.
        var cleared = Ok(_service.Save(Mika, new ProfileInput("   ", Guid.Empty, false)));
        Assert.Null(cleared.About);
        Assert.Null(cleared.Background);
    }

    [Fact]
    public void A_background_they_cannot_see_is_not_shown_to_them()
    {
        Ok(_service.Save(Mika, new ProfileInput(null, Secret, false)));
        Assert.Equal(Secret, Ok(_service.View(Mika, Mika)).Background?.Id);
        Assert.Null(Ok(_service.View(Rin, Mika)).Background);
    }

    [Fact]
    public void Want_to_watch_keeps_movies_and_series_newest_first()
    {
        Assert.False(Ok(_service.Wanted(Mika, Movie)).Listed);
        Assert.True(Ok(_service.Want(Mika, Movie)).Listed);
        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(Ok(_service.Want(Mika, Series)).Listed);
        Assert.True(Ok(_service.Want(Mika, Movie)).Listed);
        Assert.True(Ok(_service.Wanted(Mika, Movie)).Listed);
        Assert.Equal([Series, Movie], Ok(_service.Items(Rin, Mika, ProfileList.WantToWatch, 0, 10)).Items.Select(i => i.Id));

        Assert.Equal("not-rateable", Error(_service.Want(Mika, Season)));
        Assert.Equal("not-found", Error(_service.Want(Rin, Secret)));
        Assert.Equal("not-found", Error(_service.Want(Mika, Guid.NewGuid())));

        Assert.False(Ok(_service.Unwant(Mika, Movie)).Listed);
        Assert.False(Ok(_service.Unwant(Mika, Movie)).Listed);
        Assert.Equal([Series], Ok(_service.Items(Mika, Mika, ProfileList.WantToWatch, 0, 10)).Items.Select(i => i.Id));

        // Kept across a restart.
        Assert.Equal([Series], Ok(Open().Items(Mika, Mika, ProfileList.WantToWatch, 0, 10)).Items.Select(i => i.Id));
    }

    [Fact]
    public void Want_to_watch_has_a_limit()
    {
        for (var i = 0; i < ProfileRules.MaxWantToWatch; i++)
        {
            var id = Guid.NewGuid();
            _library.Items[id] = new CommunityItem(id, CommunityKind.Movie, $"Movie {i}", null, null, null, null);
            Ok(_service.Want(Rin, id));
        }

        Assert.Equal("list-full", Error(_service.Want(Rin, Movie)));
        Assert.False(Ok(_service.Wanted(Rin, Movie)).Listed);
    }

    [Fact]
    public void Members_are_found_by_name_the_closest_first()
    {
        var found = Ok(_service.Find(Rin, "mika"));
        Assert.Equal(["Mika"], found.Users.Select(u => u.UserName));
        Assert.Equal(["Admin", "Mika", "Rin"], Ok(_service.Find(Rin, "i")).Users.Select(u => u.UserName).Order());
        Assert.Equal(["Mika", "Admin"], Ok(_service.Find(Rin, "mi")).Users.Select(u => u.UserName));
        Assert.Empty(Ok(_service.Find(Rin, "zzz")).Users);
        Assert.Equal("bad-query", Error(_service.Find(Rin, "   ")));
        Assert.Equal("bad-query", Error(_service.Find(Rin, null)));
    }

    [Fact]
    public void Lists_are_worked_out_once_a_minute_at_most()
    {
        Ok(_service.View(Mika, Mika));
        Ok(_service.Items(Rin, Mika, ProfileList.Watched, 0, 10));
        Ok(_service.Card(Guest, Mika));
        Assert.Equal(1, _profiles.ListReads);
        _clock.Advance(ProfileService.ListsFresh);
        Ok(_service.Card(Guest, Mika));
        Assert.Equal(2, _profiles.ListReads);
    }

    [Fact]
    public void A_store_that_cannot_be_read_says_so()
    {
        _file.ReadFails = new IOException("disk");
        Assert.Equal("store-unavailable", Error(_service.View(Mika, Mika)));
        Assert.Equal("store-unavailable", Error(_service.Want(Mika, Movie)));
    }

    [Fact]
    public void Series_are_watched_when_every_regular_episode_is_played()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid(), d = Guid.NewGuid();
        Guid a1 = Guid.NewGuid(), a2 = Guid.NewGuid(), aSpecial = Guid.NewGuid();
        Guid b1 = Guid.NewGuid(), b2 = Guid.NewGuid();
        Guid c1 = Guid.NewGuid();
        Guid dSpecial = Guid.NewGuid();
        var episodes = new[]
        {
            new EpisodeMark(a, a1, false), new EpisodeMark(a, a2, false), new EpisodeMark(a, aSpecial, true),
            new EpisodeMark(b, b1, false), new EpisodeMark(b, b2, false),
            new EpisodeMark(c, c1, false),
            new EpisodeMark(d, dSpecial, true),
        };
        var (watched, watching) = SeriesProgress.Sort(episodes, new HashSet<Guid> { a1, a2, b1, dSpecial });
        Assert.Equal(new[] { a, d }.Order(), watched.Order());
        Assert.Equal([b], watching);
        Assert.DoesNotContain(c, watched.Concat(watching));
    }

    // --- A picture of their own as the background ----------------------------------
    [Fact]
    public void A_picture_of_their_own_becomes_the_background_in_place_of_the_movie()
    {
        Ok(_service.Save(Mika, new ProfileInput(null, Movie, false)));
        var picture = TestPictures.Png(1600, 900);
        var view = Ok(_service.Upload(Mika, picture));
        Assert.Null(view.Background);
        Assert.True(BackgroundImage.ValidTag(view.BackgroundImage));
        Assert.Equal(picture, _backgrounds.Files[view.BackgroundImage!]);

        var served = Ok(_service.Background(Rin, Mika, view.BackgroundImage));
        Assert.Equal(("image/png", view.BackgroundImage), (served.ContentType, served.Tag));
        Assert.Equal(picture, served.Content);
        Assert.Equal(view.BackgroundImage, Ok(_service.View(Rin, Mika)).BackgroundImage);
    }

    [Fact]
    public void A_new_picture_replaces_the_old_one_whose_tag_is_then_not_found()
    {
        var first = Ok(_service.Upload(Mika, TestPictures.Jpeg(800, 600))).BackgroundImage!;
        var second = Ok(_service.Upload(Mika, TestPictures.Webp("VP8X", 1200, 800))).BackgroundImage!;
        Assert.NotEqual(first, second);
        Assert.Equal([first], _backgrounds.Deleted);
        Assert.Equal([second], _backgrounds.Files.Keys);
        Assert.Equal("not-found", Error(_service.Background(Rin, Mika, first)));
        Assert.Equal("image/webp", Ok(_service.Background(Rin, Mika, null)).ContentType);
    }

    [Fact]
    public void Saving_keeps_the_picture_unless_a_movie_or_none_is_picked()
    {
        var tag = Ok(_service.Upload(Mika, TestPictures.Png(100, 100))).BackgroundImage!;

        // An app that doesn't know of pictures leaves it.
        Assert.Equal(tag, Ok(_service.Save(Mika, new ProfileInput("Hi!", null, false))).BackgroundImage);
        Assert.Empty(_backgrounds.Deleted);

        var movie = Ok(_service.Save(Mika, new ProfileInput("Hi!", Series, false)));
        Assert.Null(movie.BackgroundImage);
        Assert.Equal(Series, movie.Background?.Id);
        Assert.Equal([tag], _backgrounds.Deleted);
        Assert.Equal("not-found", Error(_service.Background(Rin, Mika, null)));

        var other = Ok(_service.Upload(Mika, TestPictures.Png(100, 100))).BackgroundImage!;
        var none = Ok(_service.Save(Mika, new ProfileInput("Hi!", null, false, KeepUpload: false)));
        Assert.Null(none.BackgroundImage);
        Assert.Null(none.Background);
        Assert.Equal([tag, other], _backgrounds.Deleted);
        Assert.Empty(_backgrounds.Files);
    }

    [Fact]
    public void Only_a_picture_the_rules_allow_is_kept()
    {
        var html = "<!DOCTYPE html><script>alert(1)</script>"u8.ToArray();
        Assert.Equal("bad-image", Error(_service.Upload(Mika, html)));
        Assert.Equal("bad-image", Error(_service.Upload(Mika, [])));
        Assert.Equal("bad-image", Error(_service.Upload(Mika, null)));
        Assert.Equal("bad-image", Error(_service.Upload(Mika, TestPictures.Png(9000, 100))));
        Assert.Equal("bad-image", Error(_service.Upload(Mika, TestPictures.Png(8000, 8000))));
        Assert.Equal("image-too-large", Error(_service.Upload(Mika, TestPictures.Png(100, 100, BackgroundImage.MaxBytes + 1))));
        Assert.Equal("guest-not-allowed", Error(_service.Upload(Guest, TestPictures.Png(100, 100))));
        Assert.Empty(_backgrounds.Files);
        Assert.Null(_file.Content);
    }

    [Fact]
    public void A_private_profile_still_shows_its_picture_to_members_only()
    {
        var tag = Ok(_service.Upload(Mika, TestPictures.Png(100, 100))).BackgroundImage!;
        Ok(_service.Save(Mika, new ProfileInput(null, null, true)));
        Assert.Equal(tag, Ok(_service.Background(Rin, Mika, tag)).Tag);
        Assert.Equal("guest-not-allowed", Error(_service.Background(Guest, Mika, tag)));
        Assert.Equal("not-found", Error(_service.Background(Rin, Rin, null)));
        Assert.Equal("not-found", Error(_service.Background(Rin, Guid.NewGuid(), null)));
    }

    [Fact]
    public void A_picture_that_cannot_be_kept_changes_nothing()
    {
        _backgrounds.Fails = new IOException("disk");
        Assert.Equal("store-unavailable", Error(_service.Upload(Mika, TestPictures.Png(100, 100))));
        Assert.Null(_file.Content);
        _backgrounds.Fails = null;

        // The profile can't be saved: the picture just kept goes again.
        _file.WriteFails = new IOException("disk");
        Assert.Equal("store-unavailable", Error(_service.Upload(Mika, TestPictures.Png(100, 100))));
        Assert.Empty(_backgrounds.Files);
        Assert.Single(_backgrounds.Deleted);
    }

    [Fact]
    public void A_picture_whose_file_is_gone_or_unreadable_is_not_served()
    {
        var tag = Ok(_service.Upload(Mika, TestPictures.Png(100, 100))).BackgroundImage!;
        _backgrounds.Fails = new IOException("disk");
        Assert.Equal("store-unavailable", Error(_service.Background(Rin, Mika, tag)));
        _backgrounds.Fails = null;
        _backgrounds.Files[tag] = "not a picture"u8.ToArray();
        Assert.Equal("not-found", Error(_service.Background(Rin, Mika, tag)));
        _backgrounds.Files.Remove(tag);
        Assert.Equal("not-found", Error(_service.Background(Rin, Mika, tag)));
    }

    [Fact]
    public void A_profiles_file_naming_any_other_file_is_not_read()
    {
        _file.Text = "{\"Version\":1,\"Content\":[{\"UserId\":\"" + Mika + "\",\"About\":null,\"BackgroundItemId\":null,\"Private\":false,\"WantToWatch\":[],\"Upload\":\"../profiles.json\"}]}";
        Assert.Equal("store-unavailable", Error(_service.Background(Rin, Mika, null)));
    }

    [Fact]
    public void Private_left_out_stays_as_it_was()
    {
        Ok(_reviews.Save(Mika, Series, new ReviewInput(4, new string('a', ReviewRules.MinLength))));
        Assert.True(Ok(_service.Save(Mika, new ProfileInput("Hi", null, true))).Private);

        // An app that sends only the About (JSON without "Private") keeps the profile private,
        // and the review anonymous.
        var sent = JsonSerializer.Deserialize<ProfileInput>("{\"About\":\"Hello\"}", new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Null(sent.Private);
        var saved = Ok(_service.Save(Mika, sent));
        Assert.Equal(("Hello", true), (saved.About, saved.Private));
        Assert.True(Ok(_reviews.ForItem(Rin, Series, 0, 10)).Reviews.Single().Anonymous);

        Assert.False(Ok(_service.Save(Mika, new ProfileInput("Hello", null, false))).Private);
        Assert.False(Ok(_service.Save(Mika, new ProfileInput("Hello", null))).Private);
        Assert.False(Ok(_reviews.ForItem(Rin, Series, 0, 10)).Reviews.Single().Anonymous);
    }

    [Fact]
    public void An_about_sent_far_over_the_longest_is_refused_before_it_is_cleaned()
    {
        var lines = new string('\n', ProfileRules.MaxAbout * ReviewRules.SentFactor);
        Assert.Null(Ok(_service.Save(Mika, new ProfileInput(lines, null))).About);
        Assert.Equal("bad-profile", Error(_service.Save(Mika, new ProfileInput(lines + "\n", null))));
        Assert.Equal("bad-profile", Error(_service.Save(Mika, new ProfileInput(new string('\n', 3_000_000), null))));
    }

    [Fact]
    public async Task Guests_cards_are_counted_too()
    {
        var limiter = new UserLimiter(_clock);
        ProfilesController Routes(Guid who) => new(_service, new RequestGate(_people), limiter, new As(who)) { ControllerContext = new() { HttpContext = new DefaultHttpContext() } };
        foreach (var who in new[] { Guest, Rin })
        {
            for (var i = 0; i < 60; i++)
            {
                Assert.NotNull((await Routes(who).Card(Mika)).Value);
            }

            var routes = Routes(who);
            var refusal = Assert.IsAssignableFrom<ObjectResult>((await routes.Card(Mika)).Result);
            Assert.Equal(429, refusal.StatusCode);
            Assert.True(routes.Response.Headers.ContainsKey("Retry-After"));
        }

        // Each counts for themselves.
        Assert.NotNull((await Routes(Admin).Card(Mika)).Value);
    }

    [Theory]
    [InlineData(typeof(ReviewsController), nameof(ReviewsController.Save))]
    [InlineData(typeof(ReviewsController), nameof(ReviewsController.Report))]
    [InlineData(typeof(ProfilesController), nameof(ProfilesController.Save))]
    public void Routes_that_take_a_few_lines_take_at_most_64_KB(Type controller, string action)
    {
        var method = controller.GetMethod(action)!;
        Assert.Equal(64 * 1024, method.GetCustomAttributes().OfType<IRequestSizeLimitMetadata>().Single().MaxRequestBodySize);
        Assert.NotNull(method.GetCustomAttribute<BodyTooLargeAttribute>());
    }

    [Fact]
    public void A_body_over_the_limit_is_refused_as_413_too_large_and_nothing_else_is_caught()
    {
        ExceptionContext Thrown(Exception e) =>
            new(new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor()), []) { Exception = e };

        var tooLarge = Thrown(new BadHttpRequestException("Request body too large.", StatusCodes.Status413PayloadTooLarge));
        new BodyTooLargeAttribute().OnException(tooLarge);
        var refusal = Assert.IsType<ObjectResult>(tooLarge.Result);
        Assert.Equal((413, "too-large"), (refusal.StatusCode, refusal.Value?.GetType().GetProperty("Error")?.GetValue(refusal.Value) as string));
        Assert.True(tooLarge.ExceptionHandled);

        foreach (var other in new Exception[] { new BadHttpRequestException("Bad chunk.", StatusCodes.Status400BadRequest), new IOException("disk") })
        {
            var context = Thrown(other);
            new BodyTooLargeAttribute().OnException(context);
            Assert.Null(context.Result);
            Assert.False(context.ExceptionHandled);
        }
    }

    /// <summary>Jellyfin's sign-in, as the routes read it.</summary>
    private sealed class As(Guid who) : IAuthorizationContext
    {
        public Task<AuthorizationInfo> GetAuthorizationInfo(HttpContext requestContext) => Task.FromResult(Info());

        public Task<AuthorizationInfo> GetAuthorizationInfo(HttpRequest requestContext) => Task.FromResult(Info());

        private AuthorizationInfo Info() => new() { User = new User("someone", "provider", "reset") { Id = who } };
    }
}
