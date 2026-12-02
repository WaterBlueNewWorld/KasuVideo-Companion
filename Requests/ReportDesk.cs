// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

namespace Jellyfin.Plugin.KasuVideoCompanion.Requests;

/// <summary>A report as one of its reporters sees it: never who else, who decided, or what Sonarr has.</summary>
/// <param name="Id">The report.</param>
/// <param name="Kind">What is wrong.</param>
/// <param name="Item">What it is about.</param>
/// <param name="Note">What they said.</param>
/// <param name="Others">How many others reported it too.</param>
/// <param name="State">Where it is: <c>open</c>, <c>resolved</c>, <c>dismissed</c> or <c>withdrawn</c>.</param>
/// <param name="Answer">What an administrator told them.</param>
/// <param name="WorkedOn">Whether an administrator has done something about it already.</param>
/// <param name="CreatedAt">When they reported it.</param>
/// <param name="ChangedAt">When it last changed.</param>
public sealed record MyReport(Guid Id, string Kind, ReportedItem Item, string? Note, int Others, string State, string? Answer, bool WorkedOn, DateTime CreatedAt, DateTime ChangedAt);

/// <summary>Someone who reported, as administrators see them.</summary>
/// <param name="Name">Their name; null when they're gone.</param>
/// <param name="At">When.</param>
/// <param name="Note">What they said.</param>
/// <param name="EditedAt">When they last changed it; null if never.</param>
public sealed record ReporterView(string? Name, DateTime At, string? Note, DateTime? EditedAt);

/// <summary>Something done about a report, as administrators see it.</summary>
/// <param name="At">When.</param>
/// <param name="ByName">Who; null when they're gone.</param>
/// <param name="What"><c>search</c>, <c>add-season</c> or <c>replace</c>.</param>
/// <param name="Season">The season, if one.</param>
/// <param name="Outcome"><c>ok</c>, or what went wrong.</param>
public sealed record ActionView(DateTime At, string? ByName, string What, int? Season, string Outcome);

/// <summary>A report as administrators see it.</summary>
/// <param name="Id">The report.</param>
/// <param name="Revision">Its revision, to decide with.</param>
/// <param name="Kind">What is wrong.</param>
/// <param name="Item">What it is about.</param>
/// <param name="Reporters">Who reported it, first first.</param>
/// <param name="State">Where it is.</param>
/// <param name="DecidedByName">Who decided on it last.</param>
/// <param name="Answer">What they told its reporters.</param>
/// <param name="Actions">What was done about it, oldest first.</param>
/// <param name="CreatedAt">When it was made.</param>
/// <param name="ChangedAt">When it last changed.</param>
public sealed record QueuedReport(Guid Id, int Revision, string Kind, ReportedItem Item, IReadOnlyList<ReporterView> Reporters, string State, string? DecidedByName, string? Answer, IReadOnlyList<ActionView> Actions, DateTime CreatedAt, DateTime ChangedAt);

/// <summary>A page of the reports.</summary>
/// <param name="Total">How many there are in all.</param>
/// <param name="Reports">Those on this page.</param>
public sealed record ReportPage(int Total, IReadOnlyList<QueuedReport> Reports);

/// <summary>A season, as Sonarr has it, for a report.</summary>
/// <param name="Number">Its number; 0 is the specials.</param>
/// <param name="Monitored">Whether Sonarr looks for its episodes.</param>
/// <param name="Episodes">How many it lists.</param>
/// <param name="Aired">How many of them have aired.</param>
/// <param name="Files">How many have a file.</param>
/// <param name="Missing">The numbers of those aired, monitored and without a file.</param>
/// <param name="MoreToCome">Whether an episode of it is still to air.</param>
/// <param name="Unmonitored">
/// In a season Sonarr looks for, those aired and without a file that it doesn't look for: maybe on
/// purpose, so they are looked for only when an administrator says so.
/// </param>
public sealed record SeasonFacts(int Number, bool Monitored, int Episodes, int Aired, int Files, IReadOnlyList<int> Missing, bool MoreToCome, IReadOnlyList<UnmonitoredEpisode> Unmonitored);

/// <summary>An episode Sonarr doesn't look for, as an administrator is asked about it.</summary>
/// <param name="Number">Its number in its season.</param>
/// <param name="Title">Its title, if Sonarr has one.</param>
/// <param name="AiredAt">When it aired, if Sonarr knows.</param>
public sealed record UnmonitoredEpisode(int Number, string? Title, DateTime? AiredAt);

/// <summary>An episode, as Sonarr has it, for a report about it.</summary>
/// <param name="Number">Its number.</param>
/// <param name="Monitored">Whether Sonarr looks for it.</param>
/// <param name="File">Its file, if it has one.</param>
public sealed record EpisodeFacts(int Number, bool Monitored, TargetFile? File);

/// <summary>What Sonarr knows about what a report is about, and what can be done about it from here.</summary>
/// <param name="InTarget">Whether Sonarr has the series (by its TVDB id).</param>
/// <param name="Title">Its title in Sonarr.</param>
/// <param name="TvdbId">The TVDB id it was looked for by.</param>
/// <param name="Seasons">Its seasons: all for a series, the one for a season or an episode.</param>
/// <param name="Episode">The episode, for an episode report.</param>
/// <param name="Can">What can be done: <c>search</c>, <c>add-season</c>, <c>replace</c>.</param>
public sealed record ReportFacts(bool InTarget, string? Title, int TvdbId, IReadOnlyList<SeasonFacts> Seasons, EpisodeFacts? Episode, IReadOnlyList<string> Can);

/// <summary>
/// Where reports and the target meet: what each side is told, what Sonarr knows about a report,
/// and the one-press fixes. Every id sent to Sonarr is read from it here, for the report's own
/// series, season and episode; a browser only names the report and, to add one, a season.
/// </summary>
public sealed class ReportDesk
{
    /// <summary>The most seasons a series' facts cover.</summary>
    public const int MaxSeasons = 60;

    /// <summary>The most episodes one search names.</summary>
    public const int MaxSearch = 100;

    private readonly ReportService _reports;
    private readonly IReportTarget _target;
    private readonly Func<RequestConfig> _config;
    private readonly IRequestPeople _people;
    private readonly TimeProvider _clock;

    /// <summary>Creates the desk.</summary>
    /// <param name="reports">The reports.</param>
    /// <param name="target">Sonarr.</param>
    /// <param name="config">The current settings, with the key.</param>
    /// <param name="people">Who is who, for names.</param>
    /// <param name="clock">The time.</param>
    public ReportDesk(ReportService reports, IReportTarget target, Func<RequestConfig> config, IRequestPeople people, TimeProvider clock)
    {
        _reports = reports;
        _target = target;
        _config = config;
        _people = people;
        _clock = clock;
    }

    /// <summary>The caller's reports, as they see them, newest first.</summary>
    /// <param name="callerId">Who asks.</param>
    /// <returns>Their reports, or why not.</returns>
    public RequestResult<IReadOnlyList<MyReport>> Mine(Guid callerId)
    {
        var mine = _reports.Mine(callerId);
        return mine.Value is { } reports ? new RequestResult<IReadOnlyList<MyReport>>(reports.Select(r => Told(r, callerId)).ToArray(), null) : mine.Error!;
    }

    /// <summary>Reports a problem; answered as the caller sees it.</summary>
    /// <param name="callerId">Who reports.</param>
    /// <param name="itemId">The item.</param>
    /// <param name="kind">What is wrong.</param>
    /// <param name="note">What they add.</param>
    /// <returns>The report, or why not.</returns>
    public RequestResult<MyReport> Report(Guid callerId, Guid itemId, ReportKind kind, string? note)
    {
        var made = _reports.Report(callerId, itemId, kind, note);
        return made.Value is { } report ? Told(report, callerId) : made.Error!;
    }

    /// <summary>Takes back the caller's part in a report.</summary>
    /// <param name="callerId">Who.</param>
    /// <param name="id">The report.</param>
    /// <returns>Nothing, or why not.</returns>
    public RequestError? Withdraw(Guid callerId, Guid id) => _reports.Withdraw(callerId, id).Error;

    /// <summary>Changes what the caller said in an open report of theirs.</summary>
    /// <param name="callerId">Who.</param>
    /// <param name="id">The report.</param>
    /// <param name="note">What they say now.</param>
    /// <returns>The report as they see it, or why not.</returns>
    public RequestResult<MyReport> Edit(Guid callerId, Guid id, string? note)
    {
        var edited = _reports.Edit(callerId, id, note);
        return edited.Value is { } report ? Told(report, callerId) : edited.Error!;
    }

    /// <summary>A page of the reports: the open ones oldest first, the closed ones newest first.</summary>
    /// <param name="adminId">Who asks.</param>
    /// <param name="closed">Whether the closed ones are wanted.</param>
    /// <param name="start">How many to pass over.</param>
    /// <param name="limit">How many at most.</param>
    /// <returns>The page, or why not.</returns>
    public RequestResult<ReportPage> Queue(Guid adminId, bool closed, int start, int limit)
    {
        var all = _reports.Queue(adminId);
        if (all.Value is not { } reports)
        {
            return all.Error!;
        }

        if (start < 0 || limit is < 1 or > RequestDesk.LargestPage)
        {
            return RequestError.BadPage;
        }

        var wanted = closed ? reports.Where(r => !r.IsOpen()).OrderByDescending(r => r.ChangedAt).ToArray() : reports.Where(r => r.IsOpen()).ToArray();
        return new ReportPage(wanted.Length, wanted.Skip(start).Take(limit).Select(Seen).ToArray());
    }

    /// <summary>A report, as administrators see it.</summary>
    /// <param name="result">What a decision gave.</param>
    /// <returns>The report, or why not.</returns>
    public RequestResult<QueuedReport> Seen(RequestResult<SeriesReport> result) => result.Value is { } report ? Seen(report) : result.Error!;

    /// <summary>What Sonarr knows about what a report is about.</summary>
    /// <param name="adminId">Who asks.</param>
    /// <param name="id">The report.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>The facts, or why not.</returns>
    public async Task<RequestResult<ReportFacts>> FactsAsync(Guid adminId, Guid id, CancellationToken cancellationToken)
    {
        var got = _reports.Get(adminId, id);
        if (got.Value is not { } report)
        {
            return got.Error!;
        }

        var looked = await LookAsync(report, cancellationToken).ConfigureAwait(false);
        return looked.Facts is { } facts ? facts : looked.Error!;
    }

    /// <summary>
    /// Has Sonarr look for the report's episode, or for the episodes of its season (or of
    /// <paramref name="season"/>, for a series) that aired and have no file, of the seasons it looks
    /// for. Episodes of those it doesn't look for are left alone (that may be on purpose), unless
    /// <paramref name="alsoUnmonitored"/>: then it looks for them from now on too, and that is noted.
    /// </summary>
    /// <param name="adminId">Who.</param>
    /// <param name="id">The report.</param>
    /// <param name="revision">The revision they saw.</param>
    /// <param name="season">For a series report, one season only.</param>
    /// <param name="alsoUnmonitored">Whether the administrator said to look for those it doesn't look for too.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>The report, or why not.</returns>
    public Task<RequestResult<QueuedReport>> SearchAsync(Guid adminId, Guid id, int revision, int? season, bool alsoUnmonitored, CancellationToken cancellationToken) =>
        ActAsync(adminId, id, revision, alsoUnmonitored ? "search-unmonitored" : "search", season, async (report, show, config) =>
        {
            var item = report.Item;
            if (item.Scope == ReportScope.Episode)
            {
                var episode = await EpisodeAsync(config, show, item, cancellationToken).ConfigureAwait(false);
                return episode.Value is { } found ? await _target.SearchAsync(config, [found.Id], cancellationToken).ConfigureAwait(false) : Failed(episode.Reply);
            }

            var seasons = item.Scope == ReportScope.Season ? [item.Season!.Value] : season is { } one ? [one] : show.Seasons.Where(s => s.Monitored).Select(s => s.Number).Take(MaxSeasons).ToArray();
            if (seasons.Any(s => show.Seasons.All(x => x.Number != s)))
            {
                return Failed(TargetReply.None);
            }

            var missing = new List<int>();
            var unmonitored = new List<int>();
            foreach (var number in seasons)
            {
                var episodes = await _target.EpisodesAsync(config, show.Id, number, cancellationToken).ConfigureAwait(false);
                if (episodes.Value is not { } list)
                {
                    return Failed(episodes.Reply);
                }

                missing.AddRange(list.Where(e => e.Monitored && e.FileId is null && Aired(e)).Select(e => e.Id));
                if (alsoUnmonitored && show.Seasons.First(s => s.Number == number).Monitored)
                {
                    unmonitored.AddRange(list.Where(e => !e.Monitored && e.FileId is null && Aired(e)).Select(e => e.Id));
                }
            }

            if (missing.Count + unmonitored.Count == 0)
            {
                return RequestError.NothingToDo;
            }

            if (unmonitored.Count > 0)
            {
                var monitored = await _target.MonitorEpisodesAsync(config, unmonitored.Take(MaxSearch).ToArray(), cancellationToken).ConfigureAwait(false);
                if (monitored != TargetReply.Ok)
                {
                    return monitored;
                }
            }

            return await _target.SearchAsync(config, missing.Concat(unmonitored).Take(MaxSearch).ToArray(), cancellationToken).ConfigureAwait(false);
        }, cancellationToken);

    /// <summary>
    /// Has Sonarr look for a season from now on (its episodes too), and for those of them that aired
    /// and have no file. Only for missing episodes, and only a season Sonarr doesn't look for yet.
    /// </summary>
    /// <param name="adminId">Who.</param>
    /// <param name="id">The report.</param>
    /// <param name="revision">The revision they saw.</param>
    /// <param name="season">The season; for a season report, it must be that one.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>The report, or why not.</returns>
    public Task<RequestResult<QueuedReport>> AddSeasonAsync(Guid adminId, Guid id, int revision, int season, CancellationToken cancellationToken) =>
        ActAsync(adminId, id, revision, "add-season", season, async (report, show, config) =>
        {
            if (report.Kind != ReportKind.Missing || report.Item.Scope == ReportScope.Episode
                || (report.Item.Scope == ReportScope.Season && report.Item.Season != season))
            {
                return RequestError.NotReportable;
            }

            if (show.Seasons.FirstOrDefault(s => s.Number == season) is not { } there)
            {
                return Failed(TargetReply.None);
            }

            if (there.Monitored)
            {
                return RequestError.NothingToDo;
            }

            var episodes = await _target.EpisodesAsync(config, show.Id, season, cancellationToken).ConfigureAwait(false);
            if (episodes.Value is not { } list)
            {
                return Failed(episodes.Reply);
            }

            var monitored = await _target.MonitorAsync(config, show.Id, season, list.Select(e => e.Id).ToArray(), cancellationToken).ConfigureAwait(false);
            var wanted = list.Where(e => e.FileId is null && Aired(e)).Select(e => e.Id).Take(MaxSearch).ToArray();
            return monitored != TargetReply.Ok || wanted.Length == 0
                ? monitored
                : await _target.SearchAsync(config, wanted, cancellationToken).ConfigureAwait(false);
        }, cancellationToken);

    /// <summary>
    /// Has Sonarr delete the report's episode's file and look for another. Only for an episode, and
    /// only when it has a file: KasuVideo asks the administrator first.
    /// </summary>
    /// <param name="adminId">Who.</param>
    /// <param name="id">The report.</param>
    /// <param name="revision">The revision they saw.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>The report, or why not.</returns>
    public Task<RequestResult<QueuedReport>> ReplaceAsync(Guid adminId, Guid id, int revision, CancellationToken cancellationToken) =>
        ActAsync(adminId, id, revision, "replace", null, async (report, show, config) =>
        {
            if (report.Item.Scope != ReportScope.Episode || report.Kind is ReportKind.Missing or ReportKind.WrongSeries)
            {
                return RequestError.NotReportable;
            }

            var episode = await EpisodeAsync(config, show, report.Item, cancellationToken).ConfigureAwait(false);
            if (episode.Value is not { } found)
            {
                return Failed(episode.Reply);
            }

            if (found.FileId is not { } file)
            {
                return RequestError.NothingToDo;
            }

            var deleted = await _target.DeleteFileAsync(config, file, cancellationToken).ConfigureAwait(false);
            if (deleted is not (TargetReply.Ok or TargetReply.None))
            {
                return deleted;
            }

            var monitored = found.Monitored ? TargetReply.Ok : await _target.MonitorAsync(config, show.Id, report.Item.Season!.Value, [found.Id], cancellationToken).ConfigureAwait(false);
            return monitored != TargetReply.Ok ? monitored : await _target.SearchAsync(config, [found.Id], cancellationToken).ConfigureAwait(false);
        }, cancellationToken);

    private static RequestError Failed(TargetReply reply) => reply == TargetReply.None ? RequestError.NotInTarget : RequestError.SonarrUnavailable;

    private static string NameOf(ReportKind kind) => kind switch
    {
        ReportKind.Missing => "missing",
        ReportKind.Quality => "quality",
        ReportKind.Language => "language",
        ReportKind.WrongSeries => "wrong-series",
        _ => "other",
    };

    private static string NameOf(ReportState state) => state switch
    {
        ReportState.Resolved => "resolved",
        ReportState.Dismissed => "dismissed",
        ReportState.Withdrawn => "withdrawn",
        _ => "open",
    };

    private bool Aired(TargetEpisode episode) => episode.AirsAt is { } at && at <= _clock.GetUtcNow().UtcDateTime;

    /// <summary>A report as <paramref name="callerId"/>, one of its reporters, sees it.</summary>
    private static MyReport Told(SeriesReport report, Guid callerId)
    {
        var me = report.Reporters.First(p => p.UserId == callerId);
        return new MyReport(report.Id, NameOf(report.Kind), report.Item, me.Note, report.Reporters.Count(p => p.UserId != callerId), NameOf(report.State), report.Answer, report.Actions.Count > 0, me.At, report.ChangedAt);
    }

    private QueuedReport Seen(SeriesReport report) => new(
        report.Id,
        report.Revision,
        NameOf(report.Kind),
        report.Item,
        report.Reporters.Select(p => new ReporterView(_people.Find(p.UserId)?.Name, p.At, p.Note, p.EditedAt)).ToArray(),
        NameOf(report.State),
        report.DecidedBy is { } by ? _people.Find(by)?.Name : null,
        report.Answer,
        report.Actions.Select(a => new ActionView(a.At, _people.Find(a.By)?.Name, a.What, a.Season, a.Outcome)).ToArray(),
        report.CreatedAt,
        report.ChangedAt);

    private async Task<TargetAnswer<TargetEpisode>> EpisodeAsync(RequestConfig config, TargetShow show, ReportedItem item, CancellationToken cancellationToken)
    {
        if (show.Seasons.All(s => s.Number != item.Season))
        {
            return new TargetAnswer<TargetEpisode>(TargetReply.None, null);
        }

        var episodes = await _target.EpisodesAsync(config, show.Id, item.Season!.Value, cancellationToken).ConfigureAwait(false);
        return episodes.Value is not { } list ? new TargetAnswer<TargetEpisode>(episodes.Reply, null)
            : list.FirstOrDefault(e => e.Number == item.Episode) is { } found ? new TargetAnswer<TargetEpisode>(TargetReply.Ok, found)
            : new TargetAnswer<TargetEpisode>(TargetReply.None, null);
    }

    private async Task<(ReportFacts? Facts, RequestError? Error)> LookAsync(SeriesReport report, CancellationToken cancellationToken)
    {
        var item = report.Item;
        var config = _config();
        if (item.TvdbId <= 0)
        {
            return (new ReportFacts(false, null, 0, [], null, []), null);
        }

        var show = await _target.ShowAsync(config, item.TvdbId, cancellationToken).ConfigureAwait(false);
        if (show.Reply == TargetReply.None)
        {
            return (new ReportFacts(false, null, item.TvdbId, [], null, []), null);
        }

        if (show.Value is not { } found)
        {
            return (null, RequestError.SonarrUnavailable);
        }

        var numbers = item.Scope == ReportScope.Series ? found.Seasons.Select(s => s.Number).Take(MaxSeasons).ToArray() : [item.Season!.Value];
        var seasons = new List<SeasonFacts>();
        EpisodeFacts? episodeFacts = null;
        foreach (var number in numbers.Where(n => found.Seasons.Any(s => s.Number == n)))
        {
            var there = found.Seasons.First(s => s.Number == number);
            var episodes = await _target.EpisodesAsync(config, found.Id, number, cancellationToken).ConfigureAwait(false);
            if (episodes.Value is not { } list)
            {
                return (null, RequestError.SonarrUnavailable);
            }

            var aired = list.Where(Aired).ToArray();
            seasons.Add(new SeasonFacts(
                number,
                there.Monitored,
                list.Count,
                aired.Length,
                list.Count(e => e.FileId is not null),
                aired.Where(e => e.Monitored && e.FileId is null).Select(e => e.Number).Take(MaxSearch).ToArray(),
                there.MoreToCome,
                there.Monitored ? aired.Where(e => !e.Monitored && e.FileId is null).Select(e => new UnmonitoredEpisode(e.Number, e.Title, e.AirsAt)).Take(MaxSearch).ToArray() : []));
            if (item.Scope == ReportScope.Episode && list.FirstOrDefault(e => e.Number == item.Episode) is { } episode)
            {
                var file = episode.FileId is { } fileId ? await _target.FileAsync(config, fileId, cancellationToken).ConfigureAwait(false) : null;
                if (file is { Value: null, Reply: not TargetReply.None })
                {
                    return (null, RequestError.SonarrUnavailable);
                }

                episodeFacts = new EpisodeFacts(episode.Number, episode.Monitored, file?.Value);
            }
        }

        var can = new List<string>();
        if (report.IsOpen())
        {
            if (item.Scope == ReportScope.Episode ? episodeFacts is not null : seasons.Any(s => s.Missing.Count > 0 || s.Unmonitored.Count > 0))
            {
                can.Add("search");
            }

            if (report.Kind == ReportKind.Missing && seasons.Any(s => !s.Monitored))
            {
                can.Add("add-season");
            }

            if (item.Scope == ReportScope.Episode && report.Kind is not (ReportKind.Missing or ReportKind.WrongSeries) && episodeFacts?.File is not null)
            {
                can.Add("replace");
            }
        }

        return (new ReportFacts(true, found.Title, item.TvdbId, seasons, episodeFacts, can), null);
    }

    private async Task<RequestResult<QueuedReport>> ActAsync(
        Guid adminId,
        Guid id,
        int revision,
        string what,
        int? season,
        Func<SeriesReport, TargetShow, RequestConfig, Task<OneOf>> act,
        CancellationToken cancellationToken)
    {
        var got = _reports.Get(adminId, id);
        if (got.Value is not { } report)
        {
            return got.Error!;
        }

        if (report.Revision != revision)
        {
            return RequestError.Changed;
        }

        if (!report.IsOpen())
        {
            return RequestError.State;
        }

        if (report.Item.TvdbId <= 0)
        {
            return RequestError.NotInTarget;
        }

        var config = _config();
        var show = await _target.ShowAsync(config, report.Item.TvdbId, cancellationToken).ConfigureAwait(false);
        if (show.Value is not { } found)
        {
            return Failed(show.Reply);
        }

        var done = await act(report, found, config).ConfigureAwait(false);
        if (done.Error is { } refusal)
        {
            return refusal;
        }

        // What Sonarr refused is noted too: an administrator reads it in the report.
        if (done.Reply == TargetReply.Unavailable)
        {
            return RequestError.SonarrUnavailable;
        }

        var outcome = done.Reply switch
        {
            TargetReply.Ok => "ok",
            TargetReply.Refused => "refused",
            TargetReply.None => "gone",
            _ => "refused",
        };
        return Seen(_reports.Note(adminId, id, revision, what, season, outcome));
    }

    /// <summary>What an action came to: a refusal of the companion's own, or what the target said.</summary>
    private readonly record struct OneOf(RequestError? Error, TargetReply Reply)
    {
        public static implicit operator OneOf(RequestError error) => new(error, TargetReply.Ok);

        public static implicit operator OneOf(TargetReply reply) => new(null, reply);
    }
}
