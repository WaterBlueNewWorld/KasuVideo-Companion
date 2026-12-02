// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

namespace Jellyfin.Plugin.KasuVideoCompanion.Requests;

/// <summary>
/// What members find: TMDB's series, less what an account under parental control may not find. The
/// limits are asked of Jellyfin each time, and hold for a list, for one title, and for a request
/// made of one. What is kept from someone looks like what doesn't exist.
/// </summary>
public sealed class RequestCatalogue
{
    /// <summary>The shortest name to search for.</summary>
    public const int MinQuery = 2;

    /// <summary>The longest.</summary>
    public const int MaxQuery = 100;

    /// <summary>How long one answer may take in all; KasuVideo waits thirty seconds.</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromSeconds(20);

    private readonly TmdbClient _tmdb;
    private readonly RequestGate _gate;
    private readonly IRatingScale _scale;
    private readonly Func<RequestSettings> _settings;

    /// <summary>Creates the catalogue.</summary>
    /// <param name="tmdb">TMDB.</param>
    /// <param name="gate">Who may look.</param>
    /// <param name="scale">Jellyfin's rating scale.</param>
    /// <param name="settings">The current settings.</param>
    public RequestCatalogue(TmdbClient tmdb, RequestGate gate, IRatingScale scale, Func<RequestSettings> settings)
    {
        _tmdb = tmdb;
        _gate = gate;
        _scale = scale;
        _settings = settings;
    }

    /// <summary>Series by name.</summary>
    /// <param name="callerId">Who asks.</param>
    /// <param name="query">The name.</param>
    /// <param name="page">Which page, from 1.</param>
    /// <param name="language">The app's language.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>The page, or why not.</returns>
    public Task<RequestResult<TmdbPage>> SearchAsync(Guid callerId, string? query, int page, string? language, CancellationToken cancellationToken)
    {
        var name = PlainText.Line(query, MaxQuery + 1);
        return name is not { Length: >= MinQuery and <= MaxQuery }
            ? Task.FromResult<RequestResult<TmdbPage>>(Refusal(callerId) ?? RequestError.BadQuery)
            : ListAsync(callerId, page, (limits, stop) => _tmdb.SearchAsync(name, page, language, !limits.Any, stop), cancellationToken);
    }

    /// <summary>The series people look at this week.</summary>
    /// <param name="callerId">Who asks.</param>
    /// <param name="page">Which page, from 1.</param>
    /// <param name="language">The app's language.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>The page, or why not.</returns>
    public Task<RequestResult<TmdbPage>> TrendingAsync(Guid callerId, int page, string? language, CancellationToken cancellationToken) =>
        ListAsync(callerId, page, (_, stop) => _tmdb.TrendingAsync(page, language, stop), cancellationToken);

    /// <summary>One series, if the caller may find it.</summary>
    /// <param name="callerId">Who asks.</param>
    /// <param name="tmdbId">Its TMDB id.</param>
    /// <param name="language">The app's language.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>The series, or why not.</returns>
    public async Task<RequestResult<TmdbTitle>> FindAsync(Guid callerId, int tmdbId, string? language, CancellationToken cancellationToken)
    {
        if (Refusal(callerId) is { } refusal)
        {
            return refusal;
        }

        if (tmdbId <= 0)
        {
            return RequestError.NotFound;
        }

        return await InTimeAsync<TmdbTitle>(
            async stop =>
            {
                var found = await _tmdb.TitleAsync(tmdbId, language, stop).ConfigureAwait(false);
                if (found.Value is not { } title)
                {
                    return Error(found.Failure);
                }

                // Asked again here: the limits may have changed while TMDB was answering.
                var caller = _gate.Member(callerId);
                return caller.Value is not { } person ? caller.Error!
                    : ParentalRules.Allows(person.Limits, title.Ratings, _scale) ? title
                    : RequestError.NotFound;
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>How long the titles of a list may take in another language, in all.</summary>
    public static readonly TimeSpan NamesWithin = TimeSpan.FromSeconds(4);

    /// <summary>
    /// The names of series already asked for, in the reader's language, for the lists of requests.
    /// No limit is asked about: these are requests that were allowed when they were made, and their
    /// names are shown anyway. Those TMDB doesn't give in time are left out, for the list to keep the
    /// name a request was made with; a list never waits more than <see cref="NamesWithin"/>.
    /// </summary>
    /// <param name="tmdbIds">The series.</param>
    /// <param name="language">The app's language.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>The names found, by TMDB id.</returns>
    public async Task<IReadOnlyDictionary<int, string>> NamesAsync(IEnumerable<int> tmdbIds, string language, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(NamesWithin);
        var found = await Task.WhenAll(tmdbIds.Where(id => id > 0).Distinct().Select(async id =>
        {
            try
            {
                return (Id: id, Name: (await _tmdb.TitleAsync(id, language, limit.Token).ConfigureAwait(false)).Value?.Series.Name);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return (Id: id, Name: null);
            }
        })).ConfigureAwait(false);
        return found.Where(f => !string.IsNullOrWhiteSpace(f.Name)).ToDictionary(f => f.Id, f => f.Name!);
    }

    private static RequestError Error(TmdbFailure failure) => failure == TmdbFailure.NotFound ? RequestError.NotFound : RequestError.TmdbUnavailable;

    private static async Task<RequestResult<T>> InTimeAsync<T>(Func<CancellationToken, Task<RequestResult<T>>> act, CancellationToken cancellationToken)
        where T : class
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Longest);
        try
        {
            return await act(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return RequestError.TmdbUnavailable;
        }
        catch (RequestStoreException)
        {
            return RequestError.StoreUnavailable;
        }
    }

    private RequestError? Refusal(Guid callerId)
    {
        if (_gate.Member(callerId).Error is { } refusal)
        {
            return refusal;
        }

        try
        {
            return _settings().Enabled ? null : RequestError.Off;
        }
        catch (RequestStoreException)
        {
            return RequestError.StoreUnavailable;
        }
    }

    private async Task<RequestResult<TmdbPage>> ListAsync(
        Guid callerId,
        int page,
        Func<ParentalLimits, CancellationToken, Task<TmdbAnswer<TmdbPage>>> list,
        CancellationToken cancellationToken)
    {
        if (Refusal(callerId) is { } refusal)
        {
            return refusal;
        }

        if (page is < 1 or > TmdbClient.LastPage)
        {
            return RequestError.BadPage;
        }

        return await InTimeAsync<TmdbPage>(
            async stop =>
            {
                var caller = _gate.Member(callerId);
                if (caller.Value is not { } person)
                {
                    return caller.Error!;
                }

                var found = await list(person.Limits, stop).ConfigureAwait(false);
                if (found.Value is not { } all)
                {
                    return Error(found.Failure);
                }

                // Only an unlimited account gets it as it is.
                return person.Limits.Any
                    ? await AllowedAsync(person.Limits, all, stop).ConfigureAwait(false)
                    : all;
            },
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<RequestResult<TmdbPage>> AllowedAsync(ParentalLimits limits, TmdbPage page, CancellationToken cancellationToken)
    {
        var allowed = page.Series.Where(s => !s.Adult && !s.Softcore).ToArray();
        if (!ParentalRules.NeedsRatings(limits))
        {
            return page with { Series = allowed };
        }

        var ratings = await Task.WhenAll(allowed.Select(s => _tmdb.RatingsAsync(s, cancellationToken))).ConfigureAwait(false);

        // One that can't be rated just now says nothing about the series: no page, instead of one with holes.
        if (ratings.Any(r => r.Failure is not (TmdbFailure.None or TmdbFailure.NotFound)))
        {
            return RequestError.TmdbUnavailable;
        }

        return page with { Series = allowed.Where((_, i) => ratings[i].Value is { } rated && ParentalRules.Allows(limits, rated, _scale)).ToArray() };
    }
}
