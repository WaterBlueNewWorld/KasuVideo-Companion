// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using System.Text.Json;
using Jellyfin.Plugin.KasuVideoCompanion.Requests;
using Microsoft.Extensions.Logging.Abstractions;
using static Jellyfin.Plugin.KasuVideoCompanion.Tests.RequestWorld;

namespace Jellyfin.Plugin.KasuVideoCompanion.Tests;

/// <summary>Reports of problems with series: who may report what, counted once, and decided on a revision.</summary>
public sealed class ReportServiceTests
{
    private static readonly Guid SeriesId = Guid.NewGuid();
    private static readonly Guid SeasonId = Guid.NewGuid();
    private static readonly Guid EpisodeId = Guid.NewGuid();
    private readonly RequestWorld _world = new();
    private readonly FakeLibrary _library = new();
    private readonly FakeRequestFile _file = new();
    private ReportService _reports;

    public ReportServiceTests()
    {
        _library.Items[SeriesId] = new ReportedItem(SeriesId, ReportScope.Series, SeriesId, "Elf", 100, 5, null, null, null, null);
        _library.Items[SeasonId] = new ReportedItem(SeasonId, ReportScope.Season, SeriesId, "Elf", 100, 5, 1, null, null, null);
        _library.Items[EpisodeId] = new ReportedItem(EpisodeId, ReportScope.Episode, SeriesId, "Elf", 100, 5, 1, 3, null, "The third");
        _reports = Open();
    }

    private ReportService Open() => _reports = new ReportService(new ReportStore(_file, _world.Clock), new RequestGate(_world.People), _library, () => _world.Settings, _world.Clock, NullLogger<ReportService>.Instance);

    /// <summary>One more member.</summary>
    private Guid Another()
    {
        var id = Guid.NewGuid();
        _world.People.People[id] = new RequestPerson(false, false, false);
        return id;
    }

    private SeriesReport Made(Guid who, Guid item, ReportKind kind = ReportKind.Quality, string? note = null)
    {
        var made = _reports.Report(who, item, kind, note);
        Assert.Null(made.Error);
        return made.Value!;
    }

    [Fact]
    public void AMemberReportsWhatTheyCanSee()
    {
        var report = Made(Mika, EpisodeId, ReportKind.Language, "  Spanish\taudio,\nnot Japanese ");
        Assert.Equal((ReportState.Open, ReportKind.Language, ReportScope.Episode, 1, 3, "The third"), (report.State, report.Kind, report.Item.Scope, report.Item.Season, report.Item.Episode, report.Item.EpisodeName));
        Assert.Equal([new Reporter(Mika, _world.Clock.Now, "Spanish audio, not Japanese")], report.Reporters);
        Assert.Equal(1, report.Revision);
    }

    [Fact]
    public void WhatTheyCantSeeIsAsIfItWerentThere()
    {
        _library.Hidden.Add((Mika, EpisodeId));
        Assert.Equal(RequestError.NotFound, _reports.Report(Mika, EpisodeId, ReportKind.Quality, null).Error);
        Assert.Equal(RequestError.NotFound, _reports.Report(Mika, Guid.NewGuid(), ReportKind.Quality, null).Error);
        Assert.Equal(RequestError.NotFound, _reports.Report(Mika, Guid.Empty, ReportKind.Quality, null).Error);
        Assert.Empty(_reports.Queue(Admin).Value!);
    }

    [Theory]
    [InlineData(ReportScope.Series, true)]
    [InlineData(ReportScope.Season, true)]
    [InlineData(ReportScope.Episode, false)]
    public void MissingEpisodesAreSaidOfASeriesOrASeason(ReportScope scope, bool fits)
    {
        Assert.Equal(fits, ReportService.Fits(ReportKind.Missing, scope));
        var item = scope switch { ReportScope.Series => SeriesId, ReportScope.Season => SeasonId, _ => EpisodeId };
        Assert.Equal(fits ? null : RequestError.NotReportable, _reports.Report(Mika, item, ReportKind.Missing, null).Error);
        Assert.Null(_reports.Report(Rin, item, ReportKind.Other, null).Error);
    }

    [Fact]
    public void AKindThatIsntOneIsntReported()
    {
        Assert.Equal(RequestError.NotReportable, _reports.Report(Mika, EpisodeId, (ReportKind)99, null).Error);
    }

    [Fact]
    public void TheSameProblemIsOneReportWithEveryoneInIt()
    {
        var first = Made(Mika, EpisodeId);
        _world.Clock.Advance(TimeSpan.FromMinutes(5));
        var counted = Made(Rin, EpisodeId, ReportKind.Quality, "blocky");
        Assert.Equal(first.Id, counted.Id);
        Assert.Equal([Mika, Rin], counted.Reporters.Select(p => p.UserId));
        Assert.Equal(2, counted.Revision);
        Assert.Single(_reports.Queue(Admin).Value!);
        Assert.Equal(RequestError.AlreadyReported, _reports.Report(Mika, EpisodeId, ReportKind.Quality, null).Error);

        // Another problem is another report, from someone not in one on that item; the same of another item too.
        Assert.NotEqual(first.Id, Made(Another(), EpisodeId, ReportKind.Language).Id);
        Assert.NotEqual(first.Id, Made(Mika, SeasonId).Id);
    }

    [Fact]
    public void OneOpenReportEachPerItemWhateverIsWrong()
    {
        var first = Made(Mika, EpisodeId, ReportKind.Quality);
        foreach (var kind in new[] { ReportKind.Quality, ReportKind.Language, ReportKind.WrongSeries, ReportKind.Other })
        {
            Assert.Equal(RequestError.AlreadyReported, _reports.Report(Mika, EpisodeId, kind, "and this").Error);
        }

        // Counted into someone else's on that item: the same.
        var theirs = Made(Rin, SeasonId, ReportKind.Missing);
        Assert.Equal(theirs.Id, Made(Mika, SeasonId, ReportKind.Missing).Id);
        Assert.Equal(RequestError.AlreadyReported, _reports.Report(Mika, SeasonId, ReportKind.Other, null).Error);

        // Another item is another report; once theirs is closed or taken back, they report again.
        Assert.Null(_reports.Report(Mika, SeriesId, ReportKind.Other, null).Error);
        Assert.Null(_reports.Resolve(Admin, first.Id, _reports.Get(Admin, first.Id).Value!.Revision, null).Error);
        Assert.Null(_reports.Report(Mika, EpisodeId, ReportKind.Language, null).Error);
        Assert.Null(_reports.Withdraw(Mika, theirs.Id).Error);
        Assert.Null(_reports.Report(Mika, SeasonId, ReportKind.Other, null).Error);
        Assert.Equal(1, _reports.Queue(Admin).Value!.Count(r => r.Id == theirs.Id && r.Reporters.Count == 1));
    }

    [Fact]
    public void WhatTheySaidCanBeChangedWhileItIsOpen()
    {
        var report = Made(Mika, EpisodeId, ReportKind.Quality, "blocky");
        Made(Rin, EpisodeId, ReportKind.Quality, "very blocky");
        var before = _reports.Get(Admin, report.Id).Value!.Revision;
        _world.Clock.Advance(TimeSpan.FromMinutes(3));
        var edited = _reports.Edit(Mika, report.Id, "  blocky\nfrom 10:00\tto 12:00 ");
        Assert.Null(edited.Error);
        var mika = edited.Value!.Reporters.Single(p => p.UserId == Mika);
        Assert.Equal(("blocky from 10:00 to 12:00", _world.Clock.GetUtcNow().UtcDateTime), (mika.Note, mika.EditedAt));
        Assert.Equal(("very blocky", (DateTime?)null), (edited.Value.Reporters.Single(p => p.UserId == Rin).Note, edited.Value.Reporters.Single(p => p.UserId == Rin).EditedAt));
        Assert.Equal(before + 1, edited.Value.Revision);
        Assert.Equal(edited.Value.Reporters, Open().Get(Admin, report.Id).Value!.Reporters);

        // The same words change nothing; nothing clears it; it is cut to the longest note.
        Assert.Equal(before + 1, _reports.Edit(Mika, report.Id, "blocky from 10:00 to 12:00").Value!.Revision);
        Assert.Null(_reports.Edit(Mika, report.Id, "   ").Value!.Reporters.Single(p => p.UserId == Mika).Note);
        Assert.Equal(ReportService.MaxNote, _reports.Edit(Mika, report.Id, new string('x', 900)).Value!.Reporters.Single(p => p.UserId == Mika).Note!.Length);

        // Only their own, only while open, only members.
        Assert.Equal(RequestError.NotFound, _reports.Edit(Mika, Guid.NewGuid(), "x").Error);
        var other = Made(Rin, SeasonId);
        Assert.Equal(RequestError.NotFound, _reports.Edit(Mika, other.Id, "x").Error);
        foreach (var (who, error) in new[] { (Guid.Empty, RequestError.NoUser), (Disabled, RequestError.NoUser), (Guest, RequestError.Guest) })
        {
            Assert.Equal(error, _reports.Edit(who, report.Id, "x").Error);
        }

        Assert.Null(_reports.Dismiss(Admin, report.Id, _reports.Get(Admin, report.Id).Value!.Revision, null).Error);
        Assert.Equal(RequestError.State, _reports.Edit(Mika, report.Id, "x").Error);
    }

    [Fact]
    public void NoLimitOnOpenReportsAndTheStatusCountsThoseTheyreCountedIn()
    {
        var items = Enumerable.Range(0, 30).Select(_ => Guid.NewGuid()).ToArray();
        foreach (var item in items)
        {
            _library.Items[item] = new ReportedItem(item, ReportScope.Episode, SeriesId, "Elf", 100, 5, 1, 1, null, null);
        }

        foreach (var item in items.Skip(1))
        {
            Made(Mika, item);
        }

        Made(Rin, items[0]);
        Made(Mika, items[0]);
        Assert.Equal(new ReportStatus(true, 30), _reports.Status(Mika).Value);
        Assert.Equal(new ReportStatus(true, 1), _reports.Status(Rin).Value);

        // A closed one isn't counted.
        var one = _reports.Queue(Admin).Value![0];
        Assert.Null(_reports.Resolve(Admin, one.Id, one.Revision, null).Error);
        Assert.Equal(new ReportStatus(true, 29), _reports.Status(Mika).Value);
    }

    [Fact]
    public void GuestsDisabledAndUnknownUsersCantReport()
    {
        foreach (var (who, error) in new[] { (Guid.Empty, RequestError.NoUser), (Nobody, RequestError.NoUser), (Disabled, RequestError.NoUser), (Guest, RequestError.Guest) })
        {
            Assert.Equal(error, _reports.Report(who, EpisodeId, ReportKind.Quality, null).Error);
            Assert.Equal(error, _reports.Mine(who).Error);
            Assert.Equal(error, _reports.Status(who).Error);
            Assert.Equal(error, _reports.Withdraw(who, Guid.NewGuid()).Error);
        }

        Assert.Empty(_reports.Queue(Admin).Value!);
    }

    [Fact]
    public void OffMeansOff()
    {
        _world.Settings = _world.Settings with { Enabled = false };
        Assert.Equal(RequestError.Off, _reports.Report(Mika, EpisodeId, ReportKind.Quality, null).Error);
        Assert.Equal(new ReportStatus(false, 0), _reports.Status(Mika).Value);
    }

    [Fact]
    public void ANoteIsOneLineAndHasAnEnd()
    {
        Assert.Equal(ReportService.MaxNote, Made(Mika, EpisodeId, ReportKind.Other, new string('x', 2000)).Reporters[0].Note!.Length);
        Assert.Null(Made(Rin, EpisodeId, ReportKind.Other, " ‎\n ").Reporters[1].Note);
    }

    [Fact]
    public void MembersSeeOnlyTheirOwn()
    {
        var mine = Made(Mika, EpisodeId);
        Made(Rin, SeasonId);
        Assert.Equal([mine.Id], _reports.Mine(Mika).Value!.Select(r => r.Id));
        var newer = Made(Mika, SeasonId);
        Assert.Equal([newer.Id, mine.Id], _reports.Mine(Mika).Value!.Select(r => r.Id));
    }

    [Fact]
    public void TakenBackByAllItIsWithdrawn()
    {
        var report = Made(Mika, EpisodeId);
        Made(Rin, EpisodeId);
        Assert.Equal(RequestError.NotFound, _reports.Withdraw(Admin, report.Id).Error);
        var after = _reports.Withdraw(Mika, report.Id).Value!;
        Assert.Equal(ReportState.Open, after.State);
        Assert.Equal([Rin], after.Reporters.Select(p => p.UserId));
        Assert.Empty(_reports.Mine(Mika).Value!);
        Assert.Equal(RequestError.NotFound, _reports.Withdraw(Mika, report.Id).Error);
        Assert.Equal(ReportState.Withdrawn, _reports.Withdraw(Rin, report.Id).Value!.State);

        // A withdrawn one is closed: the same problem is a new report.
        Assert.NotEqual(report.Id, Made(Mika, EpisodeId).Id);
    }

    [Fact]
    public void OnlyAnOpenOneIsTakenBack()
    {
        var report = Made(Mika, EpisodeId);
        _reports.Dismiss(Admin, report.Id, report.Revision, null);
        Assert.Equal(RequestError.State, _reports.Withdraw(Mika, report.Id).Error);
    }

    [Fact]
    public void AdministratorsDecideOnWhatTheySaw()
    {
        var report = Made(Mika, EpisodeId);
        Assert.Equal(RequestError.NotAdmin, _reports.Resolve(Mika, report.Id, report.Revision, null).Error);
        Assert.Equal(RequestError.NotAdmin, _reports.Queue(Mika).Error);
        Assert.Equal(RequestError.NotAdmin, _reports.Get(Rin, report.Id).Error);
        Assert.Equal(RequestError.NotFound, _reports.Resolve(Admin, Guid.NewGuid(), 1, null).Error);
        Made(Rin, EpisodeId);
        Assert.Equal(RequestError.Changed, _reports.Resolve(Admin, report.Id, report.Revision, null).Error);
        var now = _reports.Get(Admin, report.Id).Value!;
        var resolved = _reports.Resolve(Admin, report.Id, now.Revision, "  Replaced, " + new string('y', 400)).Value!;
        Assert.Equal((ReportState.Resolved, Admin), (resolved.State, resolved.DecidedBy));
        Assert.Equal(ReportService.MaxAnswer, resolved.Answer!.Length);
        Assert.StartsWith("Replaced, y", resolved.Answer);
        Assert.Equal(RequestError.State, _reports.Dismiss(Admin, report.Id, resolved.Revision, null).Error);
    }

    [Fact]
    public void DismissedWithoutAWord()
    {
        var report = Made(Mika, EpisodeId);
        var dismissed = _reports.Dismiss(Admin, report.Id, report.Revision, "   ").Value!;
        Assert.Equal((ReportState.Dismissed, null), (dismissed.State, dismissed.Answer));
    }

    [Fact]
    public void WhatWasDoneIsKeptTheNewestTwenty()
    {
        var report = Made(Mika, SeasonId, ReportKind.Missing);
        for (var i = 0; i < 25; i++)
        {
            report = _reports.Note(Admin, report.Id, report.Revision, "search", i, "ok").Value!;
        }

        Assert.Equal(ReportService.MaxActions, report.Actions.Count);
        Assert.Equal((24, "search", "ok", Admin), (report.Actions[^1].Season, report.Actions[^1].What, report.Actions[^1].Outcome, report.Actions[^1].By));
        Assert.Equal(RequestError.Changed, _reports.Note(Admin, report.Id, report.Revision - 1, "search", 1, "ok").Error);
        Assert.Equal(RequestError.NotAdmin, _reports.Note(Mika, report.Id, report.Revision, "search", 1, "ok").Error);
    }

    [Fact]
    public void ClosedOnesGoAfterNinetyDaysOpenOnesStay()
    {
        var closed = Made(Mika, EpisodeId);
        _reports.Dismiss(Admin, closed.Id, closed.Revision, null);
        var open = Made(Rin, SeasonId);
        _world.Clock.Advance(RequestService.ClosedKept - TimeSpan.FromMinutes(1));
        _reports.Prune();
        Assert.Equal(2, _reports.Queue(Admin).Value!.Count);
        _world.Clock.Advance(TimeSpan.FromMinutes(1));
        _reports.Prune();
        Assert.Equal([open.Id], _reports.Queue(Admin).Value!.Select(r => r.Id));
    }

    [Fact]
    public void ADeletedUserIsTakenOutAndALeftOverOneGoes()
    {
        var shared = Made(Mika, EpisodeId);
        Made(Rin, EpisodeId);
        var alone = Made(Mika, SeasonId);
        Assert.Equal(new HashSet<Guid> { Mika, Rin }, _reports.Reporters());
        _reports.Forget(Mika);
        var left = _reports.Queue(Admin).Value!;
        Assert.Equal([shared.Id], left.Select(r => r.Id));
        Assert.Equal([Rin], left[0].Reporters.Select(p => p.UserId));
        Assert.DoesNotContain(left, r => r.Id == alone.Id);
    }

    [Fact]
    public void ItIsAllKeptOnDiskAndReadAgain()
    {
        var report = Made(Mika, EpisodeId, ReportKind.Language, "dub");
        Open();
        var again = _reports.Queue(Admin).Value!.Single();
        Assert.Equal(report.Id, again.Id);
        Assert.Equal(report.Item, again.Item);
        Assert.Equal(report.Reporters, again.Reporters);
        using var json = JsonDocument.Parse(_file.Content!);
        Assert.Equal(ReportStore.Version, json.RootElement.GetProperty("Version").GetInt32());
    }

    [Fact]
    public void AFileThatCantBeReadIsSaidToBeAndNeverWrittenOver()
    {
        _file.Text = "{ not json";
        Open();
        Assert.Equal(RequestError.StoreUnavailable, _reports.Report(Mika, EpisodeId, ReportKind.Quality, null).Error);
        Assert.Equal(RequestError.StoreUnavailable, _reports.Mine(Mika).Error);
        Assert.Equal("{ not json", _file.Text);
    }

    [Fact]
    public void AFileWithAReportTwiceIsntTakenForSound()
    {
        Made(Mika, EpisodeId);
        using var json = JsonDocument.Parse(_file.Content!);
        var one = json.RootElement.GetProperty("Content")[0].GetRawText();
        _file.Text = "{\"Version\":1,\"Content\":[" + one + "," + one + "]}";
        Open();
        Assert.Equal(RequestError.StoreUnavailable, _reports.Mine(Mika).Error);
    }

    [Fact]
    public void ASaveThatFailsChangesNothing()
    {
        Made(Mika, EpisodeId);
        _file.WriteFails = new IOException("full");
        Assert.Equal(RequestError.StoreUnavailable, _reports.Report(Rin, EpisodeId, ReportKind.Quality, null).Error);
        _file.WriteFails = null;
        Assert.Single(_reports.Queue(Admin).Value!.Single().Reporters);
    }

    [Fact]
    public void TwoAtOnceAreBothCounted()
    {
        var all = new[] { Mika, Rin }.AsParallel().Select(u => _reports.Report(u, EpisodeId, ReportKind.Quality, null)).ToArray();
        Assert.All(all, r => Assert.Null(r.Error));
        Assert.Equal(2, _reports.Queue(Admin).Value!.Single().Reporters.Count);
    }
}
