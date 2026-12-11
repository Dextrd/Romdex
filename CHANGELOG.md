# Changelog

What changed in each release of Romdex. Versions follow [semantic versioning](https://semver.org).

## Unreleased

### New

- A catalogue of games, the first stage of [moving the catalogue off DATs](docs/plans/catalogue.md): a new catalogue
  plugin type, and an IGDB plugin with your own Twitch app, asked live. Romdex keeps only the games something of yours
  points to, with their releases by region and their other names, and looks them up again every 30 days. It sits beside
  the DATs for now and changes nothing about what's owned. The DAT plugins are shown as Verifiers, as they'll only say
  whether a file is a good dump.
- Each file in the library is linked to its game in the catalogue by its name, on its platform, after each scan. The
  DATs and Hasheous check each link by the file's hashes: confirmed, contradicted, or unchecked for a file nothing knows,
  which is still linked. Review → Games lists files with no game, with suggestions, and files whose hashes disagree;
  link one by searching the catalogue, and Romdex never changes it.
- Files are linked to a region of their game: their name's, or their DAT's where the name has none. Only where the
  name finds no game does the DAT say which it is. A file whose region nothing says waits in Review, where you can link
  it with its region or with none. Hashes that say another region flag the link. Each DAT title is linked to its game,
  and a game's regions are the catalogue's and the DATs' combined.
- Review has three tabs. **Matching** is files with no game, or whose hashes say another
  game or region, with the files you deferred or hid. **File problems** is one list of files that failed
  verification, are no longer verified, are missing files, or can't be read. **Couldn't fetch** is as before. Files
  are no longer matched to a dump by hand: approving or keeping one defers it, still linked to its game.
- The Scan menu has Melodex's ways to scan: **Scan for changes**, **Match unmatched files again** and **Match
  everything again…**, then **Update the verifiers** (new DATs) and **Update the catalogue** (every kept game looked up
  again, as each is every 30 days anyway). A scan is one task, as Melodex's is: it reads and hashes the files, checks
  them against the verifiers, then matches their games. Tasks are named for what they do: **Library scan**, **Matching
  games**, **Updating the verifiers**, **Updating the catalogue**.
- Review's Matching tab looks like Melodex's: each file beside its one most likely game, with its cover and how sure
  Romdex is, as a percentage. Accepting it, or a game found by searching the catalogue (one entry a game, with its
  cover), asks which region it is: the one the file's name says first, then where the game came out, then any other
  region, or none.
- Matching is one list, as Melodex's is: files with no game, and files whose hashes say they're another game, whose
  suggestion is then the game the hashes say. Under each file, a line in red says why it's there, such as *Its name
  doesn't say its region, and no verifier knows it* or *Matched as X, but its hashes say it's Y*.
- A name that finds no game named so is searched for again as the catalogue may write it: in the other English
  spelling, either way (*Sonic Colours* finds *Sonic Colors*), with its numbers the other way (*7* as *VII*), and with
  each two words side by side as one (*Club House Games* finds *Clubhouse Games*). What only those find is suggested at
  a lower percentage, never matched by itself, and so is a game whose name differs only by its spaces. *Nothing was
  found* says each way it was searched for.
- IGDB is asked at most four times a second, and again a little later when it says it's busy. A scan or Match again
  whose matching stops before the end fails under Activity, saying why, rather than looking done.
- Review's File problems tab is two: **Unverified**, files of a known game whose copy no verifier knows (one named as a
  verified copy but with other contents, or one a new DAT dropped, among them), and **Corrupted**, files that can't be
  read and games missing some of their files. An unverified file can be **replaced** by a verified copy in its region,
  or **marked as verified**: its hashes then count as its game's everywhere, shown as *Verified by you*, and it's
  listed to undo.
- API: `GET /review/bad-dumps` and `GET /review/outdated` are gone for `GET /review/unverified`; `GET /review/games`
  lists both kinds in one, without `contradicted`, with a `reason` for each; `POST /review/files/{id}/verify` and
  `DELETE /review/verified/{sha1}` mark a copy as verified and take it back. `GET /review` has `unverified` in place
  of `badDumps` and `outdated`.
- Moving what was kept by DAT title onto the catalogue's games only runs on a library from before the catalogue: a
  fresh install never runs it.
- The Library is what you have as the catalogue sees it: **Platforms** (each opening its games) and **Games**, one
  for each platform, with its cover, the regions your copies are from, and whether a verifier vouches for one.
- Every game has a page on each platform it came out on, whether or not you have it: your copies and whether each is
  verified, its regions and release dates, and the verifiers' dumps of it, with Get for one you don't have. **Search**
  asks the catalogue live, on one platform or any, and marks what you have. Review and Activity link to games' pages.
- Catalogue plugins can give each game's cover (catalogue contract 1.1), and IGDB does. Where the catalogue has none,
  a metadata plugin's is used. Games kept before this are looked up again for theirs.
- API: `GET /catalogue/games/{id}/platforms/{platform}` and `GET /editions/{id}` give a game's page;
  `GET /catalogue/games/{id}/cover` a catalogue game's cover; `GET /catalogue/platforms` the platforms it has.
  Searching the catalogue says which platforms you have each game on.
- API: `GET /review/set-aside` is now `GET /review/deferred` and `GET /review/hidden`.
- A catalogue plugin is now needed: setup asks for one first, and the Library, Search and Review say so while none is
  on. The DAT folder and Redump are optional verifiers; setup's Games step is the library folder and your regions.
- On a game's page you can star and rate it, put it on your wishlist in a region or any, and ignore it; with what it's
  about, its reviews and its screenshots. Stars and ratings are for the game on every platform, or, with the new
  setting in Settings → Appearance, for each platform separately. The Library's Games can show only those you starred,
  and each has a dot for how well your copies fit your regions.
- Region preferences and filing are kept by platform, shared by all its DATs, on each platform's page.
- Upgrading moves what was kept by DAT title onto the catalogue's games once, after the library is first identified:
  wishlists, ignores, stars and ratings, files matched to a dump by hand, and each DAT's region preferences and filing.
  What it couldn't find, and where two became one, is listed on the Tools page.
- API: `PUT /catalogue/games/{id}/platforms/{platform}/mark`, `POST` and `DELETE …/ignore` and `GET …/about`;
  `GET` and `PUT /marks/settings`; `GET`, `PUT` and `DELETE /platforms/{key}/preferences`; `GET` and `PUT
  /platforms/{key}/filing` and `GET /platforms/{key}/filing/formats`; `GET /catalogue/migration`. The wishlist takes a
  catalogue game, platform and region, and `DELETE /wishlist/{id}` an edition's ID. `GET /library/editions`
  takes `starred`.
- Getting a game asks the retrievers for it by its name on a platform, as the catalogue names it (retrieval contract
  1.1), with the regions it came out in and the formats the platform takes. Their offers are tried in the order of the
  platform's region tiers, by the region each says or its name does, then whether its source vouches for it, then the
  platform's formats. Get is on every game's page, for the regions you want or one you pick, and on the wishlist.
- What arrives for a game is filed when a verifier knows it, under the DAT's name, as before. One no verifier knows is
  filed when its name says it's the game and it's in a format the platform takes: named as the catalogue names the
  game, with its own name's tags such as its region, and linked to the game. Another game, or a format the platform
  doesn't take, is turned away and the next offer is tried.
- Formats per platform: PS3 (disc image, game folder, PKG with its licence), PS Vita (NoNpDrm folder, VPK), Switch
  (NSP, NSZ, XCI, XCZ) and Wii U (WUA, loadiine folder, WUD/WUX); every other platform's are what its DATs list. A game
  that's a folder is placed in the library whole.
- **Verified dumps only**, on each platform's region tiers (off by default): only copies a verifier vouches for are
  fetched and filed. One that isn't waits under Review → Couldn't fetch, to accept anyway.
- A copy no DAT knows plays in the browser, or opens in the connected app, from its game's page.
- API: `POST /editions/{id}/get` and `POST /editions/{id}/offers`; `POST /catalogue/games/{id}/platforms/{platform}/get`.
  Requests and arrivals say the game and platform they're for (`edition`), and an arrival filed by its name where it
  went (`filed`). `GET /play/{id}` takes a library file's ID. Hold reasons `Unverified` and `WrongFormat`. The igir
  worker has `POST /v1/place`.
- A DAT's titles, its own grouping of a game's dumps, are no longer shown anywhere: games are the catalogue's, on each
  platform. Each title is still worked out when the DAT is imported, from its parent/clone data, then Retool's clone
  lists, then Romdex's reading of the names, and linked to its game by name, so the verifiers can check your copies.
- The DAT update is now **Updating the verifiers**, scheduled as **Update the verifiers**.
- A platform's page lists its BIOS and firmware files, from its DATs, and the one its player in the browser needs.
- A game's cover still being looked up from a metadata plugin now appears once it's found, rather than staying blank.
- A game's page looks as it did before the catalogue: what's known of the game below its cover, its age rating, its
  description shortened until shown in full, reviewers' logos, screenshots that open bigger, the platform switcher, and
  **More of** its series, of the games Romdex keeps. Where a game's own DAT entries don't say what to look it up by,
  such as its Wikipedia article, its other platforms' do.
- One **Roms** section on a game's page in place of Your copies, Regions and Verified copies: each region the catalogue
  says it came out in, a verifier's dump taking the place of each region it's of, the latest revision of each listed
  and the rest under **Show more**, and what you have first, as **Owned**. **Get** on each gets that one: a dump by its
  name, then by the game's name in its regions; a region no dump is of, in that region alone.
- **More of** a game's series lists every game of it the catalogue has, not only those Romdex keeps: the names
  Wikipedia gives are looked for in the catalogue the first time a page lists them, word for word, and kept only as
  tiles (name, cover, platforms, first release), looked for again every 30 days. Wikipedia needs neither a verifier
  nor Hasheous to find a game's article.
- A file whose name says no region, and that no verifier knows, is linked to its game in the region it came out in,
  where the catalogue has it come out in only one on the platform; otherwise it waits in Review as before.
- Without a verifier on, nothing is said to be verified or not: no Verified or Unverified on games and their copies,
  no Unverified tab in Review, and none counted as waiting there; no verified counts on platforms, and no **Verified
  dumps only**, which is ignored until a verifier is on. Removing the last verifier no longer says Romdex
  can't tell what your files are: the catalogue still matches them.
- API: the library's pages of games, a game's page and Review's summary have `verifiers`.
- Each platform's formats, storage and BIOS files are built in rather than read from its verifiers' DATs: the
  extensions of its games, the most wanted first, whether they're discs (kept as a CHD, or an RVZ for the GameCube
  and Wii), and the names of its BIOS and firmware files. A file whose extension only one platform's games have, such
  as `.gba`, is that platform's wherever it is, and says its folder's; a file named as a BIOS is never taken for a game.
- The BIOS a game plays with in the browser is found by its checksum among all the library's files, whatever it's
  called, without a verifier. A platform's page lists the BIOS files emulators look for there, and which the library
  has; the API's `GET /platforms/{key}/bios` has `named`.
- Metadata plugins no longer need a verifier. A game no verifier knows is looked up by the checksums of the library's
  own copies of it, as a dump would be, for its cover, its links and what it's about, and again when another copy
  arrives; a game you don't have gets libretro's box by the catalogue's name, spelled as No-Intro and Redump spell
  names in each of its regions. A game's page looks it up too, and **Look up missing covers** includes these games.
- A Virtual Console dump, such as a DS game's *(Wii U Virtual Console)* one, is listed and linked on the platform it
  came out on rather than the one it was made for: on its game's page there, with your copy, and fetched for it there.
  So are those of the Wii's and the 3DS's Virtual Console and of Nintendo Switch Online.
- Formatting the library moves the games no verifier knows too, each linked to its game by its name: to its
  platform's folder, named as one that arrives by its name is. A disc's loose files no verifier knows stay where they are.
- Metadata plugins can find a game by its name on its platform (metadata contract 1.1), for a game no checksum finds.
  TheGamesDB and ScreenScraper do, matching the platform against their own lists of platforms and taking only a game
  of exactly one of its names, the one out that year where there are several.
- API: a game's page has `roms` and `have`; `GameInfo` has `inSeries`; `POST …/get` takes `only`, for a region alone.
  A request for a dump looks for it by the game's name in its regions when it isn't found by its own.

- Review's tabs each have Melodex's bar: a filter, a sort, and buttons at the right that act on every file listed
  (**Accept all**, **Defer all**, **Hide all**, **Replace all**). Matching's Deferred and Hidden lists open and close,
  as Melodex's set-aside lists do, and a deferred file can be hidden instead, or a hidden one deferred.
- The Library's Platforms, Games and Wishlist tabs have Melodex's browse bar: the grid or list toggle, then a filter
  (which drops below on a narrow screen), the starred filter and the sort. Platforms can now be filtered.
- A game's page: only the main button has its name (**Play**, or **Get** for a game you don't have, now the primary
  one); the rest are icons. The stars are at the right. Reviews graded with letters, such as *B+*, are coloured as
  scores are, and the Roms heading counts only the roms listed. A wish is for the whole game: the region list beside
  Wishlist is gone, and Get fetches the region your preferences put first.

- A game's page: the Roms each say **Owned** or **Missing**, with how good your copy is beside it, and **Play** or
  **Get** below, named, with the rest as icons. Wanted, fallback and preferred are beside the region. The best of your
  copies is said beside **Owned** at the top too, as **Verified**, **Unverified** or **Bad dump**, drawn by its border.
  What the page finds rises in as it comes, the Roms' details and **Show more** slide open, and **Show more** is centred.
- The dots in the Library say how good the best of your copies is, not their regions: green verified, yellow
  unverified, red a bad dump.
- IGDB's screenshots of a game are on its page (catalogue contract 1.2), with or without a metadata plugin on.
- A reviewer's several scores, such as a magazine's four reviewers', are shown as their average, and reviews from
  several years as the one nearest the game's release on the platform. Review tiles are smaller, and a reviewer whose
  logo won't load shows its letters rather than a blank.
- Wishes made for one region are for the whole game now.
- A Game Boy Advance or DS dump tagged plain *(Virtual Console)* is the Wii U's, as is one tagged with a list, such as
  *(Virtual Console, Switch Online)*, by its first.

- A game's page: Reviews and Screenshots open
  and close. A reviewer's whole name shows when pointed at; screenshots are no longer each labelled *Screenshot*. Each
  of the Roms has its Owned or Missing badge and a status dot by its name, and small buttons at its right, Play or Get
  outlined in the accent; Preferred is no longer shown. Owned and Missing badges have a border, so they're the size of
  the status badges.
- Fixed: a review score Wikipedia ends a line of with a comma, such as Game Informer's two for Super Mario 64, or
  GameSpot's tagged *(N64)*, is read as the others are; logos drawn without a size of their own, such as EGM's and
  Famitsu's, show.
- A game's page: its platforms are tabs at the top right, on the line of where you came from, green where you have it.
  A game on one platform has its one tab. Its description fills the room beside the cover and scrolls through itself
  slowly, pausing while it's pointed at or scrolled, in place of **Show more**; below, the full width, are its
  reviews, screenshots, Roms and series. What was listed under the cover (its releases, makers, genres and links) is
  left out for now.
- A game's page: Reviews and Screenshots say where they're from at the right of their titles while open, linked to the
  game's page there where Romdex has it; the description's scrollbar is the page's, a little way from the text, and
  its foot no longer fades once there's no more below.
- A game's page: the description starts with where it's from. Under it is when the game came out in a region you want,
  else the first release there is, and **More details…** opens all that's known of it in a dialog: its releases as a
  table of regions and dates, its makers, genres, credits and the rest, and its links as buttons.
- A game's Roms, and its Updates and DLC, are a table: region (with *Rev 1* and the like), languages, size and status,
  which is how good your copy is or a grey **Missing**, with **Play** or **Get** at the right. Opened, each has a line
  for its release and serial, where the library has it, its dump's name and each checksum, with a copy button on the
  line pointed at.
- A game's **More of** sections open and close as its others do, each with how many games it has.
- Several catalogue plugins can be on at once, as in Melodex: the first is the core catalogue, such as IGDB, and the
  ones after it fill in what it lacks, such as a game's updates and DLC and the serials of its releases, added to its
  games rather than as games of their own. A game is found in them by a serial the two share, else by its name on its
  platforms; an add-on two of them know is one add-on. The catalogue plugin contract is 1.3: releases have serials,
  games a version and files (names, sizes and checksums only), and a catalogue can list a game's add-ons and find a
  game by a serial.
- A **titledb** catalogue plugin, to go after IGDB: Switch games' title IDs, every version of their updates and their
  DLC, from blawar's titledb, read once a week and kept as a small index without keys.
- A **PlayStation Network** catalogue plugin: PS3, PS Vita and PSP games' title IDs, DLC and updates from
  NoPayStation's lists, and PS3 updates from Sony's update server, trusting Sony's root certificate for it alone.
  Disc games are found by the serials the verifiers' DATs give their dumps, now kept for each game after matching,
  and a game can be several of another catalogue's, one for each region.
- A **Nintendo 3DS titles** catalogue plugin: 3DS games' title IDs and product codes from 3dsdb and hax0kartik's eShop
  lists, and each game's latest update and DLC, with sizes and checksums, from the title metadata on Nintendo's CDN.
- An **Xbox Unity** catalogue plugin: Xbox 360 games' title IDs and every version of their title updates, with sizes
  and checksums, found by the serials the verifiers' DATs give their discs.
- A game's page lists its **Updates** from those catalogues, newest first, with when each came out, its size and
  checksums, and which you have. Your update and DLC files are linked to the update or DLC they are, by the title ID
  and version in their names or by their checksums, rather than counted as copies of the game; they aren't games of
  their own in the Library, nor listed as unverified in Review. **Get** on an update asks retrievers for it by its
  title ID and version (retrieval contract 1.2), and passes over an offer whose name doesn't say both.
- Its **DLC** too, from IGDB (which now lists each game's DLC, expansions and packs) and the catalogues after it, each
  owned or not on its own without counting towards the game. One IGDB has an entry for has a page of its own, and is
  in the Library; its page links back to its game. **Get everything** gets the game, its latest update and every DLC
  you don't have.
- A game kept before then, or before a catalogue was added, is filled in with its updates and DLC when its page is
  opened, with the serials the verifiers' DATs give its discs, which find a PS3 disc's updates. A DLC that names no
  platforms is on its game's. A game Romdex doesn't keep lists its updates and DLC from every catalogue live, without
  keeping anything.
- Mods are in a **Mods** section of their own, below DLC, shown only when **Show mods** is ticked under Settings →
  Appearance. They aren't part of **Get everything**.
- **Get** on an update or DLC of a game Romdex doesn't keep yet keeps the game and gets it. Mods have no **Get**, as
  many change the game's own files rather than sit beside them.
- Roms, Updates and DLC all count as **· owned of all**, and their statuses are badges, as the Roms' are.
- Each rom's details end with who lists it: "Listed by IGDB, verified by No-Intro."; updates and DLC say the same.
- A DLC two catalogues list under different names, as IGDB's "Apotos & Shamar Adventure Pack" and NoPayStation's with
  the game's name in front, is one row, listed by both, with the size the second gives; so is one a catalogue lists
  once for each region.
- **Get** on a DLC listed for several regions asks which region's you want. Open, the Updates, DLC and Mods sections
  have a region switch at the top right, as the Library's grid and list one, showing only that region's and those for
  every region. What you choose is kept, as which sections are open is, for every game that has that region.
- A fetch that failed before anything arrived, as when a retriever's qBittorrent was down or a torrent was removed from
  it, no longer turns the offer away for good: the request that tried it goes on to the next, and **Look again** (or
  the scheduled retry) tries it again. Before, its game said "Everything offered was turned away before." until
  another retriever offered something.
- A Minerva Archive retriever, in a repository of its own (`dextrd/romdex-retriever-minerva`): it finds a game's
  dumps in Minerva's No-Intro and Redump collections by the DAT's names, and downloads just the dump's file from the
  collection's torrent with your qBittorrent. It's among the templates under **Add**.
- The Internet Archive retriever can look inside the torrents uploaded to your items too, and download what's only in
  them with your qBittorrent; or download everything through archive.org's own torrent of each item. Both are off
  until you turn them on in its settings.
- The retrievers are built on two Python libraries of their own, `romdex-retriever-kit` for the contract and
  `romdex-retriever-qbit-kit` for qBittorrent, which [Writing a retriever](docs/guide/writing-a-retriever-plugin.md)
  points to for anyone writing one.

### Removed

- The pages of DAT titles and systems, the Library's and Review's views from before the catalogue, and linking a file to
  a dump by hand. Ignoring a DAT title, choosing its preferred dump, wishing for a system's missing games, and the
  igir-style report of a system go with them.
- API: `/systems/…`, `/titles/…`, `GET /catalogue/search`, `GET /library/missing`, `GET /library/unknown`,
  `GET /review/matching`, `/review/links`, `GET /review/set-aside`, and filing and format preview by DAT system. Use
  `GET /platforms/{key}/bios`, `GET /review/arrivals/unmatched` (held arrivals that match nothing),
  `POST /covers/status` and `POST /verifiers/update` (was `POST /catalogue/refresh`). Requests, arrivals, the wishlist
  and marks are by game on a platform only: a request or arrival started for a DAT title moves to its game, and a
  request for a title linked to no game is dropped.

## [0.1.0] - 2026-11-18

The first release. Romdex knows what every file in your game library is, by its hash against the No-Intro and Redump
DATs, and what's missing after your 1G1R preferences. It brings new dumps in from a folder or your dumping tools,
files them with igir, plays games in the browser with EmulatorJS, and opens them in RomM. It installs from one
compose file: see [installing](docs/guide/installing.md).

### New

- Romdex's shell, from Melodex: household accounts, API keys and webhooks, background tasks, the activity log, and
  the `/api/v1` API with its reference at `/api/docs`.
- Plugins: index, retrieval and connector contracts, and the built-in DAT folder catalogue, which reads No-Intro and
  Redump DATs, zipped or not.
- The web app: first-run setup, Activity, and Settings.
- The catalogue: DATs imported by system and grouped into titles, updated daily, with IDs that survive a new DAT
  version. The Redump plugin fetches Redump's DATs and BIOS DATs, and a libretro DATs plugin fetches No-Intro's, as
  libretro keeps them. Where catalogues have DATs of the same system, the newest wins, and the DAT folder reads
  clrmamepro DATs as well as Logiqx ones. Updates and DLC join their game's page, under Updates and DLC beside its ROMs, and
  don't count towards owning it.
- The library: every file hashed once (CRC32, MD5 and SHA-1, with and without a header), inside zips, 7z and CHDs, and
  matched against the catalogue.
- The Library, with Systems and Games views, a system's games, a game's dumps, and Review: what's verified, partial
  and bad. The API also has what's missing after 1G1R preferences, ignoring and choosing a dump, and an igir-shaped
  report per system (`/systems/{id}/report.csv`).
- Search: every game the DATs list, in the library or not, by system and by whether you have it. A game on several
  systems is one result, owned if you have it on any, and its page lists each system's version. Names count as the
  same whatever their punctuation, and titles with the same IGDB ID from a metadata plugin are one game too.
- Search is one long list, however many games it finds, drawing and fetching only what's near the screen. A game named
  just what you searched for comes first, then the most widely released: the DATs don't say how well known a game is,
  so the regions it came out in, on each system, stand in for it.
- Games are named as they're written, "The Legend of Zelda: Majora's Mask" rather than the DATs' "Legend of Zelda,
  The - Majora's Mask", and lists still put it with the Ls.
- Switching a game's page to another system keeps what's the same, such as what it's about, until that version's
  details are in, and the cover until the new one has loaded. The other systems' versions are fetched while you look,
  so switching is usually instant. Its rows that scroll sideways are Melodex's: round arrows float over each end only
  while there's more that way, and the "More of" rows put the most widely released games first, as Search does.
- Grid and list layouts for the Library's games, a system's and Search, with tiles coloured for owned and missing,
  and short system names, such as PS2 and GC, in lists.
- A game's page has what it is, from a new Wikipedia plugin and Hasheous: what it's about, its release dates, who
  made it, its genres and credits, review scores with the reviewers' logos, its age rating, and links to IGDB and
  other sites. A new libretro thumbnails plugin adds its title screen and a screenshot. New TheGamesDB and
  ScreenScraper plugins look games up with your own API key or developer ID, for covers, details, ratings and
  screenshots. What's found shows as it comes in, plugins are asked all at once, and reviews, screenshots and the
  other games of its series (from Wikidata, on any system the catalogue has them) are rows that scroll sideways. A
  switch at the top moves between the game's systems, green where you have a copy, and reviews show only the scores
  given for the system you're on. Its dumps open to show their
  files and checksums, and show where they came out and in what languages at a glance.
- Settings → Appearance chooses whose age ratings games' pages show: ESRB's, PEGI's, USK's, CERO's or ACB's, or
  by the browser's language.
- Retool's clone lists, fetched with Redump's DATs or read from the DAT folder, make one title of a game released
  under other names, such as Crash Twinsanity and Crash Bandicoot 5.
- The retrieval contract gains search and fetch, as Melodex's has, for retrievers that bring dumps in.
- `tools/compare-igir.py`, to check Romdex's report against igir's.
- Downloads: dumps arrive through retrievers, are identified by hash and filed in the library, and whatever can't be
  verified waits on the new Downloads page to be accepted, rejected or retried. They show on the Activity page too.
- The igir worker, the only thing that writes the library: it files each dump with igir, and makes and reads CHDs
  (chdman) and RVZs (DolphinTool). It's GPL, so it's a container of its own.
- Systems Romdex knows by name, in one list: the main Nintendo, Sega, Sony and Microsoft consoles and handhelds from the
  NES to the PlayStation 5 and Xbox Series X, Wii U, 3DS and Vita among them, and the NEC, SNK, Bandai, Atari, Coleco
  and 3DO systems. Each gets its short name in lists, whichever way No-Intro, Redump or libretro spell its DAT, and
  the storage formats that suit it: discs nothing plays from a CHD, such as the Xbox's, are kept as they come. Any
  other system with a DAT works as before.
- Redump's systems are ticked from a list, from the PlayStation to the PlayStation 5 and Xbox Series X; settings
  saved as typed codes still work.
- The library's layout, under Settings: system folders named as RomM, ES-DE and EmuDeck, Batocera, RetroDECK or MiSTer
  name them, or as the DATs are; a games folder, such as `roms`; and a BIOS folder, by system or all together.
  **Match my library** works it out from where your games are. Everything Downloads files follows it.
- Formatting the library: a preview of every game that would move to where the layout puts it, renamed as the DAT
  names it, then the moves, once confirmed, for the whole library or one system. Folders left empty, or with only
  `.DS_Store` or `Thumbs.db` in them, go; files that match nothing stay where they are.
- Each system's filing, on its page: its own layout or folder, the storage format (CHD and RVZ checked against the DAT
  before the original goes), and what to do with another dump of a game you have.
- **Get** on Search and on a game's page asks the plugins that search, and fetches what you choose.
- Review's **Send to Downloads** takes a file that matches nothing out of the library, to be identified again or rejected.
- Three retrievers, each in a repository of its own (`dextrd/romdex-retriever-<name>`) with its own releases and
  image, as Melodex 2.0's are: the inbox folder, which also searches; dumping tools, which takes finished dumps from
  disc rippers' and cartridge dumpers' output with their logs; and Prowlarr, which searches your torrent indexers and
  downloads just the game's files with your qBittorrent, with the same settings as Melodex's. The compose file is just
  Romdex: each retriever's README has the lines to add, and the guide's Plugins page lists them.
- The retrieval contract gains `list`, for plugins that hand over what arrived by themselves, and candidates gain notes.
- Guide pages: downloads and filing, and writing a retriever.
- Play in the browser: **Play** on a game's page opens it in EmulatorJS, a container of its own, through a link
  that's good for 12 hours. A disc of several files goes to it as one zip. A system's page lists the BIOS files its
  emulator looks for, each known by its checksum, and whether you have them. Every dump in a DAT of BIOS files, such as
  Redump's, counts as a BIOS, whether or not the DAT marks it as one.
- Players, a kind of plugin of their own (`player`): they play the games you have in the browser. EmulatorJS is one,
  built in, and set up from `Romdex__EmulatorUrl` the first time Romdex starts, as the compose file gives it; after
  that its address is its own setting. A player says which systems it plays and which BIOS files it takes, and
  writes the page that plays a game; Romdex still finds the game's files, picks the BIOS and signs the links, and
  passes the player's own files on at `/players/{id}/`. A game plays in the first player that plays its system.
- Plugins for titles and covers, a kind of their own (`metadata`, beside `index`, `retrieval` and `connector`): they
  look up the games you have by checksum, and only change how those are shown, never what exists. The Hasheous one
  finds covers and the names people know games by. The games you have are looked up ahead; any other, such as one in
  Search, the first time it's shown. Every game has a cover's place, in lists, Search and its page, that shimmers
  while its cover is looked up and shows a placeholder when there's none.
- Settings → Plugins and the plugins guide say what each kind of plugin does, and what's lost without one.
- The RomM connector: each dump filed is passed to RomM, which scans only that system, and **Open in RomM** shows on a
  game's page. Telling RomM runs beside the task queue, so a slow scan holds up nothing else.
- `tools/play-gate.py` and `tools/romm-gate.compose.yml`, to check playing and RomM on a gate install, with
  homebrew games. The gate's made-up DATs now carry real system names, so they map to emulators and RomM's folders.
- The top bar has **Scan**, with **Update the catalogue** in its menu, as Melodex has; the pages are in Melodex's
  order, and Search filters by owned, all and missing in the library's colours.
- Download events: `download.filed`, `download.needs_review` and `download.failed`, on `GET /events` and to webhooks,
  beside `task.completed` and `task.failed`.
- The [client guide](docs/client-guide.md), for apps that use Romdex's API, and an OpenAPI document in which every
  operation is named, described and grouped.
- Published images for amd64 and arm64 on the GitHub Container Registry: `romdex`, `romdex-igir-worker`,
  and `romdex-emulatorjs`.
