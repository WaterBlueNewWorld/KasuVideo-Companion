// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using System.Text.Json;
using Jellyfin.Plugin.KasuVideoCompanion.Requests;
using Microsoft.Extensions.Logging;
using static Jellyfin.Plugin.KasuVideoCompanion.Tests.RequestWorld;

namespace Jellyfin.Plugin.KasuVideoCompanion.Tests;

/// <summary>The settings of subtitle requests (Bazarr), beside series requests', and that Bazarr's key goes nowhere.</summary>
public class SubtitleSettingsTests
{
    private const string SonarrKey = "0123456789abcdef0123456789abcdef";
    private const string Key = "b4zarrb4zarrb4zarrb4zarrb4zarr12";
    private const string Other = "ffffffffffffffffffffffffffffffff";
    private const string Token = "eyJhbGci.eyJzdWIi.c2ln_x-y";
    private readonly RequestWorld _world = new();
    private readonly FakeRequestFile _file = new();
    private readonly Lines _log = new();
    private RequestConfigService _config;

    public SubtitleSettingsTests() => _config = Open();

    private RequestConfigService Open() => _config = new RequestConfigService(_file, new RequestGate(_world.People), _world.Clock, _log);

    /// <summary>What a KasuVideo from before subtitle requests saves: none of their fields.</summary>
    private RequestConfigInput Older(Action<RequestConfigInput>? change = null)
    {
        var now = _config.Current();
        var input = new RequestConfigInput { Revision = now.Revision, Enabled = now.Enabled, MaxPending = now.MaxPending, SonarrUrl = now.SonarrUrl, Defaults = now.Defaults };
        change?.Invoke(input);
        return input;
    }

    private RequestConfigInput Input(Action<RequestConfigInput>? change = null) => Older(i =>
    {
        var now = _config.Current();
        (i.BazarrUrl, i.SubtitlesEnabled, i.MaxPendingSubtitles) = (now.BazarrUrl ?? string.Empty, now.SubtitlesEnabled, now.MaxPendingSubtitles);
        change?.Invoke(i);
    });

    private RequestConfigView Save(RequestConfigInput input)
    {
        var saved = _config.Save(Admin, input);
        Assert.Null(saved.Error);
        Assert.Null(saved.Problems);
        return saved.View!;
    }

    private RequestConfigView Save(Action<RequestConfigInput>? change = null) => Save(Input(change));

    private RequestConfigView Sonarr() => Save(i => (i.SonarrUrl, i.SonarrKey) = ("http://sonarr:8989", SonarrKey));

    private RequestConfigView Complete()
    {
        Sonarr();
        return Save(i => (i.BazarrUrl, i.BazarrKey, i.SubtitlesEnabled) = ("http://bazarr:6767", Key, true));
    }

    private string Problem(string name, Action<RequestConfigInput> change)
    {
        var before = _file.Text;
        var saved = _config.Save(Admin, Input(change));
        Assert.Null(saved.View);
        Assert.Equal(before, _file.Text);
        return Assert.Contains(name, saved.Problems!);
    }

    [Fact]
    public void ItIsOffAndEmptyUntilSet()
    {
        var view = _config.Get(Admin).Value!;
        Assert.Equal((string.Empty, false, false, 5), (view.BazarrUrl, view.HasBazarrKey, view.SubtitlesEnabled, view.MaxPendingSubtitles));
        Assert.Equal(new SubtitleSettings(false, 5), _config.Current().ToSubtitleSettings());
    }

    [Fact]
    public void WhatIsSavedComesBackButNeverTheKey()
    {
        var view = Complete();
        Assert.Equal(("http://bazarr:6767", true, true, 5), (view.BazarrUrl, view.HasBazarrKey, view.SubtitlesEnabled, view.MaxPendingSubtitles));
        Assert.Equal(view, _config.Get(Admin).Value);
        var answered = JsonSerializer.Serialize(view) + JsonSerializer.Serialize(_config.Save(Admin, Input())) + JsonSerializer.Serialize(_config.Forget(Admin, RequestKey.Bazarr));
        Assert.DoesNotContain(Key, answered, StringComparison.Ordinal);
        Assert.Contains("\"HasBazarrKey\":", answered, StringComparison.Ordinal);
        Open();
        Assert.Null(_config.Current().BazarrKey);
    }

    [Fact]
    public void TheKeyIsKeptAfterARestart()
    {
        Complete();
        Open();
        Assert.Equal(("http://bazarr:6767", Key, true), (_config.Current().BazarrUrl, _config.Current().BazarrKey, _config.Current().SubtitlesEnabled));
        Assert.True(_config.Current().ToSubtitleSettings().Enabled);
    }

    [Fact]
    public void TheKeyIsNeverInTextOrTheLog()
    {
        Complete();
        _file.WriteFails = new IOException("full");
        _config.Save(Admin, Input(i => i.BazarrKey = Other));
        _file.WriteFails = null;
        Save(i => i.BazarrKey = Other);
        _config.Forget(Admin, RequestKey.Bazarr);
        var text = $"{RequestConfig.Initial with { BazarrKey = Key }}";
        Assert.DoesNotContain(Key, text, StringComparison.Ordinal);
        Assert.NotEmpty(_log.Written);
        Assert.DoesNotContain(_log.Written, l => l.Contains(Key, StringComparison.Ordinal) || l.Contains(Other, StringComparison.Ordinal) || l.Contains("bazarr:6767", StringComparison.Ordinal));
    }

    [Fact]
    public void AnEmptyKeyKeepsTheSavedOne()
    {
        Complete();
        Save(i => i.BazarrKey = string.Empty);
        Assert.Equal(Key, _config.Current().BazarrKey);
        Save(i => i.BazarrKey = null);
        Assert.Equal(Key, _config.Current().BazarrKey);
        Save(i => i.BazarrKey = Other);
        Assert.Equal(Other, _config.Current().BazarrKey);
    }

    [Theory]
    [InlineData("http://elsewhere:6767")]
    [InlineData("https://bazarr:6767")]
    [InlineData("http://bazarr:6768")]
    [InlineData("http://bazarr:6767/base")]
    public void AnotherAddressNeverGetsTheSavedKey(string url)
    {
        Complete();
        Problem("SubtitlesEnabled", i => i.BazarrUrl = url);
        Assert.Equal(Key, _config.Current().BazarrKey);
        var view = Save(i => (i.BazarrUrl, i.SubtitlesEnabled) = (url, false));
        Assert.False(view.HasBazarrKey);
        Assert.Null(_config.Current().BazarrKey);

        // Nor does it come back with the old address; Sonarr's key stays where it was.
        Assert.False(Save(i => i.BazarrUrl = "http://bazarr:6767").HasBazarrKey);
        Assert.Equal(SonarrKey, _config.Current().SonarrKey);

        // With the key given again, the new address is set.
        Assert.True(Save(i => (i.BazarrUrl, i.BazarrKey, i.SubtitlesEnabled) = (url, Other, true)).HasBazarrKey);
        Assert.Equal(Other, _config.Current().BazarrKey);
    }

    [Theory]
    [InlineData("http://bazarr:6767/")]
    [InlineData(" http://bazarr:6767 ")]
    [InlineData("HTTP://BAZARR:6767")]
    public void TheSameAddressWrittenOtherwiseIsTheSame(string url)
    {
        Complete();
        Assert.True(Save(i => i.BazarrUrl = url).HasBazarrKey);
        Assert.Equal("http://bazarr:6767", _config.Current().BazarrUrl);
    }

    [Fact]
    public void AnEmptyAddressClearsItAndItsKey()
    {
        Complete();
        var view = Save(i => (i.BazarrUrl, i.BazarrKey, i.SubtitlesEnabled) = (string.Empty, Other, false));
        Assert.Equal((string.Empty, false), (view.BazarrUrl, view.HasBazarrKey));
        Assert.Null(_config.Current().BazarrKey);
    }

    [Fact]
    public void ASaveFromBeforeSubtitleRequestsLeavesThemAsTheyAre()
    {
        Complete();
        Save(i => i.MaxPendingSubtitles = 9);
        var view = Save(Older(i => i.MaxPending = 7));
        Assert.Equal(("http://bazarr:6767", true, true, 9, 7), (view.BazarrUrl, view.HasBazarrKey, view.SubtitlesEnabled, view.MaxPendingSubtitles, view.MaxPending));
        Assert.Equal(Key, _config.Current().BazarrKey);
    }

    [Fact]
    public void ASaveThatTakesWhatTheyNeedAwayTurnsThemOff()
    {
        Complete();

        // An older KasuVideo moving Sonarr without its key: saved, and subtitle requests are off.
        var view = Save(Older(i => i.SonarrUrl = "http://other:8989"));
        Assert.False(view.SubtitlesEnabled);
        Assert.False(_config.Current().ToSubtitleSettings().Enabled);
        Assert.True(view.HasBazarrKey);
    }

    [Fact]
    public void TheyTurnOnOnlyWhenBazarrAndSonarrAreSet()
    {
        Problem("SubtitlesEnabled", i => i.SubtitlesEnabled = true);
        Problem("SubtitlesEnabled", i => (i.SubtitlesEnabled, i.BazarrUrl, i.BazarrKey) = (true, "http://bazarr", Key));
        Problem("SubtitlesEnabled", i => (i.SubtitlesEnabled, i.SonarrUrl, i.SonarrKey, i.BazarrUrl) = (true, "http://sonarr", SonarrKey, "http://bazarr"));
        Problem("SubtitlesEnabled", i => (i.SubtitlesEnabled, i.SonarrUrl, i.BazarrUrl, i.BazarrKey) = (true, "http://sonarr", "http://bazarr", Key));

        // TMDB isn't needed, nor series requests on.
        var view = Save(i => (i.SubtitlesEnabled, i.SonarrUrl, i.SonarrKey, i.BazarrUrl, i.BazarrKey) = (true, "http://sonarr", SonarrKey, "http://bazarr", Key));
        Assert.Equal((true, false), (view.SubtitlesEnabled, view.Enabled));
        Assert.True(_config.Current().ToSubtitleSettings().Enabled);
        Assert.False(_config.Current().ToSettings().Enabled);
    }

    [Fact]
    public void TurnedOnWithSomethingMissingIsOff()
    {
        var all = new RequestConfig { SubtitlesEnabled = true, SonarrUrl = "http://a", SonarrKey = SonarrKey, BazarrUrl = "http://b", BazarrKey = Key, MaxPendingSubtitles = 3 };
        Assert.Equal(new SubtitleSettings(true, 3), all.ToSubtitleSettings());
        Assert.False((all with { SonarrUrl = null }).ToSubtitleSettings().Enabled);
        Assert.False((all with { SonarrKey = null }).ToSubtitleSettings().Enabled);
        Assert.False((all with { BazarrUrl = null }).ToSubtitleSettings().Enabled);
        Assert.False((all with { BazarrKey = null }).ToSubtitleSettings().Enabled);
        Assert.False((all with { SubtitlesEnabled = false }).ToSubtitleSettings().Enabled);
        Assert.True((all with { TmdbToken = null, Enabled = false }).ToSubtitleSettings().Enabled);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(51)]
    public void TheLimitHasItsRange(int pending) => Problem("MaxPendingSubtitles", i => i.MaxPendingSubtitles = pending);

    [Fact]
    public void BothEndsOfTheRangeAreFine()
    {
        Assert.Equal(1, Save(i => i.MaxPendingSubtitles = 1).MaxPendingSubtitles);
        Assert.Equal(50, Save(i => i.MaxPendingSubtitles = 50).MaxPendingSubtitles);
        Assert.Equal(50, _config.Current().ToSubtitleSettings().MaxPending);
    }

    [Theory]
    [InlineData("bazarr:6767")]
    [InlineData("ftp://bazarr")]
    [InlineData("http://user:pw@bazarr")]
    [InlineData("http://bazarr/?a=b")]
    [InlineData("http://bazarr/#a")]
    [InlineData("javascript:alert(1)")]
    public void WhatIsntAnAddressIsRefused(string url) => Problem("BazarrUrl", i => i.BazarrUrl = url);

    [Theory]
    [InlineData("short")]
    [InlineData("0123456789abcdef 0123456789abcdef")]
    [InlineData("0123456789abcdef\r\nX-Other: 1")]
    public void WhatIsntAKeyIsRefused(string key) => Problem("BazarrKey", i => (i.BazarrUrl, i.BazarrKey) = ("http://bazarr", key));

    [Fact]
    public void ForgettingBazarrsKeyTurnsOnlySubtitleRequestsOff()
    {
        Complete();
        Save(i => (i.Enabled, i.TmdbToken) = (true, Token));
        var view = _config.Forget(Admin, RequestKey.Bazarr).View!;
        Assert.Equal((false, false, true, true, true), (view.SubtitlesEnabled, view.HasBazarrKey, view.Enabled, view.HasSonarrKey, view.HasTmdbToken));
        Assert.DoesNotContain(Key, _file.Text, StringComparison.Ordinal);
        Assert.Equal("http://bazarr:6767", view.BazarrUrl);
    }

    [Fact]
    public void ForgettingSonarrsKeyTurnsBothOffAndTmdbsOnlySeriesRequests()
    {
        Complete();
        Save(i => (i.Enabled, i.TmdbToken) = (true, Token));
        var view = _config.Forget(Admin, RequestKey.Tmdb).View!;
        Assert.Equal((false, true), (view.Enabled, view.SubtitlesEnabled));
        view = _config.Forget(Admin, RequestKey.Sonarr).View!;
        Assert.Equal((false, false, true), (view.Enabled, view.SubtitlesEnabled, view.HasBazarrKey));
    }

    [Fact]
    public void OnlyAdministratorsWhoAreUsersForgetIt()
    {
        Complete();
        var before = _file.Text;
        foreach (var (who, error) in new[] { (Guid.Empty, RequestError.NoUser), (Guest, RequestError.Guest), (Mika, RequestError.NotAdmin) })
        {
            Assert.Equal(error, _config.Forget(who, RequestKey.Bazarr).Error);
            Assert.Equal(error, _config.Save(who, Input(i => i.BazarrKey = Other)).Error);
        }

        Assert.Equal(before, _file.Text);
    }

    [Theory]
    [InlineData("\"MaxPendingSubtitles\": 5", "\"MaxPendingSubtitles\": 0")]
    [InlineData("\"MaxPendingSubtitles\": 5", "\"MaxPendingSubtitles\": 500")]
    [InlineData("\"BazarrUrl\": \"http://bazarr:6767\"", "\"BazarrUrl\": \"http://u:p@bazarr:6767\"")]
    [InlineData("\"BazarrKey\": \"b4zarr", "\"BazarrKey\": \"\\r\\nb4zarr")]
    public void ASpoiltFileIsUnavailableAndNotWrittenOver(string from, string to)
    {
        Complete();
        Assert.Contains(from, _file.Text, StringComparison.Ordinal);
        _file.Text = _file.Text.Replace(from, to, StringComparison.Ordinal);
        var spoilt = _file.Text;
        Open();
        Assert.Throws<RequestStoreException>(() => _config.Current());
        Assert.Equal(RequestError.StoreUnavailable, _config.Get(Admin).Error);
        Assert.Equal(spoilt, _file.Text);
    }

    [Fact]
    public void AFileFromBeforeSubtitleRequestsIsRead()
    {
        _file.Text = "{\"Version\": 1, \"Content\": {\"Revision\": 4, \"Enabled\": false, \"MaxPending\": 5, \"SonarrUrl\": \"http://sonarr:8989\", \"SonarrKey\": \"" + SonarrKey + "\", \"TmdbToken\": null, \"Defaults\": null, \"EpisodeCounts\": \"Sonarr\", \"Target\": \"99999999-9999-9999-9999-999999999999\"}}";
        var view = _config.Get(Admin).Value!;
        Assert.Equal((4, string.Empty, false, false, 5), (view.Revision, view.BazarrUrl, view.HasBazarrKey, view.SubtitlesEnabled, view.MaxPendingSubtitles));
    }

    // --- What a check is about -------------------------------------------------
    [Theory]
    [InlineData("http://elsewhere", null)]
    [InlineData(null, Other)]
    [InlineData("ftp://x", Other)]
    [InlineData("http://elsewhere", "short")]
    public void ACheckNeverMixesWhatIsGivenWithWhatIsSaved(string? url, string? key)
    {
        Complete();
        Assert.False(RequestConfigService.WhatToCheckOfBazarr(url, key, _config.Current(), out var which));
        Assert.Null(which);
    }

    [Fact]
    public void ACheckIsOfBothGivenOrBothSaved()
    {
        Assert.True(RequestConfigService.WhatToCheckOfBazarr(null, null, _config.Current(), out var which));
        Assert.Null(which);
        Sonarr();
        Assert.True(RequestConfigService.WhatToCheckOfBazarr(null, null, _config.Current(), out which));
        Assert.Null(which);
        Complete();
        Assert.True(RequestConfigService.WhatToCheckOfBazarr(string.Empty, string.Empty, _config.Current(), out which));
        Assert.Equal(("http://bazarr:6767", Key), which);
        Assert.True(RequestConfigService.WhatToCheckOfBazarr("http://other:1/", Other, _config.Current(), out which));
        Assert.Equal(("http://other:1", Other), which);
    }

    /// <summary>What is logged.</summary>
    private sealed class Lines : ILogger<RequestConfigService>
    {
        public List<string> Written { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Written.Add(formatter(state, exception) + exception);
    }
}
