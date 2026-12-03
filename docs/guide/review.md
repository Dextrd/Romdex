# Review

**Review** is what needs a person: files Romdex can't say the game of, files whose contents aren't right, and fetches
that didn't bring what they were for. Each tab is one kind, with what can be done about it, and its count shows beside
its name. The count in the top bar's menu, and on the Library page, is all of them together.

With a catalogue plugin on, such as IGDB, Review has three tabs: [Matching](#matching), [File problems](#file-problems)
and [Couldn't fetch](#couldnt-fetch). Without one, it has the tabs of [before the catalogue](#without-a-catalogue-plugin),
until a catalogue is required.

Arrivals that wait for you are under the tab their reason belongs to. **Retry** identifies one again; **Reject**
throws its files away; **Details** opens it under Activity → Fetches, with its files and their hashes.

Deleting a file takes it out of the library through the igir worker and throws it away; Activity → Fetches keeps a
note of it. **Send to Downloads** takes a file out of the library and puts it through Downloads from the start, as if
it had just arrived, to have it identified and filed again; a rescan alone identifies a file in place, but doesn't move
or rename it.

What came of each thing you do here shows in a notification in the corner.

## Matching

With a catalogue plugin on, such as IGDB, each file is also linked to the game it is, by its name: the name without
its tags, such as `(USA)` or `[!]`, is searched for on the file's platform. Its platform is its DAT's, or else that of
most of the files around it, or else its folder's name, such as `ps2` or `Game Boy`. A game named so, or with that as
one of its other names, is the one, whatever the order of its words (IGDB's *Super Mario World: Super Mario Advance 2*
is *Super Mario Advance 2: Super Mario World*). Where two are, as IGDB has two PS2 *Kingdom Hearts*, the regions in the
file's name pick the one released there, or else the one released much more widely. It runs after each scan; a name
that found nothing is asked about again a month later, or straight away with **Identify now**.

A file is linked to a game in a region: the one its name's tags say, or, where its name has none, its DAT's. Only
where its name finds no game does its DAT say which it is. A file whose region nothing says waits under **No game**.

The verifiers then check each link by the file's hashes. A DAT dump of the same hashes that's the game, in a region the
link has, confirms it. A file no DAT knows, such as a translation, is still linked, and yours.

- **No game**: files whose name found no game, or more than one, with the games it might be. Pick one, or **Search**
  the catalogue, then pick its region, or **Don't know**. A file whose platform nothing says shows its suggestions,
  but needs a search to say which platform.
  A file that isn't a game, such as system software or homebrew, can be **hidden** here, as under Matching.
- **Hashes disagree**: files linked by their name whose hashes say they're another game, or another region, such as
  a file renamed by hand. **Keep** it as it is, or **Search** for the right one.

- **Defer** takes a file off the list, as it is; each scan still identifies it. **Hide** takes a file that isn't a game, such as system software
  or homebrew, out of Romdex altogether, though it stays in your library folder. Both are listed below, to **put
  back**.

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
when every one has been turned away does it wait here, with each attempt and why it was turned away.

- **Accept** files another game that came instead, as what it is, when it's one the DATs know.
- **Look again** searches every retriever again, passing over what was turned away.
- **Dismiss** takes it off this list, throwing away what it kept.

Arrivals no one asked for that failed are here too, with **Try again**, **Accept** and **Dismiss** of their own.

## Without a catalogue plugin

Before a catalogue is on, the DATs decide what a file is, by its hash, and Review has a tab for each exception.

### Matching

Files that match nothing in the catalogue, and aren't named as anything in it is: homebrew, hacks, translations, or
dumps from a system you have no DAT for.

- **Accept** the suggestion, where there is one: the dump named most like the file, as Melodex suggests a song for a
  file it can't match. Names are compared word by word, so punctuation, the order of tags and a revision's letter for
  its number (*Rev-A* for *Rev 1*) don't count against it, and a dump of the file's own kind, such as `.nes`, comes
  first. How alike they are shows beside it; **Accept all** accepts every suggestion, and says how many are less than
  65% alike first. An accepted file counts as that dump while no DAT matches it, as one picked by **Search** does.
- **Search** for what it is. Pick the dump it is, and it counts as that dump while no DAT matches it. On its game's
  page the dump shows under **In your library** as **Linked** rather than **Verified**, and opened, its **Overrides**
  say which file you linked, why, when and its SHA-1, with **×** to unlink it. Or keep it as **a version no DAT
  lists**, such as a translation, with a name you give it: it shows on its game's page under **Versions you linked**,
  as there's no dump for it to sit under, but never makes the game owned.
- **Defer** takes it off the list. Each scan still matches it, so a DAT that adds it later finds it.
- **Hide** takes it out of Romdex altogether: it's never matched or listed again, though it stays in your library folder.

Deferred and hidden files are listed below the tab, each with **Put back**.

### Bad dumps

Files named as a dump's file is, whose hashes differ: most likely a bad or modified copy of that dump, or a hack saved
under its name.

- **Approve** counts it as the dump all the same.
- **Replace** fetches a good copy. Once it's filed and verifies, this one is deleted.

### Outdated

Files that matched a dump until a new version of the DAT changed it, such as after a redump. Romdex remembers what
each file matched, and in which version of the DAT, so these aren't mixed up with files that never matched.

- **Upgrade** fetches the dump as the DAT has it now. Once it's filed and verifies, the old file is deleted.
- **Keep** counts the file as that dump all the same.

A dump that has left the DAT altogether can only be searched for, as under Matching.

### Incomplete

Dumps the library has some files of but not all, such as a disc missing a track. Each says which files are missing.

- **Get** fetches the whole dump. Once it's filed and verifies, the part you had is deleted, unless the new one was
  filed over it.
- **Keep as it is** if the missing files are meant to be, such as audio tracks left out to save room. It counts as
  whole while only those are missing; if others go too, it's back here.
- **Delete** takes out what the library has of it, if those files hold nothing else.

A game missing a disc isn't here: each disc is a dump of its own, so the game shows as partly owned instead.

### Corrupted

Files that couldn't be read: damaged, or not what their extension says. Where the file's name is a dump's, **Replace**
fetches it, and the damaged file is deleted once it's filed and verifies. Each scan tries every one again.

What's fetched to replace a file never deletes one that holds another game too, such as an archive of several.

A file that only needs a tool to be read, such as `chdman` for a CHD or `dolphin-tool` for an RVZ, isn't listed: it's
probably fine. A note above the list says how many wait for a tool, and they're read once it's there.

Next: [Playing, covers and apps](playing-and-apps.md).
