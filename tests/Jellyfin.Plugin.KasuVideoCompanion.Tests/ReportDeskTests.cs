// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using Jellyfin.Plugin.KasuVideoCompanion.Api;
using Jellyfin.Plugin.KasuVideoCompanion.Requests;
using Microsoft.Extensions.Logging.Abstractions;
using static Jellyfin.Plugin.KasuVideoCompanion.Tests.RequestWorld;

namespace Jellyfin.Plugin.KasuVideoCompanion.Tests;

/// <summary>A Sonarr for reports: a series with seasons and episodes, and what was asked of it.</summary>
public sealed class FakeReportTarget : IReportTarget
{
    public TargetShow? Show { get; set; }

    public Dictionary<int, List<TargetEpisode>> Episodes { get; } = [];

    public Dictionary<int, TargetFile> Files { get; } = [];

    public TargetReply Fails { get; set; } = TargetReply.Ok;

    /// <summary>Gets or sets what the writes answer.</summary>
    public TargetReply Writes { get; set; } = TargetReply.Ok;

    public List<string> Calls { get; } = [];

    public Task<TargetAnswer<TargetShow>> ShowAsync(RequestConfig to, int tvdbId, CancellationToken cancellationToken)
    {
        Calls.Add($"show {tvdbId}");
        return Task.FromResult(Fails != TargetReply.Ok ? new TargetAnswer<TargetShow>(Fails, null)
            : Show is null ? new TargetAnswer<TargetShow>(TargetReply.None, null)
            : new TargetAnswer<TargetShow>(TargetReply.Ok, Show));
    }

    /// <summary>Gets or sets what asking for a season's episodes answers instead of them, if anything.</summary>
    public TargetReply? EpisodesFail { get; set; }

    public Task<TargetAnswer<IReadOnlyList<TargetEpisode>>> EpisodesAsync(RequestConfig to, int seriesId, int season, CancellationToken cancellationToken)
    {
        Calls.Add($"episodes {seriesId} {season}");
        return Task.FromResult(EpisodesFail is { } fails
            ? new TargetAnswer<IReadOnlyList<TargetEpisode>>(fails, null)
            : new TargetAnswer<IReadOnlyList<TargetEpisode>>(TargetReply.Ok, Episodes.GetValueOrDefault(season) ?? []));
    }

    public Task<TargetAnswer<TargetFile>> FileAsync(RequestConfig to, int fileId, CancellationToken cancellationToken)
    {
        Calls.Add($"file {fileId}");
        return Task.FromResult(Files.TryGetValue(fileId, out var file) ? new TargetAnswer<TargetFile>(TargetReply.Ok, file) : new TargetAnswer<TargetFile>(TargetReply.None, null));
    }

    public Task<TargetReply> SearchAsync(RequestConfig to, IReadOnlyList<int> episodeIds, CancellationToken cancellationToken)
    {
        Calls.Add("search " + string.Join(',', episodeIds));
        return Task.FromResult(Writes);
    }

    public Task<TargetReply> MonitorAsync(RequestConfig to, int seriesId, int season, IReadOnlyList<int> episodeIds, CancellationToken cancellationToken)
    {
        Calls.Add($"monitor {seriesId} {season} " + string.Join(',', episodeIds));
        return Task.FromResult(Writes);
    }

    public Task<TargetReply> MonitorEpisodesAsync(RequestConfig to, IReadOnlyList<int> episodeIds, CancellationToken cancellationToken)
    {
        Calls.Add("monitor-episodes " + string.Join(',', episodeIds));
        return Task.FromResult(Writes);
    }

    public Task<TargetReply> DeleteFileAsync(RequestConfig to, int fileId, CancellationToken cancellationToken)
    {
        Calls.Add($"delete {fileId}");
        return Task.FromResult(Writes);
    }
}

/// <summary>Reports and Sonarr: what each side is told, what Sonarr knows, and the one-press fixes.</summary>
public sealed class ReportDeskTests
{
    private static readonly Guid SeriesId = Guid.NewGuid();
    private static readonly Guid SeasonId = Guid.NewGuid();
    private static readonly Guid EpisodeId = Guid.NewGuid();
    private static readonly DateTime Past = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Future = new(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private readonly RequestWorld _world = new();
    private readonly FakeLibrary _library = new();
    private readonly FakeReportTarget _target = new();
    private readonly ReportService _reports;
    private readonly ReportDesk _desk;

    public ReportDeskTests()
    {
        _world.People.People[Mika] = new RequestPerson(false, false, false) { Name = "Mika" };
        _world.People.People[Rin] = new RequestPerson(false, false, false) { Name = "Rin" };
        _world.People.People[Admin] = new RequestPerson(true, false, false) { Name = "Boss" };
        _library.Items[SeriesId] = new ReportedItem(SeriesId, ReportScope.Series, SeriesId, "Elf", 100, 5, null, null, null, null);
        _library.Items[SeasonId] = new ReportedItem(SeasonId, ReportScope.Season, SeriesId, "Elf", 100, 5, 1, null, null, null);
        _library.Items[EpisodeId] = new ReportedItem(EpisodeId, ReportScope.Episode, SeriesId, "Elf", 100, 5, 1, 2, null, "Two");
        _reports = new ReportService(new ReportStore(new FakeRequestFile(), _world.Clock), new RequestGate(_world.People), _library, () => _world.Settings, _world.Clock, NullLogger<ReportService>.Instance);
        _desk = new ReportDesk(_reports, _target, () => new RequestConfig { SonarrUrl = "http://s", SonarrKey = "k" }, _world.People, _world.Clock);

        // Season 1 monitored: 1 has a file, 2 has a file, 3 aired without one, 4 is to come.
        // Season 2 not monitored: two aired, no files. Season 3 not monitored, all to come.
        _target.Show = new TargetShow(7, "Elf on Sonarr", [new(1, true, true), new(2, false, false), new(3, false, true)]);
        _target.Episodes[1] = [new(11, 1, true, 101, Past), new(12, 2, true, 102, Past), new(13, 3, true, null, Past), new(14, 4, true, null, Future)];
        _target.Episodes[2] = [new(21, 1, false, null, Past), new(22, 2, false, null, Past)];
        _target.Episodes[3] = [new(31, 1, false, null, Future)];
        _target.Files[102] = new TargetFile(102, "HDTV-720p", ["Japanese"], ["jpn"], ["eng", "spa"], 123456);
    }

    /// <summary>One more member.</summary>
    private Guid Another()
    {
        var id = Guid.NewGuid();
        _world.People.People[id] = new RequestPerson(false, false, false) { Name = "Another" };
        return id;
    }

    private SeriesReport Made(Guid who, Guid item, ReportKind kind) => _reports.Report(who, item, kind, "note of " + who.ToString()[..4]).Value!;

    private SeriesReport Now(Guid id) => _reports.Get(Admin, id).Value!;

    // --- what each side is told -----------------------------------------------------------
    [Fact]
    public void AReporterIsToldTheirsAndHowManyElseNeverWho()
    {
        var report = Made(Mika, EpisodeId, ReportKind.Quality);
        Made(Rin, EpisodeId, ReportKind.Quality);
        var mine = _desk.Mine(Mika).Value!.Single();
        Assert.Equal(("quality", "open", 1, "note of 1111", false), (mine.Kind, mine.State, mine.Others, mine.Note, mine.WorkedOn));
        Assert.Equal(_library.Items[EpisodeId], mine.Item);
        Assert.Equal(
            ["Answer", "ChangedAt", "CreatedAt", "Id", "Item", "Kind", "Note", "Others", "State", "WorkedOn"],
            typeof(MyReport).GetProperties().Select(p => p.Name).Where(n => n != "EqualityContract").Order());
        _reports.Note(Admin, report.Id, Now(report.Id).Revision, "search", null, "ok");
        Assert.True(_desk.Mine(Mika).Value!.Single().WorkedOn);
        Assert.Equal(("note of 2222", 1), (_desk.Mine(Rin).Value!.Single().Note, _desk.Mine(Rin).Value!.Single().Others));
    }

    [Fact]
    public void AnEditedNoteIsToldAsTheirsAndMarkedForAdministrators()
    {
        var report = Made(Mika, EpisodeId, ReportKind.Quality);
        Made(Rin, EpisodeId, ReportKind.Quality);
        _world.Clock.Advance(TimeSpan.FromMinutes(2));
        var mine = _desk.Edit(Mika, report.Id, "From 10:00").Value!;
        Assert.Equal(("From 10:00", 1, "open"), (mine.Note, mine.Others, mine.State));
        var seen = _desk.Queue(Admin, false, 0, 10).Value!.Reports.Single();
        Assert.Equal(
            [("Mika", "From 10:00", (DateTime?)_world.Clock.GetUtcNow().UtcDateTime), ("Rin", "note of 2222", (DateTime?)null)],
            seen.Reporters.Select(p => (p.Name, p.Note, p.EditedAt)));
        Assert.Equal(RequestError.NotFound, _desk.Edit(Admin, report.Id, "x").Error);
    }

    [Fact]
    public void KindsAndStatesHaveTheirNames()
    {
        // One open report each per item: five items, one problem each.
        Guid Season(int number)
        {
            var id = Guid.NewGuid();
            _library.Items[id] = new ReportedItem(id, ReportScope.Season, SeriesId, "Elf", 100, 5, number, null, null, null);
            return id;
        }

        var items = new[] { SeriesId, SeasonId, EpisodeId, Season(2), Season(3) };
        var kinds = new[] { ReportKind.Missing, ReportKind.Quality, ReportKind.Language, ReportKind.WrongSeries, ReportKind.Other };
        var names = items.Zip(kinds, (item, kind) => _desk.Report(Mika, item, kind, null).Value!.Kind).ToList();

        Assert.Equal(["missing", "quality", "language", "wrong-series", "other"], names);
        var reports = _reports.Queue(Admin).Value!;
        _reports.Resolve(Admin, reports[0].Id, reports[0].Revision, null);
        _world.Clock.Advance(TimeSpan.FromMinutes(1));
        _reports.Dismiss(Admin, reports[1].Id, reports[1].Revision, null);
        var states = _desk.Mine(Mika).Value!.ToDictionary(r => r.Id, r => r.State);
        Assert.Equal(("resolved", "dismissed", "open"), (states[reports[0].Id], states[reports[1].Id], states[reports[2].Id]));
        Assert.Equal(["open", "open", "open", "dismissed", "resolved"], _desk.Queue(Admin, false, 0, 10).Value!.Reports.Select(r => r.State).Concat(_desk.Queue(Admin, true, 0, 10).Value!.Reports.Select(r => r.State)));
    }

    [Fact]
    public void AdministratorsSeeEveryoneByName()
    {
        var report = Made(Mika, EpisodeId, ReportKind.Language);
        Made(Rin, EpisodeId, ReportKind.Language);
        _world.People.People.Remove(Rin);
        var seen = _desk.Queue(Admin, false, 0, 10).Value!.Reports.Single();
        Assert.Equal(["Mika", null], seen.Reporters.Select(r => r.Name));
        Assert.Equal(["note of 1111", "note of 2222"], seen.Reporters.Select(r => r.Note));
        var resolved = _desk.Seen(_reports.Resolve(Admin, report.Id, seen.Revision, "done"));
        Assert.Equal(("resolved", "Boss", "done"), (resolved.Value!.State, resolved.Value.DecidedByName, resolved.Value.Answer));
    }

    [Fact]
    public void TheQueueIsPagedOpenOldestFirstClosedNewestFirst()
    {
        var a = Made(Mika, EpisodeId, ReportKind.Quality);
        _world.Clock.Advance(TimeSpan.FromMinutes(1));
        var b = Made(Mika, SeasonId, ReportKind.Missing);
        _world.Clock.Advance(TimeSpan.FromMinutes(1));
        var c = Made(Mika, SeriesId, ReportKind.Other);
        Assert.Equal([a.Id, b.Id, c.Id], _desk.Queue(Admin, false, 0, 10).Value!.Reports.Select(r => r.Id));
        Assert.Equal([b.Id], _desk.Queue(Admin, false, 1, 1).Value!.Reports.Select(r => r.Id));
        _reports.Dismiss(Admin, a.Id, a.Revision, null);
        _world.Clock.Advance(TimeSpan.FromMinutes(1));
        _reports.Dismiss(Admin, c.Id, c.Revision, null);
        Assert.Equal([b.Id], _desk.Queue(Admin, false, 0, 10).Value!.Reports.Select(r => r.Id));
        var closed = _desk.Queue(Admin, true, 0, 10).Value!;
        Assert.Equal(2, closed.Total);
        Assert.Equal([c.Id, a.Id], closed.Reports.Select(r => r.Id));
        Assert.Equal(RequestError.BadPage, _desk.Queue(Admin, false, -1, 10).Error);
        Assert.Equal(RequestError.BadPage, _desk.Queue(Admin, false, 0, 101).Error);
        Assert.Equal(RequestError.NotAdmin, _desk.Queue(Mika, false, 0, 10).Error);
    }

    [Fact]
    public void TakenBackItIsNoLongerTheirsToFollow()
    {
        var report = Made(Mika, EpisodeId, ReportKind.Quality);
        Made(Rin, EpisodeId, ReportKind.Quality);
        Assert.Null(_desk.Withdraw(Mika, report.Id));
        Assert.Empty(_desk.Mine(Mika).Value!);
        Assert.Equal(RequestError.NotFound, _desk.Withdraw(Mika, report.Id));
        Assert.Equal(0, _desk.Mine(Rin).Value!.Single().Others);
    }

    [Fact]
    public void AKindIsOneOfFive()
    {
        Assert.Equal([ReportKind.Missing, ReportKind.Quality, ReportKind.Language, ReportKind.WrongSeries, ReportKind.Other], new[] { "missing", "quality", "language", "wrong-series", "other" }.Select(ReportsController.KindOf));
        Assert.Null(ReportsController.KindOf("Quality"));
        Assert.Null(ReportsController.KindOf("4"));
        Assert.Null(ReportsController.KindOf(null));
    }

    // --- what Sonarr knows ----------------------------------------------------------------
    [Fact]
    public async Task ASeriesFactsCoverEverySeason()
    {
        var report = Made(Mika, SeriesId, ReportKind.Missing);
        var facts = (await _desk.FactsAsync(Admin, report.Id, CancellationToken.None)).Value!;
        Assert.Equal((true, "Elf on Sonarr", 100), (facts.InTarget, facts.Title, facts.TvdbId));
        var one = facts.Seasons[0];
        Assert.Equal((1, true, 4, 3, 2, true), (one.Number, one.Monitored, one.Episodes, one.Aired, one.Files, one.MoreToCome));
        Assert.Equal([3], facts.Seasons[0].Missing);
        Assert.Equal((2, false, 2, 2, 0), (facts.Seasons[1].Number, facts.Seasons[1].Monitored, facts.Seasons[1].Episodes, facts.Seasons[1].Aired, facts.Seasons[1].Files));
        Assert.Empty(facts.Seasons[1].Missing);
        Assert.Equal((3, 0, true), (facts.Seasons[2].Number, facts.Seasons[2].Aired, facts.Seasons[2].MoreToCome));
        Assert.Null(facts.Episode);
        Assert.Equal(["search", "add-season"], facts.Can);
    }

    [Fact]
    public async Task AnEpisodesFactsHaveItsFile()
    {
        var report = Made(Mika, EpisodeId, ReportKind.Language);
        var facts = (await _desk.FactsAsync(Admin, report.Id, CancellationToken.None)).Value!;
        Assert.Equal([1], facts.Seasons.Select(s => s.Number));
        Assert.Equal(new EpisodeFacts(2, true, _target.Files[102]), facts.Episode);
        Assert.Equal(["search", "replace"], facts.Can);
        Assert.DoesNotContain(_target.Calls, c => c.StartsWith("episodes 7 2", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WhatSonarrDoesntHaveIsSaidPlainly()
    {
        var report = Made(Mika, EpisodeId, ReportKind.Quality);
        _target.Show = null;
        var facts = (await _desk.FactsAsync(Admin, report.Id, CancellationToken.None)).Value!;
        Assert.Equal((false, 0, 0), (facts.InTarget, facts.Seasons.Count, facts.Can.Count));
        _target.Fails = TargetReply.Unavailable;
        Assert.Equal(RequestError.SonarrUnavailable, (await _desk.FactsAsync(Admin, report.Id, CancellationToken.None)).Error);
        Assert.Equal(RequestError.NotAdmin, (await _desk.FactsAsync(Mika, report.Id, CancellationToken.None)).Error);
    }

    [Fact]
    public async Task ASeriesWithoutATvdbIdIsntLookedFor()
    {
        var item = Guid.NewGuid();
        _library.Items[item] = new ReportedItem(item, ReportScope.Series, item, "Home video", 0, 0, null, null, null, null);
        var report = Made(Mika, item, ReportKind.Other);
        Assert.False((await _desk.FactsAsync(Admin, report.Id, CancellationToken.None)).Value!.InTarget);
        Assert.Empty(_target.Calls);
        Assert.Equal(RequestError.NotInTarget, (await _desk.SearchAsync(Admin, report.Id, report.Revision, null, false, CancellationToken.None)).Error);
    }

    [Theory]
    [InlineData("season 1, missing", 1, ReportKind.Missing, new[] { "search" })]
    [InlineData("season 2, missing", 2, ReportKind.Missing, new[] { "add-season" })]
    [InlineData("season 2, quality", 2, ReportKind.Quality, new string[0])]
    [InlineData("season 1, quality", 1, ReportKind.Quality, new[] { "search" })]
    public async Task OnlyWhatCanBeDoneIsOffered(string what, int season, ReportKind kind, string[] can)
    {
        Assert.NotEmpty(what);
        var item = Guid.NewGuid();
        _library.Items[item] = _library.Items[SeasonId] with { ItemId = item, Season = season };
        var report = Made(Mika, item, kind);
        Assert.Equal(can, (await _desk.FactsAsync(Admin, report.Id, CancellationToken.None)).Value!.Can);
    }

    [Fact]
    public async Task ASeriesOffersAddingSeasonsOnlyForMissingEpisodes()
    {
        var report = Made(Mika, SeriesId, ReportKind.Quality);
        Assert.Equal(["search"], (await _desk.FactsAsync(Admin, report.Id, CancellationToken.None)).Value!.Can);
    }

    [Fact]
    public async Task AnEpisodeOffersReplacingOnlyItsFileForWhatAFileCanBe()
    {
        var wrong = Made(Mika, EpisodeId, ReportKind.WrongSeries);
        Assert.Equal(["search"], (await _desk.FactsAsync(Admin, wrong.Id, CancellationToken.None)).Value!.Can);
        _target.Episodes[1][1] = _target.Episodes[1][1] with { FileId = null };
        var bare = Made(Another(), EpisodeId, ReportKind.Quality);
        Assert.Equal(["search"], (await _desk.FactsAsync(Admin, bare.Id, CancellationToken.None)).Value!.Can);
    }

    [Fact]
    public async Task AClosedReportOffersNothing()
    {
        var report = Made(Mika, EpisodeId, ReportKind.Quality);
        _reports.Resolve(Admin, report.Id, report.Revision, null);
        Assert.Empty((await _desk.FactsAsync(Admin, report.Id, CancellationToken.None)).Value!.Can);
    }

    // --- the fixes ------------------------------------------------------------------------
    [Fact]
    public async Task ASeasonReportSearchesItsOwnSeasonWhateverIsSent()
    {
        var report = Made(Mika, SeasonId, ReportKind.Missing);
        Assert.Null((await _desk.SearchAsync(Admin, report.Id, report.Revision, 2, false, CancellationToken.None)).Error);
        Assert.Contains("search 13", _target.Calls);
        Assert.DoesNotContain(_target.Calls, c => c.StartsWith("episodes 7 2", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ASeasonSonarrDoesntLookForIsntSearchedEvenWithMonitoredEpisodes()
    {
        _target.Episodes[2] = [new(21, 1, true, null, Past)];
        var report = Made(Mika, SeriesId, ReportKind.Missing);
        Assert.Null((await _desk.SearchAsync(Admin, report.Id, report.Revision, null, false, CancellationToken.None)).Error);
        Assert.DoesNotContain(_target.Calls, c => c.StartsWith("episodes 7 2", StringComparison.Ordinal));
        Assert.Contains("search 13", _target.Calls);
    }

    [Fact]
    public async Task OneSearchNamesAHundredAtMost()
    {
        _target.Episodes[1] = Enumerable.Range(1, 150).Select(n => new TargetEpisode(1000 + n, n, true, null, Past)).ToList();
        var report = Made(Mika, SeasonId, ReportKind.Missing);
        Assert.Null((await _desk.SearchAsync(Admin, report.Id, report.Revision, null, false, CancellationToken.None)).Error);
        Assert.Equal(ReportDesk.MaxSearch, _target.Calls.Single(c => c.StartsWith("search", StringComparison.Ordinal))["search ".Length..].Split(',').Length);
    }

    [Fact]
    public async Task AnAddedSeasonsFilesArentLookedForAgain()
    {
        _target.Episodes[2] = [new(21, 1, false, 201, Past), new(22, 2, false, null, Past)];
        var report = Made(Mika, SeriesId, ReportKind.Missing);
        Assert.Null((await _desk.AddSeasonAsync(Admin, report.Id, report.Revision, 2, CancellationToken.None)).Error);
        Assert.Equal(["show 100", "episodes 7 2", "monitor 7 2 21,22", "search 22"], _target.Calls);
    }

    [Fact]
    public async Task ASeasonSonarrWouldntMonitorIsntSearched()
    {
        _target.Writes = TargetReply.Refused;
        var report = Made(Mika, SeriesId, ReportKind.Missing);
        var done = (await _desk.AddSeasonAsync(Admin, report.Id, report.Revision, 2, CancellationToken.None)).Value!;
        Assert.Equal("refused", done.Actions[0].Outcome);
        Assert.DoesNotContain(_target.Calls, c => c.StartsWith("search", StringComparison.Ordinal));
    }

    // Season 1 is looked for; its third episode aired without a file, and Sonarr doesn't look for it.
    private void ThirdUnmonitored() => _target.Episodes[1][2] = _target.Episodes[1][2] with { Monitored = false, Title = "The Third" };

    [Fact]
    public async Task EpisodesSonarrDoesntLookForAreSaidApartFromTheMissing()
    {
        ThirdUnmonitored();
        var report = Made(Mika, SeriesId, ReportKind.Missing);
        var facts = (await _desk.FactsAsync(Admin, report.Id, CancellationToken.None)).Value!;
        var one = facts.Seasons.Single(x => x.Number == 1);
        Assert.Equal((0, 1), (one.Missing.Count, one.Unmonitored.Count));
        Assert.Equal(new UnmonitoredEpisode(3, "The Third", Past), one.Unmonitored[0]);
        // A season Sonarr doesn't look for at all is the added season's, not this.
        Assert.Empty(facts.Seasons.Single(x => x.Number == 2).Unmonitored);
        Assert.Contains("search", facts.Can);
    }

    [Fact]
    public async Task EpisodesSonarrDoesntLookForAreLeftAloneUnlessSaid()
    {
        ThirdUnmonitored();
        var report = Made(Mika, SeasonId, ReportKind.Missing);
        Assert.Equal(RequestError.NothingToDo, (await _desk.SearchAsync(Admin, report.Id, report.Revision, null, false, CancellationToken.None)).Error);
        Assert.DoesNotContain(_target.Calls, c => c.StartsWith("monitor", StringComparison.Ordinal) || c.StartsWith("search", StringComparison.Ordinal));
        var done = (await _desk.SearchAsync(Admin, report.Id, report.Revision, null, true, CancellationToken.None)).Value!;
        Assert.Equal(["monitor-episodes 13", "search 13"], _target.Calls.Where(c => c.StartsWith("monitor", StringComparison.Ordinal) || c.StartsWith("search", StringComparison.Ordinal)));
        Assert.Equal(("search-unmonitored", "ok"), (done.Actions[0].What, done.Actions[0].Outcome));
    }

    [Fact]
    public async Task SaidToLookForAllOfASeriesItLeavesSeasonsItDoesntLookForAlone()
    {
        ThirdUnmonitored();
        var report = Made(Mika, SeriesId, ReportKind.Missing);
        Assert.Null((await _desk.SearchAsync(Admin, report.Id, report.Revision, null, true, CancellationToken.None)).Error);
        Assert.Equal(["monitor-episodes 13", "search 13"], _target.Calls.Where(c => c.StartsWith("monitor", StringComparison.Ordinal) || c.StartsWith("search", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task ASeasonSonarrDoesntLookForAtAllIsTheAddedSeasonsEvenWhenSaid()
    {
        var report = Made(Mika, SeriesId, ReportKind.Missing);
        Assert.Equal(RequestError.NothingToDo, (await _desk.SearchAsync(Admin, report.Id, report.Revision, 2, true, CancellationToken.None)).Error);
        Assert.DoesNotContain(_target.Calls, c => c.StartsWith("monitor", StringComparison.Ordinal) || c.StartsWith("search", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WhatSonarrWouldntMonitorIsntSearched()
    {
        ThirdUnmonitored();
        _target.Writes = TargetReply.Refused;
        var report = Made(Mika, SeasonId, ReportKind.Missing);
        var done = (await _desk.SearchAsync(Admin, report.Id, report.Revision, null, true, CancellationToken.None)).Value!;
        Assert.Equal("refused", done.Actions[0].Outcome);
        Assert.DoesNotContain(_target.Calls, c => c.StartsWith("search", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SaidToLookForThemTooWithNoneTheMissingAreLookedFor()
    {
        var report = Made(Mika, SeasonId, ReportKind.Missing);
        Assert.Null((await _desk.SearchAsync(Admin, report.Id, report.Revision, null, true, CancellationToken.None)).Error);
        Assert.Equal(["search 13"], _target.Calls.Where(c => c.StartsWith("monitor", StringComparison.Ordinal) || c.StartsWith("search", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task SearchingASeriesLooksForWhatIsMissingWhereSonarrLooks()
    {
        var report = Made(Mika, SeriesId, ReportKind.Missing);
        var done = (await _desk.SearchAsync(Admin, report.Id, report.Revision, null, false, CancellationToken.None)).Value!;
        Assert.Contains("search 13", _target.Calls);
        Assert.Equal(("search", "ok", "Boss", null), (done.Actions[0].What, done.Actions[0].Outcome, done.Actions[0].ByName, done.Actions[0].Season));
        Assert.DoesNotContain(_target.Calls, c => c.StartsWith("search 2", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SearchingOneSeasonOfASeries()
    {
        var report = Made(Mika, SeriesId, ReportKind.Missing);
        Assert.Equal(RequestError.NothingToDo, (await _desk.SearchAsync(Admin, report.Id, report.Revision, 2, false, CancellationToken.None)).Error);
        Assert.Equal(RequestError.NotInTarget, (await _desk.SearchAsync(Admin, report.Id, report.Revision, 9, false, CancellationToken.None)).Error);
        Assert.DoesNotContain(_target.Calls, c => c.StartsWith("search", StringComparison.Ordinal));
        Assert.Equal(report.Revision, Now(report.Id).Revision);
    }

    [Fact]
    public async Task SearchingAnEpisodeLooksForItEvenWithAFile()
    {
        var report = Made(Mika, EpisodeId, ReportKind.Quality);
        Assert.Null((await _desk.SearchAsync(Admin, report.Id, report.Revision, 5, false, CancellationToken.None)).Error);
        Assert.Contains("search 12", _target.Calls);
    }

    [Fact]
    public async Task AnEpisodeSonarrDoesntListIsSaidToBeNotThere()
    {
        var item = Guid.NewGuid();
        _library.Items[item] = _library.Items[EpisodeId] with { ItemId = item, Episode = 40 };
        var report = Made(Mika, item, ReportKind.Quality);
        Assert.Equal(RequestError.NotInTarget, (await _desk.SearchAsync(Admin, report.Id, report.Revision, null, false, CancellationToken.None)).Error);
        Assert.Equal(RequestError.NotInTarget, (await _desk.ReplaceAsync(Admin, report.Id, report.Revision, CancellationToken.None)).Error);
    }

    [Fact]
    public async Task AddingASeasonMonitorsItAndLooksForWhatAired()
    {
        var report = Made(Mika, SeriesId, ReportKind.Missing);
        var done = (await _desk.AddSeasonAsync(Admin, report.Id, report.Revision, 2, CancellationToken.None)).Value!;
        Assert.Equal(["show 100", "episodes 7 2", "monitor 7 2 21,22", "search 21,22"], _target.Calls);
        Assert.Equal(("add-season", 2, "ok"), (done.Actions[0].What, done.Actions[0].Season, done.Actions[0].Outcome));
    }

    [Fact]
    public async Task AFutureSeasonIsOnlyMonitored()
    {
        var report = Made(Mika, SeriesId, ReportKind.Missing);
        Assert.Null((await _desk.AddSeasonAsync(Admin, report.Id, report.Revision, 3, CancellationToken.None)).Error);
        Assert.Equal(["show 100", "episodes 7 3", "monitor 7 3 31"], _target.Calls);
    }

    [Fact]
    public async Task OnlyASeasonSonarrDoesntLookForIsAdded()
    {
        var report = Made(Mika, SeriesId, ReportKind.Missing);
        Assert.Equal(RequestError.NothingToDo, (await _desk.AddSeasonAsync(Admin, report.Id, report.Revision, 1, CancellationToken.None)).Error);
        Assert.Equal(RequestError.NotInTarget, (await _desk.AddSeasonAsync(Admin, report.Id, report.Revision, 8, CancellationToken.None)).Error);
        var quality = Made(Another(), SeriesId, ReportKind.Quality);
        Assert.Equal(RequestError.NotReportable, (await _desk.AddSeasonAsync(Admin, quality.Id, quality.Revision, 2, CancellationToken.None)).Error);
        var season = Made(Rin, SeasonId, ReportKind.Missing);
        Assert.Equal(RequestError.NotReportable, (await _desk.AddSeasonAsync(Admin, season.Id, season.Revision, 2, CancellationToken.None)).Error);
        Assert.DoesNotContain(_target.Calls, c => c.StartsWith("monitor", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ReplacingDeletesTheFileAndLooksForAnother()
    {
        var report = Made(Mika, EpisodeId, ReportKind.Language);
        var done = (await _desk.ReplaceAsync(Admin, report.Id, report.Revision, CancellationToken.None)).Value!;
        Assert.Equal(["show 100", "episodes 7 1", "delete 102", "search 12"], _target.Calls);
        Assert.Equal(("replace", "ok"), (done.Actions[0].What, done.Actions[0].Outcome));
    }

    [Fact]
    public async Task AnUnmonitoredEpisodeIsMonitoredBeforeTheSearch()
    {
        _target.Episodes[1][1] = _target.Episodes[1][1] with { Monitored = false };
        var report = Made(Mika, EpisodeId, ReportKind.Quality);
        Assert.Null((await _desk.ReplaceAsync(Admin, report.Id, report.Revision, CancellationToken.None)).Error);
        Assert.Equal(["show 100", "episodes 7 1", "delete 102", "monitor 7 1 12", "search 12"], _target.Calls);
    }

    [Fact]
    public async Task ReplacingIsForAnEpisodesFileOnly()
    {
        var season = Made(Mika, SeasonId, ReportKind.Quality);
        Assert.Equal(RequestError.NotReportable, (await _desk.ReplaceAsync(Admin, season.Id, season.Revision, CancellationToken.None)).Error);
        var wrong = Made(Mika, EpisodeId, ReportKind.WrongSeries);
        Assert.Equal(RequestError.NotReportable, (await _desk.ReplaceAsync(Admin, wrong.Id, wrong.Revision, CancellationToken.None)).Error);
        _target.Episodes[1][1] = _target.Episodes[1][1] with { FileId = null };
        var bare = Made(Another(), EpisodeId, ReportKind.Quality);
        Assert.Equal(RequestError.NothingToDo, (await _desk.ReplaceAsync(Admin, bare.Id, bare.Revision, CancellationToken.None)).Error);
        Assert.DoesNotContain(_target.Calls, c => c.StartsWith("delete", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AFileSonarrCantDeleteIsntSearchedFor()
    {
        var report = Made(Mika, EpisodeId, ReportKind.Quality);
        _target.Writes = TargetReply.Unavailable;
        Assert.Equal(RequestError.SonarrUnavailable, (await _desk.ReplaceAsync(Admin, report.Id, report.Revision, CancellationToken.None)).Error);
        Assert.DoesNotContain(_target.Calls, c => c.StartsWith("search", StringComparison.Ordinal));
        Assert.Empty(Now(report.Id).Actions);
        _target.Writes = TargetReply.Refused;
        var refused = (await _desk.ReplaceAsync(Admin, report.Id, report.Revision, CancellationToken.None)).Value!;
        Assert.Equal("refused", refused.Actions[0].Outcome);
        Assert.DoesNotContain(_target.Calls, c => c.StartsWith("search", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AFileAlreadyGoneIsStillLookedFor()
    {
        var report = Made(Mika, EpisodeId, ReportKind.Quality);
        var gone = new FakeGoneDelete(_target);
        var desk = new ReportDesk(_reports, gone, () => new RequestConfig { SonarrUrl = "http://s", SonarrKey = "k" }, _world.People, _world.Clock);
        Assert.Null((await desk.ReplaceAsync(Admin, report.Id, report.Revision, CancellationToken.None)).Error);
        Assert.Contains("search 12", _target.Calls);
    }

    [Fact]
    public async Task AFixNamesTheRevisionItWasMadeOnAndAnOpenReport()
    {
        var report = Made(Mika, EpisodeId, ReportKind.Quality);
        Assert.Equal(RequestError.Changed, (await _desk.SearchAsync(Admin, report.Id, report.Revision - 1, null, false, CancellationToken.None)).Error);
        Assert.Equal(RequestError.NotAdmin, (await _desk.SearchAsync(Mika, report.Id, report.Revision, null, false, CancellationToken.None)).Error);
        Assert.Equal(RequestError.NotFound, (await _desk.SearchAsync(Admin, Guid.NewGuid(), 1, null, false, CancellationToken.None)).Error);
        _reports.Dismiss(Admin, report.Id, report.Revision, null);
        Assert.Equal(RequestError.State, (await _desk.ReplaceAsync(Admin, report.Id, Now(report.Id).Revision, CancellationToken.None)).Error);
        Assert.Empty(_target.Calls);
    }

    [Fact]
    public async Task SonarrUnreachableNotesNothing()
    {
        var report = Made(Mika, SeriesId, ReportKind.Missing);
        _target.Fails = TargetReply.Unavailable;
        Assert.Equal(RequestError.SonarrUnavailable, (await _desk.SearchAsync(Admin, report.Id, report.Revision, null, false, CancellationToken.None)).Error);
        Assert.Equal(report.Revision, Now(report.Id).Revision);
    }

    /// <summary>A Sonarr whose file is gone by the time it is deleted.</summary>
    private sealed class FakeGoneDelete(FakeReportTarget inner) : IReportTarget
    {
        public Task<TargetAnswer<TargetShow>> ShowAsync(RequestConfig to, int tvdbId, CancellationToken cancellationToken) => inner.ShowAsync(to, tvdbId, cancellationToken);

        public Task<TargetAnswer<IReadOnlyList<TargetEpisode>>> EpisodesAsync(RequestConfig to, int seriesId, int season, CancellationToken cancellationToken) => inner.EpisodesAsync(to, seriesId, season, cancellationToken);

        public Task<TargetAnswer<TargetFile>> FileAsync(RequestConfig to, int fileId, CancellationToken cancellationToken) => inner.FileAsync(to, fileId, cancellationToken);

        public Task<TargetReply> SearchAsync(RequestConfig to, IReadOnlyList<int> episodeIds, CancellationToken cancellationToken) => inner.SearchAsync(to, episodeIds, cancellationToken);

        public Task<TargetReply> MonitorAsync(RequestConfig to, int seriesId, int season, IReadOnlyList<int> episodeIds, CancellationToken cancellationToken) => inner.MonitorAsync(to, seriesId, season, episodeIds, cancellationToken);

        public Task<TargetReply> MonitorEpisodesAsync(RequestConfig to, IReadOnlyList<int> episodeIds, CancellationToken cancellationToken) => inner.MonitorEpisodesAsync(to, episodeIds, cancellationToken);

        public Task<TargetReply> DeleteFileAsync(RequestConfig to, int fileId, CancellationToken cancellationToken) => Task.FromResult(TargetReply.None);
    }
}
