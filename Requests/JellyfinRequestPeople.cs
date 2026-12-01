// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using Jellyfin.Data.Enums;
using Jellyfin.Plugin.KasuVideoCompanion.Guests;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Globalization;

namespace Jellyfin.Plugin.KasuVideoCompanion.Requests;

/// <summary><see cref="IRequestPeople"/> on Jellyfin's own users.</summary>
public sealed class JellyfinRequestPeople : IRequestPeople
{
    private readonly IUserManager _users;

    /// <summary>Creates it (Jellyfin does, with its services).</summary>
    /// <param name="users">Users.</param>
    public JellyfinRequestPeople(IUserManager users) => _users = users;

    /// <inheritdoc />
    public RequestPerson? Find(Guid userId)
    {
        if (userId == Guid.Empty || _users.GetUserById(userId) is not { } user)
        {
            return null;
        }

        var policy = _users.GetUserDto(user, null).Policy;
        return new RequestPerson(
            policy.IsAdministrator,
            policy.AuthenticationProviderId == GuestAuthenticationProvider.ProviderId,
            policy.IsDisabled)
        {
            Limits = new ParentalLimits(
                policy.MaxParentalRating,
                policy.MaxParentalSubRating,
                policy.BlockUnratedItems?.Contains(UnratedItem.Series) ?? false,
                policy.BlockedTags is { Length: > 0 } || policy.AllowedTags is { Length: > 0 }),
        };
    }
}

/// <summary><see cref="IRatingScale"/> on Jellyfin's own.</summary>
public sealed class JellyfinRatingScale : IRatingScale
{
    private readonly ILocalizationManager _localization;
    private readonly IServerConfigurationManager _configuration;

    /// <summary>Creates it (Jellyfin does, with its services).</summary>
    /// <param name="localization">The scale.</param>
    /// <param name="configuration">The server's settings (its country).</param>
    public JellyfinRatingScale(ILocalizationManager localization, IServerConfigurationManager configuration)
    {
        _localization = localization;
        _configuration = configuration;
    }

    /// <inheritdoc />
    public string? Country => _configuration.Configuration.MetadataCountryCode is { Length: 2 } country ? country : null;

    /// <inheritdoc />
    public RatingScore? Score(string rating, string country)
    {
        try
        {
            return _localization.GetRatingScore(rating, country) is { } score ? new RatingScore(score.Score, score.SubScore) : null;
        }
        catch (ArgumentException)
        {
            // Jellyfin throws for some that aren't ratings: not known.
            return null;
        }
    }
}
