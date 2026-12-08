# Playing, covers and apps

## Playing in the browser

**Play**, on a copy you have on a game's page, opens it in the browser, in a [player](plugins.md#players): EmulatorJS
unless you've added another. Romdex hands the emulator the
library's own file: a verified copy as its DAT lists it, and a copy no verifier knows, such as one a retriever brought
in by its name, as the file it is, with the game's other files in its folder, such as a disc's tracks. Someone needs
the Play permission. The link is good for
12 hours, and needs no sign-in, so it can be opened on a TV's browser or a phone.

EmulatorJS is GPL, so it's a container of its own, `emulatorjs` in the compose file, and a plugin under **Settings →
Plugins → Players**, set up for you the first time Romdex starts. Romdex passes its files on, so the games and the
emulator come from the same place and nothing else needs opening. Without a player, games say that none is set up;
with the container stopped, that EmulatorJS isn't working, and why.

It plays the Game Boy, Game Boy Color and Advance, NES and Famicom Disk System, SNES, N64, Virtual Boy, DS, the Sega
consoles up to the 32X and Mega-CD, PlayStation, PSP, PC Engine, Atari, WonderSwan, Neo Geo Pocket and ColecoVision.
Not the GameCube, the PS2 or later: open those in a connected app instead (below). A disc of several files goes to
the emulator together. A game stored as RVZ can't be played in the browser; one in a CHD can.

The browser holds the whole game in memory while it plays. For a CD, a CHD is best: it's smaller, and the browser
doesn't have to unpack it first, as it does a zip, so it needs about twice the game's size rather than several times
it. On a computer or phone with little memory, set the platform's storage format to CHD (see
[Each platform's filing](downloads-and-filing.md#each-platforms-filing)).

The emulator draws with WebGL, which most browsers have. If a browser has it turned off, such as one with hardware
acceleration off, the player says so.

### BIOS files

Some platforms need their console's BIOS, and some play better with it. Put BIOS files in the library as you would games. Romdex knows each one by its checksum, so it uses
only a BIOS that's really what the emulator expects, whatever the file is called and whether or not a verifier lists
it, and prefers one from the game's region. A file named as a platform's BIOS is, such as `scph5501.bin`, is never
taken for a game. A platform's page lists the BIOS files emulators look for on it, and which the library has. Without one, the
PlayStation emulator plays with its own stand-in, which runs most games.

## Covers

A game's cover is the catalogue's, such as IGDB's. Where the catalogue has none, it comes from a metadata plugin. The
**Hasheous** one (built in, off until you add it, under
**Settings → Plugins → Metadata**) looks up games by their checksums at [hasheous.org](https://hasheous.org),
for a cover and the name people know the game by. It needs no account, and only sends checksums, one a second.

The games you have are looked up as soon as it's added, and as they arrive, by your copies' checksums where no
verifier knows them. Any other game, such as one in Search,
is looked up the first time it's shown; its cover shimmers until then. Covers are kept in Romdex's data folder.

A game's page shows what's kept of it at once, and looks the game up again while it's open: what the sources know of
a game grows, and a game a source didn't know, such as by checksums it hadn't seen, may be known now. What's
new replaces what was shown as it arrives, its cover too; what a lookup doesn't find, such as when a source is down,
stays as it was. A game opened again within ten minutes isn't looked up again, so going back and forth doesn't use up
sources' allowances. Games no page has opened are looked up again after a month, if nothing was found.

## Opening games in another app

A connected app, such as [RomM](https://romm.app), shows your library its own way. Add the **RomM** connector under
**Settings → Plugins**, with RomM's address and an API token made in RomM (or a username and password). RomM needs to
read the same library folder; if it sees it under another name, set **Library folder**. If people open RomM at another
address than Romdex reaches it at, set **Public address**.

Then each game Romdex files is passed to RomM, which is asked to scan only that platform, and **Open in RomM** shows on a
game's page. If RomM hasn't found a game yet, the button asks it to scan again. Romdex works the same without one.

Next: [Writing a retriever](writing-a-retriever-plugin.md).
