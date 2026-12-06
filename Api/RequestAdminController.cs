// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using Jellyfin.Plugin.KasuVideoCompanion.Requests;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.KasuVideoCompanion.Api;

/// <summary>
/// Series requests, for administrators who are users (never an API key): deciding on requests, and the
/// settings, those of subtitle requests (Bazarr) included.
/// </summary>
[ApiController]
[Route("KasuVideo/Requests")]
public class RequestAdminController : RequestControllerBase
{
    private readonly RequestService _requests;
    private readonly RequestDesk _desk;
    private readonly RequestConfigService _config;
    private readonly TmdbClient _tmdb;
    private readonly ISeriesTarget _target;
    private readonly ISubtitleSource _bazarr;

    /// <summary>Creates the controller.</summary>
    /// <param name="requests">The requests.</param>
    /// <param name="desk">How they are shown.</param>
    /// <param name="config">The settings.</param>
    /// <param name="tmdb">TMDB (for the check).</param>
    /// <param name="target">Sonarr (for the check).</param>
    /// <param name="bazarr">Bazarr (for the check).</param>
    /// <param name="gate">Who may do what.</param>
    /// <param name="limiter">How often.</param>
    /// <param name="auth">Who is asking.</param>
    public RequestAdminController(
        RequestService requests,
        RequestDesk desk,
        RequestConfigService config,
        TmdbClient tmdb,
        ISeriesTarget target,
        ISubtitleSource bazarr,
        RequestGate gate,
        UserLimiter limiter,
        IAuthorizationContext auth)
        : base(gate, limiter, auth)
    {
        _requests = requests;
        _desk = desk;
        _config = config;
        _tmdb = tmdb;
        _target = target;
        _bazarr = bazarr;
    }

    /// <summary>The requests: the open ones oldest first, or the closed ones newest first.</summary>
    /// <param name="closed">Whether the closed ones are wanted.</param>
    /// <param name="start">How many to pass over.</param>
    /// <param name="limit">How many at most, up to 100.</param>
    /// <param name="language">The app's language, for the series' names.</param>
    /// <returns>The page, or why not.</returns>
    [HttpGet("Queue")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult<QueuePage>> Queue([FromQuery] bool closed = false, [FromQuery] int start = 0, [FromQuery] int limit = 50, [FromQuery] string? language = null) =>
        Answer(await _desk.QueueAsync(await CallerAsync().ConfigureAwait(false), closed, start, limit, language, HttpContext.RequestAborted).ConfigureAwait(false));

    /// <summary>Approves a pending request. It is sent in the background; the queue says what becomes of it.</summary>
    /// <param name="id">The request.</param>
    /// <param name="input">The revision seen, and what to send it with.</param>
    /// <returns>The request, or why not.</returns>
    [HttpPost("Queue/{id:guid}/Approve")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult<QueuedRequest>> Approve([FromRoute] Guid id, [FromBody] DecisionInput input) =>
        Answer(await _desk.ApproveAsync(await CallerAsync().ConfigureAwait(false), id, input.Revision, input.Options, HttpContext.RequestAborted).ConfigureAwait(false));

    /// <summary>Says no to a request that isn't on its way.</summary>
    /// <param name="id">The request.</param>
    /// <param name="input">The revision seen, and why.</param>
    /// <returns>The request, or why not.</returns>
    [HttpPost("Queue/{id:guid}/Decline")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult<QueuedRequest>> Decline([FromRoute] Guid id, [FromBody] DecisionInput input) =>
        Answer(_desk.Seen(_requests.Decline(await CallerAsync().ConfigureAwait(false), id, input.Revision, input.Reason)));

    /// <summary>Sends a request again that failed or needed a decision.</summary>
    /// <param name="id">The request.</param>
    /// <param name="input">The revision seen, and what to send it with (nothing for what it was approved with).</param>
    /// <returns>The request, or why not.</returns>
    [HttpPost("Queue/{id:guid}/Retry")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult<QueuedRequest>> Retry([FromRoute] Guid id, [FromBody] DecisionInput input) =>
        Answer(await _desk.RetryAsync(await CallerAsync().ConfigureAwait(false), id, input.Revision, input.Options, HttpContext.RequestAborted).ConfigureAwait(false));

    /// <summary>Accepts that the series is (or will be) there by other means.</summary>
    /// <param name="id">The request.</param>
    /// <param name="input">The revision seen.</param>
    /// <returns>The request, or why not.</returns>
    [HttpPost("Queue/{id:guid}/Link")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult<QueuedRequest>> Link([FromRoute] Guid id, [FromBody] DecisionInput input) =>
        Answer(_desk.Seen(_requests.Link(await CallerAsync().ConfigureAwait(false), id, input.Revision)));

    /// <summary>The settings, without their keys.</summary>
    /// <returns>The settings.</returns>
    [HttpGet("Settings")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult<RequestConfigView>> Settings() => Answer(_config.Get(await CallerAsync().ConfigureAwait(false)));

    /// <summary>Saves the settings. Refused with <c>400 {"Problems": {name: message}}</c> when something is wrong with them.</summary>
    /// <param name="input">The settings.</param>
    /// <returns>The settings as saved.</returns>
    [HttpPost("Settings")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult<RequestConfigView>> Save([FromBody] RequestConfigInput input) =>
        Saved(_config.Save(await CallerAsync().ConfigureAwait(false), input));

    /// <summary>Forgets Sonarr's key, which turns series and subtitle requests off.</summary>
    /// <returns>The settings as saved.</returns>
    [HttpDelete("Settings/Keys/Sonarr")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult<RequestConfigView>> ForgetSonarrKey() =>
        Saved(_config.Forget(await CallerAsync().ConfigureAwait(false), RequestKey.Sonarr));

    /// <summary>Forgets TMDB's token, which turns requests off.</summary>
    /// <returns>The settings as saved.</returns>
    [HttpDelete("Settings/Keys/Tmdb")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult<RequestConfigView>> ForgetTmdbToken() =>
        Saved(_config.Forget(await CallerAsync().ConfigureAwait(false), RequestKey.Tmdb));

    /// <summary>Forgets Bazarr's key, which turns subtitle requests off (series requests stay as they are).</summary>
    /// <returns>The settings as saved.</returns>
    [HttpDelete("Settings/Keys/Bazarr")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult<RequestConfigView>> ForgetBazarrKey() =>
        Saved(_config.Forget(await CallerAsync().ConfigureAwait(false), RequestKey.Bazarr));

    /// <summary>The saved Sonarr's profiles and root folders.</summary>
    /// <returns>The choices, or why not.</returns>
    [HttpGet("Settings/Choices")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult<TargetChoices>> Choices()
    {
        var caller = await CallerAsync().ConfigureAwait(false);
        try
        {
            return AdminWait(caller, "choices", 20) is { } refusal
                ? refusal
                : Answer(await _desk.ChoicesAsync(caller, HttpContext.RequestAborted).ConfigureAwait(false));
        }
        catch (RequestStoreException)
        {
            return Refuse(RequestError.StoreUnavailable);
        }
    }

    /// <summary>Whether TMDB takes the token given, or else the saved one.</summary>
    /// <param name="input">The token to check, or nothing.</param>
    /// <returns><c>{"Result": "ok" | "not-set" | "refused" | "unavailable"}</c>.</returns>
    [HttpPost("Check/Tmdb")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult<RequestCheck>> CheckTmdb([FromBody] TmdbCheckInput? input)
    {
        if (AdminWait(await CallerAsync().ConfigureAwait(false), "check", 10) is { } refusal)
        {
            return refusal;
        }

        string? token;
        try
        {
            token = string.IsNullOrEmpty(input?.Token) ? _config.Current().TmdbToken : input.Token;
        }
        catch (RequestStoreException)
        {
            return Refuse(RequestError.StoreUnavailable);
        }

        if (token is null)
        {
            return new RequestCheck("not-set");
        }

        // One that can't be a token isn't sent anywhere.
        var failure = RequestConfigService.ValidToken(token)
            ? await _tmdb.CheckAsync(token, HttpContext.RequestAborted).ConfigureAwait(false)
            : TmdbFailure.Refused;
        return new RequestCheck(failure switch
        {
            TmdbFailure.None => "ok",
            TmdbFailure.Refused => "refused",
            _ => "unavailable",
        });
    }

    /// <summary>
    /// Whether an address and key are those of a Sonarr that can be used: both given, or both
    /// saved. An address given without a key never gets the saved one.
    /// </summary>
    /// <param name="input">The address and key to check, or nothing.</param>
    /// <returns><c>{"Result": "ok" | "not-set" | "refused" | "not-sonarr" | "unavailable"}</c>.</returns>
    [HttpPost("Check/Sonarr")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult<RequestCheck>> CheckSonarr([FromBody] SonarrCheckInput? input)
    {
        if (AdminWait(await CallerAsync().ConfigureAwait(false), "check", 10) is { } refusal)
        {
            return refusal;
        }

        (string Url, string Key)? which;
        try
        {
            if (!RequestConfigService.WhatToCheck(input?.Url, input?.Key, _config.Current(), out which))
            {
                return Refuse(RequestError.BadCheck);
            }
        }
        catch (RequestStoreException)
        {
            return Refuse(RequestError.StoreUnavailable);
        }

        if (which is not { } target)
        {
            return new RequestCheck("not-set");
        }

        return new RequestCheck(await _target.CheckAsync(target.Url, target.Key, HttpContext.RequestAborted).ConfigureAwait(false) switch
        {
            TargetReply.Ok => "ok",
            TargetReply.Refused => "refused",
            TargetReply.NotOne => "not-sonarr",
            _ => "unavailable",
        });
    }

    /// <summary>
    /// Whether an address and key are those of a Bazarr that takes them: both given, or both saved. An
    /// address given without a key never gets the saved one.
    /// </summary>
    /// <param name="input">The address and key to check, or nothing.</param>
    /// <returns><c>{"Result": "ok" | "not-set" | "refused" | "not-bazarr" | "unavailable"}</c>.</returns>
    [HttpPost("Check/Bazarr")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult<RequestCheck>> CheckBazarr([FromBody] BazarrCheckInput? input)
    {
        if (AdminWait(await CallerAsync().ConfigureAwait(false), "check", 10) is { } refusal)
        {
            return refusal;
        }

        (string Url, string Key)? which;
        try
        {
            if (!RequestConfigService.WhatToCheckOfBazarr(input?.Url, input?.Key, _config.Current(), out which))
            {
                return Refuse(RequestError.BadCheck);
            }
        }
        catch (RequestStoreException)
        {
            return Refuse(RequestError.StoreUnavailable);
        }

        if (which is not { } bazarr)
        {
            return new RequestCheck("not-set");
        }

        return new RequestCheck(await _bazarr.CheckAsync(bazarr.Url, bazarr.Key, HttpContext.RequestAborted).ConfigureAwait(false) switch
        {
            TargetReply.Ok => "ok",
            TargetReply.Refused => "refused",
            TargetReply.NotOne => "not-bazarr",
            _ => "unavailable",
        });
    }

    private ActionResult<RequestConfigView> Saved(RequestConfigSaved saved) =>
        saved.View is { } view ? view
        : saved.Error is { } error ? Refuse(error)
        : BadRequest(new { saved.Problems });
}

/// <summary>What an administrator decides.</summary>
public sealed class DecisionInput
{
    /// <summary>Gets or sets the revision they saw.</summary>
    public int Revision { get; set; }

    /// <summary>Gets or sets what to send it with.</summary>
    public SendOptions? Options { get; set; }

    /// <summary>Gets or sets why it is declined.</summary>
    public string? Reason { get; set; }
}

/// <summary>What a check answers.</summary>
/// <param name="Result">How it went.</param>
public sealed record RequestCheck(string Result);

/// <summary>What <c>POST /KasuVideo/Requests/Check/Tmdb</c> takes.</summary>
public sealed class TmdbCheckInput
{
    /// <summary>Gets or sets the token to check; none for the saved one.</summary>
    public string? Token { get; set; }
}

/// <summary>What <c>POST /KasuVideo/Requests/Check/Sonarr</c> takes.</summary>
public sealed class SonarrCheckInput
{
    /// <summary>Gets or sets the address to check; none, like the key, for the saved ones.</summary>
    public string? Url { get; set; }

    /// <summary>Gets or sets the key to check.</summary>
    public string? Key { get; set; }
}

/// <summary>What <c>POST /KasuVideo/Requests/Check/Bazarr</c> takes.</summary>
public sealed class BazarrCheckInput
{
    /// <summary>Gets or sets the address to check; none, like the key, for the saved ones.</summary>
    public string? Url { get; set; }

    /// <summary>Gets or sets the key to check.</summary>
    public string? Key { get; set; }
}
