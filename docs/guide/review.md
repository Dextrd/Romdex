# Review

**Review** is what needs a person: files Romdex can't say the game of, files whose contents aren't right, and fetches
that didn't bring what they were for. Each tab is one kind, with what can be done about it, and its count shows beside
its name. The count in the top bar's menu, and on the Library page, is all of them together.

Review has three tabs: [Matching](#matching), [File problems](#file-problems) and [Couldn't fetch](#couldnt-fetch).
Romdex needs a [catalogue plugin](plugins.md#catalogue) for them; until one is on, Review shows its tabs from before the
catalogue, as the DATs saw your files.

Arrivals that wait for you are under the tab their reason belongs to. **Retry** identifies one again; **Reject**
throws its files away; **Details** opens it under Activity → Fetches, with its files and their hashes.

Deleting a file takes it out of the library through the igir worker and throws it away; Activity → Fetches keeps a
note of it. **Send to Downloads** takes a file out of the library and puts it through Downloads from the start, as if
it had just arrived, to have it identified and filed again; a rescan alone identifies a file in place, but doesn't move
or rename it.

What came of each thing you do here shows in a notification in the corner.

## Matching

Each file is linked to the game it is, on its platform, by its name: the name without its tags, such as `(USA)` or
`[!]`, is searched for in the catalogue on the file's platform. Its platform is the one a verifier knows its hashes
on, or else that of most of the files around it, or else its folder's name, such as `ps2` or `Game Boy`. A game named
so, or with that as one of its other names, is the one, whatever the order of its words (IGDB's *Super Mario World:
Super Mario Advance 2* is *Super Mario Advance 2: Super Mario World*). Where two are, as IGDB has two PS2 *Kingdom Hearts*, the regions in the file's name pick
the one released there, or else the one released much more widely. It runs after each scan; a name that found nothing
is asked about again a month later, or straight away with **Identify now**.

A file is linked to a game in a region: the one its name's tags say. Only where its name can't say which game or
region it is does a verifier's match, by its hashes, say instead. A file nothing says the region of waits under
**No game**.

The verifiers then check each link by the file's hashes: a verified copy of the same hashes that's the game, in a
region the link has, confirms it. A file no verifier knows, such as a translation, is still linked, and yours.

Matching lists:

- **No game**: files whose name found no game, or more than one, with the games it might be. Pick one, or **Search**
  the catalogue, then pick its region, or **Don't know**. A file whose platform nothing says shows its suggestions,
  but needs a search to say which platform.
- **Hashes disagree**: files linked by their name whose hashes say they're another game, or another region, such as
  a file renamed by hand. **Keep** it as it is, or **Search** for the right one.

**Defer** takes a file off the list, as it is; each scan still identifies it. **Hide** takes a file that isn't a game,
such as system software or homebrew, out of Romdex altogether, though it stays in your library folder. Both are listed
below, to **put back**.

A link you make is never changed by Romdex.

## File problems

Files whose contents aren't right, whatever game they are: each is still linked to its game by its name, and still
yours. One list, in four parts:

- **Failed verification**: named as a verified copy, but with other contents: most likely damaged or modified, or a
  hack under its name.
- **No longer verified**: verified until a verifier's list changed, such as after a redump.
- **Missing files**: some of a game's files are here, but not all, such as a disc missing a track. **Keep as it is**
  if they're meant to be missing, such as audio tracks left out to save room.
- **Unreadable**: damaged, or not what its extension says. Each scan tries every one again. A file that only needs a
  tool to be read, such as `chdman` for a CHD, isn't listed: a note says how many wait for one.

**Replace** (or **Get**) fetches a verified copy; once it's filed and verifies, the file it replaces is deleted, unless
it holds another game too. **Defer** keeps a file as it is, off the list.

## Couldn't fetch

Requests that ran out of offers. Getting a game tries each offer in turn until one is filed, as Melodex does; only
when every one has been turned away does it wait here, with each attempt and why it was turned away. For now, what's
asked for, and what arrives, are still matched by the verifiers' DATs.

- **Accept** files another game that came instead, as what it is, when it's one a verifier knows.
- **Look again** searches every retriever again, passing over what was turned away.
- **Dismiss** takes it off this list, throwing away what it kept.

Arrivals no one asked for that failed are here too, with **Try again**, **Accept** and **Dismiss** of their own.

Next: [Playing, covers and apps](playing-and-apps.md).
