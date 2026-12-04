// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using System.Reflection;
using System.Text.Json;
using Jellyfin.Plugin.KasuVideoCompanion.Api;
using Jellyfin.Plugin.KasuVideoCompanion.Configuration;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.KasuVideoCompanion.Tests;

public class PlaybackSettingsTests
{
    [Fact]
    public void TheDefaultsAreTheOwnersAndAmongTheChoices()
    {
        var settings = new PluginConfiguration();
        Assert.Equal(("standard", "cautious", "everyone"), (settings.SpeedTest, settings.HeavyH264, settings.PictureInPicture));
        Assert.Empty(SettingsBounds.Problems(settings));
    }

    [Fact]
    public void TheChoicesAreKasuVideosNames()
    {
        Assert.Equal(["standard", "halfHour", "hour", "once", "off"], PlaybackChoices.SpeedTest);
        Assert.Equal(["automatic", "cautious", "generous", "always", "off"], PlaybackChoices.HeavyH264);
        Assert.Equal(["everyone", "notTogether", "off"], PlaybackChoices.PictureInPicture);
        Assert.Equal(["HeavyH264", "PictureInPicture", "SpeedTest"], PlaybackChoices.All.Keys.Order());
    }

    [Theory]
    [InlineData("SpeedTest")]
    [InlineData("HeavyH264")]
    [InlineData("PictureInPicture")]
    public void AnythingElseIsAProblem(string name)
    {
        foreach (var bad in new[] { "sometimes", "Standard", string.Empty, null })
        {
            var settings = new PluginConfiguration();
            typeof(PluginConfiguration).GetProperty(name)!.SetValue(settings, bad);
            Assert.Equal([name], SettingsBounds.Problems(settings).Keys);
        }
    }

    [Fact]
    public void ThePlaybackRouteChangesOnlyWhatItIsGiven()
    {
        var current = new PluginConfiguration { HeavyH264 = "always", RoomMaxMembers = 9, InviterIds = [Guid.NewGuid()] };
        var next = new PlaybackInput { SpeedTest = "off" }.ApplyTo(current);
        Assert.Equal(("off", "always", "everyone"), (next.SpeedTest, next.HeavyH264, next.PictureInPicture));
        Assert.Equal(9, next.RoomMaxMembers);
        Assert.Equal(current.InviterIds, next.InviterIds);
        // What is saved now isn't touched before the new settings are checked.
        Assert.Equal("standard", current.SpeedTest);
        Assert.NotSame(current.InviterIds, next.InviterIds);
    }

    [Fact]
    public void ACopyHasEverySetting()
    {
        var full = new PluginConfiguration();
        var i = 0;
        foreach (var p in typeof(PluginConfiguration).GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
        {
            i++;
            object value = p.PropertyType == typeof(bool) ? true
                : p.PropertyType == typeof(int) ? 1000 + i
                : p.PropertyType == typeof(string) ? "value " + i
                : p.PropertyType == typeof(Guid[]) ? new[] { Guid.NewGuid() }
                : throw new InvalidOperationException("a setting of a new kind: " + p.Name);
            p.SetValue(full, value);
        }

        var copy = PlaybackInput.Copy(full);
        foreach (var p in typeof(PluginConfiguration).GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
        {
            var a = p.GetValue(full);
            var b = p.GetValue(copy);
            if (a is Guid[] ga)
            {
                Assert.Equal(ga, (Guid[])b!);
            }
            else
            {
                Assert.Equal(a, b);
            }
        }
    }

    [Fact]
    public void TheSettingsPageSendsThemTooAndAnOlderOneKeepsThem()
    {
        var current = new PluginConfiguration { SpeedTest = "hour", HeavyH264 = "off", PictureInPicture = "notTogether" };
        var kept = new SettingsInput { RoomMaxMembers = 16, RoomMaxGuests = 4 }.ToConfiguration(current);
        Assert.Equal(("hour", "off", "notTogether"), (kept.SpeedTest, kept.HeavyH264, kept.PictureInPicture));
        var changed = new SettingsInput { SpeedTest = "once", HeavyH264 = "generous", PictureInPicture = "off" }.ToConfiguration(current);
        Assert.Equal(("once", "generous", "off"), (changed.SpeedTest, changed.HeavyH264, changed.PictureInPicture));
    }

    [Fact]
    public void TheSettingsSayThemWithTheirChoices()
    {
        var settings = CompanionSettings.Of(new PluginConfiguration { PictureInPicture = "off" });
        Assert.Equal(("standard", "cautious", "off"), (settings.SpeedTest, settings.HeavyH264, settings.PictureInPicture));
        Assert.Equal(PlaybackChoices.HeavyH264, settings.Choices["HeavyH264"]);
        var json = JsonSerializer.Serialize(settings);
        Assert.Contains("\"PictureInPicture\":\"off\"", json, StringComparison.Ordinal);
        Assert.Contains("\"Choices\":{", json, StringComparison.Ordinal);
    }

    [Fact]
    public void InfoSaysThemToAnyoneSignedIn()
    {
        Assert.Contains("playbackSettings", CompanionController.Capabilities);
        var info = new CompanionInfo("KasuVideo Companion", "0.3.0.0", 1, CompanionController.SourceUrl, CompanionController.Capabilities, PlaybackSettings.Of(new PluginConfiguration()));
        var json = JsonSerializer.Serialize(info);
        Assert.Contains("\"Playback\":{\"SpeedTest\":\"standard\",\"HeavyH264\":\"cautious\",\"PictureInPicture\":\"everyone\"}", json, StringComparison.Ordinal);
        var get = typeof(CompanionController).GetMethod(nameof(CompanionController.Info))!;
        Assert.NotNull(get.GetCustomAttribute<AuthorizeAttribute>());
        Assert.Null(get.GetCustomAttribute<AuthorizeAttribute>()!.Policy);
    }

    [Fact]
    public void OnlyAdministratorsChangeThem()
    {
        var save = typeof(SettingsController).GetMethod(nameof(SettingsController.SavePlayback))!;
        Assert.Equal(Policies.RequiresElevation, save.GetCustomAttribute<AuthorizeAttribute>()!.Policy);
        Assert.Equal("Settings/Playback", save.GetCustomAttribute<HttpPostAttribute>()!.Template);
        Assert.Null(save.GetCustomAttribute<AllowAnonymousAttribute>());
    }
}
