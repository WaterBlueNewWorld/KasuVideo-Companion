// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.KasuVideoCompanion.Requests;

/// <summary>An episode in the library, as subtitle requests need it.</summary>
/// <param name="ItemId">Its item.</param>
/// <param name="Season">Its season's number; 0 is the specials.</param>
/// <param name="Episode">Its number in its season (the first, for a file with several).</param>
/// <param name="Name">Its name, if it has one.</param>
public sealed record LibraryEpisode(Guid ItemId, int Season, int Episode, string? Name);

/// <summary>
/// What subtitle requests ask of the libraries besides what <see cref="IRequestLibrary"/> answers: a
/// series' episodes, and a refresh of one, so that subtitles Bazarr saved beside it show.
/// <see cref="JellyfinSubtitleLibrary"/> is the real one.
/// </summary>
public interface ISubtitleLibrary
{
    /// <summary>A series' episodes that are really there and have numbers, whoever may see them.</summary>
    /// <param name="seriesId">The series' item.</param>
    /// <returns>The episodes, in order.</returns>
    IReadOnlyList<LibraryEpisode> Episodes(Guid seriesId);

    /// <summary>Has Jellyfin look at an episode's files again, which finds subtitles saved beside it since.</summary>
    /// <param name="episodeId">The episode's item.</param>
    void Refresh(Guid episodeId);
}

/// <summary>
/// <see cref="ISubtitleLibrary"/> on Jellyfin's own libraries. Like <see cref="JellyfinRequestLibrary"/>, it
/// asks without a user: who may see what is asked of each item. Built against 10.11, with only what 12.x
/// still has.
/// </summary>
public sealed class JellyfinSubtitleLibrary : ISubtitleLibrary
{
    private const int MaxName = 300;

    private readonly ILibraryManager _libraries;
    private readonly IProviderManager _providers;
    private readonly IFileSystem _files;
    private readonly ILogger<JellyfinSubtitleLibrary> _logger;

    /// <summary>Creates it (Jellyfin does, with its services).</summary>
    /// <param name="libraries">The libraries.</param>
    /// <param name="providers">What refreshes an item.</param>
    /// <param name="files">The file system, which a refresh reads the item's folder from.</param>
    /// <param name="logger">Where a refresh that couldn't be asked for is noted (ids only).</param>
    public JellyfinSubtitleLibrary(ILibraryManager libraries, IProviderManager providers, IFileSystem files, ILogger<JellyfinSubtitleLibrary> logger)
    {
        _libraries = libraries;
        _providers = providers;
        _files = files;
        _logger = logger;
    }

    /// <inheritdoc />
    public IReadOnlyList<LibraryEpisode> Episodes(Guid seriesId) => seriesId == Guid.Empty ? [] : _libraries
        .GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.Episode],
            AncestorIds = [seriesId],
            IsVirtualItem = false,
            Recursive = true,
            DtoOptions = new DtoOptions(false),
        })
        .OfType<Episode>()
        .Where(e => !e.IsVirtualItem && e.ParentIndexNumber is >= 0 && e.IndexNumber is >= 0)
        .Select(e => new LibraryEpisode(e.Id, e.ParentIndexNumber!.Value, e.IndexNumber!.Value, PlainText.Line(e.Name, MaxName)))
        .OrderBy(e => e.Season)
        .ThenBy(e => e.Episode)
        .ToArray();

    /// <inheritdoc />
    public void Refresh(Guid episodeId)
    {
        if (_libraries.GetItemById(episodeId) is null)
        {
            return;
        }

        // As "scan for new and updated files" does: what changed beside the file (its external
        // subtitles) is read again; nothing that is there already is replaced.
        _providers.QueueRefresh(
            episodeId,
            new MetadataRefreshOptions(new DirectoryService(_files))
            {
                MetadataRefreshMode = MetadataRefreshMode.Default,
                ImageRefreshMode = MetadataRefreshMode.ValidationOnly,
                ReplaceAllMetadata = false,
                ReplaceAllImages = false,
            },
            RefreshPriority.High);
        _logger.LogInformation("Asked Jellyfin to refresh episode {Episode} for its new subtitles", episodeId);
    }
}
