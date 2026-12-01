// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using System.Globalization;
using Jellyfin.Plugin.KasuVideoCompanion.Requests;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.KasuVideoCompanion.Api;

/// <summary>
/// Series requests: finding series, for every member, and the settings, for administrators. Guests
/// are refused by the guard and by the rules. Refusals answer <c>{"Error": code}</c>
/// (<see cref="RequestError"/>). What another server answered is never passed on, least of all a
/// 401: KasuVideo would take it for its own session's end.
/// </summary>
[ApiController]
[Route("KasuVideo/Requests")]
public class RequestsController : ControllerBase
{
    private readonly RequestService _requests;
    private readonly RequestCatalogue _catalogue;
    private readonly RequestConfigService _config;
    private readonly RequestGate _gate;
    private readonly TmdbClient _tmdb;
    private readonly UserLimiter _limiter;
    private readonly IAuthorizationContext _auth;

    /// <summary>Creates the controller.</summary>
    /// <param name="requests">The requests.</param>
    /// <param name="catalogue">What members find.</param>
    /// <param name="config">The settings.</param>
    /// <param name="gate">Who may do what.</param>
    /// <param name="tmdb">TMDB (for the check).</param>
    /// <param name="limiter">How often.</param>
    /// <param name="auth">Who is asking.</param>
    public RequestsController(
        RequestService requests,
        RequestCatalogue catalogue,
        RequestConfigService config,
        RequestGate gate,
        TmdbClient tmdb,
        UserLimiter limiter,
        IAuthorizationContext auth)
    {
        _requests = requests;
        _catalogue = catalogue;
        _config = config;
        _gate = gate;
        _tmdb = tmdb;
        _limiter = limiter;
        _auth = auth;
    }

    /// <summary>For members: whether series can be requested, and how many more they may ask for.</summary>
    /// <returns>Their status.</returns>
    [HttpGet("Status")]
    [Authorize]
    public async Task<ActionResult<RequestStatus>> Status()
    {
        var result = _requests.Status(await CallerAsync().ConfigureAwait(false));
        return result.Ok ? result.Value! : Refuse(result.Error!);
    }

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
        if (Wait(caller, "search", 20) is { } refusal)
        {
            return refusal;
        }

        var result = await _catalogue.SearchAsync(caller, query, page, language, HttpContext.RequestAborted).ConfigureAwait(false);
        return result.Ok ? result.Value! : Refuse(result.Error!);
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
        if (Wait(caller, "trending", 30) is { } refusal)
        {
            return refusal;
        }

        var result = await _catalogue.TrendingAsync(caller, page, language, HttpContext.RequestAborted).ConfigureAwait(false);
        return result.Ok ? result.Value! : Refuse(result.Error!);
    }

    /// <summary>For administrators: the settings, without their keys.</summary>
    /// <returns>The settings.</returns>
    [HttpGet("Settings")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult<RequestConfigView>> Settings()
    {
        var result = _config.Get(await CallerAsync().ConfigureAwait(false));
        return result.Ok ? result.Value! : Refuse(result.Error!);
    }

    /// <summary>For administrators: saves the settings. Refused with <c>400 {"Problems": {name: message}}</c> when something is wrong with them.</summary>
    /// <param name="input">The settings.</param>
    /// <returns>The settings as saved.</returns>
    [HttpPost("Settings")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult<RequestConfigView>> Save([FromBody] RequestConfigInput input) =>
        Answer(_config.Save(await CallerAsync().ConfigureAwait(false), input));

    /// <summary>For administrators: forgets Sonarr's key, which turns requests off.</summary>
    /// <returns>The settings as saved.</returns>
    [HttpDelete("Settings/Keys/Sonarr")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult<RequestConfigView>> ForgetSonarrKey() =>
        Answer(_config.Forget(await CallerAsync().ConfigureAwait(false), RequestKey.Sonarr));

    /// <summary>For administrators: forgets TMDB's token, which turns requests off.</summary>
    /// <returns>The settings as saved.</returns>
    [HttpDelete("Settings/Keys/Tmdb")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult<RequestConfigView>> ForgetTmdbToken() =>
        Answer(_config.Forget(await CallerAsync().ConfigureAwait(false), RequestKey.Tmdb));

    /// <summary>For administrators: whether TMDB takes the token given, or else the saved one.</summary>
    /// <param name="input">The token to check, or nothing.</param>
    /// <returns><c>{"Result": "ok" | "not-set" | "refused" | "unavailable"}</c>.</returns>
    [HttpPost("Check/Tmdb")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult<RequestCheck>> CheckTmdb([FromBody] TmdbCheckInput? input)
    {
        var caller = await CallerAsync().ConfigureAwait(false);
        if (_gate.Admin(caller).Error is { } error)
        {
            return Refuse(error);
        }

        if (Wait(caller, "check", 10) is { } refusal)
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

    /// <summary>The status a refusal answers with. Never 401, whatever happened elsewhere.</summary>
    /// <param name="error">The refusal.</param>
    /// <returns>The status.</returns>
    public static int StatusOf(RequestError error) => error.Code switch
    {
        "off" or "no-user" or "guest-not-allowed" or "not-admin" => StatusCodes.Status403Forbidden,
        "bad-seasons" or "bad-options" or "bad-query" or "bad-page" => StatusCodes.Status400BadRequest,
        "not-found" => StatusCodes.Status404NotFound,
        "already-requested" or "too-many" or "state" or "changed" or "requester-gone" => StatusCodes.Status409Conflict,
        "not-requestable" => StatusCodes.Status422UnprocessableEntity,
        "tmdb-unavailable" => StatusCodes.Status424FailedDependency,
        "too-many-requests" => StatusCodes.Status429TooManyRequests,
        "store-unavailable" => StatusCodes.Status503ServiceUnavailable,
        _ => StatusCodes.Status500InternalServerError,
    };

    private async Task<Guid> CallerAsync() => (await _auth.GetAuthorizationInfo(Request).ConfigureAwait(false)).UserId;

    private ObjectResult? Wait(Guid caller, string what, int perMinute)
    {
        // Only members are counted; the rules refuse everyone else, for their own reason.
        if (!_gate.Member(caller).Ok || _limiter.Wait(caller, what, perMinute) is not (> 0 and var seconds))
        {
            return null;
        }

        Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        return Refuse(RequestError.TooManyCalls);
    }

    private ActionResult<RequestConfigView> Answer(RequestConfigSaved saved) =>
        saved.View is { } view ? view
        : saved.Error is { } error ? Refuse(error)
        : BadRequest(new { saved.Problems });

    private ObjectResult Refuse(RequestError error) => StatusCode(StatusOf(error), new { Error = error.Code });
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
