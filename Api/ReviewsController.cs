// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using Jellyfin.Plugin.KasuVideoCompanion.Community;
using Jellyfin.Plugin.KasuVideoCompanion.Requests;
using MediaBrowser.Controller.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.KasuVideoCompanion.Api;

/// <summary>
/// Ratings and reviews of movies, series and seasons, kept on this server alone: members rate
/// what they can see and read everyone's; administrators delete any. Guests are refused by the
/// guard and by the rules. Refusals answer <c>{"Error": code}</c>.
/// </summary>
[ApiController]
[Route("KasuVideo/Reviews")]
public class ReviewsController : RequestControllerBase
{
    private readonly ReviewService _reviews;

    /// <summary>Creates the controller.</summary>
    /// <param name="reviews">The ratings.</param>
    /// <param name="gate">Who may do what.</param>
    /// <param name="limiter">How often.</param>
    /// <param name="auth">Who is asking.</param>
    public ReviewsController(ReviewService reviews, RequestGate gate, UserLimiter limiter, IAuthorizationContext auth)
        : base(gate, limiter, auth) => _reviews = reviews;

    /// <summary>For members: what ratings allow (the stars, the review's length).</summary>
    /// <returns>The status.</returns>
    [HttpGet("Status")]
    [Authorize]
    public async Task<ActionResult<ReviewStatus>> Status()
    {
        var caller = await CallerAsync().ConfigureAwait(false);
        return Wait(caller, "review-status", 60) is { } refusal ? refusal : Answer(_reviews.Status(caller));
    }

    /// <summary>For members: an item's ratings and a page of its reviews, newest first.</summary>
    /// <param name="itemId">A movie, series or season they can see.</param>
    /// <param name="startIndex">Where the page starts.</param>
    /// <param name="limit">How long it is (1 to 50).</param>
    /// <returns>The ratings, or why not.</returns>
    [HttpGet("Items/{itemId:guid}")]
    [Authorize]
    public async Task<ActionResult<ItemReviews>> ForItem([FromRoute] Guid itemId, [FromQuery] int startIndex = 0, [FromQuery] int limit = 20)
    {
        var caller = await CallerAsync().ConfigureAwait(false);
        return Wait(caller, "reviews", 120) is { } refusal ? refusal : Answer(_reviews.ForItem(caller, itemId, startIndex, limit));
    }

    /// <summary>For members: rates an item, or changes their rating: <c>{"Stars": 0-5, "Text": null or 50-700 characters}</c>.</summary>
    /// <param name="itemId">A movie, series or season they can see.</param>
    /// <param name="input">The stars and the review.</param>
    /// <returns>Their rating as saved, or why not.</returns>
    [HttpPut("Items/{itemId:guid}/Mine")]
    [Authorize]
    public async Task<ActionResult<ReviewView>> Save([FromRoute] Guid itemId, [FromBody] ReviewInput input)
    {
        var caller = await CallerAsync().ConfigureAwait(false);
        return Wait(caller, "review-save", 20) is { } refusal ? refusal : Answer(_reviews.Save(caller, itemId, input));
    }

    /// <summary>For members: deletes their rating of an item.</summary>
    /// <param name="itemId">The item.</param>
    /// <returns>Nothing, or why not.</returns>
    [HttpDelete("Items/{itemId:guid}/Mine")]
    [Authorize]
    public async Task<ActionResult> DeleteMine([FromRoute] Guid itemId)
    {
        var caller = await CallerAsync().ConfigureAwait(false);
        if (Wait(caller, "review-delete", 20) is { } refusal)
        {
            return refusal;
        }

        return _reviews.DeleteMine(caller, itemId) is { Error: { } error } ? Refuse(error) : NoContent();
    }

    /// <summary>For administrators: deletes anyone's rating.</summary>
    /// <param name="reviewId">The rating.</param>
    /// <returns>Nothing, or why not.</returns>
    [HttpDelete("{reviewId:guid}")]
    [Authorize]
    public async Task<ActionResult> Delete([FromRoute] Guid reviewId)
    {
        var caller = await CallerAsync().ConfigureAwait(false);
        if (AdminWait(caller, "review-moderate", 30) is { } refusal)
        {
            return refusal;
        }

        return _reviews.Delete(caller, reviewId) is { Error: { } error } ? Refuse(error) : NoContent();
    }
}
