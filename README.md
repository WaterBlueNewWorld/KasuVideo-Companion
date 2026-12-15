# KasuVideo Companion
# THIS WAS DONE USING AI - Thanks for your attention! :p

> This package and its parent project (KasuVideo yet to be made public, probably next week idk), was done using tools such as "Claude code" with the guidance of a human (Me, WaterBlueNewWorld) which makes this plugin/repository qualify as "AI Slop", you are free to install this plugin (Despite it would do nothing on your current Jellyfin server) and you are free to contribute, copy or modify it however you want. Any issue which may come to me regarding the usage of AI, assumes that you have already read this disclaimer. 
>
> I am open to any suggestions for this plugin, as I plan to maintain it (with or without AI) c:
>
> BTW the logo was not done using AI (What a surprise! right?), it was done by one of my closest friends @BosefoSefo (On Twitter/X).

> As for the reason on why use AI for this?
> * Simple, I was bored and I am lazy.

## Your AI Slop plugin, sir.
A Jellyfin server plugin made for KasuVideo, a web frontend for Jellyfin. It does seven things
Jellyfin itself doesn't do for KasuVideo:

1. **What do the server's plugins add to KasuVideo?** Plugins describe their additions (entries
   in KasuVideo's item menus, pages in its Dashboard) in a manifest: a plugin page named
   `*.kasuvideo.json`. Jellyfin lists plugin pages to administrators only, so without the
   companion only an administrator's KasuVideo finds them. The companion hands them to every
   signed-in user.
2. **What does each plugin implement?** Jellyfin finds a plugin's metadata providers, image
   providers, scheduled tasks, services and so on through its interfaces, and never tells a
   client. The companion reads them from the loaded assemblies, for administrators.
3. **Watch together's settings and guest passes** (from 0.2.0). It keeps the settings of
   KasuVideo's Watch together rooms, and lets a room's owner invite someone who has no account on
   the server: opening the invite link makes them a short-lived, confined account, deleted when
   the pass ends ([Guest passes](#guest-passes)). Administrators change the settings from
   KasuVideo's own page for the companion; it has no page in Jellyfin's dashboard.
4. **Series requests** (from 0.3.0). Members ask for series that aren't in the library, an
   administrator approves, and the companion adds them to the server's own Sonarr and says when
   they have arrived ([Series requests](#series-requests)).
5. **Subtitle requests** (from 0.4.0). Members ask for subtitles in a language for something they
   can see, an administrator approves, and the companion has the server's own Bazarr look for them
   ([Subtitle requests](#subtitle-requests)).
6. **Ratings and reviews** (from 0.5.0). Members rate the movies, series and seasons they can
   see, review them and report others' reviews, kept on this server alone
   ([Ratings and reviews](#ratings-and-reviews)).
7. **Profiles** (from 0.5.0). Each member has a profile: what they have watched and want to
   watch, their reviews and favourites, an About me and a background ([Profiles](#profiles)).

The first two change nothing on the server. Guest passes are off until an administrator turns
them on; then they make and delete users. Series requests are off until an administrator sets them
up; then they add series to Sonarr. Subtitle requests are off until an administrator sets them up;
then they ask Bazarr to search. Ratings, reviews and profiles are always on, for members; what
they write is kept in the companion's own files. KasuVideo works without the companion: plugins'
additions show for administrators only, the "what it does for the server" panel isn't there, and
there are no guest passes, series requests, subtitle requests, ratings, reviews or profiles.

The manifest format is KasuVideo's, documented in its repository (`docs/PLUGIN_MANIFEST.md`);
the companion only finds the manifests and hands them over, whatever they contain.

## What it answers

All under the server's base URL (for example `/jellyfin`, if the server has that Base URL).

| Route | Who | What |
| --- | --- | --- |
| `GET /KasuVideo/Companion/Info` | Any signed-in user | `{ "Name", "Version", "Contract": 1, "Source", "Capabilities" }`. KasuVideo asks it first: a 404 means no companion. `Source` is where this version's source code is (see [License](#license)). `Capabilities` (from 0.2.0) names what this version can do: `manifests`, `implementations`, `settings`, `roomSettings`, `guestPasses`, `endNotices`, from 0.3.0 `seriesRequests` and `playbackSettings`, from 0.4.0 `subtitleRequests`, and from 0.5.0 `reviews` and `profiles`. From 0.3.0 it also has `Playback`: `{ "SpeedTest", "HeavyH264", "PictureInPicture" }` ([Playback for everyone](#playback-for-everyone)). |
| `GET /KasuVideo/Companion/Manifests` | Any signed-in user | `{ "Manifests": [{ "PluginId", "PluginName", "PluginVersion", "Page", "Manifest" }] }`: the manifest of every **active** plugin, read from the plugin's own resources. A page that isn't JSON is left out and logged (without its content). |
| `GET /KasuVideo/Companion/Implementations` | Administrators (`RequiresElevation`) | `{ "Plugins": [{ "Id", "Name", "Version", "Status", "Interfaces": [{ "Interface", "Name", "Types" }], "Routes" }] }`: for every plugin, the Jellyfin interfaces its public types implement and the API routes its controllers add. |

How `Implementations` decides what belongs to a plugin:

- **Its types** are the public, non-abstract classes of the DLLs Jellyfin loaded for it. Jellyfin's
  bundled plugins (TMDb, OMDb, MusicBrainz, AudioDB, Studio Images) share one assembly with the
  server's own providers; in an assembly several plugins share, a plugin's types are those under
  the namespace of its Plugin class.
- **The interfaces** are those in `MediaBrowser.*` and `Jellyfin.*` namespaces, and
  `IHostedService`, minus the three every plugin has (`IPlugin`, `IHasPluginConfiguration`,
  `IPluginAssembly`). `Interface` is the full name of the generic definition
  (`MediaBrowser.Controller.Providers.IRemoteMetadataProvider\`2`), to group by; `Name` is how
  C# writes it; `Types` lists the plugin's classes, with the type arguments when they differ
  (`TmdbMovieProvider (IRemoteMetadataProvider<Movie, MovieInfo>)`).
- **The routes** come from controllers' `[Route]` and `[Http…]` attributes, with ASP.NET's
  `[controller]` token filled in.
- A plugin that isn't loaded (disabled, failed) lists none.

From 0.2.0, the settings and guest passes:

| Route | Who | What |
| --- | --- | --- |
| `GET /KasuVideo/Companion/Settings` | Administrators | Every setting ([Settings](#settings)), with `Bounds`: the range each number may take, and (from 0.3.0) `Choices`: what each playback setting may be. |
| `POST /KasuVideo/Companion/Settings` | Administrators | Saves every setting at once; `400 { "Problems": { name: message } }` when one is out of range. Turning guest passes off ends every pass. A playback setting left out keeps its value. |
| `POST /KasuVideo/Companion/Settings/Playback` | Administrators | From 0.3.0: changes only the playback settings given (`{ "SpeedTest", "HeavyH264", "PictureInPicture" }`, each optional) and answers them as saved; `400 { "Problems": … }` for a value that isn't one of its choices. |
| `GET /KasuVideo/Companion/RoomSettings` | Any signed-in user | `{ "MaxMembers", "MaxGuests" }`: how many people and guests a Watch together room takes. KasuVideo's rooms Worker reads it with the joining user's own header. |
| `GET /KasuVideo/Companion/NoticeKey` | Anyone | `{ "Key" }`: the public key the companion's notices to the rooms server are signed with (base64 DER, ECDSA P-256), which the rooms Worker reads without a token ([Notices to the rooms server](#notices-to-the-rooms-server)). Only the public half. |
| `POST /KasuVideo/Companion/RoomsServer/Check` | Administrators | `{ "Url" }` (or nothing, for the saved address): sends the rooms server a signed test notice and answers `{ "Result" }`: `ok`, `not-set`, `unreachable` or `refused`; `400 { "Problems" }` for an address that can't be one. |
| `GET /KasuVideo/Guests/Status` | Any signed-in user | Whether guest passes are on, whether the caller may invite, the libraries they may give, their open passes and the allowed lengths. |
| `GET /KasuVideo/Guests/Invites` | An inviter | Their open passes (links not yet opened, and guests), never with a code. |
| `POST /KasuVideo/Guests/Invites` | An inviter | `{ "GroupId", "LibraryIds", "Hours" }`: a new invite for a Watch together group they're in. Answers the code, the only time it's given. |
| `DELETE /KasuVideo/Guests/Invites/{id}` | The pass's inviter, administrators | Ends the pass, and the guest's account. |
| `POST /KasuVideo/Guests/Invites/Preview` | Anyone (wrong codes limited) | `{ "Code" }`: who invited them and until when the link works; `404 invalid` otherwise, never saying why. |
| `POST /KasuVideo/Guests/Redeem` | Anyone (wrong codes limited) | `{ "Code", "Nickname", "DeviceId", "DeviceName", "AppVersion" }`: opens the link, once; makes the guest's account and answers its session (`AccessToken`, `UserId`, `UserName`, `ServerId`), the room's `GroupId` and `EndsAt`. |
| `GET /KasuVideo/Guests/Me` | A guest | Their pass: `PassId`, `GroupId`, `InviterId`, `InviterName`, `EndsAt`; `404 not-guest` for anyone else. |
| `DELETE /KasuVideo/Guests/Me` | A guest whose pass lives | Ends their own pass (KasuVideo's Leave) and deletes their account; it takes no id, so it's only ever the caller's. `404 not-guest` for anyone else (nothing is touched), `403 guest-not-allowed` once the pass no longer lives. |
| `GET /KasuVideo/Guests/Passes` | Administrators | Every pass, live and ended in the last week, with why each ended. |

Refusals answer `{ "Error": code }`: `off`, `not-inviter`, `guest`, `not-in-group` (403);
`bad-group`, `bad-libraries`, `bad-hours`, `bad-name`, `bad-device` (400); `too-many`,
`name-taken` (409); `invalid`, `not-found`, `not-guest` (404); `too-many-requests` (429);
`failed` (500); and from the guard, `guest-not-allowed`, `guest-item`, `guest-group` (403).

From 0.3.0, series requests ([below](#series-requests)), all under `/KasuVideo/Requests`. Members
are signed-in users who aren't guests; an API key isn't one, nor an administrator.

| Route | Who | What |
| --- | --- | --- |
| `GET Status` | Members | `{ "Enabled", "Pending", "MaxPending" }`: whether series can be requested, and how many pending requests the caller has and may have. A companion before 0.3.0 answers 404. |
| `GET Search` | Members, 20 a minute | `?query=` (2–100 characters) `&page=` (1–500) `&language=` (`en`, `en-GB`, `es`, `es-MX`, `ja`, `zh`): `{ "Series": [{ "Id", "Name", "OriginalName", "Year", "Overview", "Poster", "Adult", "Softcore" }], "HasMore" }`. `Id` is TMDB's; `Poster` a path on TMDB's picture server. A page may be shorter than another, or empty, with more to follow. |
| `GET Trending` | Members, 30 a minute | `?page=&language=`: the same, the series people look at this week. |
| `GET Titles/{tmdbId:int}` | Members, 30 a minute | `?language=`: `{ "Series", "Requestable", "Seasons", "Rating", "InLibrary", "Mine", "SeasonDetails" }`. `Seasons` are Sonarr's, 0 the specials; `Rating` is the US one; `InLibrary` is the series' item when the caller can see it (it can't be asked for then); `Mine` is the caller's open request for it. `SeasonDetails`: each season's `Number`, `Episodes` (counted as `EpisodeCounts` says; null when not known) and `Status`: `none`, `requested` (someone else's waits for a decision) or `approved` (on its way for someone else; it can't be asked for). Never who. |
| `POST` (no more path) | Members, 10 a minute | `{ "TmdbId", "Seasons" }`: asks. A season on its way for someone else is refused (`seasons-taken`). Answers the request, as in `Mine`. |
| `GET Mine` | Members, 60 a minute | `?language=` names the series as TMDB does in that language, where it answers within four seconds (else the name the request was made with): `{ "Requests": [{ "Id", "TmdbId", "Title", "Year", "Seasons", "State", "DeclineReason", "CreatedAt", "ChangedAt", "ItemId" }] }`, newest first. `State` is `pending`, `approved`, `downloading`, `partly-available`, `completed`, `declined`, `cancelled` or `gone`. |
| `DELETE Mine/{id:guid}` | Members, 10 a minute | Takes back a pending request of one's own. |
| `GET Queue` | Administrators | `?closed=&start=&limit=` (1–100)`&language=` (as in `Mine`): `{ "Total", "Requests" }`, the open ones oldest first or the closed ones newest first. Each has `Id`, `Revision`, `RequesterId`, `RequesterName`, `TmdbId`, `TvdbId`, `Title`, `Year`, `Seasons`, `State`, `Problem`, `Options`, `Attempts`, `LinkedTo`, `DecidedByName`, `DeclineReason`, `CreatedAt`, `ChangedAt`, `InLibrary`, `RequesterSees` and, while it waits for its episodes, `Progress` (`Downloading`, `Files`, `Aired`, `StillAiring`, `NotInLibrary`, `Stale`). |
| `POST Queue/{id:guid}/Approve` | Administrators | `{ "Revision", "Options": { "ProfileId", "RootFolder", "Type" } }`; `Type` is `Standard`, `Anime` or `Daily`. The profile and the root folder must be among what `Settings/Choices` gives, else `400 bad-options` (when Sonarr can't be asked, they're taken as they are). It is sent in the background. |
| `POST Queue/{id:guid}/Decline` | Administrators | `{ "Revision", "Reason" }`; the requester reads the reason (200 characters). |
| `POST Queue/{id:guid}/Retry` | Administrators | `{ "Revision", "Options" }`: sends a failed one, or one that needs a decision, again; without options, with those it had; options are checked as in `Approve`. |
| `POST Queue/{id:guid}/Link` | Administrators | `{ "Revision" }`: accepts that the series is, or will be, there by other means. |
| `GET Settings` | Administrators | `{ "Revision", "Enabled", "MaxPending", "SonarrUrl", "HasSonarrKey", "HasTmdbToken", "Defaults", "EpisodeCounts" }`, and from 0.4.0 those of [subtitle requests](#subtitle-requests): `"BazarrUrl"` (empty when unset), `"HasBazarrKey"`, `"SubtitlesEnabled"`, `"MaxPendingSubtitles"`. Never a key. |
| `POST Settings` | Administrators | `{ "Revision", "Enabled", "MaxPending" (0–50), "SonarrUrl", "SonarrKey", "TmdbToken", "Defaults", "EpisodeCounts", "BazarrUrl", "BazarrKey", "SubtitlesEnabled", "MaxPendingSubtitles" (1–50) }`; an empty key or token keeps the saved one; `EpisodeCounts` is `sonarr` (the default), `tmdb` or `agree`, and left out keeps it; `BazarrUrl`, `SubtitlesEnabled` and `MaxPendingSubtitles` left out (a KasuVideo from before them) keep theirs, and an empty `BazarrUrl` clears it and its key; `400 { "Problems": { name: message } }`. A new address drops the saved key (and, for Sonarr, the defaults). `SubtitlesEnabled` needs Bazarr's address and key and Sonarr's; a save that takes them away without saying `SubtitlesEnabled` turns subtitle requests off. |
| `DELETE Settings/Keys/Sonarr`, `DELETE Settings/Keys/Tmdb` | Administrators | Forgets a key, which turns requests off (Sonarr's: subtitle requests too). |
| `DELETE Settings/Keys/Bazarr` | Administrators | From 0.4.0: forgets Bazarr's key, which turns subtitle requests off (series requests stay as they are). Answers the settings. |
| `GET Settings/Choices` | Administrators, 20 a minute | The saved Sonarr's `{ "Profiles": [{ "Id", "Name" }], "RootFolders": [{ "Path", "Accessible" }] }`. |
| `POST Check/Sonarr` | Administrators, 10 a minute with the next | `{ "Url", "Key" }`, both or neither (for the saved ones): `{ "Result" }`: `ok`, `not-set`, `refused`, `not-sonarr` (or older than 4) or `unavailable`. |
| `POST Check/Tmdb` | Administrators | `{ "Token" }`, or nothing for the saved one: `ok`, `not-set`, `refused` or `unavailable`. |
| `POST Check/Bazarr` | Administrators, 10 a minute with the other checks | From 0.4.0: `{ "Url", "Key" }`, both or neither (`{}`, for the saved ones): `{ "Result" }`: `ok`, `not-set`, `refused` (its 401 or 403), `not-bazarr` (it answers, and not as Bazarr's `system/status` does: other JSON, or a 404) or `unavailable` (no answer, not in time, a 5xx, or one that isn't JSON). |

Reports of problems with series in the library ([below](#reports)), under `/KasuVideo/Requests/Reports`,
on and off with series requests:

| Route | Who | What |
| --- | --- | --- |
| `GET Status` | Members, 60 a minute | `{ "Enabled", "Open" }`: whether reports can be made, and how many open ones the caller is in. There is no limit on how many. |
| `POST` (no more path) | Members, 10 a minute | `{ "ItemId", "Kind", "Note" }`: a series, season or episode they can see; `Kind` is `missing` (not of an episode), `quality`, `language`, `wrong-series` or `other`; `Note` 500 characters. The same problem with the same item, open, counts them in instead. A member already in an open report on that item, whatever is wrong, is refused (`already-reported`): they change its note instead. Answers it as in `Mine`. |
| `GET Mine` | Members, 60 a minute | `{ "Reports": [{ "Id", "Kind", "Item", "Note", "Others", "State", "Answer", "WorkedOn", "CreatedAt", "ChangedAt" }] }`, newest first. `Item` is what it is about (`Scope`: `Series`, `Season` or `Episode`, the series' name and ids, the numbers); `Others` how many others reported it; `State` `open`, `resolved`, `dismissed` or `withdrawn`; never who else, nor who decided. |
| `PUT Mine/{id:guid}` | Members, 10 a minute | `{ "Note" }`: changes what they said in an open report of theirs (500 characters; nothing clears it). Answers it as in `Mine`. |
| `DELETE Mine/{id:guid}` | Members, 10 a minute | Takes them out of an open report; one nobody is in any more is withdrawn. |
| `GET Queue` | Administrators | `?closed=&start=&limit=` (1–100): `{ "Total", "Reports" }`, the open ones oldest first or the closed ones newest first, each with its `Revision`, `Kind`, `Item`, `Reporters` (`Name`, `At`, `Note`, `EditedAt`: when they last changed it, or null), `State`, `DecidedByName`, `Answer` and `Actions` (`At`, `ByName`, `What`: `search`, `search-unmonitored`, `add-season` or `replace`; `Season`, `Outcome`). |
| `GET Queue/{id:guid}/Facts` | Administrators, 30 a minute | What Sonarr has of it: `{ "InTarget", "Title", "TvdbId", "Seasons", "Episode", "Can" }`. `Seasons` (all of a series, the one of a season or an episode): `Number`, `Monitored`, `Episodes`, `Aired`, `Files`, `Missing` (aired, monitored, without a file), `MoreToCome`, `Unmonitored` (in a season it looks for, those aired and without a file that Sonarr doesn't look for: `Number`, `Title`, `AiredAt`). `Episode`: its `File` (`Quality`, `Languages`, `Audio`, `Subtitles`, `Size`). `Can`: `search`, `add-season`, `replace`. |
| `POST Queue/{id:guid}/Search` | Administrators, 10 a minute with the next two | `{ "Revision", "Season", "AlsoUnmonitored" }`: Sonarr looks for the episode, or for what is missing of the season, or of the series (of `Season` only, if given). With `AlsoUnmonitored`, also for those it doesn't look for in the seasons it does, which it monitors from now on (noted as `search-unmonitored`). |
| `POST Queue/{id:guid}/AddSeason` | Administrators | `{ "Revision", "Season" }`, for missing episodes: Sonarr looks for a season it didn't (and each of its episodes) from now on, and now for those that aired. |
| `POST Queue/{id:guid}/Replace` | Administrators | `{ "Revision" }`, for an episode's quality, language or something else: Sonarr deletes its file, from the disk too, and looks for another. KasuVideo asks first. |
| `POST Queue/{id:guid}/Resolve` | Administrators | `{ "Revision", "Answer" }`: it is fixed; its reporters read the answer (200 characters). |
| `POST Queue/{id:guid}/Dismiss` | Administrators | `{ "Revision", "Answer" }`: there is nothing to fix. |

From 0.4.0, subtitle requests ([below](#subtitle-requests)): the members' under `/KasuVideo/Subtitles`, the
administrators' under `/KasuVideo/Subtitles/Admin`; their settings are with series requests' (`Settings`,
`Check/Bazarr`, `Settings/Keys/Bazarr` above).

| Route | Who | What |
| --- | --- | --- |
| `GET Status` | Members, 60 a minute | `{ "Enabled", "Languages": [{ "Code", "Name" }] }`: whether subtitles can be requested (turned on, with Bazarr's and Sonarr's addresses and keys), and in which languages: those Bazarr has enabled (`Code` is Bazarr's `code2`), kept for ten minutes, by name; none while Bazarr can't be asked. A companion without subtitle requests answers 404. |
| `POST Requests` | Members, 10 a minute | `{ "ItemId", "Language", "Forced", "HearingImpaired", "Note" }`: a series, a season or an episode they can see, in one of `Status`'s languages; `Note` 500 characters. Its episodes are those of the item they can see that Sonarr has, each number once. One open request (`waiting`, `approved` or `searching`) per person, item and language (`already-requested`); `MaxPendingSubtitles` waiting each (`too-many`). An administrator's own is approved at once and not counted. Answers the request, as in `Requests/Mine`. |
| `GET Requests/Mine` | Members, 60 a minute | `{ "Requests": [{ "Id", "Revision", "ItemId", "Kind", "SeriesName", "Title", "Language", "LanguageName", "Forced", "HearingImpaired", "Note", "State", "DeclineReason", "DecidedAt", "CreatedAt", "ChangedAt", "Episodes": [{ "ItemId", "Season", "Episode", "Name", "State", "Tried" }] }] }`, newest first. `Kind` is `series`, `season` or `episode`; `Title` the series' name, `S2` for a season, `S2E5 · its name` for an episode. `State` is `waiting`, `approved`, `searching`, `done` (every episode found), `partly`, `nothing`, `declined` or `failed`; an episode's `pending`, `found`, `nothing` or `failed`. Never why it failed, nor who decided. |
| `DELETE Requests/Mine/{id:guid}` | Members, 10 a minute | Takes back one of their own while it is `waiting`: `204`, and it is gone; `409 state` once it isn't. |
| `GET Queue` (`/KasuVideo/Subtitles/Admin`) | Administrators | `?closed=&start=&limit=` (1–100): `{ "Total", "Requests" }`, the open ones (`waiting`, `approved`, `searching`, and `failed`, which wait for a decision) oldest first, or the closed ones newest first. Each as in `Requests/Mine`, with `RequesterId`, `RequesterName`, `Problem` (why it failed), `DecidedByName`, and each episode's `Problem`. |
| `POST Queue/{id:guid}/Approve` (`/KasuVideo/Subtitles/Admin`) | Administrators | `{ "Revision" }`, of a `waiting` one: it is searched for in the background, in its turn. Answers it as in `Queue`. |
| `POST Queue/{id:guid}/Decline` (`/KasuVideo/Subtitles/Admin`) | Administrators | `{ "Revision", "Reason" }`, of a `waiting` or `failed` one; its requester reads the reason (200 characters). |
| `POST Queue/{id:guid}/Retry` (`/KasuVideo/Subtitles/Admin`) | Administrators | `{ "Revision" }`, of a `failed`, `partly` or `nothing` one: the episodes not found are `pending` again, and it is searched for in its turn. |

What is `null` is left out of an answer. A decision names the `Revision` it was made on. Refusals
answer `{ "Error": code }`: `off`, `no-user`, `guest-not-allowed`, `not-admin`, `private-profile` (403); `bad-seasons`,
`bad-options`, `bad-query`, `bad-page`, `bad-check`, `unknown-language`, `bad-review`, `bad-report`, `bad-profile`, `bad-image` (400); `not-found` (404); `image-too-large`, `too-large` (413); `already-requested`,
`seasons-taken`, `already-available`, `already-reported`, `nothing-to-do`, `not-in-sonarr`, `too-many`, `state`, `changed`,
`requester-gone`, `list-full` (409);
`not-requestable`, `not-reportable`, `no-episodes`, `not-rateable` (422);
`tmdb-unavailable`, `sonarr-unavailable`, `bazarr-unavailable` (424, whatever they answered: a 401 of theirs would look like
the end of the caller's own session); `too-many-requests` (429, with `Retry-After`);
`store-unavailable` (503).

## Settings

Kept by Jellyfin in the plugin's settings file, changed from KasuVideo's page for the companion
(administrators). The defaults are the KasuVideo owner's choices.

| Setting | Default | Range | What |
| --- | --- | --- | --- |
| `GuestPassesEnabled` | off | | Whether guest passes work at all. Turning them off ends every pass. |
| `InviterIds` | nobody | | Who may invite (to rooms they own). Administrators too only if listed. |
| `GuestLibraryIds` | none | | The libraries a guest may ever be given; each invite picks among them, and only those the inviter can see. |
| `MaxLivePassesPerInviter` | 3 | 1–20 | Open passes (unopened links and guests) per inviter. |
| `LinkMinutes` | 10 | 5–60 | How long a link waits to be opened. |
| `PassHoursMin`, `PassHoursMax` | 3, 6 | 1–24 | The pass lengths an inviter may pick (the shortest by default). |
| `IdleMinutes` | 20 | 5–120 | How long a guest may go without a session before the pass ends. |
| `GuestTranscoding` | on | | Whether guests may transcode (most browsers need it for HEVC). |
| `GuestBitrateMbps` | 8 | 1–200 | The most a guest may stream. |
| `RoomMaxMembers` | 16 | 2–50 | The most people a Watch together room takes, its owner included. |
| `RoomMaxGuests` | 4 | 0–49 | The most guests a room takes at once; at least one place is left for the owner. |
| `RoomsServerUrl` | none | | The rooms server's address (`https://example.org/rooms`), told the moment a guest's pass ends ([Notices to the rooms server](#notices-to-the-rooms-server)): an `http` or `https` address, without a query, fragment or user name. A save that leaves it out (a KasuVideo from before it) keeps it; empty clears it. |
| `SpeedTest` | `standard` | see below | How often KasuVideo measures the connection while nothing plays ([Playback for everyone](#playback-for-everyone)). |
| `HeavyH264` | `cautious` | see below | Which machines KasuVideo offers 10-bit and 4:2:2 H.264. |
| `PictureInPicture` | `everyone` | see below | Who KasuVideo offers picture in picture. |

### Playback for everyone

From 0.3.0. KasuVideo applies these for everyone who uses it on this server, and reads them from
`Info` (any signed-in user; KasuVideo leaves guests on its defaults). Administrators change them
from KasuVideo's page for the companion or its command palette. Without the companion KasuVideo
uses the same defaults.

| Setting | Choices |
| --- | --- |
| `SpeedTest` | `standard` (about every nine minutes), `halfHour`, `hour`, `once` (after signing in), `off` |
| `HeavyH264` | `automatic` (machines with room for it twice over), `cautious` (four times over), `generous` (those that should just manage), `always` (every browser that says it plays it), `off` |
| `PictureInPicture` | `everyone` (everyone but guests), `notTogether` (the same, never in Watch together), `off` |

## Guest passes

A Watch together room's owner (one an administrator listed) invites someone who has no account
on the server. The design is in KasuVideo's repository (`docs/GUEST_PASSES.md`).

1. **The invite.** The owner, in a Watch together group, asks for an invite with the libraries the
   guest may see and the pass's length. The companion checks with Jellyfin that they're in the
   group, keeps only the code's SHA-256, and answers the code once. KasuVideo puts it in the
   link's fragment (`/guest#code`), so no server logs it.
2. **Opening it.** Within `LinkMinutes`, once: the companion makes a hidden user named after the
   visitor's nickname with `-G` at the end (`Mika-G`; `Mika2-G` when taken), signs it in with
   Jellyfin's `AuthenticateDirect` (as Quick Connect does), and the pass's clock starts. The
   user is made under a random name and given the nickname only once its policy is the guest's
   (a new user starts with Jellyfin's default policy, which takes an empty password). A device id
   any user already holds is refused (`400 bad-device`): Jellyfin keys sessions by device, so a
   guest on it would take over that user's session. The pass keeps the device, and the guard
   lets the guest's token in only from it. The device's name and KasuVideo's version are cleaned
   and cut to 64 characters.
3. **The guest's account** can't sign in with a password: its authentication provider (`KasuVideo
   guest pass`) refuses every one. That provider is also how anything tells a guest: `/Users/Me`
   says `Policy.AuthenticationProviderId` is
   `Jellyfin.Plugin.KasuVideoCompanion.Guests.GuestAuthenticationProvider`, which only an
   administrator can change. Its policy: hidden, the invite's libraries only, Watch together
   join-only, one session, the guest bitrate and transcoding settings, and nothing else (no
   downloads, sharing, Live TV, preferences, control of others' devices or any management).
4. **The end.** The guest leaves (KasuVideo's Leave, `DELETE Guests/Me`), or the inviter or an
   administrator ends it, or it reaches its length, or the guest goes `IdleMinutes` without a
   session, or its inviter is no longer listed (at once when the settings are saved), or guest
   passes are turned off, or **the server stops** (a restart, an update, or the companion
   disabled, which takes effect at the restart: without the companion nothing would confine the
   guest's token). Ending signs out every device of the guest (their token stops working, and
   they leave their Watch together group), deletes the user, and tells the rooms server, so the
   guest leaves the room's chat and voice call at once ([Notices to the rooms
   server](#notices-to-the-rooms-server)). Uninstalling the companion ends every pass.
5. **Leftover accounts.** Two scheduled tasks, under KasuVideo, delete any guest account without
   a live pass (left by a crash, or a delete that failed, say a Leave over a dropped connection;
   or whose pass ran out):
   - **Guest passes**, every five minutes and at startup, which also ends the passes that are due;
   - **Leftover guest accounts**, every hour and at startup, which keeps working if an
     administrator turns the other off.

   An account is never reused: every pass makes a new one (a lingering `Mika-G` makes the next
   `Mika2-G`), and the guard refuses an account without a live pass. While a link is being
   opened, its new account isn't on its pass yet, so neither task sweeps then.

The passes are kept in `guest-passes.json` in the plugin's folder
(`<config>/plugins/Jellyfin.Plugin.KasuVideoCompanion/`); ended ones are forgotten after a week,
once their account is gone. A file that can't be read is set aside
(`guest-passes.json.unreadable-<time>`) and the store starts empty: the server keeps working, and
every guest account is refused until the tasks delete it.

**Prior art:** [ShareLinks](https://github.com/Franciskid/jellyfin-plugin-sharelinks) by
Franciskid (GPL-3.0) makes temporary guest users from links too. The ideas of a hidden user per
visitor with a provider that refuses passwords, `AuthenticateDirect`, and hashed codes come
from it; none of its code is used. Guest passes differ by being bound to a KasuVideo room.

### Notices to the rooms server

When a pass ends, Jellyfin refuses the guest's token at once, but KasuVideo's rooms Worker, which
runs the room's chat and voice call elsewhere, doesn't see it: without a word from the companion,
the room lets the guest go only when their room ticket runs out (ten minutes at most). So the
companion tells it (KasuVideo's G8b, at its owner's wish: "immediately if possible").

- **Where:** `POST {RoomsServerUrl}/notices`. Nothing is sent while the setting is empty.
- **What:** `{ "type": "guest-ended", "userId", "groups", "at" }`: the guest's account, the
  pass's group and the groups the tracker saw them in (read before the account ends, whose
  sign-out empties the tracker; ten at most), and the time in milliseconds.
- **Signed:** with an ECDSA P-256 key the companion makes on first use and keeps in its folder
  (`notice-key.pem`, readable by Jellyfin's user only), never in the plugin settings, which
  Jellyfin hands to administrators. The signature (SHA-256; r then s, IEEE P1363, as WebCrypto
  verifies) goes in `X-Kasu-Signature`, over the exact bytes sent. The Worker reads the public
  half from `GET /KasuVideo/Companion/NoticeKey` on the one Jellyfin it trusts, so there's no
  secret to copy between the two; it refuses a notice that doesn't verify, or whose `at` is more
  than two minutes off. An unreadable key file is replaced by a new key, which the Worker fetches
  when a notice fails to verify.
- **When:** from the end of every pass that had a guest, in the background, so whatever ended it
  never waits: tried three times (at once, after 1 and after 5 seconds, 5 seconds each), a
  refusal not tried again. At the server's stop the notices are awaited, 5 seconds in all. One
  that doesn't get through is logged with the pass's id only, and the room lets the guest go when
  their ticket runs out, as before.
- **Setting it up:** KasuVideo's page for the companion has the address, with "Use this
  KasuVideo's" in a build with rooms, and **Check** (`POST RoomsServer/Check`), which sends a
  signed `{ "type": "ping", "at" }` and says what came back.

### What a guest may call

A guest's token works in any app, so the companion confines it on the server: every API call
passes through its guard (`Guests/GuestGuard.cs`, an MVC action filter), and for a guest only
an allow-list gets through (`Guests/GuestAccessRules.cs`). Everything else answers `403 {
"Error": "guest-not-allowed" }` (or `guest-item`, `guest-group`, `guest-device`, `guest-busy`).
A guest is anyone the companion has a pass for, or any account with the guest provider: one
without a live pass may only sign out. Every argument that names something is checked, not only
the route's item: in the route, the query or the body, an item or a media source must be their
room's (trickplay reads its `mediaSourceId` as an item; a subtitle's query `itemId` wins over its
route's), and a session, device or play session must be theirs. A request from another device
than the one their pass was opened on is refused (`guest-device`).

- **Their own session:** `/Users/Me` and their own user, public system info, `/System/Ping`,
  branding, the server's time (Watch together measures its clock), reading display preferences,
  localization, reporting capabilities and playback (their own session only, and only their
  room's items), the bitrate test (2 MiB at most), fallback fonts, stopping their own encode,
  signing out.
- **Their room's Watch together group:** joining it, asking about it, leaving it, ready,
  buffering (12 times a minute at most: `guest-busy`), ping. When they join it, the companion
  sets SyncPlay's "ignore wait" on their session, so their stalls never hold the room, and a
  guest can't turn it off. The group list shows only it. Which groups count: the one the invite was made
  in, and any group the inviter is in right now (so the pass follows the room when its group is
  started again). Starting a group and every control (pause, seek, queue, next, stop…) are
  refused: a guest never holds the remote.
- **What their room plays:** an item, its playback info, its streams (direct, HLS playlists and
  segments), subtitles, attachments, trickplay and media segments, only for items queued in
  those groups, plus an episode's season and series. Items by id (`/Items?ids=…`) only when
  every one was queued, and only what the guest may see. Pictures are public in Jellyfin anyway
  (their list, with the server's file paths, `GET /Items/{id}/Images`, isn't).
- **The companion:** `Info`, `RoomSettings`, `Guests/Me`, leaving (`DELETE Guests/Me`, only
  their own pass) and, from 0.5.0, a member's card (`GET Profiles/{userId}/Card`: their name,
  picture and two numbers, as Watch together shows them). Other plugins' routes are refused.
- **Refused, among the rest:** browsing (libraries, `/Items` without ids, search, Latest,
  Resume, Next up, episodes lists), other users, sessions, favourites, played state, downloads,
  writing preferences, Quick Connect, settings, the companion's other routes.

Jellyfin doesn't tell a plugin what a group queues or who is in it, so the same guard notes it
from everyone's SyncPlay requests (`Guests/GroupTracker.cs`, written by
`Guests/GroupRecorder.cs`): making, joining and leaving a group, a session's end, `SetNewQueue`
and `Queue`. Only what Jellyfin did counts (it answers a refused join or queue 204 too): a join
once Jellyfin lists the session in the group, a queue from inside it, of what the requester may
see. Kept in memory, at most 1,000 groups: groups end with the server.
A group made by a client that queues something without those requests (a stock client starting
a group while already playing) isn't known, so its items stay closed to guests. The server's
WebSocket and raw endpoints aren't controller actions and don't pass through the guard.

## Series requests

Members ask for seasons of series that aren't in the library; nothing goes to Sonarr until an
administrator approves. Set up from KasuVideo's page for the companion: the address and API key of the
server's own **Sonarr 4**, and a **TMDB API read access token** of the administrator's own (a free TMDB
account; TMDB's terms allow non-commercial use). This product uses the TMDB API but is not endorsed
or certified by TMDB.

1. **Finding.** Search and trending come from TMDB. A title's seasons come from Sonarr's own lookup of
   its TVDB id, because the two number seasons differently for many series; a title without a TVDB id,
   or that Sonarr doesn't know, can't be asked for. Posters are loaded by the browser from TMDB's
   picture server, which so sees members' addresses.
2. **Asking.** What was found and what there is, is asked again; a browser sends only the TMDB id and
   the numbers of the seasons. One open request for a series each, and `MaxPending` pending ones (5). An
   administrator's own is approved at once when there are defaults to approve it with. Seasons on their way
   for someone else (approved, being sent, sent, or linked to one that is) can't be asked for again; what
   waits for a decision can, and approving links them.
   Each season shows its episode count, as an administrator chose in the request settings:
   - **Sonarr's** (the default). Sonarr counts only a series it has, and is asked only about one someone's
     request put there, so that a count never tells a member that the server has a series in a library
     they can't see; any other shows no count.
   - **TMDB's**, which may number seasons otherwise than Sonarr (often for anime).
   - **Where they agree**: for a series Sonarr may be asked about, where its count and TMDB's are the same;
     for any other, TMDB's when it lists the same seasons as Sonarr's lookup (the specials aside).
3. **Deciding.** An administrator approves with a profile, a root folder and a kind (Sonarr's lookup
   calls everything standard, so anime has to be said), or declines with a reason. Approving one links
   the pending ones for the same seasons to it. Other seasons of a series under way, and a series Sonarr
   has already, are left for the administrator (`NeedsAdmin`): link it, retry it or decline it.
4. **Sending.** One at a time: ask Sonarr whether it has the series, look it up, save that the add is
   about to be made, make it, save how it ended. An add without an answer is asked about, and Sonarr's
   "no" isn't believed for two minutes (it may still be on its way); after three that came to nothing an
   administrator decides. An add monitors the seasons asked for and nothing else, no new ones either.
   While Sonarr can't be asked, sending waits 15 seconds, then twice as long each time, 5 minutes at most.
5. **Arriving.** Every five minutes, soon after something is added to a library, and when someone looks.
   A request is completed when Sonarr has every aired episode of its seasons, none is to come, and one
   library has as many (after an hour, fewer will do). One whose series Sonarr goes on not having for
   five minutes is `gone`. A Sonarr that can't be asked says nothing.
6. **Telling.** A member is told of the libraries only what they can see, parental control included.
   What was completed where they can't see it stays `approved` for them, and a series there looks, to
   them, as if it weren't. Why a send failed, or that Sonarr has a series already, is for administrators.

**Parental control.** An account with a highest rating, blocked unrated series, or blocked or allowed
tags finds only series that TMDB doesn't mark as adult or softcore. With a highest rating or blocked
unrated series, also only those with a US rating for television, within the limit, on Jellyfin's own
scale. This holds for lists, for a title by its id and for a request; what is kept back answers as if it
didn't exist. TMDB's ratings are entered by volunteers, and some are wrong: an administrator approves
each request, and Jellyfin's own limits hold once it is in the library.

## Reports

Members report a problem with a series, a season or an episode they can see: episodes missing, the
quality, the language, the wrong series, or something else, with a note. What the item is, the
companion reads from the library itself; parental control holds, and what a member can't see answers
as if it didn't exist. The same problem with the same item is one report, with everyone who reported
it. A member is in one open report per item at most: what else they noticed goes in its note, which
they can change while it is open (administrators see that it was). There is no limit on how many open
reports a member is in; reporting is limited to ten a minute.
Guests never report.

An administrator reads what Sonarr has of it, found by the series' TVDB id: for a series every season,
for a season or an episode that one, with what is missing and, for an episode, its file. The fixes
from KasuVideo, each on the revision they saw, with the ids read from Sonarr there and then:

- **Search:** the episode, or the episodes of the season (or series) that aired, are monitored and
  have no file. Episodes Sonarr doesn't look for, in a season it does, may be so on purpose: they are
  left alone unless the administrator says to look for them too (KasuVideo asks), and then they are
  monitored from now on.
- **Add the season:** for missing episodes, a season Sonarr doesn't look for (a future one too) is
  monitored from now on, each of its episodes too, and those that aired are looked for.
- **Replace:** for an episode, Sonarr deletes its file, from the disk too, and looks for another.

What was done is kept in the report (the last twenty), with what Sonarr said; a Sonarr that can't be
asked changes nothing. A wrong series is put right in Sonarr by hand. Then the administrator resolves
the report or dismisses it, with an answer its reporters read. Reports are kept in
`series-reports.json`, beside the requests; closed ones go after 90 days, and a deleted user is taken
out of every report (one nobody is in any more goes).

**What is kept.** The requests in `series-requests.json` and the settings with their keys in
`series-requests-settings.json`, in the plugin's folder
(`<config>/plugins/Jellyfin.Plugin.KasuVideoCompanion/`), readable by Jellyfin's user only. A file that
can't be read, or that a newer companion wrote, makes series requests unavailable
(`503 store-unavailable`) until it can; it is never taken for an empty one nor written over. Closed
requests go after 90 days, or when one person has more than a hundred. A deleted user's go once the user
has been gone for five minutes, those under way once they've ended. Uninstalling deletes the settings
and keys and leaves the requests.

## Subtitle requests

From 0.4.0. Members ask for subtitles in a language for a series, a season or an episode they can see;
nothing is searched for until an administrator approves. Set up from KasuVideo's page for the companion,
beside series requests: the address and API key of the server's own **Bazarr** (checked on 1.6.2), and
Sonarr's (Bazarr knows series and episodes by Sonarr's ids, so only what Sonarr has can be asked for; TMDB
isn't needed). Off until an administrator turns them on; the languages are those enabled in Bazarr (a
fresh Bazarr has none).

1. **Asking.** What the item is comes from the library, parental control included: one a member can't see
   answers as if it weren't there. Its episodes are those under it they can see, with numbers, matched to
   Sonarr's by season and number (Sonarr's series by its TVDB id); none left is `no-episodes`, a series
   Sonarr doesn't have is `not-in-sonarr`. The language must be one Bazarr offers. A browser sends only the
   item's id, the language's code, the two choices and a note.
2. **Deciding.** An administrator approves, or declines with a reason; an administrator's own is approved
   at once. A request that failed, found some or found nothing can be retried: what wasn't found is
   looked for again, what was stays.
3. **Searching.** In the background, one request at a time, one episode at a time: the series and its
   episodes are found in Sonarr anew (its ids change when a series is added again), then, for each episode
   still pending, Bazarr is asked what it has of it (`GET /api/episodes`). Subtitles there already in that
   language, forced or not and for the deaf and hard of hearing or not as asked (a file, or a track inside
   the video), are found without a search; an episode Bazarr doesn't know is `not-in-bazarr`. Otherwise
   Bazarr is asked to search its providers and download the best (`PATCH /api/episodes/subtitles`, sent
   once). Bazarr 1.6 only puts the search in its jobs' line and answers `204` at once, whatever comes of it,
   so the companion follows it, every three seconds for up to two minutes: the episode, and Bazarr's jobs
   (`GET /api/system/jobs`, by their names, states and times only). New subtitles as asked for are found;
   the search's job ending without them is nothing (its providers had nothing or were in trouble); still
   at it after two minutes is nothing for now (an administrator can retry). An older Bazarr, without jobs,
   searched before it answered: its status says what came of it (`500` nothing, `404` `not-in-bazarr`,
   `409` `cant-save`), and after a `2xx` the episode is read once. Bazarr's words never decide. Found,
   nothing and `not-in-bazarr` go on to the next episode; what became of each is saved before the next. A
   key it doesn't take (`refused`), subtitles it couldn't save (`cant-save`: its rights or path mappings),
   or no answer (`bazarr-unavailable`) stop the request there. A series or episode Sonarr no longer has is
   `not-in-sonarr`; a Sonarr that can't be asked, `sonarr-unavailable`.
4. **Showing.** Each episode found is refreshed in Jellyfin (as "scan for new and updated files" does),
   so the subtitle file Bazarr saved beside it shows.
5. **Ending.** Every episode found: `done`; some: `partly`; none: `nothing`; every one failed, or stopped:
   `failed`, with why for administrators. Members see where it is and each episode's state, never why.

A stop (a restart, an update) leaves the request being searched for as it was: at the next start it waits
for its turn again, and only its pending episodes are asked for. Turning subtitle requests off stops
before the next episode; the rest waits. Requests are kept in `subtitle-requests.json`, beside series
requests; closed ones go after 90 days or past a hundred per person, and a deleted user's once the user has
been gone for five minutes. Guests never ask.

## Ratings and reviews

From 0.5.0 (capability `reviews`), all under `/KasuVideo/Reviews`. Members rate the movies, series and seasons they can see,
from 0 to 5 stars in halves, with a review if they like (50 to 700 characters), read everyone's, and report a
review to the administrators. Kept in `reviews.json` (the reports in `review-reports.json`) on this server alone: nothing reaches Jellyfin's item metadata (its community and critic
ratings stay the providers'), nor TMDB, TheTVDB, MyAnimeList or any other service. Always on; guests and API
keys can't use it.

| Route | Who | What |
| --- | --- | --- |
| `GET Status` | Members, 60 a minute | `{ "Enabled": true, "MinLength": 50, "MaxLength": 700, "MaxStars": 5, "StarStep": 0.5 }`. A companion without ratings answers 404. |
| `GET Items/{itemId:guid}` | Members, 120 a minute | `?startIndex=&limit=`: `{ "ItemId", "Average", "Count", "Stars": [eleven counts, by halves: 0, ½, 1 … 5 stars], "Mine", "Reviews", "TotalReviews" }`: the average to a tenth (left out before anyone rated it), the caller's own rating, and a page (1 to 50, 20 by default) of the ratings that have a review, newest first. Each is `{ "Id", "UserId", "UserName", "ItemId", "Stars", "Text", "Created", "Edited", "Anonymous", "ReportedByMe" }`. |
| `PUT Items/{itemId:guid}/Mine` | Members, 20 a minute | `{ "Stars", "Text" }` rates the item, or changes the caller's rating of it (one each); answers it as saved. No text, or only spaces, is a rating alone. |
| `DELETE Items/{itemId:guid}/Mine` | Members, 20 a minute | Deletes the caller's rating, and its reports; one already gone counts as deleted. `204`. |
| `DELETE {reviewId:guid}` | Administrators, 30 a minute | Deletes anyone's rating, and its reports. `204`, or `404 not-found`. |
| `POST {reviewId:guid}/Report` | Members, 10 a minute | `{ "Reason", "Note" }`: reports someone else's review, once. `Reason` is `Spoilers`, `Offensive`, `Spam` or `Other` (any case, by name; else `400 bad-report`); `Note` is one line of up to 300 characters, or none. `204`; `409 already-reported` the second time; `422 not-reportable` for the caller's own or a rating without a review; `404 not-found` for one they can't see. |
| `GET Reports` | Administrators, 60 a minute | `{ "Reviews": [{ "Review", "Item", "Reports": [{ "ReporterId", "ReporterName", "Reason", "Note", "Created" }], "Latest" }] }`: the reported reviews, the last reported first, each with who wrote it (anonymous or not) and what it rates (an item, as in Profiles, when the administrator can see it). |
| `DELETE Reports/{reviewId:guid}` | Administrators, 30 a minute | Dismisses a review's reports and keeps the review; it can be reported again. `204`, or `404 not-found` when it has none. |

- **What can be rated:** a movie, a series or a season the caller can see (libraries and parental control,
  as Jellyfin decides); one they can't see answers `404 not-found`, as if it weren't there; anything else
  (an episode, a video) is `422 not-rateable`.
- **A review** is kept as plain text: its lines stay, with at most one empty line in a row; control and
  direction characters go, and spaces at a line's ends. Its length is counted in characters (Unicode scalar
  values, as KasuVideo counts them), after that. Stars outside 0 to 5 or between halves (3.25), or a review
  shorter or longer than allowed, is `400 bad-review`.
- **Private profiles' reviews are anonymous.** A member who keeps their profile private (Profiles, `PUT Me`)
  still has their reviews shown and counted, but to everyone else, administrators on an item's page too, as
  `"Anonymous": true` with no `UserId` (all zeros) and no `UserName`, and their profile neither lists nor
  counts them. Only `GET Reports` names the author, for administrators to act. When `profiles.json` can't be
  read, every review but the caller's own is anonymous until it can.
- **Reports** stay until an administrator dismisses them or the review goes. `ReportedByMe` tells the caller
  which they reported.
- **Someone whose account is gone** counts no more: their ratings are left out of the average and the
  reviews. Their names are read from Jellyfin each time, so a renamed user's reviews follow.
- **What is sent:** a body over 64 KB is refused (`413 too-large`) by `PUT Items/{itemId:guid}/Mine` and `POST {reviewId:guid}/Report`,
  and a review sent over eight times the longest (5,600 UTF-16 code units, the spaces, empty lines and invisible characters cleaning
  drops included) is `400 bad-review` before it is cleaned.
- Over those limits, `429` with `Retry-After`. A `reviews.json` that can't be read is never written over: `503 store-unavailable` until
  it can.

## Profiles

From 0.5.0 (capability `profiles`), all under `/KasuVideo/Profiles`. Each member has a profile:
what they have watched, what they are watching, what they want to watch, their reviews, their favourites,
an About me and a background (a movie's or series' backdrop, or a picture of their own). Members see each
other's; guests see only a member's card (in a Watch together room), and have no profile themselves, nor do
disabled accounts. The About, the background, Want to watch and whether the lists are private are kept in
`profiles.json` on this server alone, and members' own pictures in `profile-backgrounds/`; the rest is
Jellyfin's own (what was played, the favourites) or the ratings' (`reviews.json`).

| Route | Who | What |
| --- | --- | --- |
| `GET Status` | Members, 60 a minute | `{ "Enabled": true, "MaxAbout": 1000, "MaxWantToWatch": 500 }`. A companion without profiles answers 404. |
| `GET` (no more path) | Members, 60 a minute | `?name=` (1–100 characters): `{ "Users": [{ "UserId", "UserName", "ImageTag" }] }`, up to 20 members whose name holds it, ignoring case: the same name first, then those that begin with it, then by name. Never a guest or a disabled account. |
| `GET {userId:guid}/Card` | Anyone signed in, guests too, 60 a minute | `{ "UserId", "UserName", "ImageTag", "SeriesWatched", "ReviewsWritten" }`: the card Watch together shows. `SeriesWatched` and `ReviewsWritten` are left out when the member keeps their profile private (but for themselves). |
| `GET {userId:guid}` | Members, 60 a minute | `{ "UserId", "UserName", "ImageTag", "About", "Background", "Private", "IsMe", "Counts": { "Watched", "Watching", "WantToWatch", "Favorites", "Reviews", "SeriesWatched" }, "BackgroundImage" }`. `Background` is an item (below) when the caller can see it; `BackgroundImage`, the tag of the member's own picture when they put one (`GET {userId:guid}/Background`). The two never come together. With private lists, only their owner gets the lists' counts, and the reviews' (those are anonymous). |
| `GET {userId:guid}/Items` | Members, 120 a minute | `?list=watched`, `watching`, `wantToWatch` or `favorites` `&startIndex=&limit=` (1–50, 24 by default): `{ "Items", "Total" }`, of what the caller can see. `403 private-profile` when the lists are private and the caller isn't their owner. |
| `GET {userId:guid}/Reviews` | Members, 120 a minute | `?startIndex=&limit=`: `{ "Reviews": [{ "Review", "Item" }], "Total" }`, the member's ratings with a review, newest first, of what the caller can see; `Review` as in `Reviews/Items/{id}`. `403 private-profile` when the profile is private and the caller isn't its owner: those reviews are anonymous. |
| `PUT Me` | Members, 20 a minute | `{ "About", "BackgroundItemId", "Private", "KeepUpload" }`: the caller's About me (up to 1000 characters, kept as reviews are; empty is none), a movie or series they can see whose backdrop is their background (none when left out or empty), and whether their lists are theirs alone (left out, they stay as they were, so an app that doesn't send it never makes a private member's reviews signed again). A movie or series deletes their own picture, and so does none with `"KeepUpload": false`; with none and `KeepUpload` true or left out, their picture stays (an app that doesn't know of pictures never deletes one). Answers the profile as `GET {userId:guid}` does. |
| `POST Me/Background` | Members, 10 a minute | The picture's bytes as the body, whatever its `Content-Type` says: a JPEG, a PNG or a WebP of up to 9 MB, at most 8192 pixels wide or tall and 40 million pixels in all, as its own bytes tell. It becomes the caller's background in place of the movie, series or picture they had (an old picture is deleted). `400 bad-image` for anything else, `413 image-too-large` over 9 MB (read no further). Answers the profile. |
| `GET {userId:guid}/Background` | Members, 120 a minute | `?tag=` (the profile's `BackgroundImage`): the member's own picture, served as what its bytes are (`image/jpeg`, `image/png` or `image/webp`) with `X-Content-Type-Options: nosniff` and a `Content-Security-Policy` of `default-src 'none'; sandbox`. Asked for by its tag it may be kept for a year (a new picture has a new tag), and a replaced one is `404 not-found`; without one, it is asked again each time. Private lists don't hide it, as they don't hide the About. |
| `GET Me/WantToWatch/{itemId:guid}` | Members, 120 a minute | `{ "Listed" }`: whether the item is on the caller's Want to watch. |
| `PUT Me/WantToWatch/{itemId:guid}` | Members, 30 a minute | Puts a movie or series they can see on it, first (`404 not-found` for one they can't, `422 not-rateable` for anything else; up to 500, then `409 list-full`). Already there stays where it is. `{ "Listed": true }`. |
| `DELETE Me/WantToWatch/{itemId:guid}` | Members, 30 a minute | Takes it off; not there counts as taken off. `{ "Listed": false }`. |

An item is `{ "Id", "Kind", "Name", "SeriesName", "SeriesId", "SeasonNumber", "Year", "Rateable" }`; `Kind` is
`Movie`, `Series`, `Season` or `Other`.

- **The lists.** *Watched* holds the movies the member played and the series whose every episode they played
  (the specials aside: a series of specials alone needs them all); *Watching*, the series they played some of.
  *Favorites* are the movies and series they marked. All come from what the member can see, then are narrowed
  to what the caller can see, by name; they are worked out at most once a minute per member.
- **Private lists** hide Watched, Watching, Want to watch and Favorites (and their counts, and the card's
  series) from everyone but their owner. The About and the background stay. The reviews stay on the items'
  pages, as anonymous (Ratings and reviews), so they are left out of the profile, its counts and the card
  for everyone but their owner: listing them there would tell whose they are.
- **Own pictures** are kept one file each in `profile-backgrounds/` in the plugin's data folder, named by a
  random tag and readable by the server's own user alone, as the companion's other files. What a picture is
  comes from its first bytes, never from the name or type it was sent with; anything else is refused. KasuVideo
  sends a JPEG it made itself in the browser (at most 2560 pixels wide or tall, without the original's
  EXIF data, such as where a photo was taken).
- **What is sent:** `PUT Me` refuses a body over 64 KB (`413 too-large`), and an About sent over eight times the longest (8,000
  UTF-16 code units, as for reviews) is `400 bad-profile` before it is cleaned. Guests are counted on the card like everyone
  else.
- Over those limits, `429` with `Retry-After`. A `profiles.json` that can't be read is never written over:
  `503 store-unavailable` until it can.

## Installing

### From its plugin repository

The companion is published as a Jellyfin plugin repository, like the official one. On the
server: Dashboard › Plugins › Repositories (Jellyfin's or KasuVideo's) › add

```
https://waterbluenewworld.github.io/KasuVideo-Companion/manifest.json
```

then install "KasuVideo Companion" from the Catalog and restart the server. Servers with it
installed are offered each new version. It needs Jellyfin 10.11 or newer.

### By hand

Build it (below), copy the DLL into a folder of its own under the server's plugin folder,
`<config>/plugins/KasuVideo Companion_0.5.0.0/`, then restart the server. For a server in
Docker (a container named `jellyfin`, config at `/config`):

```bash
# Under Git Bash on Windows, stop it rewriting paths first: export MSYS_NO_PATHCONV=1
docker cp bin/Release/net9.0/Jellyfin.Plugin.KasuVideoCompanion.dll jellyfin:/tmp/c.dll
docker exec jellyfin sh -c 'mkdir -p "/config/plugins/KasuVideo Companion_0.5.0.0" && mv /tmp/c.dll "/config/plugins/KasuVideo Companion_0.5.0.0/Jellyfin.Plugin.KasuVideoCompanion.dll"'
docker restart jellyfin
```

It then shows in Dashboard › Plugins (Jellyfin's or KasuVideo's) as "KasuVideo Companion", and
can be uninstalled there like any plugin. (Jellyfin 10.11 deletes the folder of a hand-copied
plugin that is disabled when the server restarts; copy it again to get it back.)

## Building

The .NET 9 SDK, then, at the repository's root:

```bash
dotnet build -c Release
```

The plugin is `bin/Release/net9.0/Jellyfin.Plugin.KasuVideoCompanion.dll`. It compiles against
the Jellyfin 10.11 packages (`-p:JellyfinVersion=…` for others) and doesn't ship them: the server
provides them.

## Testing

```bash
dotnet test tests/Jellyfin.Plugin.KasuVideoCompanion.Tests
```

The tests (xUnit) run without a Jellyfin server, a Sonarr, a Bazarr or a network: ratings and reviews
(their rules, store, reports, and whose name is shown), profiles (their rules, store, lists, pages, private
lists, the guests' card and members' own pictures), subtitle requests (their
rules, settings, searching, and what Bazarr may answer), series requests (their rules,
store, sending, arriving, what is told to whom, and what TMDB and Sonarr may answer, from servers in
memory that answer anything), guest passes' rules, store, codes, names and
policy, the settings' ranges, the visitors' rate limit, the guard's allow-list (with every
argument it checks), the group tracker and what notes it, the guests' stalls, and passes ending
when the server stops. A fake stands in for Jellyfin
(`IGuestAccounts`, which `JellyfinGuestAccounts` implements for real), so what touches Jellyfin
itself is checked on a server: see [Where it was checked](#where-it-was-checked). The test
project lives in `tests/` and is never part of the plugin (the plugin's project leaves `tests/`
out). CI runs it on every push to `main`.

## Files

| File | What it is |
| --- | --- |
| `Plugin.cs`, `PluginServiceRegistrator.cs` | The plugin, and the services it adds to Jellyfin's. |
| `Api/CompanionController.cs` | Info, Manifests, Implementations and NoticeKey. |
| `Api/SettingsController.cs` | Settings, RoomSettings and the rooms server's check. |
| `Api/GuestsController.cs` | Guest passes' routes. |
| `Api/RequestsController.cs`, `Api/RequestAdminController.cs` | Series requests' routes, for members and for administrators (the settings of subtitle requests too). |
| `Api/SubtitlesController.cs`, `Api/SubtitleAdminController.cs` | Subtitle requests' routes, for members and for administrators. |
| `Api/ReviewsController.cs` | Ratings and reviews' routes. |
| `Api/ProfilesController.cs` | Profiles' routes. |
| `Community/` | Ratings and reviews: the rules and the store (`Reviews.cs`: `ReviewRules`, `ReviewStore`, `ReviewService`) and the library as they see it (`CommunityLibrary.cs`). Profiles: the rules, the store and the service (`Profiles.cs`), and the users and their lists (`ProfileLibrary.cs`: `SeriesProgress` decides what is watched). |
| `Configuration/` | The settings (`PluginConfiguration`), their ranges (`SettingsBounds`) and the playback settings' choices (`PlaybackChoices`). |
| `Guests/` | Guest passes: the rules (`GuestPassService`), the store, codes, names, the guest policy, the provider that refuses passwords, Jellyfin's side (`JellyfinGuestAccounts`), the two scheduled tasks (`GuestPassCleanupTask`, `LeftoverGuestAccountsTask`), the visitors' rate limit, the guard (`GuestGuard`, `GuestAccessRules`, `GroupTracker`, `GroupRecorder`, `GuestStalls`), the end of every pass when the server stops (`GuestPassesOnStop`), and the notices to the rooms server (`EndNotices`, signed with `NoticeKey`). |
| `Requests/` | Series requests: the rules (`RequestService`, `RequestGate`, `ParentalRules`), what is saved (`SavedState`, `RequestStore`, `RequestConfigService`), TMDB (`TmdbClient`, `RequestCatalogue`) and Sonarr (`SonarrClient`) behind one careful HTTP client (`OutsideJson`), sending (`SendWorker`, `SendService`), arriving (`Reconciler`, `ReconcileService`, `JellyfinRequestLibrary`) and what is told to whom (`RequestDesk`). Subtitle requests: the rules and store (`SubtitleService`, `SubtitleRequest`), Bazarr (`BazarrClient`), what is told to whom (`SubtitleDesk`), the search (`SubtitleWorker`, `SubtitleSearchService`) and Jellyfin's side (`JellyfinSubtitleLibrary`). |
| `tests/` | The tests ([Testing](#testing)). |
| `Jellyfin.Plugin.KasuVideoCompanion.csproj` | The project; its `<Version>` is the plugin's version. |
| `build.yaml` | What jprm (Jellyfin's plugin repository tool) needs to package it: name, id, version, `targetAbi`, the catalog's texts and this version's changelog. |
| `image.png` | Its picture in the catalog and the Installed list (960×540): KasuVideo's hat logo and name, in Nunito, on KasuVideo's cream background. |
| `CHANGELOG.md` | Its releases; a version's section becomes its release notes. |
| `scripts/check-version.sh` | Checks the version is the same in every place that names it, and the release tag. |
| `.github/workflows/ci.yml` | On every push to `main`: the version check and the build. |
| `.github/workflows/release.yml` | On a `v*` tag: CI, the zip, the GitHub release and the plugin repository. |
| `LICENSE` | The GNU Affero General Public License, version 3. |

## Where it was checked

- **Jellyfin 10.11.11** (KasuVideo's dev server): Info and Manifests answer the administrator and
  the test user; Implementations answers the administrator and refuses the test user (403);
  signed out, everything is 401.
- **Jellyfin 12.1.0** (a throwaway local container): the same DLL, built against 10.11, loads and
  answers all three, and reports 12.x's new interfaces too.
- **From a plugin repository** (2026-11-25), built with jprm 1.1.0 exactly as the release workflow
  does and served locally: on 10.11.11 through KasuVideo (Repositories › add, the Catalog shows
  it with its texts and changelog, Install, Restart, Active with its picture, and it answers);
  on 12.1.0 through the API (the catalog offers it, it installs, Active with its picture after a
  restart, and it answers).
- **Settings and guest passes** (2026-11-25), on 10.11.11 and on a throwaway 12.1.0, 43 checks
  each: the settings (administrators only, the defaults, a range refused, saved), room settings
  for any user; invites refused outside the group, for a library guests may not get, and from
  someone not listed; the preview; opening the link once (Mika-G, signed in, in the group); the
  guest's policy as above, no password sign-in, not on the login screen, can't start a group
  but can join the room's; the inviter's list without codes; ending a pass (the token stops
  working, the account is gone, they're out of the group); turning passes off ending them; the
  administrators' list; the scheduled task; the visitors' rate limit. On 12.1.0 also a guest
  account whose record was lost, deleted by the cleanup at the next startup.
- **The guard** (2026-11-25), on 10.11.11 and on a throwaway 12.1.0 with its library scanned,
  73 checks each: a guest's own session and the server allowed; browsing, other users, sessions,
  search, writes, settings and other routes refused; the room's queued film (details, legacy
  route, by id, playback info, direct stream, an HLS transcode with the token in the query:
  playlists and a segment) allowed, another film's refused, each way; only their room in the
  group list; another group refused, theirs joined; starting a group and every control refused,
  ready allowed; a film queued later let through; a queued episode lets its season and series
  through, not another series; another group's queue stays refused; the owner's new group open
  to the guest; everyone else unaffected; an ended pass's token opens nothing.
- **KasuVideo's penetration test** (2026-11-26, G8), on 10.11.11 and on a throwaway 12.1.0, before
  and after its fixes: every Jellyfin action with a guest's token (424 and 419, the hidden routes
  included; after the fixes none gets through that shouldn't, on either), arguments aimed at
  other items, sessions, devices and play sessions, the server's WebSocket, the tracker, every
  route as every role, invite codes and the rate limit, every way a pass ends, the companion
  disabled and uninstalled, its store lost and corrupt, a guest's stalls, and server stops and
  restarts. The details are in KasuVideo's `docs/GUEST_PASSES.md`, "Penetration test (G8)". It
  also saw Jellyfin 10.11 log, at each guest sign-in, that the guest provider isn't registered
  ("invalid/missing Authentication Provider", then Jellyfin's own invalid provider): passwords
  are refused either way.
- **Notices to the rooms server** (2026-11-26, KasuVideo's G8b), on 10.11.11 with KasuVideo's
  rooms Worker running locally, and on a throwaway 12.1.0 with a stand-in rooms server. On
  10.11.11, a guest in a room was told their pass had ended within a second however it ended:
  an administrator's or the inviter's End, passes turned off, the inviter taken off the list,
  idle, the server stopping. Each time they were out of the voice call, and their ticket and token
  were dead. Forged, stale and edited notices were refused, and the key answered without a sign-in.
  The check was refused to anyone but an administrator; it said ok, unreachable or refused as it
  should. With the Worker stopped, the pass still ended and the failed notice was logged with the
  pass's id only. In Chrome, the guest's page said the pass had ended 0.3 s after an outside end.
  On 12.1.0, the companion loaded, and a pass's end sent a notice within 0.1 s that verified
  against the key it published.

- **Series requests** (2026-11-30 and 12-01), on throwaway 10.11.11 and 12.1.0 with a throwaway
  Sonarr 4.0.20 and the real TMDB, 215 checks each. Settings, keys and parental control: every route
  as anonymous, member, guest, administrator and API key; the keys in no answer and no log, not in or
  through the plugin's settings, gone when uninstalled; a spoilt file, a restart. Sending, through a
  proxy that lost answers, swallowed adds and refused the key, with Sonarr stopped and Jellyfin killed in
  the middle of an add: no series was added twice. Arriving, with folders shared with Sonarr: a part at
  a time, double episodes, a library some can't see, limits set and lifted, a series taken out of
  Sonarr, a deleted user. And the package as jprm 1.1.0 builds it, over a released 0.2.0 that was set up, back to
  that 0.2.0, and up again (29 checks each): every setting, key and file was kept. Not checked: a
  download through an indexer, Sonarr 5, and a large library's speed.
- **Subtitle requests' search** (2026-12-06), against a throwaway Bazarr 1.6.2 with its Sonarr: it
  answers a search `204`, `application/json` and nothing in it, in a few milliseconds, and the job it
  queues is "Searching subtitles" (`pending`), then "Searching ES for {series} - S01E01 - {title}" (`ES:HI`
  for the deaf and hard of hearing), `completed` within a second (its providers found nothing). Against
  it, the client found English that was already inside the video (normal and forced) without a search,
  answered `not-in-bazarr` for an episode it doesn't know and `refused` for a wrong key without one, and
  for Spanish and Spanish for the deaf and hard of hearing sent one search each and answered nothing at
  its first look, three seconds later. Not checked: a search that downloads something (its providers
  were left as they were), and a Bazarr older than 1.6.

- **Ratings, reviews and profiles** (2026-12-14), on throwaway 10.11.11 and 12.1.0 servers: 0.4.0
  installed from the plugin repository and set up, then 0.5.0 through the catalog from a local copy of the
  repository (the package as jprm 1.1.0 builds it), 143 checks each; and 0.5.0 on two fresh servers, 125
  each. Every route as signed out, an API key, two members (one seeing only part of the library), an
  administrator, and a guest invited into a Watch together group. Ratings in halves and their refusals,
  what can't be rated or seen, the average and the spread; reports (once each, not one's own, dismissed and
  made again) and their queue; deleting. Profiles: the lists and a background as each viewer may see them,
  Want to watch, finding members; a private profile (its lists refused, its reviews anonymous to everyone,
  the administrator on an item's page too, named only in the reports' queue), and a save without
  `Private` keeping it private; the guest's card, and every other route refused to the guest and to their
  token from another device. Pictures of their own: a JPEG sent as `text/html` kept as a JPEG; HTML, SVG,
  GIF, a broken JPEG, too many pixels and an empty body refused; over 9 MB refused, chunked too; a PNG
  with HTML after it served only as `image/png`, with `nosniff` and the sandboxing CSP; a path in the tag
  not found. Bodies over 64 KB answer `413 too-large`, chunked too, and nothing is logged as an error
  (before the fix, Jellyfin answered them 500); no token, About or review in the server's log. The
  settings, the request settings and every file were kept through the upgrade, restarts, the released
  0.4.0 again (which leaves the new files as they are) and 0.5.0 once more. A watched list comes from
  Jellyfin at most once a minute, so a play shows within a minute. Not checked: a large library's speed.

## Security

Everything needs a signed-in user, except the notice key (public by design: the rooms Worker
reads it without a token, and it's only the public half) and an invite's preview and opening it,
which anyone holding a link may call: on those two, wrong codes are limited to 10 a minute per address and 60
a minute in all (`429`, with `Retry-After`), and a real link always goes through; they answer
the same `invalid` for every kind of bad link. Behind a reverse proxy, Jellyfin's
`KnownProxies` must list it, or every visitor counts as the proxy's address. Manifests are written for clients
to read, so every signed-in user may read them; the manifest's own `requiresAdmin` says which
additions KasuVideo shows only to administrators. What a plugin implements, the settings and the
list of every pass are for administrators only. Never log a token, an invite code or a manifest's
content; only a code's SHA-256 is kept. Anything a regular user may call needs `[Authorize]`;
anything about the plugins themselves or the settings, `[Authorize(Policy =
Policies.RequiresElevation)]`; the three anonymous routes, `[AllowAnonymous]`. The notices'
private key never leaves the companion's folder; the rooms server's check, which sends a request
to an address it's given, is for administrators only.

**Subtitle requests** add Bazarr, whose key can change its settings: it is kept, checked and never
answered or logged as Sonarr's is (in the same file; another address never gets it; a check takes an
address and a key together or neither), and goes only in Bazarr's `X-API-KEY` header. Bazarr's own
messages (its 500s carry its providers' errors, its jobs' progress what they found) are never read,
logged or passed on: its statuses, the subtitles an episode has, and its search jobs' states and times
say what happened, and a job's name is only matched, never logged or kept. A search is sent once, on a
connection of its own; what came of it is only read.

**Series requests** talk to two other servers, with keys that can do harm. Sonarr's key has no limits:
whoever holds it can change or delete anything in that Sonarr. So it and TMDB's token are in a file that
only Jellyfin's user may read, outside the plugin's settings (Jellyfin hands those to administrators and
API keys, and takes them back changed); they go in a header, to their own address and nowhere else: no
redirect is followed, another address never gets the saved key, and a check takes an address and a key
together or neither. Nothing another server answered is passed on or logged. Its answers are read as
JSON only, 2 MB at most, unpacked, within 8 seconds (25 for an add), and every value is checked. The
address may be on the server's own network, where Sonarr usually is: only an administrator who is a
user (never an API key) sets it. Guests are refused by the guard and by the rules.

KasuVideo's penetration test of guest passes (its `docs/GUEST_PASSES.md`, "Penetration test
(G8)") attacked all of this on 10.11.11 and 12.1.0; its findings are fixed here. Two things it
recorded are Jellyfin's own, for every user, and outside a plugin's reach: video streams,
pictures, subtitles and attachments need no sign-in (anyone with an item's id can stream it),
and a session follows its device id.

## History

The companion was written inside KasuVideo's repository (`services/jellyfin-companion/`) and
moved here, without that history, before its first release.

## License

Copyright (C) 2026 WaterBlueNewWorld.

This program is free software: you can redistribute it and/or modify it under the terms of the
GNU Affero General Public License as published by the Free Software Foundation, version 3 of the
License only (`AGPL-3.0-only`). It is distributed in the hope that it will be useful, but
WITHOUT ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A
PARTICULAR PURPOSE. See [LICENSE](LICENSE) for the full text. Everything in this repository is
under it, `image.png` included.

It is built against Jellyfin's packages (`GPL-3.0-only`); section 13 of both licenses allows the
combination.

The AGPL asks that everyone who uses a modified version over a network can get its source. The
companion answers on the network, so `Info` says where its source is (`Source`, from
`CompanionController.SourceUrl`): if you run a modified version, point it at your modified
source.
