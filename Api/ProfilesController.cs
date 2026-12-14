// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using Jellyfin.Plugin.KasuVideoCompanion.Community;
using Jellyfin.Plugin.KasuVideoCompanion.Requests;
using MediaBrowser.Controller.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.KasuVideoCompanion.Api;

/// <summary>
/// Members' profiles: what they've watched, are watching, want to watch and like, their reviews,
/// their About me and background. Members see each other's; a guest only a member's card (the
/// one route the guard lets them reach here). Refusals answer <c>{"Error": code}</c>.
/// </summary>
[ApiController]
[Route("KasuVideo/Profiles")]
public class ProfilesController : RequestControllerBase
{
    private readonly ProfileService _profiles;

    /// <summary>Creates the controller.</summary>
    /// <param name="profiles">The profiles.</param>
    /// <param name="gate">Who may do what.</param>
    /// <param name="limiter">How often.</param>
    /// <param name="auth">Who is asking.</param>
    public ProfilesController(ProfileService profiles, RequestGate gate, UserLimiter limiter, IAuthorizationContext auth)
        : base(gate, limiter, auth) => _profiles = profiles;

    /// <summary>For members: what profiles allow.</summary>
    /// <returns>The status.</returns>
    [HttpGet("Status")]
    [Authorize]
    public async Task<ActionResult<ProfileStatus>> Status()
    {
        var caller = await CallerAsync().ConfigureAwait(false);
        return Wait(caller, "profile-status", 60) is { } refusal ? refusal : Answer(_profiles.Status(caller));
    }

    /// <summary>For members: members whose name holds <paramref name="name"/>.</summary>
    /// <param name="name">Part of a name.</param>
    /// <returns>The members, or why not.</returns>
    [HttpGet]
    [Authorize]
    public async Task<ActionResult<ProfileMatches>> Find([FromQuery] string? name)
    {
        var caller = await CallerAsync().ConfigureAwait(false);
        return Wait(caller, "profile-find", 60) is { } refusal ? refusal : Answer(_profiles.Find(caller, name));
    }

    /// <summary>For anyone signed in, guests too: a member's card (their name, picture, series watched and reviews written).</summary>
    /// <param name="userId">The member.</param>
    /// <returns>The card, or why not.</returns>
    [HttpGet("{userId:guid}/Card")]
    [Authorize]
    public async Task<ActionResult<ProfileCard>> Card([FromRoute] Guid userId)
    {
        var caller = await CallerAsync().ConfigureAwait(false);

        // Guests aren't counted by the members' limiter; the guard confines them otherwise.
        return Wait(caller, "profile-card", 60) is { } refusal ? refusal : Answer(_profiles.Card(caller, userId));
    }

    /// <summary>For members: a member's profile.</summary>
    /// <param name="userId">The member.</param>
    /// <returns>The profile, or why not.</returns>
    [HttpGet("{userId:guid}")]
    [Authorize]
    public async Task<ActionResult<ProfileView>> View([FromRoute] Guid userId)
    {
        var caller = await CallerAsync().ConfigureAwait(false);
        return Wait(caller, "profile", 60) is { } refusal ? refusal : Answer(_profiles.View(caller, userId));
    }

    /// <summary>For members: a page of one of a member's lists: <c>watched</c>, <c>watching</c>, <c>wantToWatch</c> or <c>favorites</c>.</summary>
    /// <param name="userId">The member.</param>
    /// <param name="list">Which list.</param>
    /// <param name="startIndex">Where the page starts.</param>
    /// <param name="limit">How long it is (1 to 50).</param>
    /// <returns>The page, or why not.</returns>
    [HttpGet("{userId:guid}/Items")]
    [Authorize]
    public async Task<ActionResult<ProfileItemPage>> Items([FromRoute] Guid userId, [FromQuery] string? list, [FromQuery] int startIndex = 0, [FromQuery] int limit = 24)
    {
        var caller = await CallerAsync().ConfigureAwait(false);
        if (Wait(caller, "profile-items", 120) is { } refusal)
        {
            return refusal;
        }

        return Enum.TryParse<ProfileList>(list, ignoreCase: true, out var which) && Enum.IsDefined(which)
            ? Answer(_profiles.Items(caller, userId, which, startIndex, limit))
            : Refuse(RequestError.BadQuery);
    }

    /// <summary>For members: a page of a member's reviews, newest first.</summary>
    /// <param name="userId">The member.</param>
    /// <param name="startIndex">Where the page starts.</param>
    /// <param name="limit">How long it is (1 to 50).</param>
    /// <returns>The page, or why not.</returns>
    [HttpGet("{userId:guid}/Reviews")]
    [Authorize]
    public async Task<ActionResult<ReviewPage>> Reviews([FromRoute] Guid userId, [FromQuery] int startIndex = 0, [FromQuery] int limit = 20)
    {
        var caller = await CallerAsync().ConfigureAwait(false);
        return Wait(caller, "profile-reviews", 120) is { } refusal ? refusal : Answer(_profiles.Reviews(caller, userId, startIndex, limit));
    }

    /// <summary>For members: changes their own profile: <c>{"About", "BackgroundItemId", "Private"}</c>.</summary>
    /// <param name="input">The profile.</param>
    /// <returns>Their profile as it is now, or why not.</returns>
    [HttpPut("Me")]
    [Authorize]
    public async Task<ActionResult<ProfileView>> Save([FromBody] ProfileInput input)
    {
        var caller = await CallerAsync().ConfigureAwait(false);
        return Wait(caller, "profile-save", 20) is { } refusal ? refusal : Answer(_profiles.Save(caller, input));
    }

    /// <summary>For members: whether an item is on their Want to watch.</summary>
    /// <param name="itemId">The item.</param>
    /// <returns>Whether it is, or why not.</returns>
    [HttpGet("Me/WantToWatch/{itemId:guid}")]
    [Authorize]
    public async Task<ActionResult<WantToWatchState>> Wanted([FromRoute] Guid itemId)
    {
        var caller = await CallerAsync().ConfigureAwait(false);
        return Wait(caller, "want-read", 120) is { } refusal ? refusal : Answer(_profiles.Wanted(caller, itemId));
    }

    /// <summary>For members: puts a movie or series on their Want to watch.</summary>
    /// <param name="itemId">The item.</param>
    /// <returns>Whether it's listed, or why not.</returns>
    [HttpPut("Me/WantToWatch/{itemId:guid}")]
    [Authorize]
    public async Task<ActionResult<WantToWatchState>> Want([FromRoute] Guid itemId)
    {
        var caller = await CallerAsync().ConfigureAwait(false);
        return Wait(caller, "want-change", 30) is { } refusal ? refusal : Answer(_profiles.Want(caller, itemId));
    }

    /// <summary>For members: takes something off their Want to watch.</summary>
    /// <param name="itemId">The item.</param>
    /// <returns>Whether it's listed (no), or why not.</returns>
    [HttpDelete("Me/WantToWatch/{itemId:guid}")]
    [Authorize]
    public async Task<ActionResult<WantToWatchState>> Unwant([FromRoute] Guid itemId)
    {
        var caller = await CallerAsync().ConfigureAwait(false);
        return Wait(caller, "want-change", 30) is { } refusal ? refusal : Answer(_profiles.Unwant(caller, itemId));
    }
}
