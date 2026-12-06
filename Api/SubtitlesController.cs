// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using Jellyfin.Plugin.KasuVideoCompanion.Requests;
using MediaBrowser.Controller.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.KasuVideoCompanion.Api;

/// <summary>
/// Subtitle requests, for every member: whether they can be made and in which languages, asking, and
/// one's own requests. Guests are refused by the guard and by the rules; an item the caller can't see
/// answers as one that isn't there.
/// </summary>
[ApiController]
[Route("KasuVideo/Subtitles")]
public class SubtitlesController : RequestControllerBase
{
    private readonly SubtitleService _subtitles;
    private readonly SubtitleDesk _desk;

    /// <summary>Creates the controller.</summary>
    /// <param name="subtitles">The requests.</param>
    /// <param name="desk">Where the library, Sonarr and Bazarr meet.</param>
    /// <param name="gate">Who may do what.</param>
    /// <param name="limiter">How often.</param>
    /// <param name="auth">Who is asking.</param>
    public SubtitlesController(SubtitleService subtitles, SubtitleDesk desk, RequestGate gate, UserLimiter limiter, IAuthorizationContext auth)
        : base(gate, limiter, auth)
    {
        _subtitles = subtitles;
        _desk = desk;
    }

    /// <summary>For members: whether subtitles can be requested, and the languages Bazarr offers (kept for ten minutes).</summary>
    /// <returns><c>{"Enabled", "Languages": [{"Code", "Name"}]}</c>, or why not.</returns>
    [HttpGet("Status")]
    [Authorize]
    public async Task<ActionResult<SubtitleStatus>> Status()
    {
        var caller = await CallerAsync().ConfigureAwait(false);
        return Wait(caller, "subtitle-status", 60) is { } refusal
            ? refusal
            : Answer(await _desk.StatusAsync(caller, HttpContext.RequestAborted).ConfigureAwait(false));
    }

    /// <summary>For members: asks for subtitles in a language for a series, a season or an episode they can see.</summary>
    /// <param name="input">The item, the language and the choices.</param>
    /// <returns>The request, or why not.</returns>
    [HttpPost("Requests")]
    [Authorize]
    public async Task<ActionResult<MySubtitleRequest>> Create([FromBody] SubtitleInput input)
    {
        var caller = await CallerAsync().ConfigureAwait(false);
        return Wait(caller, "subtitle-create", 10) is { } refusal
            ? refusal
            : Answer(await _desk.CreateAsync(caller, input.ItemId, input.Language, input.Forced, input.HearingImpaired, input.Note, HttpContext.RequestAborted).ConfigureAwait(false));
    }

    /// <summary>For members: their own subtitle requests, newest first.</summary>
    /// <returns><c>{"Requests": [...]}</c>, or why not.</returns>
    [HttpGet("Requests/Mine")]
    [Authorize]
    public async Task<ActionResult<MySubtitleRequests>> Mine()
    {
        var caller = await CallerAsync().ConfigureAwait(false);
        return Wait(caller, "subtitle-mine", 60) is { } refusal ? refusal : Answer(_desk.Mine(caller));
    }

    /// <summary>For members: takes back a request of their own while it waits for an administrator.</summary>
    /// <param name="id">The request.</param>
    /// <returns>204, or why not (<c>state</c> once it no longer waits).</returns>
    [HttpDelete("Requests/Mine/{id:guid}")]
    [Authorize]
    public async Task<ActionResult> Withdraw([FromRoute] Guid id)
    {
        var caller = await CallerAsync().ConfigureAwait(false);
        if (Wait(caller, "subtitle-withdraw", 10) is { } refusal)
        {
            return refusal;
        }

        var withdrawn = _subtitles.Withdraw(caller, id);
        return withdrawn.Ok ? NoContent() : Refuse(withdrawn.Error!);
    }
}

/// <summary>What <c>POST /KasuVideo/Subtitles/Requests</c> takes.</summary>
public sealed class SubtitleInput
{
    /// <summary>Gets or sets the series, season or episode.</summary>
    public Guid ItemId { get; set; }

    /// <summary>Gets or sets the language's code, one of those <c>Status</c> gives.</summary>
    public string? Language { get; set; }

    /// <summary>Gets or sets a value indicating whether forced subtitles are wanted.</summary>
    public bool Forced { get; set; }

    /// <summary>Gets or sets a value indicating whether subtitles for the deaf and hard of hearing are wanted.</summary>
    public bool HearingImpaired { get; set; }

    /// <summary>Gets or sets what they add (500 characters).</summary>
    public string? Note { get; set; }
}
