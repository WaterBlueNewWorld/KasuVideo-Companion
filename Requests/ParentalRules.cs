// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

namespace Jellyfin.Plugin.KasuVideoCompanion.Requests;

/// <summary>An account's parental control, as Jellyfin has it.</summary>
/// <param name="MaxScore">The highest rating score it may see; null for no limit.</param>
/// <param name="MaxSubScore">Within that score, the highest sub-score; null for any.</param>
/// <param name="BlocksUnrated">Whether unrated series are kept from it.</param>
/// <param name="HasTags">Whether it is limited by tags.</param>
public sealed record ParentalLimits(int? MaxScore, int? MaxSubScore, bool BlocksUnrated, bool HasTags)
{
    /// <summary>No parental control.</summary>
    public static readonly ParentalLimits None = new(null, null, false, false);

    /// <summary>Gets a value indicating whether the account is under parental control.</summary>
    public bool Any => MaxScore is not null || MaxSubScore is not null || BlocksUnrated || HasTags;
}

/// <summary>A rating's place on Jellyfin's scale.</summary>
/// <param name="Score">The score; higher is for older viewers.</param>
/// <param name="SubScore">The place within that score, if it has one.</param>
public sealed record RatingScore(int Score, int? SubScore);

/// <summary>Jellyfin's rating scale, so a limit means here what it means everywhere else on the server.</summary>
public interface IRatingScale
{
    /// <summary>Where <paramref name="rating"/> is on the scale.</summary>
    /// <param name="rating">A rating, never blank.</param>
    /// <param name="country">The country it is from.</param>
    /// <returns>Its score, or null for one that isn't known.</returns>
    RatingScore? Score(string rating, string country);
}

/// <summary>What TMDB says about who a title is for.</summary>
/// <param name="Adult">Marked as adult.</param>
/// <param name="Softcore">Marked as softcore.</param>
/// <param name="Ratings">Its ratings, by country (two capital letters).</param>
public sealed record TitleRatings(bool Adult, bool Softcore, IReadOnlyDictionary<string, string> Ratings);

/// <summary>
/// Whether an account under parental control may find a title that isn't in the library yet: not
/// one that TMDB marks as adult or softcore, and only one whose US rating is within the account's
/// limit. The marks alone protect nobody (they mean pornography; harsh series are rated and not
/// marked). A title without a US rating isn't found by these accounts; someone else can ask for it.
/// The US rating has to be one of those for television: Jellyfin scores a rating its country's
/// table doesn't have with another country's, where the same letter may mean the opposite.
/// Volunteers enter TMDB's ratings and some are wrong. That is known and accepted: an
/// administrator approves each request, and Jellyfin's own limits hold once it is in the library.
/// </summary>
public static class ParentalRules
{
    private static readonly HashSet<string> UsRatings = new(StringComparer.Ordinal) { "TV-Y", "TV-Y7", "TV-G", "TV-PG", "TV-14", "TV-MA" };

    /// <summary>Whether the answer needs the title's ratings (they cost a call each).</summary>
    /// <param name="limits">The account's limits.</param>
    /// <returns>True when the marks alone don't settle it.</returns>
    public static bool NeedsRatings(ParentalLimits limits) => limits.MaxScore is not null || limits.MaxSubScore is not null || limits.BlocksUnrated;

    /// <summary>Whether the account may find the title.</summary>
    /// <param name="limits">The account's limits.</param>
    /// <param name="title">What TMDB says about it.</param>
    /// <param name="scale">Jellyfin's scale.</param>
    /// <returns>True when it may.</returns>
    public static bool Allows(ParentalLimits limits, TitleRatings title, IRatingScale scale)
    {
        if (!limits.Any)
        {
            return true;
        }

        if (title.Adult || title.Softcore)
        {
            return false;
        }

        if (!NeedsRatings(limits))
        {
            return true;
        }

        return title.Ratings.TryGetValue("US", out var us)
            && UsRatings.Contains(us)
            && scale.Score(us, "US") is { } score
            && Within(limits, score);
    }

    private static bool Within(ParentalLimits limits, RatingScore score)
    {
        // A sub-score limit belongs to a score limit; alone, it can't be judged.
        if (limits.MaxScore is not { } max)
        {
            return limits.MaxSubScore is null;
        }

        return score.Score < max
            || (score.Score == max && (limits.MaxSubScore is not { } sub || (score.SubScore ?? 0) <= sub));
    }
}
