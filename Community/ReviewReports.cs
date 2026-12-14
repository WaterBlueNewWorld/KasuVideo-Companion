// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using Jellyfin.Plugin.KasuVideoCompanion.Requests;

namespace Jellyfin.Plugin.KasuVideoCompanion.Community;

/// <summary>Why a member reports a review.</summary>
public enum ReviewReportReason
{
    /// <summary>It gives away what happens.</summary>
    Spoilers,

    /// <summary>It is rude, hateful or harassing.</summary>
    Offensive,

    /// <summary>It is an advert, gibberish or the same thing again and again.</summary>
    Spam,

    /// <summary>Something else; the note says what.</summary>
    Other,
}

/// <summary>A member's report of someone else's review, for the administrators.</summary>
/// <param name="Id">Its id.</param>
/// <param name="ReviewId">The review reported.</param>
/// <param name="ReporterId">Who reported it.</param>
/// <param name="Reason">Why.</param>
/// <param name="Note">What they said, if anything.</param>
/// <param name="Created">When (UTC).</param>
public sealed record ReviewReport(Guid Id, Guid ReviewId, Guid ReporterId, ReviewReportReason Reason, string? Note, DateTime Created);

/// <summary>What a member sends to report a review: <c>{"Reason": "Spoilers", "Note": "…"}</c>.</summary>
/// <param name="Reason">One of <see cref="ReviewReportReason"/>, by name.</param>
/// <param name="Note">What they want to say, or null.</param>
public sealed record ReviewReportInput(string? Reason, string? Note);

/// <summary>One report, as administrators see it.</summary>
/// <param name="ReporterId">Who reported it.</param>
/// <param name="ReporterName">Their name, as it is now; empty when they're gone.</param>
/// <param name="Reason">Why, by name (<see cref="ReviewReportReason"/>).</param>
/// <param name="Note">What they said, or null.</param>
/// <param name="Created">When.</param>
public sealed record ReviewReportView(Guid ReporterId, string ReporterName, string Reason, string? Note, DateTime Created);

/// <summary>A reported review and its reports. Administrators see who wrote it, private profile or not, to act on it.</summary>
/// <param name="Review">The review as it is now.</param>
/// <param name="Item">What it rates, when the administrator can see it.</param>
/// <param name="Reports">Its reports, newest first.</param>
/// <param name="Latest">When it was last reported.</param>
public sealed record ReportedReview(ReviewView Review, CommunityItem? Item, IReadOnlyList<ReviewReportView> Reports, DateTime Latest);

/// <summary>What <c>GET /KasuVideo/Reviews/Reports</c> answers.</summary>
/// <param name="Reviews">The reported reviews, the last reported first.</param>
public sealed record ReportedReviews(IReadOnlyList<ReportedReview> Reviews);

/// <summary>The rules of a review's report.</summary>
public static class ReviewReportRules
{
    /// <summary>The longest note, in characters.</summary>
    public const int MaxNote = 300;

    /// <summary>Whether <paramref name="input"/> is a report, and what it says.</summary>
    /// <param name="input">What was sent.</param>
    /// <param name="reason">Why.</param>
    /// <param name="note">The note as it is kept (one line, at most <see cref="MaxNote"/>), or null.</param>
    /// <returns>True when it is.</returns>
    public static bool Valid(ReviewReportInput? input, out ReviewReportReason reason, out string? note)
    {
        reason = default;
        note = PlainText.Line(input?.Note, MaxNote);

        // By name only: Enum.TryParse would take "7" too.
        return input?.Reason is { Length: > 0 } name
            && name.All(char.IsAsciiLetter)
            && Enum.TryParse(name, ignoreCase: true, out reason)
            && Enum.IsDefined(reason);
    }
}

/// <summary>Every report of a review, in one file (<c>review-reports.json</c>), kept as <see cref="SavedState{T}"/> says.</summary>
public sealed class ReviewReportStore
{
    /// <summary>The file's name in the plugin's data folder.</summary>
    public const string FileName = "review-reports.json";

    /// <summary>The version this companion reads and writes.</summary>
    public const int Version = 1;

    private readonly SavedState<ReviewReport[]> _saved;

    /// <summary>Creates the store; the file is read when it is first needed.</summary>
    /// <param name="file">Where the reports are kept.</param>
    /// <param name="clock">The time.</param>
    public ReviewReportStore(IRequestFile file, TimeProvider clock) =>
        _saved = new SavedState<ReviewReport[]>(file, clock, Version, [], reports =>
            reports.All(r => r is not null && Enum.IsDefined(r.Reason) && (r.Note is null || r.Note.Length <= ReviewReportRules.MaxNote * 2))
            && reports.Select(r => r.Id).Distinct().Count() == reports.Length
            && reports.Select(r => (r.ReviewId, r.ReporterId)).Distinct().Count() == reports.Length);

    /// <summary>Every report, as it stands.</summary>
    /// <returns>The reports, oldest first.</returns>
    /// <exception cref="RequestStoreException">They can't be read.</exception>
    public IReadOnlyList<ReviewReport> All() => Array.AsReadOnly(_saved.Read());

    /// <summary>Changes the reports: <paramref name="change"/> works on a copy, saved only if it says it changed something.</summary>
    /// <typeparam name="T">What the change answers.</typeparam>
    /// <param name="change">The change: what to answer, and whether it changed anything.</param>
    /// <returns>What <paramref name="change"/> answered.</returns>
    /// <exception cref="RequestStoreException">They can't be read or saved; nothing changed.</exception>
    public T Update<T>(Func<List<ReviewReport>, (T Answer, bool Changed)> change) =>
        _saved.Update<T>(reports =>
        {
            var copy = reports.ToList();
            var (answer, changed) = change(copy);
            return (answer, changed ? copy.ToArray() : null);
        });
}
