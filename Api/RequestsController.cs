// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using Jellyfin.Plugin.KasuVideoCompanion.Requests;
using MediaBrowser.Controller.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.KasuVideoCompanion.Api;

/// <summary>Series requests, for every member: finding series, asking for them, and one's own requests. Guests are refused by the guard and by the rules.</summary>
[ApiController]
[Route("KasuVideo/Requests")]
public class RequestsController : RequestControllerBase
{
    private readonly RequestService _requests;
    private readonly RequestCatalogue _catalogue;
    private readonly RequestDesk _desk;

    /// <summary>Creates the controller.</summary>
    /// <param name="requests">The requests.</param>
    /// <param name="catalogue">What members find.</param>
    /// <param name="desk">Where a title and the target meet.</param>
    /// <param name="gate">Who may do what.</param>
    /// <param name="limiter">How often.</param>
    /// <param name="auth">Who is asking.</param>
    public RequestsController(RequestService requests, RequestCatalogue catalogue, RequestDesk desk, RequestGate gate, UserLimiter limiter, IAuthorizationContext auth)
        : base(gate, limiter, auth)
    {
        _requests = requests;
        _catalogue = catalogue;
        _desk = desk;
    }

    /// <summary>For members: whether series can be requested, and how many more they may ask for.</summary>
    /// <returns>Their status.</returns>
    [HttpGet("Status")]
    [Authorize]
    public async Task<ActionResult<RequestStatus>> Status() => Answer(_requests.Status(await CallerAsync().ConfigureAwait(false)));

    /// <summary>For members: series by name.</summary>
    /// <param name="query">The name.</param>
    /// <param name="page">Which page, from 1.</param>
    /// <param name="language">The app's language.</param>
    /// <returns>The page, or why not.</returns>
    [HttpGet("Search")]
    [Authorize]
    public async Task<ActionResult<TmdbPage>> Search([FromQuery] string? query, [FromQuery] int page = 1, [FromQuery] string? language = null)
    {
        var caller = await CallerAsync().ConfigureAwait(false);
        return Wait(caller, "search", 20) is { } refusal
            ? refusal
            : Answer(await _catalogue.SearchAsync(caller, query, page, language, HttpContext.RequestAborted).ConfigureAwait(false));
    }

    /// <summary>For members: the series people look at this week.</summary>
    /// <param name="page">Which page, from 1.</param>
    /// <param name="language">The app's language.</param>
    /// <returns>The page, or why not.</returns>
    [HttpGet("Trending")]
    [Authorize]
    public async Task<ActionResult<TmdbPage>> Trending([FromQuery] int page = 1, [FromQuery] string? language = null)
    {
        var caller = await CallerAsync().ConfigureAwait(false);
        return Wait(caller, "trending", 30) is { } refusal
            ? refusal
            : Answer(await _catalogue.TrendingAsync(caller, page, language, HttpContext.RequestAborted).ConfigureAwait(false));
    }

    /// <summary>For members: a series, with the seasons that can be asked for.</summary>
    /// <param name="tmdbId">Its TMDB id.</param>
    /// <param name="language">The app's language.</param>
    /// <returns>The series, or why not.</returns>
    [HttpGet("Titles/{tmdbId:int}")]
    [Authorize]
    public async Task<ActionResult<TitleView>> Title([FromRoute] int tmdbId, [FromQuery] string? language = null)
    {
        var caller = await CallerAsync().ConfigureAwait(false);
        return Wait(caller, "title", 30) is { } refusal
            ? refusal
            : Answer(await _desk.TitleAsync(caller, tmdbId, language, HttpContext.RequestAborted).ConfigureAwait(false));
    }

    /// <summary>For members: asks for seasons of a series.</summary>
    /// <param name="input">The series and the seasons.</param>
    /// <returns>The request, or why not.</returns>
    [HttpPost("")]
    [Authorize]
    public async Task<ActionResult<MyRequest>> Create([FromBody] RequestInput input)
    {
        var caller = await CallerAsync().ConfigureAwait(false);
        return Wait(caller, "create", 10) is { } refusal
            ? refusal
            : Answer(await _desk.CreateAsync(caller, input.TmdbId, input.Seasons, HttpContext.RequestAborted).ConfigureAwait(false));
    }

    /// <summary>For members: their own requests, newest first.</summary>
    /// <param name="language">The app's language, for the series' names.</param>
    /// <returns>Their requests.</returns>
    [HttpGet("Mine")]
    [Authorize]
    public async Task<ActionResult<MyRequests>> Mine([FromQuery] string? language = null)
    {
        var caller = await CallerAsync().ConfigureAwait(false);
        if (Wait(caller, "mine", 60) is { } refusal)
        {
            return refusal;
        }

        var mine = await _desk.MineAsync(caller, language, HttpContext.RequestAborted).ConfigureAwait(false);
        return mine.Value is { } requests ? new MyRequests(requests) : Refuse(mine.Error!);
    }

    /// <summary>For members: takes back a request of their own, while it is pending.</summary>
    /// <param name="id">The request.</param>
    /// <returns>The request, or why not.</returns>
    [HttpDelete("Mine/{id:guid}")]
    [Authorize]
    public async Task<ActionResult<MyRequest>> Cancel([FromRoute] Guid id)
    {
        var caller = await CallerAsync().ConfigureAwait(false);
        return Wait(caller, "cancel", 10) is { } refusal ? refusal : Answer(_desk.Cancel(caller, id));
    }
}

/// <summary>What <c>POST /KasuVideo/Requests</c> takes.</summary>
public sealed class RequestInput
{
    /// <summary>Gets or sets the series' TMDB id.</summary>
    public int TmdbId { get; set; }

    /// <summary>Gets or sets the seasons; 0 is the specials.</summary>
    public int[]? Seasons { get; set; }
}

/// <summary>What <c>GET /KasuVideo/Requests/Mine</c> answers.</summary>
/// <param name="Requests">The requests.</param>
public sealed record MyRequests(IReadOnlyList<MyRequest> Requests);
