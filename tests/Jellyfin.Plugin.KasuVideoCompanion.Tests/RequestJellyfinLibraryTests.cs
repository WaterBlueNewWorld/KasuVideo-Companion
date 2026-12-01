// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using System.Reflection;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.KasuVideoCompanion.Requests;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Querying;

namespace Jellyfin.Plugin.KasuVideoCompanion.Tests;

/// <summary>The real library class, over a library manager that answers as Jellyfin's does.</summary>
public class RequestJellyfinLibraryTests
{
    private readonly Manager _manager;
    private readonly JellyfinRequestLibrary _library;

    public RequestJellyfinLibraryTests()
    {
        var manager = DispatchProxy.Create<ILibraryManager, Manager>();
        _manager = (Manager)(object)manager;
        _library = new JellyfinRequestLibrary(manager);
    }

    private Guid Put(string? tvdb, string? tmdb, params Episode[] episodes)
    {
        var ids = new Dictionary<string, string>();
        if (tvdb is not null)
        {
            ids["Tvdb"] = tvdb;
        }

        if (tmdb is not null)
        {
            ids["Tmdb"] = tmdb;
        }

        var id = Guid.NewGuid();
        _manager.Series[id] = (ids, episodes);
        return id;
    }

    private static Episode Episode(int? season, int? number, int? last = null, bool isVirtual = false) => new()
    {
        Id = Guid.NewGuid(),
        ParentIndexNumber = season,
        IndexNumber = number,
        IndexNumberEnd = last,
        IsVirtualItem = isVirtual,
    };

    private Guid[] Found(int tvdb, int tmdb) => _library.Find(tvdb, tmdb).Select(s => s.Id).ToArray();

    [Fact]
    public void ASeriesIsFoundByItsTvdbId()
    {
        var one = Put("100", null);
        Put("101", null);
        Assert.Equal([one], Found(100, 5));
        Assert.Equal([one], Found(100, 0));
    }

    [Fact]
    public void ByItsTmdbIdOnlyWhenItHasNoTvdbId()
    {
        var plain = Put(null, "5");
        var empty = Put(string.Empty, "5");
        Put("101", "5");
        Assert.Equal([plain, empty], Found(100, 5));
    }

    [Fact]
    public void WhatTheServerListsIsLookedAtAgain()
    {
        // Should it ever list more than was asked for.
        _manager.ListsEverything = true;
        var one = Put("100", null);
        var two = Put(null, "5");
        Put("101", "6");
        Put(null, "6");
        Put(null, null);
        Assert.Equal([one, two], Found(100, 5));
        Assert.Equal([two], Found(0, 5));
        Assert.Equal([one], Found(100, 0));
    }

    [Fact]
    public void WithoutATvdbIdTheTmdbIdIsEnough()
    {
        var one = Put("101", "5");
        var two = Put(null, "5");
        Put(null, "6");
        Assert.Equal([one, two], Found(0, 5));
    }

    [Fact]
    public void WithoutAnIdNothingIsFoundOrAsked()
    {
        Put(null, null);
        Put("0", "0");
        Assert.Empty(Found(0, 0));
        Assert.Empty(Found(-1, -1));
        Assert.Empty(_manager.Queries);
    }

    [Fact]
    public void AnIdThatIsntOneIsntLookedFor()
    {
        Put("0", null);
        Put(null, "0");
        Assert.Empty(Found(0, 5));
        Assert.Empty(Found(100, 0));
    }

    [Fact]
    public void ASeriesMayBeInSeveralLibraries()
    {
        var one = Put("100", null, Episode(1, 1));
        var two = Put("100", "5", Episode(2, 1));
        Assert.Equal([one, two], Found(100, 5));
        Assert.Equal([2], _library.Find(100, 5)[1].Seasons.Keys);
    }

    [Fact]
    public void EpisodesAreBySeason()
    {
        var first = Episode(1, 1);
        var second = Episode(1, 2);
        var special = Episode(0, 1);
        Put("100", null, first, second, special, Episode(null, 3));
        var seasons = Assert.Single(_library.Find(100, 0)).Seasons;
        Assert.Equal([0, 1], seasons.Keys.Order());
        Assert.Equal(2, seasons[1].Count);
        Assert.Equal([first.Id, second.Id], seasons[1].Episodes);
        Assert.Equal([special.Id], seasons[0].Episodes);
    }

    [Fact]
    public void EpisodesThatArentThereArent()
    {
        Put("100", null, Episode(1, 1), Episode(1, 2, isVirtual: true), Episode(2, 1, isVirtual: true));
        var seasons = Assert.Single(_library.Find(100, 0)).Seasons;
        Assert.Equal([1], seasons.Keys);
        Assert.Equal(1, seasons[1].Count);
    }

    [Theory]
    [InlineData(1, 2, 2)]
    [InlineData(1, 3, 3)]
    [InlineData(1, 1, 1)]
    [InlineData(1, null, 1)]
    [InlineData(5, 2, 1)]
    [InlineData(1, 100, 100)]
    [InlineData(1, 101, 1)]
    [InlineData(1, int.MaxValue, 1)]
    public void AFileWithSeveralEpisodesCountsAsThem(int first, int? last, int count)
    {
        Put("100", null, Episode(1, first, last));
        Assert.Equal(count, _library.Find(100, 0)[0].Seasons[1].Count);
    }

    [Fact]
    public void EachNumberCountsOnceAndThoseWithoutOneEachByItself()
    {
        Put("100", null, Episode(1, 1), Episode(1, 1), Episode(1, 1, 2), Episode(1, 2, 3), Episode(1, null), Episode(1, null));
        var season = _library.Find(100, 0)[0].Seasons[1];
        Assert.Equal((5, 6), (season.Count, season.Episodes.Count));
    }

    [Fact]
    public void OneIsAskedWhetherAUserMaySeeAnItem()
    {
        var user = Guid.NewGuid();
        var item = Guid.NewGuid();
        Assert.False(_library.CanSee(user, item));
        _manager.Visible.Add((user, item));
        Assert.True(_library.CanSee(user, item));
        Assert.False(_library.CanSee(Guid.NewGuid(), item));
        _manager.Visible.Add((Guid.Empty, item));
        _manager.Visible.Add((user, Guid.Empty));
        Assert.False(_library.CanSee(Guid.Empty, item));
        Assert.False(_library.CanSee(user, Guid.Empty));
    }

    /// <summary>Jellyfin's library manager: it leaves out the ids of what it lists unless they are asked for.</summary>
    public class Manager : DispatchProxy
    {
        public Dictionary<Guid, (Dictionary<string, string> Ids, Episode[] Episodes)> Series { get; } = [];

        public HashSet<(Guid User, Guid Item)> Visible { get; } = [];

        public List<InternalItemsQuery> Queries { get; } = [];

        public bool ListsEverything { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod!.Name)
            {
                case nameof(ILibraryManager.GetItemList) when args![0] is InternalItemsQuery query:
                    Queries.Add(query);
                    Assert.True(query.Recursive);
                    return List(query);
                case nameof(ILibraryManager.GetItemById) when args is [Guid item, Guid user]:
                    return Visible.Contains((user, item)) ? new Series { Id = item } : null;
                default:
                    throw new NotSupportedException(targetMethod.Name);
            }
        }

        private List<BaseItem> List(InternalItemsQuery query)
        {
            if (query.IncludeItemTypes is [BaseItemKind.Series])
            {
                return Series
                    .Where(s => ListsEverything || query.HasAnyProviderId is not { Count: > 0 } any || any.Any(a => s.Value.Ids.GetValueOrDefault(a.Key) == a.Value))
                    .Select(BaseItem (s) =>
                    {
                        var series = new Series { Id = s.Key };
                        if (query.DtoOptions.ContainsField(ItemFields.ProviderIds))
                        {
                            series.ProviderIds = new Dictionary<string, string>(s.Value.Ids);
                        }

                        return series;
                    })
                    .ToList();
            }

            Assert.Equal([BaseItemKind.Episode], query.IncludeItemTypes);
            Assert.Null(query.User);

            // Even asked for those that are there, one more is listed: the class looks for itself.
            return query.AncestorIds.SelectMany(a => Series[a].Episodes).Where(e => query.IsVirtualItem is null || e.IsVirtualItem == query.IsVirtualItem || e.IndexNumber == 2).ToList<BaseItem>();
        }
    }
}
