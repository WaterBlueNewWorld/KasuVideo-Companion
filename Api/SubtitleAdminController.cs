// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using Jellyfin.Plugin.KasuVideoCompanion.Requests;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.KasuVideoCompanion.Api;

/// <summary>
/// Subtitle requests, for administrators who are users (never an API key): the queue and the
/// decisions, each on the revision they saw. Their settings are with series requests'
/// (<see cref="RequestAdminController"/>).
/// </summary>
[ApiController]
[Route("KasuVideo/Subtitles/Admin")]
public class SubtitleAdminController : RequestControllerBase
{
    private readonly SubtitleService _subtitles;
    private readonly SubtitleDesk _desk;

    /// <summary>Creates the controller.</summary>
    /// <param name="subtitles">The requests.</param>
    /// <param name="desk">How they are shown.</param>
    /// <param name="gate">Who may do what.</param>
    /// <param name="limiter">How often.</param>
    /// <param name="auth">Who is asking.</param>
    public SubtitleAdminController(SubtitleService subtitles, SubtitleDesk desk, RequestGate gate, UserLimiter limiter, IAuthorizationContext auth)
        : base(gate, limiter, auth)
    {
        _subtitles = subtitles;
        _desk = desk;
    }

    /// <summary>The requests: the open ones (failed included) oldest first, or the closed ones newest first.</summary>
    /// <param name="closed">Whether the closed ones are wanted.</param>
    /// <param name="start">How many to pass over.</param>
    /// <param name="limit">How many at most, up to 100.</param>
    /// <returns><c>{"Total", "Requests"}</c>, or why not.</returns>
    [HttpGet("Queue")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult<SubtitleQueuePage>> Queue([FromQuery] bool closed = false, [FromQuery] int start = 0, [FromQuery] int limit = 50) =>
        Answer(_desk.Queue(await CallerAsync().ConfigureAwait(false), closed, start, limit));

    /// <summary>Approves a waiting request: it is searched for in the background, in its turn.</summary>
    /// <param name="id">The request.</param>
    /// <param name="input">The revision seen.</param>
    /// <returns>The request, or why not.</returns>
    [HttpPost("Queue/{id:guid}/Approve")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult<QueuedSubtitleRequest>> Approve([FromRoute] Guid id, [FromBody] SubtitleDecisionInput input) =>
        Answer(_desk.Seen(_subtitles.Approve(await CallerAsync().ConfigureAwait(false), id, input.Revision)));

    /// <summary>Says no to a request that waits, or that failed; its requester reads the reason.</summary>
    /// <param name="id">The request.</param>
    /// <param name="input">The revision seen, and why.</param>
    /// <returns>The request, or why not.</returns>
    [HttpPost("Queue/{id:guid}/Decline")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult<QueuedSubtitleRequest>> Decline([FromRoute] Guid id, [FromBody] SubtitleDecisionInput input) =>
        Answer(_desk.Seen(_subtitles.Decline(await CallerAsync().ConfigureAwait(false), id, input.Revision, input.Reason)));

    /// <summary>Searches again for what wasn't found of a request that failed, found some or found nothing.</summary>
    /// <param name="id">The request.</param>
    /// <param name="input">The revision seen.</param>
    /// <returns>The request, or why not.</returns>
    [HttpPost("Queue/{id:guid}/Retry")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult<QueuedSubtitleRequest>> Retry([FromRoute] Guid id, [FromBody] SubtitleDecisionInput input) =>
        Answer(_desk.Seen(_subtitles.Retry(await CallerAsync().ConfigureAwait(false), id, input.Revision)));
}

/// <summary>What an administrator decides on a subtitle request.</summary>
public sealed class SubtitleDecisionInput
{
    /// <summary>Gets or sets the revision they saw.</summary>
    public int Revision { get; set; }

    /// <summary>Gets or sets why it is declined (200 characters).</summary>
    public string? Reason { get; set; }
}
