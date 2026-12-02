// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.KasuVideoCompanion.Requests;

/// <summary>
/// Reports of problems with series in the library, and their rules: who may report what, the same
/// problem counted once, one open report per member and item (what else they noticed goes in its
/// note, which they may change), and administrators' decisions on a revision they saw. There is no limit on
/// how many open reports a member is in (the owner's decision); the routes limit how often. What an item is comes from the library, never from a browser. Reports are on and off
/// with series requests.
/// </summary>
public sealed class ReportService
{
    /// <summary>The longest note a member may add.</summary>
    public const int MaxNote = 500;

    /// <summary>The longest answer an administrator may give.</summary>
    public const int MaxAnswer = 200;

    /// <summary>How many actions a report keeps, newest.</summary>
    public const int MaxActions = 20;

    private readonly ReportStore _store;
    private readonly RequestGate _gate;
    private readonly IRequestLibrary _library;
    private readonly Func<RequestSettings> _settings;
    private readonly TimeProvider _clock;
    private readonly ILogger<ReportService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="store">Where reports are kept.</param>
    /// <param name="gate">Who may do what.</param>
    /// <param name="library">What items are, and who can see them.</param>
    /// <param name="settings">The current settings.</param>
    /// <param name="clock">The time.</param>
    /// <param name="logger">The log, which never gets a note.</param>
    public ReportService(ReportStore store, RequestGate gate, IRequestLibrary library, Func<RequestSettings> settings, TimeProvider clock, ILogger<ReportService> logger)
    {
        _store = store;
        _gate = gate;
        _library = library;
        _settings = settings;
        _clock = clock;
        _logger = logger;
    }

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    /// <summary>Whether <paramref name="kind"/> can be said of <paramref name="scope"/>: missing episodes not of one episode.</summary>
    /// <param name="kind">What is wrong.</param>
    /// <param name="scope">What it is about.</param>
    /// <returns>Whether it can.</returns>
    public static bool Fits(ReportKind kind, ReportScope scope) =>
        Enum.IsDefined(kind) && Enum.IsDefined(scope) && !(kind == ReportKind.Missing && scope == ReportScope.Episode);

    /// <summary>
    /// Reports a problem with an item the caller can see. The same problem with the same item, open,
    /// counts them in instead.
    /// </summary>
    /// <param name="callerId">Who reports.</param>
    /// <param name="itemId">The series, season or episode.</param>
    /// <param name="kind">What is wrong.</param>
    /// <param name="note">What they add, if anything.</param>
    /// <returns>The report, or why not.</returns>
    public RequestResult<SeriesReport> Report(Guid callerId, Guid itemId, ReportKind kind, string? note) => Guarded<SeriesReport>(() =>
    {
        if (!_settings().Enabled)
        {
            return RequestError.Off;
        }

        if (_gate.Member(callerId).Error is { } refusal)
        {
            return refusal;
        }

        // What can't be seen is answered as what isn't there.
        if (!_library.CanSee(callerId, itemId) || _library.Describe(itemId) is not { } item)
        {
            return RequestError.NotFound;
        }

        if (!Fits(kind, item.Scope))
        {
            return RequestError.NotReportable;
        }

        var said = PlainText.Line(note, MaxNote);
        var now = Now;
        return _store.Update<RequestResult<SeriesReport>>(all =>
        {
            // One open report each per item, whatever is wrong: what else they noticed goes in its note.
            if (all.Any(r => r.IsOpen() && r.Item.ItemId == item.ItemId && r.Reporters.Any(p => p.UserId == callerId)))
            {
                return (RequestError.AlreadyReported, false);
            }

            var same = all.Find(r => r.IsOpen() && r.Kind == kind && r.Item.ItemId == item.ItemId);

            var me = new Reporter(callerId, now, said);
            if (same is not null)
            {
                return (Put(all, same with { Reporters = [.. same.Reporters, me] }, now), true);
            }

            var report = new SeriesReport
            {
                Id = Guid.NewGuid(),
                Revision = 1,
                Kind = kind,
                Item = item,
                Reporters = [me],
                State = ReportState.Open,
                CreatedAt = now,
                ChangedAt = now,
            };
            all.Add(report);
            Trim(all, now);
            _logger.LogInformation("Series report {Report} made ({Kind}, {Scope})", report.Id, kind, item.Scope);
            return (report, true);
        });
    });

    /// <summary>The reports the caller is part of, newest first.</summary>
    /// <param name="callerId">Who asks.</param>
    /// <returns>Their reports, or why not.</returns>
    public RequestResult<IReadOnlyList<SeriesReport>> Mine(Guid callerId) => Guarded<IReadOnlyList<SeriesReport>>(() =>
        _gate.Member(callerId).Error is { } refusal
            ? refusal
            : new RequestResult<IReadOnlyList<SeriesReport>>(_store.All().Where(r => r.Reporters.Any(p => p.UserId == callerId)).Reverse().ToArray(), null));

    /// <summary>Whether reports can be made, and how many open ones the caller is part of.</summary>
    /// <param name="callerId">Who asks.</param>
    /// <returns>How many they have open.</returns>
    public RequestResult<ReportStatus> Status(Guid callerId) => Guarded<ReportStatus>(() =>
    {
        if (_gate.Member(callerId).Error is { } refusal)
        {
            return refusal;
        }

        var on = _settings().Enabled;
        return new ReportStatus(on, on ? _store.All().Count(r => r.IsOpen() && r.Reporters.Any(p => p.UserId == callerId)) : 0);
    });

    /// <summary>Takes the caller out of an open report; one nobody is in any more is withdrawn.</summary>
    /// <param name="callerId">Who takes it back.</param>
    /// <param name="id">The report.</param>
    /// <returns>The report as it is now (without them), or why not.</returns>
    public RequestResult<SeriesReport> Withdraw(Guid callerId, Guid id) => Guarded<SeriesReport>(() =>
        _gate.Member(callerId).Error is { } refusal
            ? refusal
            : _store.Update<RequestResult<SeriesReport>>(all =>
            {
                if (all.Find(r => r.Id == id && r.Reporters.Any(p => p.UserId == callerId)) is not { } report)
                {
                    return (RequestError.NotFound, false);
                }

                if (!report.IsOpen())
                {
                    return (RequestError.State, false);
                }

                var now = Now;
                var left = report.Reporters.Where(p => p.UserId != callerId).ToArray();
                return (Put(all, report with { Reporters = left, State = left.Length == 0 ? ReportState.Withdrawn : ReportState.Open }, now), true);
            }));

    /// <summary>Changes what the caller said in an open report they are part of. The same words change nothing.</summary>
    /// <param name="callerId">Who.</param>
    /// <param name="id">The report.</param>
    /// <param name="note">What they say now; nothing clears it.</param>
    /// <returns>The report, or why not.</returns>
    public RequestResult<SeriesReport> Edit(Guid callerId, Guid id, string? note) => Guarded<SeriesReport>(() =>
        _gate.Member(callerId).Error is { } refusal
            ? refusal
            : _store.Update<RequestResult<SeriesReport>>(all =>
            {
                if (all.Find(r => r.Id == id && r.Reporters.Any(p => p.UserId == callerId)) is not { } report)
                {
                    return (RequestError.NotFound, false);
                }

                if (!report.IsOpen())
                {
                    return (RequestError.State, false);
                }

                var said = PlainText.Line(note, MaxNote);
                if (report.Reporters.First(p => p.UserId == callerId).Note == said)
                {
                    return (report, false);
                }

                var now = Now;
                var reporters = report.Reporters.Select(p => p.UserId == callerId ? p with { Note = said, EditedAt = now } : p).ToArray();
                return (Put(all, report with { Reporters = reporters }, now), true);
            }));

    /// <summary>Every report, for administrators.</summary>
    /// <param name="adminId">Who asks.</param>
    /// <returns>The reports, oldest first, or why not.</returns>
    public RequestResult<IReadOnlyList<SeriesReport>> Queue(Guid adminId) => Guarded<IReadOnlyList<SeriesReport>>(() =>
        _gate.Admin(adminId).Error is { } refusal ? refusal : new RequestResult<IReadOnlyList<SeriesReport>>(_store.All(), null));

    /// <summary>One report, for administrators.</summary>
    /// <param name="adminId">Who asks.</param>
    /// <param name="id">The report.</param>
    /// <returns>The report, or why not.</returns>
    public RequestResult<SeriesReport> Get(Guid adminId, Guid id) => Guarded<SeriesReport>(() =>
        _gate.Admin(adminId).Error is { } refusal ? refusal
        : _store.All().FirstOrDefault(r => r.Id == id) is { } report ? report
        : RequestError.NotFound);

    /// <summary>Says an open report is fixed; its reporters read <paramref name="answer"/>.</summary>
    /// <param name="adminId">Who decides.</param>
    /// <param name="id">The report.</param>
    /// <param name="revision">The revision they saw.</param>
    /// <param name="answer">What they tell its reporters, if anything.</param>
    /// <returns>The report, or why not.</returns>
    public RequestResult<SeriesReport> Resolve(Guid adminId, Guid id, int revision, string? answer) =>
        Decide(adminId, id, revision, r => r with { State = ReportState.Resolved, DecidedBy = adminId, Answer = PlainText.Line(answer, MaxAnswer) });

    /// <summary>Says there is nothing to fix; its reporters read <paramref name="answer"/>.</summary>
    /// <param name="adminId">Who decides.</param>
    /// <param name="id">The report.</param>
    /// <param name="revision">The revision they saw.</param>
    /// <param name="answer">What they tell its reporters, if anything.</param>
    /// <returns>The report, or why not.</returns>
    public RequestResult<SeriesReport> Dismiss(Guid adminId, Guid id, int revision, string? answer) =>
        Decide(adminId, id, revision, r => r with { State = ReportState.Dismissed, DecidedBy = adminId, Answer = PlainText.Line(answer, MaxAnswer) });

    /// <summary>Notes something an administrator did about an open report (a search, a season added, a file replaced).</summary>
    /// <param name="adminId">Who did it.</param>
    /// <param name="id">The report.</param>
    /// <param name="revision">The revision they saw.</param>
    /// <param name="what">What.</param>
    /// <param name="season">The season, if one.</param>
    /// <param name="outcome">What the target said.</param>
    /// <returns>The report, or why not.</returns>
    public RequestResult<SeriesReport> Note(Guid adminId, Guid id, int revision, string what, int? season, string outcome) =>
        Decide(adminId, id, revision, r => r with { Actions = [.. r.Actions.TakeLast(MaxActions - 1), new ReportAction(Now, adminId, what, season, outcome)] });

    /// <summary>Takes a deleted user out of every report; one nobody is in any more goes.</summary>
    /// <param name="userId">The user.</param>
    public void Forget(Guid userId) =>
        _store.Update(all =>
        {
            var touched = 0;
            for (var i = all.Count - 1; i >= 0; i--)
            {
                var report = all[i];
                if (!report.Reporters.Any(p => p.UserId == userId))
                {
                    continue;
                }

                touched++;
                var left = report.Reporters.Where(p => p.UserId != userId).ToArray();
                if (left.Length == 0)
                {
                    all.RemoveAt(i);
                }
                else
                {
                    all[i] = report with { Reporters = left, Revision = report.Revision + 1, ChangedAt = Now };
                }
            }

            return (touched, touched > 0);
        });

    /// <summary>Drops closed reports kept long enough.</summary>
    public void Prune() =>
        _store.Update(all =>
        {
            var before = all.Count;
            Trim(all, Now);
            return (before, all.Count != before);
        });

    /// <summary>Everyone who is in a report, for finding who was deleted.</summary>
    /// <returns>The users.</returns>
    public IReadOnlyCollection<Guid> Reporters() => _store.All().SelectMany(r => r.Reporters).Select(p => p.UserId).ToHashSet();

    private static SeriesReport Put(List<SeriesReport> all, SeriesReport changed, DateTime now)
    {
        var next = changed with { Revision = changed.Revision + 1, ChangedAt = now };
        all[all.FindIndex(r => r.Id == changed.Id)] = next;
        return next;
    }

    private static void Trim(List<SeriesReport> all, DateTime now) =>
        all.RemoveAll(r => !r.IsOpen() && now - r.ChangedAt >= RequestService.ClosedKept);

    private RequestResult<SeriesReport> Decide(Guid adminId, Guid id, int revision, Func<SeriesReport, SeriesReport> change) => Guarded<SeriesReport>(() =>
        _gate.Admin(adminId).Error is { } refusal
            ? refusal
            : _store.Update<RequestResult<SeriesReport>>(all =>
            {
                if (all.Find(r => r.Id == id) is not { } report)
                {
                    return (RequestError.NotFound, false);
                }

                if (report.Revision != revision)
                {
                    return (RequestError.Changed, false);
                }

                if (!report.IsOpen())
                {
                    return (RequestError.State, false);
                }

                var now = Now;
                var next = Put(all, change(report), now);
                Trim(all, now);
                return (next, true);
            }));

    private RequestResult<T> Guarded<T>(Func<RequestResult<T>> act)
        where T : class
    {
        try
        {
            return act();
        }
        catch (RequestStoreException e)
        {
            _logger.LogError(e, "Series reports are unavailable");
            return RequestError.StoreUnavailable;
        }
    }
}

/// <summary>What <c>GET /KasuVideo/Requests/Reports/Status</c> answers.</summary>
/// <param name="Enabled">Whether reports can be made.</param>
/// <param name="Open">How many open reports the caller is part of.</param>
public sealed record ReportStatus(bool Enabled, int Open);
