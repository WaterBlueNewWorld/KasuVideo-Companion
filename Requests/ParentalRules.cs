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
    /// <summary>Gets the country the server takes its ratings from (two letters), or null.</summary>
    string? Country { get; }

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
/// Whether an account under parental control may find a title that isn't in the library yet. TMDB's
/// marks alone protect nobody (they mean pornography; harsh series are rated and not marked), so the
/// rating counts as well. No single rating is trusted: volunteers enter them, and some are wrong (a
/// series for adults that is TV-Y in the US, and 16 or 18 in twenty other countries). A title passes
/// when its US rating does and the other countries don't contradict it: when the median of them all,
/// of three at least, is over <see cref="Contradiction"/> years above the US rating, the median has
/// to pass too. (Their scales are cut at other ages, so a year or two says nothing: Germany has no
/// 14.) The server's own country's rating has to pass as well, if there is one. The US rating has to
/// be one of those for television: Jellyfin scores a rating its country's table doesn't have with
/// another country's, where the same letter may mean the opposite. For the same reason only
/// countries Jellyfin has a table for are counted.
/// </summary>
public static class ParentalRules
{
    /// <summary>How many countries have to have rated a title, the US included.</summary>
    public const int FewestCountries = 3;

    /// <summary>How many years above the US rating the median may be without contradicting it.</summary>
    public const int Contradiction = 3;

    /// <summary>The countries Jellyfin has a table for (10.11 and 12.1 have the same).</summary>
    private static readonly HashSet<string> Tables = new(
        "AR AU BE BG BR CA CL CO CZ DE DK ES FI FR GB GR HU ID IE IN IT JP KR KZ LT MX NL NO NZ PH PL PT RO RU SE SG SK TH TR TW UA US ZA".Split(' '),
        StringComparer.Ordinal);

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
            && Within(limits, score)
            && (limits.MaxScore is null || OthersAgree(limits, score, title, scale))
            && OwnCountryAllows(limits, title, scale);
    }

    private static bool OthersAgree(ParentalLimits limits, RatingScore us, TitleRatings title, IRatingScale scale)
    {
        var scores = title.Ratings
            .Where(r => Tables.Contains(r.Key) && !string.IsNullOrWhiteSpace(r.Value))
            .Select(r => scale.Score(r.Value, r.Key))
            .OfType<RatingScore>()
            .OrderBy(s => s.Score)
            .ThenBy(s => s.SubScore ?? 0)
            .ToArray();

        if (scores.Length < FewestCountries)
        {
            return false;
        }

        // The upper of the two in the middle, when there are two.
        var median = scores[scores.Length / 2];
        return median.Score - us.Score <= Contradiction || Within(limits, median);
    }

    private static bool OwnCountryAllows(ParentalLimits limits, TitleRatings title, IRatingScale scale)
    {
        var country = scale.Country?.ToUpperInvariant();
        return country is null
            || !title.Ratings.TryGetValue(country, out var rating)
            || string.IsNullOrWhiteSpace(rating)
            || scale.Score(rating, country) is not { } score
            || Within(limits, score);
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
