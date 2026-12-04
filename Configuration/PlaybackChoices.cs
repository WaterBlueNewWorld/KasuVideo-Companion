// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

namespace Jellyfin.Plugin.KasuVideoCompanion.Configuration;

/// <summary>
/// The playback settings an administrator sets for everyone who uses KasuVideo on this server
/// (README.md, "Playback for everyone"): what each may be, and the defaults. KasuVideo reads them
/// from <c>GET /KasuVideo/Companion/Info</c>; the names are KasuVideo's own.
/// </summary>
public static class PlaybackChoices
{
    /// <summary>
    /// How often KasuVideo measures the connection while nothing plays: about every nine minutes
    /// (<c>standard</c>), every half hour, every hour, once after signing in, or never.
    /// </summary>
    public static readonly IReadOnlyList<string> SpeedTest = ["standard", "halfHour", "hour", "once", "off"];

    /// <summary>
    /// Which machines are offered 10-bit and 4:2:2 H.264: those with room for it twice over
    /// (<c>automatic</c>), four times over (<c>cautious</c>), those that should just manage
    /// (<c>generous</c>), every browser that says it plays it (<c>always</c>), or none.
    /// </summary>
    public static readonly IReadOnlyList<string> HeavyH264 = ["automatic", "cautious", "generous", "always", "off"];

    /// <summary>
    /// Who is offered picture in picture: everyone but guests (<c>everyone</c>), the same but never
    /// in Watch together (<c>notTogether</c>), or nobody.
    /// </summary>
    public static readonly IReadOnlyList<string> PictureInPicture = ["everyone", "notTogether", "off"];

    /// <summary>The default of <see cref="SpeedTest"/> (the KasuVideo owner's, 2026-12-01).</summary>
    public const string SpeedTestDefault = "standard";

    /// <summary>The default of <see cref="HeavyH264"/> (the KasuVideo owner's, 2026-12-01).</summary>
    public const string HeavyH264Default = "cautious";

    /// <summary>The default of <see cref="PictureInPicture"/> (the KasuVideo owner's, 2026-11-29).</summary>
    public const string PictureInPictureDefault = "everyone";

    /// <summary>The choices of each playback setting, by its name.</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> All =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            [nameof(PluginConfiguration.SpeedTest)] = SpeedTest,
            [nameof(PluginConfiguration.HeavyH264)] = HeavyH264,
            [nameof(PluginConfiguration.PictureInPicture)] = PictureInPicture,
        };
}

/// <summary>The playback settings, as <c>Info</c> and <c>Settings</c> answer them.</summary>
/// <param name="SpeedTest">One of <see cref="PlaybackChoices.SpeedTest"/>.</param>
/// <param name="HeavyH264">One of <see cref="PlaybackChoices.HeavyH264"/>.</param>
/// <param name="PictureInPicture">One of <see cref="PlaybackChoices.PictureInPicture"/>.</param>
public sealed record PlaybackSettings(string SpeedTest, string HeavyH264, string PictureInPicture)
{
    /// <summary>The playback settings saved in <paramref name="c"/>.</summary>
    /// <param name="c">The settings.</param>
    /// <returns>Them.</returns>
    public static PlaybackSettings Of(PluginConfiguration c) => new(c.SpeedTest, c.HeavyH264, c.PictureInPicture);
}

/// <summary>
/// What <c>POST /KasuVideo/Companion/Settings/Playback</c> takes: the playback settings to change.
/// One left out (null) keeps its saved value.
/// </summary>
public sealed class PlaybackInput
{
    /// <summary>Gets or sets the speed test's choice.</summary>
    public string? SpeedTest { get; set; }

    /// <summary>Gets or sets heavy H.264's choice.</summary>
    public string? HeavyH264 { get; set; }

    /// <summary>Gets or sets picture in picture's choice.</summary>
    public string? PictureInPicture { get; set; }

    /// <summary>A copy of <paramref name="current"/> with these choices.</summary>
    /// <param name="current">The settings saved now.</param>
    /// <returns>The settings to save.</returns>
    public PluginConfiguration ApplyTo(PluginConfiguration current)
    {
        var next = Copy(current);
        next.SpeedTest = SpeedTest ?? current.SpeedTest;
        next.HeavyH264 = HeavyH264 ?? current.HeavyH264;
        next.PictureInPicture = PictureInPicture ?? current.PictureInPicture;
        return next;
    }

    /// <summary>A copy of every setting, so the one saved isn't changed before it is checked.</summary>
    /// <param name="c">The settings.</param>
    /// <returns>A copy.</returns>
    public static PluginConfiguration Copy(PluginConfiguration c) => new()
    {
        GuestPassesEnabled = c.GuestPassesEnabled,
        InviterIds = [.. c.InviterIds],
        GuestLibraryIds = [.. c.GuestLibraryIds],
        MaxLivePassesPerInviter = c.MaxLivePassesPerInviter,
        LinkMinutes = c.LinkMinutes,
        PassHoursMin = c.PassHoursMin,
        PassHoursMax = c.PassHoursMax,
        IdleMinutes = c.IdleMinutes,
        GuestTranscoding = c.GuestTranscoding,
        GuestBitrateMbps = c.GuestBitrateMbps,
        RoomMaxMembers = c.RoomMaxMembers,
        RoomMaxGuests = c.RoomMaxGuests,
        RoomsServerUrl = c.RoomsServerUrl,
        SpeedTest = c.SpeedTest,
        HeavyH264 = c.HeavyH264,
        PictureInPicture = c.PictureInPicture,
    };
}
