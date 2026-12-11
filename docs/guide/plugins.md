# Plugins

Everything Romdex knows about games, and everywhere games come from or go to, is a plugin. Set them up under
**Settings → Plugins**. **Test** on each says whether it's working.

There are six kinds, and each does one job:

| Kind | Its job | Without one |
| --- | --- | --- |
| [Catalogue](#catalogue) | Says what each game is, one entry each, asked live, such as from IGDB | Romdex can't tell what your games are: it needs one |
| [Verifiers](#verifiers) | Check your files by their hashes: whether each is a verified copy, and of the game and region its name says | Your games are still known by their names, but none is checked, and nothing is shown as verified or unverified |
| [Metadata](#metadata) | Covers, screenshots and what each game is: when it came out, who made it, its reviews | Games show as the catalogue has them, with its covers where it has them |
| [Retrievers](#retrievers) | Bring new games in | Nothing new comes in through Romdex |
| [Connected apps](#connected-apps) | Tell another app, such as RomM, when the library changes | Nothing else is told |
| [Players](#players) | Play the games you have, in the browser | Games don't play in the browser |

Only the catalogue decides what a game is. The verifiers say whether each file is a good copy of it; the others never
change either.

## Catalogue

A catalogue plugin says what each game is: one entry for each game, however many regions and platforms it has, with
where and when it came out, its other names, such as its Japanese title, and its cover. Romdex needs one: each file in
your library is linked to a game by its name, searched for in the catalogue on its platform, and Search asks it for
any game. Setup asks for one first.

Several can be on at once, in order, as in Melodex. The first is the **core catalogue**, such as IGDB: its games are
Romdex's games. The ones after it fill in what it lacks, such as a game's updates and DLC, or the serial a platform
gave each release. Each game of the core's is looked for in them by its ID there once it's known, else by a serial the
two share (a catalogue's, or one your verifiers' DATs give its dumps), else by its name or one of its other names, word for word, on its platforms, unless their serials say
they're two games of one name. What one knows is added to the game rather than making another: its ID there, the
serials and dates of regions the core catalogue doesn't have, and the game's add-ons. An add-on two catalogues know,
by its name and version, is one add-on too. If one of them isn't answering, the game keeps what it had from it until
it's next looked up. Catalogue plugins only read what's public about a game, such as names, IDs, versions, sizes,
dates and checksums: never keys, licences or links to download from.

- **IGDB** (built in, off until you add it) reads [IGDB](https://www.igdb.com). It needs a Twitch app of your own: any
  Twitch account with two-factor authentication on can register one, free, at
  [dev.twitch.tv/console](https://dev.twitch.tv/console): a Confidential client, with `https://localhost` as its redirect URL
  (it's never used) and any category. Give the plugin
  its client ID and client secret. Data from IGDB.com, for non-commercial use. Its screenshots of a game are shown on
  the game's page, after any a metadata plugin has, with or without one on.
- **titledb** (built in, off until you add it) fills in Switch games from [blawar's titledb](https://github.com/blawar/titledb),
  the list Switch tools share: each game's title ID, its update in every version with when each came out, and its DLC
  with their sizes. Put it after IGDB. It reads the eShop lists you choose (America, Europe and Japan to start with) once
  a week, up to 100 MB each, and keeps only a small index of names, IDs, dates and sizes: never the keys titledb also
  lists.
- **PlayStation Network** (built in, off until you add it) fills in PS3, PS Vita and PSP games: their title IDs, DLC
  and updates, from [NoPayStation](https://nopaystation.com)'s lists, read once a week, and each PS3 game's latest
  update, with its size and checksum, from Sony's own update server, asked as a game is looked up. PlayStation gives
  each region of a game a title ID of its own, so one game can be several, each with its add-ons. Disc games are found
  by the serials your verifiers' DATs give their dumps, such as Redump's `BLUS-30443`. Sony's server is signed by
  Sony's own root certificate, not one a browser trusts: the plugin trusts it for that server alone. It never reads a
  licence (NoPayStation's RAP and zRIF columns) or a link to download from.
- **Nintendo 3DS titles** (built in, off until you add it) fills in 3DS games: their title IDs and product codes from
  [3dsdb](https://3dsdb.com)'s list of cartridges and [hax0kartik's lists](https://hax0kartik.github.io/3dsdb/) of the
  eShop, read once a week, and each game's latest update and its DLC, with each content's size and SHA-256, from the
  title metadata Nintendo's CDN gives every 3DS, asked as a game is looked up. Updates are numbered as the 3DS numbers
  them, such as *v1072*, not as a game's maker does. Nintendo's CDN is only served over plain HTTP; turn **Ask
  Nintendo's CDN** off to leave it out. It never reads keys.
- **Xbox Unity** (built in, off until you add it) fills in Xbox 360 games: their title IDs and every version of their
  title updates, each with its size and SHA-1, from [Xbox Unity](https://xboxunity.net), the service Aurora and
  FreeStyle Dash use, asked as a game is looked up. A disc's serial gives its title ID, so `MS-2022` in Redump's DAT is
  Halo 3's `4D5307E6`. Each disc and region of a game has its own build of an update; Romdex shows each version once,
  with a file for each.

Romdex asks the catalogue live, as it needs to, and never copies the whole of it. It keeps only the games something of
yours points to, such as a file in your library or a wishlist entry, and looks each of those up again every 30 days,
and each time the library is identified, as a task under **Activity**. A game's cover is fetched the first time it's
shown, then kept. If IGDB is busy, what Romdex keeps stays as it is and the rest waits for next time. The Catalogue
section under **Settings → Plugins** says how many games Romdex keeps.

A platform of IGDB's is matched to Romdex's by its names, so IGDB's *Family Computer* and *Nintendo Entertainment
System* are both the NES.

How a file is linked to its game is under [Review → Matching](review.md#matching).

## Verifiers

Verifiers, also called index plugins, check your files. They're optional. Each reads No-Intro's or Redump's DATs, which
list every verified dump of a platform, and checks each file's hashes against them, to say:

- whether it's a verified copy, shown as **Verified** or **Unverified** on its game's page;
- whether it's the game and region its name says: the hashes confirm it, or contradict it, and a file they contradict
  waits under [Review → Matching](review.md#matching).

Only where a file's name can't say which game it is does a verifier's match link it to one. Otherwise they never decide
what a game is, and Romdex doesn't show their DATs or the names they give games. Where two have a DAT for the same
platform, the newest wins, by the date each was made, however each writes it; on the same date, the one first in order
wins. A headered and a headerless DAT of a platform count as the same.

Verifiers update on their own schedule, under [Scheduled tasks](configuration.md#scheduled-tasks), or now with
**Update** on each verifier; the update runs under **Activity**.

- **DAT folder** (built in, set up from the start) reads the No-Intro and Redump DATs in your DAT folder, `DATS_PATH`,
  as Logiqx XML or clrmamepro.
- **Redump** (built in, off until you turn it on) downloads Redump's DATs for the disc systems you tick, from the
  PlayStation to the PlayStation 5 and Xbox Series X, and their BIOS DATs, and checks for new ones every week. It also
  fetches [Retool's](https://github.com/unexpectedpanda/retool-clonelists-metadata) clone lists for them, unless you
  turn **Retool's clone lists** off.
- **libretro DATs** (built in, off until you add it) downloads No-Intro's DATs for the cartridge systems you tick, from
  the copies libretro keeps for RetroArch on GitHub, and checks for new ones every week. No-Intro doesn't let its own
  DATs be fetched automatically. libretro updates its copies every month or two, so they can trail DAT-o-MATIC's. A
  newer DAT from DAT-o-MATIC dropped into the DAT folder wins over it. libretro's copies leave out No-Intro's parent and
  clone links, so it also fetches Retool's clone lists for them, unless you turn **Retool's clone lists** off.

NES, Atari 7800 and Lynx ROMs come with a copier header in front of the game, and each tool writes its own. Romdex
checks them by what's past the header, whatever header they have, which takes a **headerless** DAT. A headered DAT
only matches ROMs with the very header it gives them, so the verifiers leave headered DATs out unless you turn
**Leave out headered DATs** off, and their health shows *degraded*, naming them, while one is left out or in use. Get
the headerless DAT in its place. libretro's DATs list each such game both ways, with its header and without; the
headerless entry is taken.

A clone list says which of a DAT's entries are one game under different names, such as a Japanese release with a name
of its own. Romdex groups each DAT's entries into games when the DAT is read: by the DAT's own parent and clone links
(No-Intro's parent/clone DATs have them), by a clone list where there is one, and otherwise by their names without
their tags. A group is then linked to its game in the catalogue, which is how a copy of a regional release is checked
against the right entries. Any **DAT folder** takes Retool's lists too: drop a list beside the DAT it's named for, such
as `Sony - PlayStation 2 (Redump).json`.

Retrievers are asked for a game by its name, and what arrives is filed under the DAT's name when a verifier knows it,
else under the catalogue's. See [Downloads and filing](downloads-and-filing.md).

## Metadata

Metadata plugins look up games by their checksums, for their covers and where else they're known, such as Wikipedia.
Then, by those, what each game is, for its page: what it's about, who made it, its reviews and screenshots. They're
asked about games in your library, and any other game shown, and only change how those are shown, never what a game
is or what you have. A game's cover is the catalogue's; a metadata plugin's is used where the catalogue has none.
Romdex asks them in order and puts together what each knows, the first to say each thing winning. One that fails is
passed over. Wikipedia finds a game's article by its IGDB name where Hasheous links none, and a game no plugin knows by
its checksums gets libretro's picture of its box as its cover, when libretro thumbnails is on. None of this needs a
verifier: a game a verifier knows is looked up by its dumps' checksums, and any other by the checksums of your own
copies of it, which are looked up again when you get another; a game you don't have is found at libretro by the
catalogue's name, in the way No-Intro and Redump spell names. Where checksums find nothing, TheGamesDB and
ScreenScraper look a game up by its name on its platform, and take only a game of exactly that name. Each scan that finds new games looks up their covers;
**Tools → Look up missing covers** does it for every game in the library without one.

- **Hasheous** (built in, off until you add it) looks games up at hasheous.org, for their names, covers, a short
  description (which Hasheous has written by AI, and says so), and links to IGDB, Wikipedia and other sites. See
  [Covers](playing-and-apps.md#covers).
- **Wikipedia** (built in, off until you add it) adds what Wikipedia and Wikidata know to a game's page: the opening
  of its article, when it came out in each region, its developer, publisher, genres, series and credits, the
  scores in its article's review box, its age ratings, and the other games of its series, on any platform. It finds a
  game's article through Wikidata by the catalogue's IGDB name for it, or by the article Hasheous links it to, so it
  needs neither a verifier nor Hasheous. The games of a series are looked for in the catalogue by their names the
  first time a page lists them, and kept as tiles: a game isn't kept until you open it, star it or have it.
- **libretro thumbnails** (built in, off until you add it) adds a title screen and a screenshot to a game's page,
  from the pictures RetroArch uses. It finds them by the names No-Intro's and Redump's DATs give games, reading the
  list of what libretro has for a platform once a week, so it sends nothing about your library.

- **TheGamesDB** (built in, off until you add it) looks games up at thegamesdb.net, by their checksums, their names on
  their platform, or the ID Hasheous links them to, for their covers, what they're about, release date, developer, publisher, genres, ESRB
  rating, a title screen and up to six screenshots. It needs an API key of your own: make an account on
  [TheGamesDB's forum](https://forums.thegamesdb.net) and ask for one in its API section. A key allows so many lookups
  a month; Romdex keeps the answers, and asks again only when a game's page is opened, at most every ten minutes. The
  plugin's health on **Plugins** says how many are left.
- **ScreenScraper** (built in, off until you add it) looks games up at screenscraper.fr, by their checksums and file
  names, their names on their platform, or the ID Hasheous links them to, for their covers, what they're about, release dates, developer, publisher,
  genres, age ratings, a title screen and a screenshot. ScreenScraper only answers programs it has given a developer
  ID, on [its forum](https://www.screenscraper.fr/forumsujets.php?frub=12&numpage=0), so for now you need one of your
  own. Your screenscraper.fr account is optional: with it you get more lookups a day, and are let in when it's busy.

Hasheous, Wikipedia and libretro thumbnails need no account.

## Retrievers

Retrievers bring games in, as Melodex's bring music. One can search for a game you ask for and
fetch it, or hand over files that arrived by themselves. Each runs in its own container and speaks a
small HTTP contract, so anyone can [write one](writing-a-retriever-plugin.md) in any language. Every file is checked by
its hash before it's filed, whatever the plugin says it is.

None is built in. Each retriever has a repository of its own, whose README has the lines to paste under `services:`
in the compose file you run Romdex with, and what else it needs; then `docker compose up -d` starts it.

| Retriever | Brings in | Needs |
| --- | --- | --- |
| [Inbox folder](https://github.com/dextrd/romdex-retriever-inbox) | What you drop into a folder, one dump per file or folder. It also finds games in it when you search, by checksum or by name. | A folder |
| [Dumping tools](https://github.com/dextrd/romdex-retriever-dumps) | Finished dumps from disc rippers' and cartridge dumpers' output folders, with their logs. A disc is taken once every track is there. | Your tools' output folder |
| [Prowlarr](https://github.com/dextrd/romdex-retriever-prowlarr) | What your torrent indexers offer, with your qBittorrent: just the files of the dump you asked for, even from a whole set | Your own Prowlarr and qBittorrent |
| [Internet Archive](https://github.com/dextrd/romdex-retriever-archive) | What's in the archive.org items you list, found by the checksums and names in their file lists; each item that has the dump is tried in turn. Optionally, what's in the torrents uploaded to them too, with your qBittorrent | The items to look in; an archive.org login only for items that ask for one; qBittorrent only for torrents |
| [Minerva Archive](https://github.com/dextrd/romdex-retriever-minerva) | Dumps from Minerva Archive's No-Intro and Redump collections, found by the DAT's names, with your qBittorrent: just the dump's file from the collection's torrent | Your own qBittorrent |

Once it's running, add it under **Add**, where each is a template with its **plugin address** filled in, and fill in
its settings. That's the address of the retriever's own container, such as `http://retriever-prowlarr:8080`, not of
the service it uses: Prowlarr's or qBittorrent's address goes in the retriever's settings once it's added. Each
retriever has its own releases: `latest` follows them, or name a version such as `0.1` to choose when it changes.

You're responsible for the retrievers you run, and for what they fetch.

See [Downloads and filing](downloads-and-filing.md) for what happens to what they bring.

## Connected apps

Connectors tell another app, such as RomM, when the library changes. They're optional; one is used at a time.

- **RomM** (built in) asks RomM to scan what's filed, and adds **Open in RomM** to a game's page. See
  [Opening games in another app](playing-and-apps.md#opening-games-in-another-app).

## Players

Players play the games you have in the browser. A game plays in the first one, in your order, that plays its platform and
is working. Romdex hands a player only verified files from your library, through signed links, and picks the BIOS a
game needs by its checksum.

- **EmulatorJS** (built in) plays games with EmulatorJS's libretro cores, from the `emulatorjs` container: the NES to
  the PlayStation and the PSP. Its **Address** is where Romdex reaches the container, `http://emulatorjs:8080` in the
  compose file; the browser never goes there, as Romdex passes its files on. It's set up for you the first time
  Romdex starts, from `Romdex__EmulatorUrl`. See [Playing in the browser](playing-and-apps.md#playing-in-the-browser).

Next: [Downloads and filing](downloads-and-filing.md).
