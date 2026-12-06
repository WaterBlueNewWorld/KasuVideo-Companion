// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using Jellyfin.Plugin.KasuVideoCompanion.Requests;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.KasuVideoCompanion.Tests;

/// <summary>A series' episodes in memory, and the refreshes Jellyfin was asked for.</summary>
public sealed class FakeSubtitleLibrary : ISubtitleLibrary
{
    public Dictionary<Guid, List<LibraryEpisode>> Series { get; } = [];

    public List<Guid> Refreshed { get; } = [];

    /// <summary>When set, a refresh throws it.</summary>
    public Exception? RefreshFails { get; set; }

    public IReadOnlyList<LibraryEpisode> Episodes(Guid seriesId) => Series.GetValueOrDefault(seriesId) ?? [];

    public void Refresh(Guid episodeId)
    {
        if (RefreshFails is { } e)
        {
            throw e;
        }

        Refreshed.Add(episodeId);
    }
}

/// <summary>Bazarr in memory: its languages, and what each episode's search comes to.</summary>
public sealed class FakeBazarr : ISubtitleSource
{
    private int _running;

    public List<SubtitleLanguage> Languages { get; } = [new("en", "English"), new("es", "Spanish")];

    /// <summary>When set, asking for the languages answers this.</summary>
    public TargetReply? LanguagesFail { get; set; }

    public int LanguagesAsked { get; private set; }

    /// <summary>What a search for an episode (by Sonarr's id) comes to; <see cref="SubtitleSearch.Found"/> for any other.</summary>
    public Dictionary<int, SubtitleSearch> Results { get; } = [];

    /// <summary>Each search: Sonarr's ids, the language and the two choices.</summary>
    public List<(int Series, int Episode, string Language, bool Forced, bool HearingImpaired)> Searches { get; } = [];

    /// <summary>Runs during a search, before it answers.</summary>
    public Func<int, Task> During { get; set; } = _ => Task.CompletedTask;

    /// <summary>The most searches at once.</summary>
    public int MostAtOnce { get; private set; }

    public Task<TargetAnswer<IReadOnlyList<SubtitleLanguage>>> LanguagesAsync(RequestConfig to, CancellationToken cancellationToken)
    {
        LanguagesAsked++;
        return Task.FromResult(LanguagesFail is { } fails
            ? new TargetAnswer<IReadOnlyList<SubtitleLanguage>>(fails, null)
            : new TargetAnswer<IReadOnlyList<SubtitleLanguage>>(TargetReply.Ok, Languages.ToArray()));
    }

    public async Task<SubtitleSearch> SearchAsync(RequestConfig to, int seriesId, int episodeId, SubtitleRequest request, CancellationToken cancellationToken)
    {
        var now = Interlocked.Increment(ref _running);
        lock (Searches)
        {
            MostAtOnce = Math.Max(MostAtOnce, now);
            Searches.Add((seriesId, episodeId, request.Language, request.Forced, request.HearingImpaired));
        }

        try
        {
            await Task.Yield();
            await During(episodeId);
            cancellationToken.ThrowIfCancellationRequested();
            return Results.GetValueOrDefault(episodeId, SubtitleSearch.Found);
        }
        finally
        {
            Interlocked.Decrement(ref _running);
        }
    }

    public Task<TargetReply> CheckAsync(string url, string key, CancellationToken cancellationToken) => Task.FromResult(TargetReply.Ok);
}

/// <summary>
/// Subtitle requests over fakes: a series (TVDB 100) with two seasons in the library, Sonarr with the
/// same episodes, Bazarr with English and Spanish enabled, and the people of <see cref="RequestWorld"/>.
/// </summary>
public sealed class SubtitleWorld
{
    public static readonly Guid SeriesId = Guid.Parse("a0000000-0000-0000-0000-000000000000");
    public static readonly Guid Season1 = Guid.Parse("a1000000-0000-0000-0000-000000000000");
    public static readonly Guid Season2 = Guid.Parse("a2000000-0000-0000-0000-000000000000");
    public static readonly Guid S1E1 = Guid.Parse("e1100000-0000-0000-0000-000000000000");
    public static readonly Guid S1E2 = Guid.Parse("e1200000-0000-0000-0000-000000000000");
    public static readonly Guid S1E3 = Guid.Parse("e1300000-0000-0000-0000-000000000000");
    public static readonly Guid S2E1 = Guid.Parse("e2100000-0000-0000-0000-000000000000");

    public SubtitleWorld()
    {
        Library.Items[SeriesId] = new ReportedItem(SeriesId, ReportScope.Series, SeriesId, "Elf", 100, 5, null, null, null, null);
        Library.Items[Season1] = new ReportedItem(Season1, ReportScope.Season, SeriesId, "Elf", 100, 5, 1, null, null, null);
        Library.Items[Season2] = new ReportedItem(Season2, ReportScope.Season, SeriesId, "Elf", 100, 5, 2, null, null, null);
        Library.Items[S1E1] = new ReportedItem(S1E1, ReportScope.Episode, SeriesId, "Elf", 100, 5, 1, 1, null, "Pilot");
        Library.Items[S1E2] = new ReportedItem(S1E2, ReportScope.Episode, SeriesId, "Elf", 100, 5, 1, 2, null, "The second");
        Library.Items[S1E3] = new ReportedItem(S1E3, ReportScope.Episode, SeriesId, "Elf", 100, 5, 1, 3, null, null);
        Library.Items[S2E1] = new ReportedItem(S2E1, ReportScope.Episode, SeriesId, "Elf", 100, 5, 2, 1, null, "Back");
        Episodes.Series[SeriesId] = [new(S1E1, 1, 1, "Pilot"), new(S1E2, 1, 2, "The second"), new(S1E3, 1, 3, null), new(S2E1, 2, 1, "Back")];
        Sonarr.Show = new TargetShow(3, "Elf", [new(1, true, false), new(2, true, false)]);
        Sonarr.Episodes[1] = [new(11, 1, true, 1, null), new(12, 2, true, 2, null), new(13, 3, true, 3, null)];
        Sonarr.Episodes[2] = [new(21, 1, true, 4, null)];
        Open();
    }

    public RequestWorld People { get; } = new();

    public FakeClock Clock => People.Clock;

    public FakeRequestFile File { get; } = new();

    public FakeLibrary Library { get; } = new();

    public FakeSubtitleLibrary Episodes { get; } = new();

    public FakeReportTarget Sonarr { get; } = new();

    public FakeBazarr Bazarr { get; } = new();

    public RequestConfig Config { get; set; } = new()
    {
        SonarrUrl = "http://sonarr",
        SonarrKey = "0123456789abcdef0123456789abcdef",
        BazarrUrl = "http://bazarr",
        BazarrKey = "b4zarrb4zarrb4zarrb4zarrb4zarr12",
        SubtitlesEnabled = true,
    };

    /// <summary>Gets or sets what reading the settings throws, if anything.</summary>
    public Exception? ConfigFails { get; set; }

    public SubtitleService Service { get; private set; } = null!;

    public SubtitleDesk Desk { get; private set; } = null!;

    public SubtitleWorker Worker { get; private set; } = null!;

    public int ApprovedTold { get; private set; }

    /// <summary>Everything over what the disk holds, as after a restart.</summary>
    public void Open()
    {
        var gate = new RequestGate(People.People);
        Service = new SubtitleService(new SubtitleStore(File, Clock), gate, () => ReadConfig().ToSubtitleSettings(), Clock, NullLogger<SubtitleService>.Instance);
        Service.Approved += () => ApprovedTold++;
        Desk = new SubtitleDesk(Service, Library, Episodes, Sonarr, Bazarr, ReadConfig, People.People, gate, Clock);
        Worker = new SubtitleWorker(Service, ReadConfig, Sonarr, Bazarr, Episodes, gate, Clock, NullLogger<SubtitleWorker>.Instance);
    }

    public RequestConfig ReadConfig() => ConfigFails is { } e ? throw e : Config;

    public RequestResult<MySubtitleRequest> Ask(Guid who, Guid item, string language = "es", bool forced = false, bool hearingImpaired = false, string? note = null) =>
        Desk.CreateAsync(who, item, language, forced, hearingImpaired, note, CancellationToken.None).GetAwaiter().GetResult();

    public MySubtitleRequest Made(Guid who, Guid item, string language = "es")
    {
        var made = Ask(who, item, language);
        Assert.Null(made.Error);
        return made.Value!;
    }

    public SubtitleRequest Get(Guid id) => Service.Queue(RequestWorld.Admin).Value!.Single(r => r.Id == id);

    public SubtitleRequest Approve(Guid id) => Ok(Service.Approve(RequestWorld.Admin, id, Get(id).Revision));

    public static SubtitleRequest Ok(RequestResult<SubtitleRequest> result)
    {
        Assert.Null(result.Error);
        return result.Value!;
    }

    public bool Step() => Worker.StepAsync(CancellationToken.None).GetAwaiter().GetResult();
}
