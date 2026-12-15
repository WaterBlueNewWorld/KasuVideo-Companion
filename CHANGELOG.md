# Changelog

The KasuVideo Companion's releases (tags `v<version>`). The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/). The section for a version becomes its
GitHub release notes; Jellyfin's plugin catalog shows `changelog` in `build.yaml`.

## [Unreleased]

## [0.5.0] - 2026-12-14

### Added
- **Ratings and reviews** of movies, series and seasons, kept on this server alone (`reviews.json`):
  nothing reaches Jellyfin's item metadata or any other service. Members rate what they can see from 0
  to 5 stars in halves, with a review of 50 to 700 characters if they like, one each per item, changed or
  deleted when they like; everyone sees the average, how many gave each number of stars and the reviews,
  newest first. Members report someone else's review (spoilers, offensive, spam, other) once each;
  administrators read the reports, dismiss them or delete the review, and delete anyone's. The reviews of
  a member who keeps their profile private are anonymous to everyone else. Routes under
  `/KasuVideo/Reviews`; the `reviews` capability. Guests and API keys can't.
- **Profiles.** Each member's watched movies and series, the series they're watching, what they want to
  watch, their reviews and favourites, an About me and a background: a movie's or series' backdrop, or a
  picture of their own (a JPEG, PNG or WebP of up to 9 MB, told by its bytes, served only as what it is).
  Members see each other's, of what they can see themselves, and may keep their lists private. Members are
  found by name. A guest sees only a member's card (name, picture, series watched, reviews written), the one
  route of these the guard lets them reach. Kept in `profiles.json` and `profile-backgrounds/`; routes
  under `/KasuVideo/Profiles`; the `profiles` capability.

### Security
- A rating, a report and a profile take a body of 64 KB at most (`413 too-large`), and a review or an About me sent far
  over its longest is refused before it is cleaned, so a body of empty lines can't take the server's memory.
- A profile saved without `Private` keeps it as it was: an app that doesn't send it can't make a private
  member's lists public and their reviews signed again.
- Guests' requests for a member's card are counted like everyone's (60 a minute).

## [0.4.0] - 2026-12-11

### Added
- **Subtitle requests through Bazarr**, off until an administrator sets them up (Bazarr's address and
  key, beside Sonarr's; TMDB isn't needed) and turns them on. Members ask for subtitles in a language
  Bazarr has enabled (forced, or for the deaf and hard of hearing, if they like) for a series, a season or
  an episode they can see; its episodes are those they can see that Sonarr has. One open request per
  person, item and language; five waiting each, unless an administrator says otherwise
  (`MaxPendingSubtitles`, 1 to 50); ten a minute. An administrator approves, declines with a reason, or
  retries what wasn't found; an administrator's own is approved at once. In the background, one request
  and one episode at a time: subtitles Bazarr has already, as asked for (a file, or a track inside the
  video), count as found without a search; otherwise Bazarr searches its providers, and the companion
  follows the search Bazarr 1.6 queues (the episode and Bazarr's jobs, every three seconds, two minutes
  at most each; an older Bazarr's answer says what came of it). Jellyfin refreshes each episode found so
  its new subtitles show. A request ends `done`, `partly`, `nothing` or
  `failed`; why it failed is for administrators only. A restart picks up where it stopped. Routes under
  `/KasuVideo/Subtitles` (and `/KasuVideo/Subtitles/Admin`); the settings with series requests'
  (`BazarrUrl`, `HasBazarrKey`, `SubtitlesEnabled`, `MaxPendingSubtitles`, `POST Check/Bazarr`,
  `DELETE Settings/Keys/Bazarr`); kept in `subtitle-requests.json`; the `subtitleRequests` capability.
- New refusals: `unknown-language` (400), `no-episodes` (422), `bazarr-unavailable` (424).

### Fixed
- An answer said to be JSON with nothing in it (as Bazarr 1.6's `204`s are, and as Sonarr may give) is
  taken for what its status says, no longer for no answer at all.

### Security
- Bazarr's key is kept as Sonarr's is: in the companion's own settings file, never answered or logged,
  never sent to another address (a new address needs it given again), forgotten on its own
  (`DELETE /KasuVideo/Requests/Settings/Keys/Bazarr`) and on uninstalling. Bazarr's and Sonarr's own
  messages never reach members, and Bazarr's jobs' names are only matched, never logged; a search is sent
  once, and never again by itself when its answer is lost or while it is followed.
- Guests and API keys can't use subtitle requests.

## [0.3.0] - 2026-12-03

### Added
- **Playback settings for everyone**, which KasuVideo applies on this server: how often it measures
  the connection while nothing plays, which machines are offered 10-bit and 4:2:2 H.264, and who is
  offered picture in picture (everyone but guests, never in Watch together, or nobody). Any
  signed-in user reads them in `Info` (`Playback`); administrators change them with the other
  settings or alone (`POST /KasuVideo/Companion/Settings/Playback`). The `playbackSettings`
  capability.
- **Series requests**, off until an administrator sets them up (Sonarr's address and key, TMDB's
  read token). Members search TMDB or look at what is trending, pick seasons as the server's Sonarr
  numbers them, and ask; five pending requests each, unless an administrator says otherwise. An
  administrator approves with a quality profile, a root folder and a kind; the companion adds the
  series to Sonarr with those seasons and nothing else, and has it look for them. Routes under
  `/KasuVideo/Requests`; the `seriesRequests` capability. One's own requests and the queue name
  each series in the reader's language (`?language=`), where TMDB answers in time. An approval or a
  retry names a quality profile and a root folder Sonarr offers, or is refused. A title's seasons
  say how many episodes each has (Sonarr's count by default; TMDB's, or only where the two agree, as
  an administrator chooses) and how far other people's requests got with it, never whose; a season
  on its way for someone else can't be asked for again.
- **Reports of problems with series**, on and off with series requests: members report missing
  episodes, the quality, the language, the wrong series or something else about a series, a season
  or an episode they can see; the same problem is one report with everyone in it; one open report each per item, whose note they can
  change; no limit on how many are open.
  Administrators read what Sonarr has of it and fix with one press: search, add a season Sonarr
  doesn't look for, or replace an episode's file; then resolve or dismiss, with an answer. Episodes
  Sonarr doesn't look for are left alone unless the administrator says to look for them too. Routes
  under `/KasuVideo/Requests/Reports`; kept in `series-reports.json`.
- **What becomes of a send is found out, never guessed:** an add that a crash, a full disk or a
  lost answer cut off is asked about, and no series is added twice. A series that was in Sonarr
  before is an administrator's to decide on.
- **A request is completed** when Sonarr has every aired episode of its seasons, none is to come,
  and a library has them. A member is told of the libraries only what they can see.
- **Parental control:** accounts under it find, in lists and by id, only series that TMDB doesn't
  mark as adult or softcore and whose US rating is within their limit.

### Security
- Sonarr's key (it can do anything to that Sonarr) and TMDB's token are in a file of their own that
  only the server's user may read, not in the plugin's settings, which Jellyfin hands to
  administrators and API keys and takes back changed. No answer or log holds them; another address
  never gets the saved key; a redirect is never followed; uninstalling deletes them.
- Guests and API keys (which are no user) can't use series requests.

## [0.2.0] - 2026-11-26

### Added
- **Settings** for KasuVideo's Watch together rooms and guest passes, changed by administrators
  from KasuVideo's own page for the companion: `GET`/`POST /KasuVideo/Companion/Settings`, with
  each number's range. `GET /KasuVideo/Companion/RoomSettings` tells any signed-in user (and
  KasuVideo's rooms Worker) how many people and guests a room takes.
- **Guest passes**, off by default: a room's owner (one an administrator listed) invites someone
  with no account on the server; opening the link makes them a hidden account named after their
  nickname with `-G`, which can't sign in with a password and only watches the invite's
  libraries, joining Watch together groups without starting them. The pass ends at its owner's or
  an administrator's word, at its end, after its guest is away too long, or when passes are
  turned off, and the account goes with it. Routes under `/KasuVideo/Guests`; a "Guest passes"
  scheduled task; uninstalling ends every pass.
- **A guest's token is confined on the server**, whatever app holds it: every API call passes
  a guard, and a guest only reaches their own session, their room's Watch together group (join,
  ready, leave; never control it or start one), and what that room has queued (with an
  episode's season and series). Browsing, search, other users and groups, writes and other
  plugins answer 403. The pass follows the room when its owner starts a new group.
- **A guest can leave:** `DELETE /KasuVideo/Guests/Me` ends their own pass at once and deletes
  their account (only a guest whose pass lives, and only their own).
- **A "Leftover guest accounts" scheduled task**, every hour and at startup, deletes guest
  accounts without a live pass (a crash, a failed delete, a pass that ran out), besides the
  five-minute "Guest passes" task. An account is never reused for another pass, and neither task
  sweeps while a link is being opened.
- **The rooms server hears at once when a pass ends**, so the guest leaves their room's chat
  and voice call then, not when their room ticket runs out (ten minutes at most): a signed
  notice to `POST {RoomsServerUrl}/notices`, from every end of a pass that had a guest (the
  server's stop included). A new setting, `RoomsServerUrl`; the public key at `GET
  /KasuVideo/Companion/NoticeKey` (anyone); `POST /KasuVideo/Companion/RoomsServer/Check`
  (administrators) sends a test notice; the `endNotices` capability.
- `Info` answers `Capabilities`, what this version can do.
- Tests (xUnit, `tests/`), run by CI.

### Security
From KasuVideo's penetration test of guest passes (its `docs/GUEST_PASSES.md`, "Penetration test
(G8)"):
- The guard checks every argument that names an item, a media source, a session, a device or a
  play session, not only the route's item: trickplay through a queued item no longer shows
  another's frames, and a guest can't touch another member's session or end their transcode.
- A guest's token works only from the device its pass was opened on; a device id another user
  holds is refused at opening.
- Every pass ends when the server stops (a restart, an update, the companion disabled), so a
  guest is never left with a token and no guard.
- A guest is known by their provider too, not only by their pass; an unreadable pass file is set
  aside instead of stopping every request on the server.
- The group tracker notes only what Jellyfin did (it answers a refused join or queue 204 too),
  and only items the requester may see; it remembers 1,000 groups at most. A guest's group list
  goes out trimmed or not at all: an answer of another shape is refused.
- A guest never holds their room: SyncPlay's "ignore wait" is set for them when they join, and
  their stalls are limited to 12 a minute.
- Only wrong codes are rate-limited, and a refusal says when to try again (`Retry-After`): a
  flood no longer locks real links out. A wrong code no longer writes the pass file.
- An inviter taken off the list ends their guests' passes at once. A preview names only an
  inviter who may still invite. Device names and versions are cleaned and cut to 64
  characters. Ending someone else's pass answers as for an unknown one (`404`).
- A guest may no longer list an item's images (server paths) or ask for a bitrate test over
  2 MiB; `/System/Ping` is allowed (the allow-list named its routes, not its action).
- A new guest account is made under a random name and named after the nickname once its policy
  is the guest's.

## [0.1.1] - 2026-11-25

### Changed
- The README discloses the AI tools used to make the companion, as Jellyfin's LLM/AI
  Development Policy asks of projects around Jellyfin.
- The plugin itself is unchanged.

## [0.1.0] - 2026-11-25

### Added
- `GET /KasuVideo/Companion/Info` (any signed-in user): the companion's name, version, contract
  (1) and where its source code is.
- `GET /KasuVideo/Companion/Manifests` (any signed-in user): the KasuVideo manifest of every
  active plugin (its `*.kasuvideo.json` page), read from the plugin's own resources.
- `GET /KasuVideo/Companion/Implementations` (administrators): for every plugin, the Jellyfin
  interfaces its classes implement and the API routes its controllers add. In an assembly
  several plugins share (Jellyfin's bundled ones), only the classes under the plugin's own
  namespace count.
- Built for Jellyfin 10.11 (.NET 9); checked on 10.11.11 and 12.1.0.
- Licensed under the GNU Affero General Public License v3.0 only.
