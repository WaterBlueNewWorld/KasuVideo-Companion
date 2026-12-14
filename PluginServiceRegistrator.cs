// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using Jellyfin.Plugin.KasuVideoCompanion.Community;
using Jellyfin.Plugin.KasuVideoCompanion.Guests;
using Jellyfin.Plugin.KasuVideoCompanion.Requests;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Controller.Session;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.KasuVideoCompanion;

/// <summary>
/// Adds the companion's services to Jellyfin's: guest passes (<see cref="GuestPassService"/>,
/// its store, its Jellyfin side and the visitors' rate limit), what it knows of Watch together
/// groups (<see cref="GroupTracker"/>, written by <see cref="GroupRecorder"/>), the guard every API
/// call passes through (<see cref="GuestGuard"/>, with <see cref="GuestStalls"/>), the notices that
/// tell the rooms server a pass ended (<see cref="EndNotices"/>, signed with
/// <see cref="NoticeKey"/>), the end of every pass when the server stops
/// (<see cref="GuestPassesOnStop"/>), and series and subtitle requests. Jellyfin finds this class in the
/// plugin's assembly and calls it once at startup.
/// </summary>
public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<IGuestAccounts, JellyfinGuestAccounts>();
        serviceCollection.AddSingleton<VisitorLimiter>(_ => new VisitorLimiter(TimeProvider.System));

        // A pass's end told to the rooms server at once, signed with the companion's own key.
        serviceCollection.AddSingleton<NoticeKey>(services => new NoticeKey(
            Plugin.Instance!.DataFolderPath,
            services.GetRequiredService<ILogger<NoticeKey>>()));
        serviceCollection.AddSingleton<IEndNotices>(services => new EndNotices(
            services.GetRequiredService<NoticeKey>(),
            services.GetRequiredService<GroupTracker>(),
            () => Plugin.Instance!.Configuration,
            () => services.GetRequiredService<IHttpClientFactory>().CreateClient(NamedClient.Default),
            TimeProvider.System,
            services.GetRequiredService<ILogger<EndNotices>>()));
        serviceCollection.AddSingleton<GuestPassService>(services => new GuestPassService(
            new GuestPassStore(Plugin.Instance!.DataFolderPath),
            services.GetRequiredService<IGuestAccounts>(),
            () => Plugin.Instance!.Configuration,
            TimeProvider.System,
            services.GetRequiredService<ILogger<GuestPassService>>(),
            services.GetRequiredService<IEndNotices>()));

        // A session that ends leaves its group (Jellyfin's SyncPlay does the same).
        serviceCollection.AddSingleton<GroupTracker>(services =>
        {
            var tracker = new GroupTracker();
            services.GetRequiredService<ISessionManager>().SessionEnded +=
                (_, e) => tracker.Left(e.SessionInfo.UserId, e.SessionInfo.DeviceId);
            return tracker;
        });

        serviceCollection.AddSingleton<GroupRecorder>();
        serviceCollection.AddSingleton<GuestStalls>(_ => new GuestStalls(TimeProvider.System));
        serviceCollection.AddScoped<GuestGuard>();
        serviceCollection.Configure<MvcOptions>(options => options.Filters.AddService<GuestGuard>());

        // Every pass ends when the server stops: without the companion nothing confines a guest.
        serviceCollection.AddHostedService<GuestPassesOnStop>();

        RegisterRequests(serviceCollection);
        RegisterSubtitles(serviceCollection);
        RegisterCommunity(serviceCollection);
    }

    /// <summary>
    /// Ratings and reviews of movies, series and seasons, kept in a file of their own
    /// (<c>reviews.json</c>), and members' profiles (<c>profiles.json</c>): never handed to
    /// Jellyfin's metadata or any other service.
    /// </summary>
    private static void RegisterCommunity(IServiceCollection serviceCollection)
    {
        serviceCollection.AddSingleton<ICommunityLibrary, JellyfinCommunityLibrary>();

        // One store over profiles.json: ratings read it too, for whose names to hide.
        serviceCollection.AddSingleton(_ => new ProfileStore(new RequestFile(Path.Combine(Plugin.Instance!.DataFolderPath, ProfileStore.FileName)), TimeProvider.System));
        serviceCollection.AddSingleton<ReviewService>(services => new ReviewService(
            new ReviewStore(new RequestFile(Path.Combine(Plugin.Instance!.DataFolderPath, ReviewStore.FileName)), TimeProvider.System),
            new ReviewReportStore(new RequestFile(Path.Combine(Plugin.Instance!.DataFolderPath, ReviewReportStore.FileName)), TimeProvider.System),
            services.GetRequiredService<ProfileStore>(),
            services.GetRequiredService<RequestGate>(),
            services.GetRequiredService<ICommunityLibrary>(),
            services.GetRequiredService<IRequestPeople>(),
            TimeProvider.System,
            services.GetRequiredService<ILogger<ReviewService>>()));
        serviceCollection.AddSingleton<IProfileLibrary, JellyfinProfileLibrary>();
        serviceCollection.AddSingleton<IBackgroundFiles>(_ => new BackgroundFiles(Plugin.Instance!.DataFolderPath));
        serviceCollection.AddSingleton<ProfileService>(services => new ProfileService(
            services.GetRequiredService<ProfileStore>(),
            services.GetRequiredService<RequestGate>(),
            services.GetRequiredService<ICommunityLibrary>(),
            services.GetRequiredService<IProfileLibrary>(),
            services.GetRequiredService<ReviewService>(),
            services.GetRequiredService<IBackgroundFiles>(),
            TimeProvider.System,
            services.GetRequiredService<ILogger<ProfileService>>()));
    }

    /// <summary>
    /// Series requests: the settings and their keys in a file of their own
    /// (<see cref="RequestConfig"/>), the requests in another, and TMDB behind a client that never
    /// follows a redirect. Off until an administrator turns them on.
    /// </summary>
    private static void RegisterRequests(IServiceCollection serviceCollection)
    {
        serviceCollection.AddSingleton<IRequestPeople, JellyfinRequestPeople>();
        serviceCollection.AddSingleton<IRatingScale, JellyfinRatingScale>();
        serviceCollection.AddSingleton<RequestGate>();
        serviceCollection.AddSingleton<UserLimiter>(_ => new UserLimiter(TimeProvider.System));
        serviceCollection.AddSingleton<RequestConfigService>(services => new RequestConfigService(
            new RequestFile(Path.Combine(Plugin.Instance!.DataFolderPath, RequestConfig.FileName)),
            services.GetRequiredService<RequestGate>(),
            TimeProvider.System,
            services.GetRequiredService<ILogger<RequestConfigService>>()));
        serviceCollection.AddSingleton<RequestService>(services =>
        {
            var config = services.GetRequiredService<RequestConfigService>();
            var requests = new RequestService(
                new RequestStore(new RequestFile(Path.Combine(Plugin.Instance!.DataFolderPath, RequestStore.FileName)), TimeProvider.System),
                services.GetRequiredService<RequestGate>(),
                () => config.Current().ToSettings(),
                TimeProvider.System,
                services.GetRequiredService<ILogger<RequestService>>());
            config.Changed += (before, after) =>
            {
                if (before.Target != after.Target)
                {
                    requests.TargetChanged();
                }
            };
            return requests;
        });
        serviceCollection.AddSingleton<TmdbClient>(services =>
        {
            var config = services.GetRequiredService<RequestConfigService>();
            var tmdb = new TmdbClient(new OutsideJson(TimeSpan.FromSeconds(8)), () => config.Current().TmdbToken, TimeProvider.System);
            config.Changed += (before, after) =>
            {
                if (before.TmdbToken != after.TmdbToken)
                {
                    tmdb.Forget();
                }
            };
            return tmdb;
        });
        serviceCollection.AddSingleton<SonarrClient>(_ => new SonarrClient(
            new OutsideJson(TimeSpan.FromSeconds(8)),
            new OutsideJson(TimeSpan.FromSeconds(25), freshConnections: true)));
        serviceCollection.AddSingleton<ISeriesTarget>(services => services.GetRequiredService<SonarrClient>());
        serviceCollection.AddSingleton<IReportTarget>(services => services.GetRequiredService<SonarrClient>());
        serviceCollection.AddSingleton<ReportDesk>(services => new ReportDesk(
            services.GetRequiredService<ReportService>(),
            services.GetRequiredService<IReportTarget>(),
            services.GetRequiredService<RequestConfigService>().Current,
            services.GetRequiredService<IRequestPeople>(),
            TimeProvider.System));
        serviceCollection.AddSingleton<RequestDesk>(services =>
        {
            var config = services.GetRequiredService<RequestConfigService>();
            return new RequestDesk(
                services.GetRequiredService<RequestCatalogue>(),
                services.GetRequiredService<RequestService>(),
                services.GetRequiredService<ISeriesTarget>(),
                config.Current,
                services.GetRequiredService<IRequestPeople>(),
                services.GetRequiredService<IRequestLibrary>(),
                services.GetRequiredService<Reconciler>().ProgressOf,
                services.GetRequiredService<ReconcileClock>().Ask,
                TimeProvider.System);
        });
        serviceCollection.AddSingleton<IRequestLibrary, JellyfinRequestLibrary>();
        serviceCollection.AddSingleton(_ => new ReconcileClock(TimeProvider.System));
        serviceCollection.AddSingleton<Reconciler>(services => new Reconciler(
            services.GetRequiredService<RequestService>(),
            services.GetRequiredService<RequestGate>(),
            services.GetRequiredService<RequestConfigService>().Current,
            services.GetRequiredService<ISeriesTarget>(),
            services.GetRequiredService<IRequestLibrary>(),
            TimeProvider.System,
            services.GetRequiredService<ILogger<Reconciler>>(),
            services.GetRequiredService<ReportService>()));
        serviceCollection.AddHostedService<ReconcileService>();
        serviceCollection.AddSingleton<ReportService>(services => new ReportService(
            new ReportStore(new RequestFile(Path.Combine(Plugin.Instance!.DataFolderPath, ReportStore.FileName)), TimeProvider.System),
            services.GetRequiredService<RequestGate>(),
            services.GetRequiredService<IRequestLibrary>(),
            () => services.GetRequiredService<RequestConfigService>().Current().ToSettings(),
            TimeProvider.System,
            services.GetRequiredService<ILogger<ReportService>>()));
        serviceCollection.AddSingleton<SendWorker>(services => new SendWorker(
            services.GetRequiredService<RequestService>(),
            services.GetRequiredService<RequestConfigService>().Current,
            services.GetRequiredService<ISeriesTarget>(),
            TimeProvider.System,
            services.GetRequiredService<ILogger<SendWorker>>()));
        serviceCollection.AddHostedService(services => new SendService(
            services.GetRequiredService<SendWorker>(),
            services.GetRequiredService<RequestService>(),
            services.GetRequiredService<RequestConfigService>(),
            TimeProvider.System,
            services.GetRequiredService<ILogger<SendService>>()));
        serviceCollection.AddSingleton<RequestCatalogue>(services =>
        {
            var config = services.GetRequiredService<RequestConfigService>();
            return new RequestCatalogue(
                services.GetRequiredService<TmdbClient>(),
                services.GetRequiredService<RequestGate>(),
                services.GetRequiredService<IRatingScale>(),
                () => config.Current().ToSettings());
        });
    }

    /// <summary>
    /// Subtitle requests: the requests in a file of their own (their settings are with series requests'),
    /// Bazarr behind the same careful client as Sonarr, and the search in the background. Off until an
    /// administrator sets Bazarr up and turns them on.
    /// </summary>
    private static void RegisterSubtitles(IServiceCollection serviceCollection)
    {
        serviceCollection.AddSingleton<ISubtitleLibrary, JellyfinSubtitleLibrary>();
        serviceCollection.AddSingleton<ISubtitleSource>(_ => new BazarrClient(
            new OutsideJson(TimeSpan.FromSeconds(8)),
            new OutsideJson(BazarrClient.SearchTimeout, freshConnections: true),
            TimeProvider.System,
            BazarrClient.LookEvery));
        serviceCollection.AddSingleton<SubtitleService>(services =>
        {
            var config = services.GetRequiredService<RequestConfigService>();
            return new SubtitleService(
                new SubtitleStore(new RequestFile(Path.Combine(Plugin.Instance!.DataFolderPath, SubtitleStore.FileName)), TimeProvider.System),
                services.GetRequiredService<RequestGate>(),
                () => config.Current().ToSubtitleSettings(),
                TimeProvider.System,
                services.GetRequiredService<ILogger<SubtitleService>>());
        });
        serviceCollection.AddSingleton<SubtitleDesk>(services =>
        {
            var config = services.GetRequiredService<RequestConfigService>();
            var desk = new SubtitleDesk(
                services.GetRequiredService<SubtitleService>(),
                services.GetRequiredService<IRequestLibrary>(),
                services.GetRequiredService<ISubtitleLibrary>(),
                services.GetRequiredService<IReportTarget>(),
                services.GetRequiredService<ISubtitleSource>(),
                config.Current,
                services.GetRequiredService<IRequestPeople>(),
                services.GetRequiredService<RequestGate>(),
                TimeProvider.System);
            config.Changed += (before, after) =>
            {
                if (before.BazarrUrl != after.BazarrUrl || before.BazarrKey != after.BazarrKey)
                {
                    desk.ForgetLanguages();
                }
            };
            return desk;
        });
        serviceCollection.AddSingleton<SubtitleWorker>(services => new SubtitleWorker(
            services.GetRequiredService<SubtitleService>(),
            services.GetRequiredService<RequestConfigService>().Current,
            services.GetRequiredService<IReportTarget>(),
            services.GetRequiredService<ISubtitleSource>(),
            services.GetRequiredService<ISubtitleLibrary>(),
            services.GetRequiredService<RequestGate>(),
            TimeProvider.System,
            services.GetRequiredService<ILogger<SubtitleWorker>>()));
        serviceCollection.AddHostedService(services => new SubtitleSearchService(
            services.GetRequiredService<SubtitleWorker>(),
            services.GetRequiredService<SubtitleService>(),
            services.GetRequiredService<RequestConfigService>(),
            TimeProvider.System,
            services.GetRequiredService<ILogger<SubtitleSearchService>>()));
    }
}
