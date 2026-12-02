// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using Jellyfin.Plugin.KasuVideoCompanion.Requests;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.KasuVideoCompanion.Api;

/// <summary>
/// Reports of problems with series in the library: members report and follow theirs; administrators
/// read what Sonarr knows, fix with one press, and resolve or dismiss. Guests are refused by the
/// guard and by the rules.
/// </summary>
[ApiController]
[Route("KasuVideo/Requests/Reports")]
public class ReportsController : RequestControllerBase
{
    private readonly ReportService _reports;
    private readonly ReportDesk _desk;

    /// <summary>Creates the controller.</summary>
    /// <param name="reports">The reports.</param>
    /// <param name="desk">Where they meet Sonarr.</param>
    /// <param name="gate">Who may do what.</param>
    /// <param name="limiter">How often.</param>
    /// <param name="auth">Who is asking.</param>
    public ReportsController(ReportService reports, ReportDesk desk, RequestGate gate, UserLimiter limiter, IAuthorizationContext auth)
        : base(gate, limiter, auth)
    {
        _reports = reports;
        _desk = desk;
    }

    /// <summary>For members: whether reports can be made, and how many open ones they are part of.</summary>
    /// <returns>Their status.</returns>
    [HttpGet("Status")]
    [Authorize]
    public async Task<ActionResult<ReportStatus>> Status()
    {
        var caller = await CallerAsync().ConfigureAwait(false);
        return Wait(caller, "report-status", 60) is { } refusal ? refusal : Answer(_reports.Status(caller));
    }

    /// <summary>For members: reports a problem with a series, a season or an episode they can see.</summary>
    /// <param name="input">The item, what is wrong, and a note.</param>
    /// <returns>The report as they see it, or why not.</returns>
    [HttpPost("")]
    [Authorize]
    public async Task<ActionResult<MyReport>> Report([FromBody] ReportInput input)
    {
        var caller = await CallerAsync().ConfigureAwait(false);
        if (Wait(caller, "report", 10) is { } refusal)
        {
            return refusal;
        }

        return KindOf(input.Kind) is { } kind
            ? Answer(_desk.Report(caller, input.ItemId, kind, input.Note))
            : Refuse(RequestError.NotReportable);
    }

    /// <summary>For members: their reports, newest first.</summary>
    /// <returns>Their reports.</returns>
    [HttpGet("Mine")]
    [Authorize]
    public async Task<ActionResult<MyReports>> Mine()
    {
        var caller = await CallerAsync().ConfigureAwait(false);
        if (Wait(caller, "reports-mine", 60) is { } refusal)
        {
            return refusal;
        }

        var mine = _desk.Mine(caller);
        return mine.Value is { } reports ? new MyReports(reports) : Refuse(mine.Error!);
    }

    /// <summary>For members: takes back their part in an open report.</summary>
    /// <param name="id">The report.</param>
    /// <returns>Nothing, or why not.</returns>
    [HttpDelete("Mine/{id:guid}")]
    [Authorize]
    public async Task<ActionResult> Withdraw([FromRoute] Guid id)
    {
        var caller = await CallerAsync().ConfigureAwait(false);
        if (Wait(caller, "report-withdraw", 10) is { } refusal)
        {
            return refusal;
        }

        return _desk.Withdraw(caller, id) is { } error ? Refuse(error) : NoContent();
    }

    /// <summary>For members: changes what they said in an open report of theirs.</summary>
    /// <param name="id">The report.</param>
    /// <param name="input">The note.</param>
    /// <returns>The report as they see it, or why not.</returns>
    [HttpPut("Mine/{id:guid}")]
    [Authorize]
    public async Task<ActionResult<MyReport>> Edit([FromRoute] Guid id, [FromBody] ReportNoteInput input)
    {
        var caller = await CallerAsync().ConfigureAwait(false);
        return Wait(caller, "report-edit", 10) is { } refusal ? refusal : Answer(_desk.Edit(caller, id, input.Note));
    }

    /// <summary>The reports: the open ones oldest first, or the closed ones newest first.</summary>
    /// <param name="closed">Whether the closed ones are wanted.</param>
    /// <param name="start">How many to pass over.</param>
    /// <param name="limit">How many at most, up to 100.</param>
    /// <returns>The page, or why not.</returns>
    [HttpGet("Queue")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult<ReportPage>> Queue([FromQuery] bool closed = false, [FromQuery] int start = 0, [FromQuery] int limit = 50) =>
        Answer(_desk.Queue(await CallerAsync().ConfigureAwait(false), closed, start, limit));

    /// <summary>What Sonarr knows about what a report is about, and what can be done from here.</summary>
    /// <param name="id">The report.</param>
    /// <returns>The facts, or why not.</returns>
    [HttpGet("Queue/{id:guid}/Facts")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult<ReportFacts>> Facts([FromRoute] Guid id)
    {
        var caller = await CallerAsync().ConfigureAwait(false);
        return AdminWait(caller, "report-facts", 30) is { } refusal
            ? refusal
            : Answer(await _desk.FactsAsync(caller, id, HttpContext.RequestAborted).ConfigureAwait(false));
    }

    /// <summary>Has Sonarr look for what the report says is missing (or for its episode).</summary>
    /// <param name="id">The report.</param>
    /// <param name="input">The revision seen, and for a series one season if wanted.</param>
    /// <returns>The report, or why not.</returns>
    [HttpPost("Queue/{id:guid}/Search")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult<QueuedReport>> Search([FromRoute] Guid id, [FromBody] ReportFixInput input)
    {
        var caller = await CallerAsync().ConfigureAwait(false);
        return AdminWait(caller, "report-fix", 10) is { } refusal
            ? refusal
            : Answer(await _desk.SearchAsync(caller, id, input.Revision, input.Season, input.AlsoUnmonitored, HttpContext.RequestAborted).ConfigureAwait(false));
    }

    /// <summary>Has Sonarr look for a season from now on, and for its episodes that aired.</summary>
    /// <param name="id">The report.</param>
    /// <param name="input">The revision seen, and the season.</param>
    /// <returns>The report, or why not.</returns>
    [HttpPost("Queue/{id:guid}/AddSeason")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult<QueuedReport>> AddSeason([FromRoute] Guid id, [FromBody] ReportFixInput input)
    {
        var caller = await CallerAsync().ConfigureAwait(false);
        if (AdminWait(caller, "report-fix", 10) is { } refusal)
        {
            return refusal;
        }

        return input.Season is { } season
            ? Answer(await _desk.AddSeasonAsync(caller, id, input.Revision, season, HttpContext.RequestAborted).ConfigureAwait(false))
            : Refuse(RequestError.BadSeasons);
    }

    /// <summary>Has Sonarr delete the episode's file and look for another (KasuVideo asks first).</summary>
    /// <param name="id">The report.</param>
    /// <param name="input">The revision seen.</param>
    /// <returns>The report, or why not.</returns>
    [HttpPost("Queue/{id:guid}/Replace")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult<QueuedReport>> Replace([FromRoute] Guid id, [FromBody] ReportFixInput input)
    {
        var caller = await CallerAsync().ConfigureAwait(false);
        return AdminWait(caller, "report-fix", 10) is { } refusal
            ? refusal
            : Answer(await _desk.ReplaceAsync(caller, id, input.Revision, HttpContext.RequestAborted).ConfigureAwait(false));
    }

    /// <summary>Says a report is fixed.</summary>
    /// <param name="id">The report.</param>
    /// <param name="input">The revision seen, and what to tell its reporters.</param>
    /// <returns>The report, or why not.</returns>
    [HttpPost("Queue/{id:guid}/Resolve")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult<QueuedReport>> Resolve([FromRoute] Guid id, [FromBody] ReportDecisionInput input) =>
        Answer(_desk.Seen(_reports.Resolve(await CallerAsync().ConfigureAwait(false), id, input.Revision, input.Answer)));

    /// <summary>Says there is nothing to fix.</summary>
    /// <param name="id">The report.</param>
    /// <param name="input">The revision seen, and what to tell its reporters.</param>
    /// <returns>The report, or why not.</returns>
    [HttpPost("Queue/{id:guid}/Dismiss")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult<QueuedReport>> Dismiss([FromRoute] Guid id, [FromBody] ReportDecisionInput input) =>
        Answer(_desk.Seen(_reports.Dismiss(await CallerAsync().ConfigureAwait(false), id, input.Revision, input.Answer)));

    /// <summary>The kind a report's name stands for, or null.</summary>
    /// <param name="name">The name: <c>missing</c>, <c>quality</c>, <c>language</c>, <c>wrong-series</c> or <c>other</c>.</param>
    /// <returns>The kind.</returns>
    public static ReportKind? KindOf(string? name) => name switch
    {
        "missing" => ReportKind.Missing,
        "quality" => ReportKind.Quality,
        "language" => ReportKind.Language,
        "wrong-series" => ReportKind.WrongSeries,
        "other" => ReportKind.Other,
        _ => null,
    };
}

/// <summary>What <c>POST /KasuVideo/Requests/Reports</c> takes.</summary>
public sealed class ReportInput
{
    /// <summary>Gets or sets the series, season or episode.</summary>
    public Guid ItemId { get; set; }

    /// <summary>Gets or sets what is wrong: <c>missing</c>, <c>quality</c>, <c>language</c>, <c>wrong-series</c> or <c>other</c>.</summary>
    public string? Kind { get; set; }

    /// <summary>Gets or sets a note (500 characters).</summary>
    public string? Note { get; set; }
}

/// <summary>What a member says in their report, changed.</summary>
public sealed class ReportNoteInput
{
    /// <summary>Gets or sets the note (500 characters); nothing clears it.</summary>
    public string? Note { get; set; }
}

/// <summary>What a fix takes.</summary>
public sealed class ReportFixInput
{
    /// <summary>Gets or sets the revision seen.</summary>
    public int Revision { get; set; }

    /// <summary>Gets or sets the season, where one is named.</summary>
    public int? Season { get; set; }

    /// <summary>Gets or sets a value indicating whether a search looks for episodes Sonarr doesn't look for too (from now on).</summary>
    public bool AlsoUnmonitored { get; set; }
}

/// <summary>What resolving or dismissing takes.</summary>
public sealed class ReportDecisionInput
{
    /// <summary>Gets or sets the revision seen.</summary>
    public int Revision { get; set; }

    /// <summary>Gets or sets what to tell its reporters (200 characters).</summary>
    public string? Answer { get; set; }
}

/// <summary>What <c>GET /KasuVideo/Requests/Reports/Mine</c> answers.</summary>
/// <param name="Reports">The reports.</param>
public sealed record MyReports(IReadOnlyList<MyReport> Reports);
