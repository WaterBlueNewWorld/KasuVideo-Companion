// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using System.Globalization;
using Jellyfin.Plugin.KasuVideoCompanion.Requests;
using MediaBrowser.Controller.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.KasuVideoCompanion.Api;

/// <summary>
/// What the routes of series and subtitle requests share. Refusals answer <c>{"Error": code}</c>
/// (<see cref="RequestError"/>). What another server answered is never passed on, least of all a
/// 401: KasuVideo would take it for its own session's end.
/// </summary>
public abstract class RequestControllerBase : ControllerBase
{
    /// <summary>
    /// The largest body a route that takes a few lines of text accepts (a review, an About me, a
    /// report's note): far more than the longest such text, far less than the server's own limit.
    /// </summary>
    public const int TextBodyLimit = 64 * 1024;

    private readonly RequestGate _gate;
    private readonly UserLimiter _limiter;
    private readonly IAuthorizationContext _auth;

    /// <summary>Creates the controller.</summary>
    /// <param name="gate">Who may do what.</param>
    /// <param name="limiter">How often.</param>
    /// <param name="auth">Who is asking.</param>
    protected RequestControllerBase(RequestGate gate, UserLimiter limiter, IAuthorizationContext auth)
    {
        _gate = gate;
        _limiter = limiter;
        _auth = auth;
    }

    /// <summary>The status a refusal answers with. Never 401, whatever happened elsewhere.</summary>
    /// <param name="error">The refusal.</param>
    /// <returns>The status.</returns>
    [NonAction]
    public static int StatusOf(RequestError error) => error.Code switch
    {
        "off" or "no-user" or "guest-not-allowed" or "not-admin" or "private-profile" => StatusCodes.Status403Forbidden,
        "bad-seasons" or "bad-review" or "bad-report" or "bad-profile" or "bad-image" or "bad-options" or "bad-query" or "bad-page" or "bad-check" or "unknown-language" => StatusCodes.Status400BadRequest,
        "not-found" => StatusCodes.Status404NotFound,
        "image-too-large" or "too-large" => StatusCodes.Status413PayloadTooLarge,
        "already-requested" or "seasons-taken" or "already-available" or "already-reported" or "nothing-to-do" or "not-in-sonarr" or "too-many" or "state" or "changed" or "requester-gone" or "list-full" => StatusCodes.Status409Conflict,
        "not-requestable" or "not-reportable" or "not-rateable" or "no-episodes" => StatusCodes.Status422UnprocessableEntity,
        "tmdb-unavailable" or "sonarr-unavailable" or "bazarr-unavailable" => StatusCodes.Status424FailedDependency,
        "too-many-requests" => StatusCodes.Status429TooManyRequests,
        "store-unavailable" => StatusCodes.Status503ServiceUnavailable,
        _ => StatusCodes.Status500InternalServerError,
    };

    /// <summary>Who is asking.</summary>
    /// <returns>Their id; empty for an API key.</returns>
    protected async Task<Guid> CallerAsync() => (await _auth.GetAuthorizationInfo(Request).ConfigureAwait(false)).UserId;

    /// <summary>Why an administrator's route won't do it: they aren't one, or did it too often.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="what">What they do.</param>
    /// <param name="perMinute">How often they may in a minute.</param>
    /// <returns>The refusal, or null.</returns>
    protected ObjectResult? AdminWait(Guid caller, string what, int perMinute) =>
        _gate.Admin(caller).Error is { } error ? Refuse(error) : Wait(caller, what, perMinute);

    /// <summary>Why a member has to wait, if they do. Only members are counted; the rules refuse everyone else, for their own reason.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="what">What they do.</param>
    /// <param name="perMinute">How often they may in a minute.</param>
    /// <returns>The refusal, or null.</returns>
    protected ObjectResult? Wait(Guid caller, string what, int perMinute) =>
        _gate.Member(caller).Ok ? Counted(caller, what, perMinute) : null;

    /// <summary>
    /// Why anyone signed in has to wait, if they do: members and guests alike, for the one route of
    /// the companion's own that guests reach besides their pass (a member's card).
    /// </summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="what">What they do.</param>
    /// <param name="perMinute">How often they may in a minute.</param>
    /// <returns>The refusal, or null.</returns>
    protected ObjectResult? WaitAnyone(Guid caller, string what, int perMinute) =>
        caller == Guid.Empty ? null : Counted(caller, what, perMinute);

    private ObjectResult? Counted(Guid caller, string what, int perMinute)
    {
        if (_limiter.Wait(caller, what, perMinute) is not (> 0 and var seconds))
        {
            return null;
        }

        Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        return Refuse(RequestError.TooManyCalls);
    }

    /// <summary>A result's value, or its refusal.</summary>
    /// <typeparam name="T">The value.</typeparam>
    /// <param name="result">The result.</param>
    /// <returns>The answer.</returns>
    protected ActionResult<T> Answer<T>(RequestResult<T> result)
        where T : class => result.Value is { } value ? value : Refuse(result.Error!);

    /// <summary>The refusal <paramref name="error"/>.</summary>
    /// <param name="error">Why.</param>
    /// <returns>The answer.</returns>
    protected ObjectResult Refuse(RequestError error) => StatusCode(StatusOf(error), new { Error = error.Code });
}
