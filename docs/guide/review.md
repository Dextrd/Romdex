# Review

**Review** is what needs a person: files Romdex can't say the game of, copies no verifier knows, copies that are
broken, and fetches that didn't bring what they were for. Each tab is one kind, with what can be done about it, and its count shows beside
its name. The count in the top bar's menu, and on the Library page, is all of them together.

Review has four tabs: [Matching](#matching), [Unverified](#unverified), [Corrupted](#corrupted) and
[Couldn't fetch](#couldnt-fetch). Without a [verifier](plugins.md#verifiers), nothing says whether a copy is a good
dump, so there's no Unverified tab.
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
the one released there, or else the one released much more widely. Each scan does it, after reading the files; a name
that found nothing is asked about again a month later, or straight away with **Match again**, or **Scan → Match
unmatched files again**. A name that finds no game named so is searched for again as the catalogue may write it: in
the other English spelling, either way (*Sonic Colours* as *Sonic Colors*, and back); with its numbers written the
other way (*Final Fantasy 7* as *Final Fantasy VII*); and with each two words side by side as one (*Club House Games*
as *Clubhouse Games*). What only those find is suggested, at a lower percentage, never matched by itself; a game whose
name differs only by its spaces, such as *Clubhouse Games* for *Club House Games*, is suggested too, however it was
found. IGDB is asked at most four times a second, and asked again a little later when it's busy. If matching stops
before the end all the same, the scan says so as a failure under Activity: what was matched is kept, and **Match
unmatched files again** finishes it. **Scan → Match everything again** asks about every name afresh and makes every match Romdex
made again, but for those you made and those a fetch brought; each stays until the catalogue has answered for its
file.

A file is linked to a game in a region: the one its name's tags say. Only where its name can't say which game or
region it is does a verifier's match, by its hashes, say instead. A file nothing says the region of waits under
Matching.

The verifiers then check each link by the file's hashes: a verified copy of the same hashes that's the game, in a
region the link has, confirms it. A file no verifier knows, such as a translation, is still linked, and yours: it's
listed under [Unverified](#unverified).

Matching is one list, as on Melodex's Review: files with no game, and files whose hashes say they're another game, or
another region, than they were matched as, such as a file renamed by hand. Under each file's path, a line in red says
why it's there:

- *Its name doesn't say its region, and no verifier knows it*: the game is found, often at 100%, but not which region
  it is, as the catalogue has it come out in more than one. Where it came out in only one region on the platform, the
  file is linked in that region without waiting here.
- *2 games are named …*: more than one game has its name, and its regions don't say which.
- *No game is named …, only some like it*, or *Nothing was found for …*, with the other ways it was searched for.
- *Matched as X, but its hashes say it's Y*: its suggestion is then the game its hashes say.

Each file is beside its **suggestion**: the one game it most likely is, with its cover and how sure Romdex is, as a
percentage: how near the file's name is to the game's, whether the game came out on the file's platform, and whether
in a region the file's name has. **Accept** it, or **Search** the catalogue, which lists each game once, with its
cover. Either way you're asked which region it is: the region the file's name or hashes say comes first, as a
suggestion, then where the game came out, then **Another region** of any Romdex knows, or **Don't know**. A file whose
platform nothing says needs a search, which asks the platform too.

**Defer** takes a file off the list, as it is; each scan still matches it. **Hide** takes a file that isn't a game,
such as system software or homebrew, out of Romdex altogether, though it stays in your library folder. Both are listed
below, under **Deferred** and **Hidden**, each closed until you open it: **put back** one, or hide a deferred one
instead, or defer a hidden one.

As in Melodex, each tab has a bar to filter and sort its list, with buttons at its right that act on every file listed:
**Accept all**, **Defer all** and **Hide all** here (**Accept these** and so on while a filter is on). Accept all
accepts each suggestion in the region the file's name says, or the one region the game came out in, or without a
region; a file whose platform nothing says is left for you.

A link you make is never changed by Romdex.

## Unverified

Files of a known game whose copy no verifier knows: a hack, a translation, a trimmed or damaged copy, or one named as a
verified copy is but with other contents. One a new DAT no longer lists, such as after a redump, says what it was
verified as, and when. Its game isn't in doubt here, only the copy.

- **Replace** fetches a verified copy of the game in the same region; once it's filed and verifies, the file it
  replaces is deleted, unless it holds another game too. It's only offered where a verifier has such a copy.
- **Mark as verified**, if you're sure it's right as it is: its hashes then count as that game's, in that region,
  everywhere a verifier's would: on the game's page (*Verified by you*), in what's verified, and for platforms that
  take verified copies only. It's your own verifier, in a way. What you marked is listed below, to **undo**.
- **Defer** keeps a file as it is, off the list.

**Replace all** and **Defer all**, at the right of the bar, do the same for every file listed.

## Corrupted

Copies that are broken, whatever game they are:

- **Missing files**: some of a game's files are here, but not all, such as a disc missing a track. **Keep as it is**
  if they're meant to be missing, such as audio tracks left out to save room.
- **Unreadable**: damaged, or not what its extension says. Each scan tries every one again. A file that only needs a
  tool to be read, such as `chdman` for a CHD, isn't listed: a note says how many wait for one.

**Replace** (or **Get**) fetches a whole copy; once it's filed and verifies, the file it replaces is deleted, unless it
holds another game too. **Replace all**, at the right of the bar, does so for every one listed that there's a whole copy
of.

## Couldn't fetch

Requests that ran out of offers. Getting a game tries each offer in turn until one is filed, as Melodex does; only
when every one has been turned away does it wait here, with each attempt and why it was turned away. For now, what's
asked for, and what arrives, are still matched by the verifiers' DATs.

- **Accept** files another game that came instead, as what it is, when it's one a verifier knows.
- **Look again** searches every retriever again, passing over what was turned away. An offer whose fetch failed
  before anything arrived, as when a retriever's qBittorrent was down, is tried again.
- **Dismiss** takes it off this list, throwing away what it kept.

Arrivals no one asked for that failed are here too, with **Try again**, **Accept** and **Dismiss** of their own.

Next: [Playing, covers and apps](playing-and-apps.md).
