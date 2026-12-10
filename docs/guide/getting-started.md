# Getting started

## Setting up

The first time you open Romdex, it walks you through setting up, full screen, before anything else. The numbered
circles along the bottom show where you are. Once the admin account is made, any step can be gone back to or skipped,
and everything in it can be changed later under **Settings**. Until the admin finishes, nobody else gets in.

1. **People.** First the admin account. The admin may do everything, and only they can change their own account.
   Then add anyone else who'll use Romdex, with only the permissions they need. Everyone signs in, even at home; tick
   **Remember me** to stay signed in on that browser for 30 days.
2. **Catalogue.** Romdex knows what each of your games is from a catalogue plugin, asked live, so add one first.
   IGDB is built in; it needs the client ID and secret of a Twitch app of your own, free from
   [dev.twitch.tv](https://dev.twitch.tv/console). See [Plugins](plugins.md#catalogue).
3. **Games.** Romdex checks it can read your ROM library and counts what's there. If it's empty, check `ROMS_PATH`.
   Then say which [regions](#regions) you want your games in.
4. **Plugins.** The verifiers that check your files are good copies, which are optional; the metadata plugins; the
   retrievers that bring new games in; connected apps; and players. The DAT folder verifier is set up already: drop
   No-Intro and Redump DATs into your DAT folder to have your files checked. See [Plugins](plugins.md).
5. **API.** API keys for other apps, and webhooks to tell them when things happen. Most people can skip this.
6. **Look.** How Romdex looks for everyone. Each person can choose their own later, under **Settings → Appearance**.
7. **Done.**

Romdex needs a catalogue plugin. Until one is on, it says so above the Library, and shows your games as the DATs list
them, as it did before.

## How Romdex knows your games

Each file in your library is linked to a game on a platform, such as *Kingdom Hearts* on the PS2, by its **name**: the
name, without its tags, such as `(USA)` or `[!]`, is searched for in the catalogue on the file's platform. The tags
say its region. Only where the name can't say which game it is does a verifier's DAT, matching the file's hashes, link
it. You can link a file to a game yourself under [Review → Matching](review.md#matching); Romdex never changes a link
a person made.

The verifiers then check each file by its hashes: whether it's a verified copy, and whether it's the game and region
its name says. A file no verifier knows, such as a translation, is still linked to its game, and still yours. The
verifiers never decide what a game is.

## Where DATs come from

DATs are for the verifiers, and optional. A DAT lists every verified dump of one platform, with the size and
checksums of each file. That's how a verifier knows a file is a good copy without trusting its name.

- **No-Intro** covers cartridge systems, such as the Game Boy and the SNES. Download its DATs from
  [DAT-o-MATIC](https://datomatic.no-intro.org).
- **Redump** covers disc systems, such as the PlayStation and the GameCube. Download its DATs from
  [redump.info](https://redump.info).

Drop them into your DAT folder as they come, zipped or not. Or have them fetched for you: the Redump verifier fetches
Redump's, and the libretro DATs verifier fetches No-Intro's as libretro keeps them for RetroArch. See
[Plugins](plugins.md#verifiers).

When there are two DATs for the same platform, from your DAT folder or a plugin, Romdex uses the newest, by the date
each was made. On the same date, the verifier first in order wins, which is the DAT folder unless you move it.

## Platforms

These Romdex knows by name, so they get short names in lists, such as PS2, folders in each
[library layout](downloads-and-filing.md#the-librarys-layout), the storage formats that suit them, the formats their
games come in, and their BIOS files' names, all built in. A file whose extension only one platform's games have, such
as `.gba`, is taken to be that platform's wherever it is:

| Maker | Platforms | Verifiers' DATs from |
|---|---|---|
| Nintendo | NES, Famicom Disk System, SNES, Nintendo 64, 64DD, Game Boy, Game Boy Color, Game Boy Advance, Virtual Boy, DS, DSi, 3DS | No-Intro |
| Nintendo | GameCube, Wii, Wii U | Redump |
| Nintendo | Switch | No-Intro no longer publishes it; a Switch DAT from elsewhere works |
| Sega | Master System, Game Gear, Mega Drive and Genesis, 32X | No-Intro |
| Sega | Mega CD and Sega CD, Saturn, Dreamcast | Redump |
| Sony | PlayStation, PlayStation 2, 3, 4 and 5, PlayStation Portable | Redump |
| Sony | PlayStation Vita, and the PlayStation 3's and Portable's downloads | No-Intro |
| Microsoft | Xbox, Xbox 360, Xbox One, Xbox Series X | Redump |
| NEC | PC Engine and TurboGrafx-16 | No-Intro |
| NEC | PC Engine CD and TurboGrafx-CD, PC-FX | Redump |
| SNK | Neo Geo Pocket and Pocket Color | No-Intro |
| SNK | Neo Geo CD | Redump |
| Bandai | WonderSwan and WonderSwan Color | No-Intro |
| Atari | 2600, 7800, Lynx, Jaguar | No-Intro |
| Others | ColecoVision (No-Intro), 3DO (Redump) | |

Discs that nothing plays from a CHD, such as the Xbox's, the PlayStation 3's and the Wii U's, are kept as they come.
Most cartridge systems up to the DS, and the PlayStation, Mega CD and PSP, play in the browser: see
[Playing, covers and apps](playing-and-apps.md). Nothing plays the PlayStation 4 and 5's or the Xbox One and Series
X's games, but Romdex checks and files them like any other.

## Your library

**Library**, the home page, has three tabs. **Platforms** lists every platform you have a game on, with how many games
and how many of those have a verified copy; **Games** lists every game you have, one for each platform, to filter and
search; **Wishlist** lists games you'd like, as [Your wishlist](downloads-and-filing.md#your-wishlist) says. Each tab
has an address of its own, such as `/games`, so it can be bookmarked. **Scan**, at the top, reads your library, then
identifies the games in it. It runs by itself each night, as [Scheduled tasks](configuration.md#scheduled-tasks) says.
A scan hashes each file once; later scans only hash what's new or changed.

Each game in **Games** has its cover, the regions your copies are from, and, with a verifier on, a dot for the best
of your copies: green where a verifier vouches for one (**Verified**), yellow where none does, such as a translation
(**Unverified**), and red where every copy's hashes say it's something else (**Bad dump**). Search finds a game by any of its names, such
as its Japanese title. A game's cover is the catalogue's, or, where it has none, a metadata plugin's.

The button with three lines sorts a tab, and the one beside it reverses the order: platforms by name, how many games
or how many verified; games by name, platform or when they were added. Each tab's sort is kept in this browser.

Files can be loose, zipped, 7-Zipped or in CHDs. A verifier vouches for a disc when every track matches, and for a
game of several discs when every disc does.

### A platform's page

Each platform has a page, such as `/platforms/PS2`, opened from **Platforms**. It lists the games you have on it, to
search and sort, then its **Regions**, the region preferences for its games (see [Regions](#regions)), and its
**Filing**: how what arrives for it is filed (see [Each platform's filing](downloads-and-filing.md#each-platforms-filing)).

### A game's page

A game's page is the game on one platform, whether you have it or not, with its other platforms a click away: tabs at
the top right, on the line of where you came from, green where you have it. Beside its cover are its name, **Play**
and **Get**, and what it's about, which fills the room down to the cover's foot and, where it's longer, scrolls
through itself slowly, fading back to the top at the end; pointing at it or scrolling it stops that for a few
seconds, and with reduced motion it doesn't move on its own. Below them, the full width, are its reviews, screenshots
and Roms, and the rest of its series; Reviews and Screenshots say where they're from at the right of their titles. Beside **Owned** is how good the best copy you have is: **Verified**,
**Unverified** or **Bad dump**, drawn by its border. A reviewer's several scores, such as a magazine's four
reviewers', are shown as their average, and reviews from several years as the one nearest the game's release on the
platform; pointing at a score shows them all. What the page looks up comes in as it's found. Its sections:

- **Roms**: the game in each region it came out in on the platform, as the catalogue says, such as Japan, North
  America, Europe, Australia and Korea. Where a verifier lists a dump of a region, the dump takes its place, such as
  *(USA)* for North America; a dump of several regions, or of the World, takes the place of each, and one of a region
  the catalogue doesn't list is added. Of a dump's revisions, only the latest is listed; **Show more** lists the
  earlier ones, with demos, betas, prototypes and the like. They're a table: each row its region, with what else its
  dump's name says, such as *Rev 1*, and whether the region is one you want or a fallback; its languages; its size;
  and its status: **Verified**, **Unverified** (where a verifier is on) or **Bad dump** for one you have, whose hashes
  say it's something else, which [Review](review.md#matching) lists, else **Missing**. At its right is **Play** for one
  you have, or **Get** for one you don't. A copy that's none of the listed ROMs, such as a translation, is listed on
  its own. Each opens to a line each for when it came out and its serial, where the library has it, the dump's name
  and its checksums; pointing at a line shows a button that copies it. A dump made for one platform that came out on another, such as a DS
  game's *(Wii U Virtual Console)* dump, is listed on the platform it came out on, as is your copy of it: the Wii U's
  Virtual Console, the Wii's and the 3DS's, and Nintendo Switch Online. A plain *(Virtual Console)* is the Wii's for
  the NES, SNES, Nintendo 64, Mega Drive, Master System and PC Engine, the 3DS's for the Game Boy, Game Boy
  Color and Game Gear, and the Wii U's for the Game Boy Advance and the DS.
- **Get** on one of the Roms gets that one: a dump by its name, then by the game's name in its regions; a region no
  dump is of by the game's name in that region alone. **Get** at the top gets each region you want that you don't
  have, or the best there is.
- **Updates**, as the catalogues after the core one list them (titledb, PlayStation Network, Nintendo 3DS titles, Xbox
  Unity), newest first: a row for each version, with when it came out, its size, and, opened, its title ID and each
  file's checksums. The latest of each region shows, with any you have; earlier ones are under **Show more**. The latest
  is **Missing** while you have the game and not it, and one older than a version you have is **Superseded**. A file is
  an update by the title ID and version in its name, as in `Kite Story [0100AAAA00000800][v65536].nsp`, or by its
  checksums where the catalogue gives them, as Xbox Unity does: it's then the update's, not another copy of the game.
  **Get** on one looks for that title ID and version. Updates no catalogue lists show where a verifier lists them.
- **DLC**, expansions and the like, from IGDB and the catalogues after it, each owned or not on its own: one you don't
  have is a grey **Not owned**, and never makes the game Missing or Partial. Those you have come first, then by when
  they came out. One IGDB has an entry for, such as a big expansion, has a page of its own, linked by its name, and is
  in the Library beside its game; its page links back to the game. The rest are rows here alone, each with its ID,
  checksums and your copy when opened, and **Get**. A link to the page ending `#dlc-` and the DLC's ID opens it there.
  DLC no catalogue lists shows where a verifier lists some.
- **Mods**, fan-made ones IGDB lists for the game, as rows like DLC's, only when **Show mods** is ticked under
  Settings → Appearance. They have no **Get**: many change the game's own files rather than sit beside them.
- Each section's heading counts what you have of it, as **Roms · 1 of 3**. Opened, a row ends with who lists it, as
  "Listed by IGDB, verified by No-Intro.": the catalogues that have it, and the verifier whose DAT has its dump. A DLC
  two catalogues list, or one lists once for each region, is one row, listed by both; its **Get** asks which region's
  you want. Open, **Updates**, **DLC** and **Mods** have a region switch at the top right: **All**, or one region's
  with those for every region.
- **Get everything**, beside **Get**, gets the game if you haven't it, the latest update you haven't, and every DLC you
  haven't, but no mods; pointing at it says what that is. **Get** on an update or DLC of a game Romdex doesn't keep yet
  keeps the game first.
- **More of** its series: the other games of it, from Wikipedia, found in the catalogue by their names the first time
  the page is opened. Only what their tiles show is kept.
- A star and a rating of 1 to 5; each person has their own. The star beside the search in **Games** shows only what
  you've starred. A game's star and rating are shared by all its platforms, unless you tick **Rate each platform
  separately** under **Settings → Appearance**, for games that differ by platform.
- **Wishlist**, to put the game on your wishlist, whatever its region. See
  [Your wishlist](downloads-and-filing.md#your-wishlist).
- **Ignore**, for a game you never want: getting everything you wish for leaves it out.
- What it's about, when the metadata plugins know: a description, its age rating, reviews and screenshots. The
  description starts with where it's from. Under it is when the game came out in a region you want (else the first
  release there is), and **More details…** opens all that's known of it: its releases in each region, other names,
  makers, genres, modes, series, credits and links. See
  [Metadata](plugins.md#metadata).

**Play** plays a copy in the browser, and **Open in RomM** opens it there: see
[Playing, covers and apps](playing-and-apps.md).

## Search

**Search** asks the catalogue live, such as IGDB: any game it has, whether or not you have it, on one platform or
any. Words can come in any order. A game you have is in full colour, one you don't is faded, and each says where you
have it and opens its page.

The Library's games, a platform's and Search can each be a **Grid** of covers or a **List**, as you choose beside them;
the choice is kept for every list in this browser.

## Regions

Under **Settings → Regions**, and when you first set Romdex up, you say which regions you want games in, in three
tiers:

- **Wanted**: regions you want a copy of, the main one first. Getting a game gets it in each of these it came out in
  that you don't have yet, the main one first; a copy of several, such as *(USA, Europe)*, counts for each.
- **Fallback**: for a game that came out in no wanted region. The first of these that has a copy wins, so the order
  matters: Europe, then USA, then Japan, say. Regions in no tier count as the last fallbacks.
- **Never**: regions never fetched, even when they're a game's only release. A game that came out only in these isn't
  counted as missing; one you have is still listed.

A World copy counts for every region. Within a region, the latest revision comes first, then your languages.

These are everyone's default. Each platform can have its own, set under **Regions** on its page, and kept for that
platform whichever DATs its verifiers have; **Follow everyone's** goes back to the default. Which copy of a game is
preferred, and what Romdex asks retrievers for and in what order, both follow them.

## Review

**Review** lists what needs a person: files Romdex couldn't say the game of, files whose hashes contradict their
names, files that aren't right, and fetches that didn't bring what they were for. See [Review](review.md).

Reading inside a CHD needs `chdman`, and inside an RVZ needs `dolphin-tool`. Until they're there, such files wait to be
read, and Review says how many.

## Moving what was kept by DAT game

If you used Romdex before the catalogue, what it kept by DAT title moves onto the games once, by itself: the first
time the library's games are matched with a catalogue plugin on, a task, **Moving what was kept by DAT game to the
catalogue's games**, runs under **Activity**. A fresh install has nothing to move, so it never runs there. It moves:

- wishlist entries, ignores, and stars and ratings, to the game on its platform;
- files you matched to a dump by hand, which become links you made;
- each DAT system's region preferences and filing, which become its platform's. Where two DATs of one platform
  differed, the one with the most games wins.

Anything it couldn't find in the catalogue, and anything it merged, is listed for the owner on the **Tools** page.

Next: [Users and permissions](users-and-permissions.md).
