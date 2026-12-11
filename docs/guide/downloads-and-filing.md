# Downloads and filing

Downloads bring games into the library. They arrive through retrievers, such as the inbox folder. Romdex works out
what each one is and files it where its platform's filing says. Anything it can't be sure of waits for you under
[Review](review.md).

Retrievers are asked for a game by its name on a platform, as the catalogue names it. What arrives is filed as a
verifier's dump when a verifier knows its checksums; one no verifier knows, such as a game no DAT lists, is filed when
its name says it's the game you asked for and it's in a format the platform takes, unless the platform takes
**verified dumps only**.

You're responsible for what you bring in. Romdex checks a copy against the verifiers' DATs where they know it; it
doesn't know where it came from, and it comes with no retrievers of its own: you choose which to add.

## How a dump arrives

Each arrival goes through the same steps. **Activity → Fetches** shows them, as Melodex's does: each game you asked for,
with its cover, its regions and how many offers it has tried, and what arrived by itself, such as through the inbox
folder, with the cover of the game it matched, or a placeholder until it matches one. Open
a game to step through its attempts, newest first, each with its files' hashes, what each matched, and the
retriever's notes; open one that arrived by itself to see the same. While a game is being fetched, its page shows
**Fetching** in place of **Get**. Only so many fetch at once, as [Settings → Fetching](configuration.md#fetching)
says; the rest wait their turn, and can be moved, paused or cancelled. **Recent** shows what's still
going, or changed in the last hour, in Running, Queued and Completed sections you can close; **Earlier** shows the
rest. The old Downloads page's links go there.

1. **Staged.** The plugin puts its files in the staging volume. The inbox and dumping tools plugins hand over what
   arrives by themselves; Romdex asks them every 5 minutes, or when you press **Check now**. You can also ask for a
   game: **Get** on its page asks for it in the regions you want; **Get** on one of its [Roms](getting-started.md#a-games-page)
   asks for that one, a verifier's dump by its name and then by the game's name in its regions, or a region no dump is
   of by the game's name in that region alone; and **Get them all** on your wishlist asks for each game on it. A request for a
   game is a request for each [wanted region](getting-started.md#regions) the game came out in that you don't have, or
   one for the best copy there is if it came out in none. Each request asks every plugin that searches, by the game's
   name, its platform, the regions it came out in and the formats the platform takes, and fetches the best offer
   straight away: the copy you picked, if you did; then by the region each offer is of, as the plugin says or its name
   does, in the order of the platform's region tiers; then one whose checksums its source vouches for; then one in the
   format the platform prefers; then the one the plugin is surest of, in your plugins' order. If what arrives is
   another game, isn't in a format the platform takes, or fails, the next offer is tried, as Melodex does; anything
   turned away before is passed over. A fetch that failed before anything arrived, as when a retriever's qBittorrent
   was down, says nothing of the offer: only that request passes over it, until it's looked for again. A request for a region that runs out of offers goes on to the game's other
   regions in the order you'd want them, unless it was for that region alone, from one of the Roms, wanted then fallback, but only those better than a copy you have. One that runs out altogether says what was
   offered of your never regions, without fetching it: **Get** in that region fetches it all the same. **Get** asks
   straight away, with a notification in the corner, and another when it's done.
2. **Identified.** Every file is hashed, inside zips and 7z archives too, with and without a header, and matched
   against the verifiers' DATs. What it holds whole are its dumps. For a game asked for by its name, a dump of that
   game goes on as before; a dump of another game is turned away. One no verifier knows must be named as the game, as
   the source or its files name it, and be in one of the platform's formats (below).
3. **Decided.** A copy you already have isn't filed again. Another copy of a game you have, such as another region,
   is filed or thrown away, as its platform's filing says (below).
4. **Converted**, if its platform asks for CHD or RVZ. The converted file is checked against the DAT, or against the
   files it was made from, before the original is deleted. If it doesn't match, the original is filed instead.
5. **Filed.** The igir worker moves it into the library, and Romdex checks it's there. A verifier's dump is named as
   the DAT names it, and verified. A copy no verifier knows is named as the catalogue names the game, with the tags in
   brackets from its own name, such as `Kite Story - Return (USA) (Rev 1).gb`, and linked to the game, unverified. A
   game that's a folder, such as a PS3 game's, is placed whole, under that name.

## Formats

Each platform takes its games in the formats Romdex knows its games come in, such as `.gba` for the Game Boy Advance or
a cue sheet with its tracks for the PlayStation, with CHD for CD and DVD systems and RVZ for GameCube and Wii. These
are built in, so no verifier is needed; a platform Romdex has none for, such as the Xbox One, takes any file but a
picture, a text or a web link. Some take formats of their own:

| Platform | Formats, the most wanted first |
|---|---|
| PlayStation 3 | a disc image (ISO); the game's folder, with `PS3_GAME` in it; a PKG with its RAP licence |
| PlayStation Vita | a NoNpDrm folder, with `sce_sys` in it; a VPK |
| Switch | NSP, NSZ, XCI, XCZ |
| Wii U | WUA; a loadiine folder, with `meta` in it; a WUD or WUX disc image |

Retrievers are told these, and offers in the platform's preferred format are tried first. A game that's a folder has
to arrive unpacked.

## Verified dumps only

Under a platform's region tiers, **Verified dumps only** (off by default) takes only copies a verifier vouches for by
their checksums: retrievers are told to offer only those, and a copy no verifier knows waits under Review → Couldn't
fetch, to accept anyway. It's only there while a verifier is on: without one, nothing is verified, so it's ignored.

## Your wishlist

**Wishlist** on a game's page puts it on your wishlist, under **Library → Wishlist**, to get later: the game on that
platform, whatever its region: Get fetches the region your preferences put first. Each person has their own. An entry
leaves the wishlist once the library has a copy of the game. **Get them all** asks for everything on it at
once, as Get does for each, passing over games already being fetched and games you've ignored; or tick **Get what's
on wishlists** under [Scheduled tasks](configuration.md#scheduled-tasks) to have everyone's asked for a few at a time.

## What waits for you

An arrival waits for you, under [Review](review.md), when:

- **it matches nothing the verifiers know.** It may be a bad dump, a hack, or from a platform no verifier has a DAT
  for. Reject it, or add the DAT, update the verifiers and **Retry**;
- **it's incomplete**, such as a disc missing a track. The message says which files are missing;
- **none of its files could be read**;
- **a request ran out of offers.** Every offer was tried and turned away, each attempt saying why. **Accept** files
  another game that came instead as what it is, or a copy no verifier knows, where the platform takes verified dumps
  only, as the game asked for; **Look again** searches again, passing over what was turned away, but trying again
  offers whose fetch failed, as what stopped them may be fixed.

**Reject** throws an arrival's files away. **Retry** identifies it again, or fetches it again if its files are gone.
Open an arrival to see its files' hashes, what each matched, and the plugin's notes, such as a ripper's log.

## The library's layout

Under **Settings → Library**, **Library format** says how the library folder is laid out, so the app you play with finds
everything. Whatever Downloads files goes where it says.

- **Layout:** how each platform's folder is named, as an app expects:

  | Layout | Game Boy | PlayStation | GameCube |
  |---|---|---|---|
  | RomM (the default) | `gb` | `psx` | `ngc` |
  | ES-DE and EmuDeck | `gb` | `psx` | `gc` |
  | Batocera | `gb` | `psx` | `gamecube` |
  | RetroDECK | `gb` | `psx` | `gc` |
  | MiSTer | `Gameboy` | `PSX` | (none: `Nintendo - GameCube`) |
  | Named as the DATs are, as RetroArch's playlists are | `Nintendo - Game Boy` | `Sony - PlayStation` | `Nintendo - GameCube` |

  The names are [igir](https://igir.io)'s. A platform the layout has no name for gets a folder named as its DAT is.
- **Games folder:** the folder platforms' folders are in, inside the library folder, such as `roms`. Empty when they're
  right in it.
- **BIOS folder:** where BIOS files go, such as `bios`, in a folder per platform (as RomM expects) or all together (as
  ES-DE, EmuDeck and Batocera do). Empty to keep them with each platform's games.

A game of one file goes straight in its platform's folder, named as the verifiers' DATs name it, or, for a copy no verifier
knows, as the catalogue names the game; a game of several files gets a folder of its own inside it. An archive, CHD or RVZ
is named after the game.

If your library is laid out already, mount its top folder as `ROMS_PATH` and choose **Match my library**: Romdex works
out the layout and folders from where your games are. With an `emulation` folder holding `roms/<system>` and
`bios/<system>`, say, that's games in `roms` and BIOS files in `bios`, by platform. Platforms whose folders the layout
names otherwise can keep theirs. Nothing changes until you choose **Use this layout**.

## Each platform's filing

On a platform's page, under **Filing**, each platform is filed its own way, whichever DATs its verifiers have:

- **Folder:** as the library's layout is (the default), another layout, or a folder of your own naming, inside the
  games folder.
- **Stored as:**
  - **As it arrives**, which is the default;
  - **loose files** or **a zip per game**, for cartridges;
  - **CHD**, for CD and DVD systems;
  - **RVZ**, for GameCube and Wii.
- **Another copy of a game you have:** file it beside the one you have (the default), or throw it away.

These apply to what arrives from then on. Games already in the library move only when you format it.

## Formatting the library you have

**Tools → Format the whole library** opens **Preview formatting**, which compares the games in the library with where the layout
puts them, and lists every one that would move, and where. Nothing moves until you choose **Move** and confirm.

Formatting moves each game to its platform's folder and renames what a verifier knows as its DAT names it, and any
other game linked to its game by its name as one that arrives by its name is named: the catalogue's name with the
tags its own name has, such as `(USA)`. Folders it leaves empty, or with
only what operating systems leave behind (`.DS_Store`, `Thumbs.db`, `desktop.ini`), go; any folder with something else
in it stays. It runs as a task on the Activity page, and the library follows each file as it moves, so nothing is
hashed again. A connected app is asked to scan for them in their new places.

A game a verifier knows moves only when it's whole, and a disc's loose files that no verifier knows stay together
where they are. Files that are no game stay where they are, and so does a game
whose new place is taken, or whose archive holds other games too: the preview says why. Converting what you have to
another storage format isn't part of formatting.

Under [Review](review.md), **Send to Downloads** takes a file that matches nothing, or can't be read, out of the
library and through fetching again. It shows under Activity → Fetches, and can be identified afresh, such as after you add a DAT to a verifier, or rejected.

## The igir worker

The igir worker is the only part of Romdex that writes the library; the core only reads it. It runs
[igir](https://igir.io) to file each dump, with a DAT of just that dump (for a copy no verifier knows, one made from its
own checksums), places games that are folders whole, and runs chdman and DolphinTool to make and read
CHDs and RVZs. These are GPL programs, so they run in a container of their own, beside the core.

Next: [Review](review.md).
