# Plugins

Everything Romdex knows about games, and everywhere games come from or go to, is a plugin. Set them up under
**Settings → Plugins**. **Test** on each says whether it's working.

There are six kinds, and each does one job:

| Kind | Its job | Without one |
| --- | --- | --- |
| [Catalogue](#catalogue) | Says what each game is, one entry each, asked live, such as from IGDB | The DATs name your games, as they always have |
| [Verifiers](#verifiers) | Say which files are good dumps: every verified dump of each system, from DATs | Romdex can't tell what your files are |
| [Metadata](#metadata) | Names, covers, screenshots and what each game is: when it came out, who made it, its reviews | Games show by their DAT names, without covers or details |
| [Retrievers](#retrievers) | Bring new dumps in | Nothing new comes in through Romdex |
| [Connected apps](#connected-apps) | Tell another app, such as RomM, when the library changes | Nothing else is told |
| [Players](#players) | Play the games you have, in the browser | Games don't play in the browser |

Only the verifiers decide what you have, what's missing and what's bad. The others never change that. The catalogue
of games is new: for now it sits beside the DATs, and will take over saying what each of your games is in a later
release, while the DATs go on saying whether each file is a good dump.

## Catalogue

A catalogue plugin says what each game is: one entry for each game, however many DATs, regions and platforms it has,
with where and when it came out, its other names, such as its Japanese title, and its cover. Only the first that's on
is used.

- **IGDB** (built in, off until you add it) reads [IGDB](https://www.igdb.com). It needs a Twitch app of your own: any
  Twitch account with two-factor authentication on can register one, free, at
  [dev.twitch.tv/console](https://dev.twitch.tv/console): a Confidential client, with `https://localhost` as its redirect URL
  (it's never used) and any category. Give the plugin
  its client ID and client secret. Data from IGDB.com, for non-commercial use.

Romdex asks the catalogue live, as it needs to, and never copies the whole of it. It keeps only the games something of
yours points to, such as a file in your library, and looks each of those up again every 30 days, after each catalogue
update and each time the library is identified, as a task under **Activity**. A game's cover is fetched the first time
it's shown, then kept. If IGDB is busy, what Romdex keeps stays as it is and the rest waits for next
time. The Catalogue section under **Settings → Plugins** says how many games Romdex keeps.

A platform of IGDB's is matched to Romdex's by its names, so IGDB's *Family Computer* and *Nintendo Entertainment
System* are both the NES.

## Verifiers

Verifiers, also called index plugins, say which systems and dumps exist, from No-Intro's and Redump's DATs. Your files are matched against
them by checksum. Where two have a DAT for the same system, the newest wins, by the date each was made, however each
writes it; on the same date, the one first in order wins. A headered and a headerless DAT of a system count as the
same system.

- **DAT folder** (built in, set up from the start) reads the No-Intro and Redump DATs in your DAT folder, as Logiqx
  XML or clrmamepro.
- **Redump** (built in, off until you add it) downloads Redump's DATs for the disc systems you tick, from the PlayStation to the PlayStation 5 and Xbox Series X,
  and their BIOS DATs, and checks for new ones every week. It also fetches [Retool's](https://github.com/unexpectedpanda/retool-clonelists-metadata)
  clone lists for them, unless you turn **Retool's clone lists** off.
- **libretro DATs** (built in, off until you add it) downloads No-Intro's DATs for the cartridge systems you tick, from
  the copies libretro keeps for RetroArch on GitHub, and checks for new ones every week. No-Intro doesn't let its own
  DATs be fetched automatically. libretro updates its copies every month or two, so they can trail DAT-o-MATIC's, and
  they leave out No-Intro's parent and clone links, so a game's regions are grouped by name, and Retool's clone lists
  join a game released under different names, unless you turn **Retool's clone lists** off. A newer DAT from
  DAT-o-MATIC dropped into the DAT folder wins over it.

NES, Atari 7800 and Lynx ROMs come with a copier header in front of the game, and each tool writes its own. Romdex
matches them by what's past the header, whatever header they have, which takes a **headerless** DAT. A headered DAT
only matches ROMs with the very header it gives them, so both plugins leave headered DATs out unless you turn
**Leave out headered DATs** off, and their health shows *degraded*, naming them, while one is left out or in use. Get
the headerless DAT in its place. libretro's DATs list each such game both ways, with its header and without; the
headerless entry is taken, under the headered file's name, as emulators know it.

Some DATs list different dumps under one game's name, such as a pirate cartridge's releases, or a Famicom Disk System
game as both an `.fds` and a `.qd` image. Each is kept, as one game: the first under the name, the others under their
file's name, such as *42-in-1 (Asia) (En) (Aftermarket) (Pirate)*, or else with their format, such as
*Akumajou Dracula (Japan) [qd]*.

Redump's DATs don't say which of their entries are one game under other names, such as *Crash Twinsanity* and its
Japanese release, *Crash Bandicoot 5*. Retool's clone lists do, and Romdex makes each such game one title. The DAT
folder reads them too: put a list, such as `Sony - PlayStation 2 (Redump).json`, beside its DAT.

## Metadata

Metadata plugins look up games by their checksums, for the names people know them by, their covers and where else
they're known, such as IGDB and Wikipedia. Then, by those, what each game is, for its page. They're asked about
games in your library, and any other game shown, and only change how those are shown. The IGDB IDs they find also
make one game of titles on other systems whose names differ. Romdex asks them in order and puts together what each
knows, the first to say each thing winning, until it has a cover and an ID a game's details are found by. One that
fails is passed over. A game's version that no plugin linked to Wikipedia or IGDB borrows the IDs of the game's
versions on other systems, Wikipedia finds a game's article by its IGDB name where Hasheous links none, and a game
no plugin knows by its checksums gets libretro's picture of its box as its cover, when libretro thumbnails is on. Each scan that finds new games looks up their covers; **Tools → Look up missing covers** does it for
every game in the library without one.

- **Hasheous** (built in, off until you add it) looks games up at hasheous.org, for their names, covers, a short
  description (which Hasheous has written by AI, and says so), and links to IGDB, Wikipedia and other sites. See
  [Covers](playing-and-apps.md#covers).
- **Wikipedia** (built in, off until you add it) adds what Wikipedia and Wikidata know to a game's page: the opening
  of its article, when it came out in each region, its developer, publisher, genres, series and credits, the
  scores in its article's review box, its age ratings, and the other games of its series that your catalogue has, on
  any system. It finds games by the article Hasheous links them to, so
  it needs Hasheous.
- **libretro thumbnails** (built in, off until you add it) adds a title screen and a screenshot to a game's page,
  from the pictures RetroArch uses. It finds them by the names No-Intro's and Redump's DATs give games, reading the
  list of what libretro has for a system once a week, so it sends nothing about your library.

- **TheGamesDB** (built in, off until you add it) looks games up at thegamesdb.net, by their checksums or the ID
  Hasheous links them to, for their covers, what they're about, release date, developer, publisher, genres, ESRB
  rating, a title screen and up to six screenshots. It needs an API key of your own: make an account on
  [TheGamesDB's forum](https://forums.thegamesdb.net) and ask for one in its API section. A key allows so many lookups
  a month; Romdex keeps the answers, and asks again only when a game's page is opened, at most every ten minutes. The
  plugin's health on **Plugins** says how many are left.
- **ScreenScraper** (built in, off until you add it) looks games up at screenscraper.fr, by their checksums and file
  names or the ID Hasheous links them to, for their covers, what they're about, release dates, developer, publisher,
  genres, age ratings, a title screen and a screenshot. ScreenScraper only answers programs it has given a developer
  ID, on [its forum](https://www.screenscraper.fr/forumsujets.php?frub=12&numpage=0), so for now you need one of your
  own. Your screenscraper.fr account is optional: with it you get more lookups a day, and are let in when it's busy.

Hasheous, Wikipedia and libretro thumbnails need no account.

## Retrievers

Retrievers bring dumps in, as Melodex's bring music. One can search for a game you found under
**Search** and fetch it, or hand over files that arrived by themselves. Each runs in its own container and speaks a
small HTTP contract, so anyone can [write one](writing-a-retriever-plugin.md) in any language. Every file is checked by
its hash before it's filed, whatever the plugin says it is.

None is built in. Each retriever has a repository of its own, whose README has the lines to paste under `services:`
in the compose file you run Romdex with, and what else it needs; then `docker compose up -d` starts it.

| Retriever | Brings in | Needs |
| --- | --- | --- |
| [Inbox folder](https://github.com/dextrd/romdex-retriever-inbox) | What you drop into a folder, one dump per file or folder. It also finds games in it when you search, by checksum or by name. | A folder |
| [Dumping tools](https://github.com/dextrd/romdex-retriever-dumps) | Finished dumps from disc rippers' and cartridge dumpers' output folders, with their logs. A disc is taken once every track is there. | Your tools' output folder |
| [Prowlarr](https://github.com/dextrd/romdex-retriever-prowlarr) | What your torrent indexers offer, with your qBittorrent: just the files of the dump you asked for, even from a whole set | Your own Prowlarr and qBittorrent |
| [Internet Archive](https://github.com/dextrd/romdex-retriever-archive) | What's in the archive.org items you list, found by the checksums and names in their file lists; each item that has the dump is tried in turn | The items to look in; an archive.org login only for items that ask for one |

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

Players play the games you have in the browser. A game plays in the first one, in your order, that plays its system and
is working. Romdex hands a player only verified files from your library, through signed links, and picks the BIOS a
game needs by its checksum.

- **EmulatorJS** (built in) plays games with EmulatorJS's libretro cores, from the `emulatorjs` container: the NES to
  the PlayStation and the PSP. Its **Address** is where Romdex reaches the container, `http://emulatorjs:8080` in the
  compose file; the browser never goes there, as Romdex passes its files on. It's set up for you the first time
  Romdex starts, from `Romdex__EmulatorUrl`. See [Playing in the browser](playing-and-apps.md#playing-in-the-browser).

Next: [Downloads and filing](downloads-and-filing.md).
