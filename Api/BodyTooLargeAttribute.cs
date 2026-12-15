// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using Jellyfin.Plugin.KasuVideoCompanion.Requests;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Jellyfin.Plugin.KasuVideoCompanion.Api;

/// <summary>
/// Answers a body over the route's <see cref="RequestSizeLimitAttribute"/> as the companion's other
/// refusals are: <c>413 {"Error": "too-large"}</c>. The server reads a JSON body while it binds the
/// route's arguments, before the route runs; past the limit it throws there, and Jellyfin would answer
/// a 500 and log it as an error. Nothing else is caught.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class BodyTooLargeAttribute : Attribute, IExceptionFilter
{
    /// <inheritdoc />
    public void OnException(ExceptionContext context)
    {
        if (context.Exception is BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge })
        {
            context.Result = new ObjectResult(new { Error = RequestError.TooLarge.Code })
            {
                StatusCode = RequestControllerBase.StatusOf(RequestError.TooLarge),
            };
            context.ExceptionHandled = true;
        }
    }
}
