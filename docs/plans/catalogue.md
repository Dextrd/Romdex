# Plan: a live catalogue of games, with DATs as verifiers

Status: **built**, but for stage 2b (the proxy): see [Stages](#stages).

## Why

Today the DATs are the catalogue: an index plugin's DAT decides what games exist on a system, what's owned and missing,
how a game's regions and revisions group into one title, and what retrievers are asked for. DATs are excellent at the
job they were made for, saying that some bytes are a known-good dump, but poor as a catalogue:

- **Not centralised.** One platform is spread over several DATs (No-Intro's PSP is PSN downloads, Redump's is UMDs),
  and a game on three platforms is three unrelated titles, joined after the fact by `Games` from names and IGDB IDs.
- **Not exhaustive.** Games no one has dumped and verified don't exist, and new releases arrive late or never.
- **Too narrow for retrievers.** A retriever is asked for DAT dumps and nothing else, so a good copy that isn't a
  verified dump can't be fetched at all, and platforms whose games come in other shapes (PS3 PKG + RAP, Switch NSP/XCI,
  extracted folders) barely work.

## The idea

Romdex is about the games you have, one file at a time, not about completing a console. So:

- The **catalogue** (IGDB, through a plugin) is asked **live**: to say what a file in the library is, and to find a game
  to request. Romdex keeps only the games something of yours points to: a file in the library, a wishlist entry, a
  request. Nothing is synced platform by platform, and there's no list of every game a platform has to be "missing".
- The **DATs** only **verify**: this file is a known-good dump, this one is bad, this one was good in an older DAT.
  They no longer say what exists, and their entries are no longer the Library's games.

### The design in brief (the owner's)

- **Catalogue plugins** give the games' details and are the source of truth.
- **Verifiers** give DATs, whose entries are **linked to regions of the catalogue's games**: several of a DAT's regions
  can fall under one of the catalogue's coarse ones (France, Germany and Spain under Europe). A DAT's entries that
  aren't linked to the catalogue are ignored, for now.
- A **scan** matches your files to **regions of the catalogue's games**: by their names, their file format (such as a
  title ID or serial the file carries), or their hashes matching a DAT entry that's linked to the game.
- **Searching** for games you don't own searches the catalogue, never the DATs.
- **Getting** a game is for a region of it. Where the game is linked to a DAT, the DAT's regions are **combined** with
  the catalogue's coarse ones and collapsed, so neither loses a region: a DAT may only have the US release of a game
  the catalogue says also came out in Europe, and Europe is still offered.
- A **retriever** picks a suitable file and fetches it. If it arrives whole with no apparent problem, it's **filed**.
  It's then checked against the DATs: a match is **verified**, no match is **unverified**, and a match with something
  unexpected (another game, or another region) goes to **Review**. A file needn't match a DAT to be accepted and filed.

## Goals

1. Every game in the library is **one catalogue game**, however many DATs, regions, revisions and platforms it has,
   with its releases, other names and IDs, looked up live and kept while you have it.
2. DATs kept as **verifiers**. A file in a DAT is a verified dump; a file in no DAT can still be a game you have.
3. Requests and the wishlist are for **a game on a platform**, found by searching the catalogue live, and retrievers
   ask for it in any format that platform uses, preferring verified dumps.
4. No library loses what it has: what you own stays owned, and your links, ignores, preferences, wishlist and requests
   carry over.

Not goals: changing how files are hashed, filed or played; changing metadata plugins beyond where their IDs feed
identification.

## Decisions so far

| Question | Answer |
| --- | --- |
| Live, or a synced copy? | **Live.** The catalogue is asked when something needs it; only games the library, wishlist or requests point to are kept. |
| Missing games | **No platform-wide "missing".** The Library is what you have. Finding a game you don't have is a live search or browse of the catalogue. |
| Keep a permanent "DATs only, no online catalogue" mode? | **No.** After migration a catalogue plugin is required. Files a DAT knows but the catalogue doesn't still show (see [Local games](#local-games)). |
| Default for dumps no DAT lists ("identified")? | **Accept by default.** A verified dump is always preferred when one is offered; each platform can be set to verified only. |
| Catalogue source | **IGDB**, through two plugins: one that uses the user's own Twitch credentials, and one, the default, that goes through a proxy the owner hosts, so nobody has to sign in. See [Catalogue sources](#catalogue-sources). |
| Proxy | **Live**: it answers each request as it comes, through a Cloudflare Tunnel, with caching to keep IGDB's load down. |
| Word for a game on one platform | **Edition.** |
| Plugin types | New type `catalogue`; today's `index` type shown as **Verifiers**. |
| How files are matched | **By name, against the catalogue.** Verifiers no longer match: they confirm or contradict a match, and say whether the file is a good dump. A file no DAT knows is still linked, and counts as owned. |
| DATs in the interface | **Not shown.** People see games, platforms and regions; a verifier only shows as a file's verified badge and its health. Nobody matches a file to a dump by hand: a file matches one or it doesn't. |
| Covers | **From the catalogue**: contract 1.1 gives each game's cover, IGDB's own. Where the catalogue has none, a metadata plugin's, found by checksum, as today. |
| File health in Review | **Unverified** for copies of a known game no verifier knows (Replace, or Mark as verified: your own verifier), and **Corrupted** for unreadable and incomplete ones, worded as results, not DAT terms. |
| Stars and ratings | **On the game, shared by its platforms**, by default. A setting rates **each platform separately**, for games that differ by platform (Sonic Heroes on the PS2 is the weak one). Games the catalogue splits by platform, such as Sonic Unleashed's two different games, are two games either way. |

## Layers

| Layer | Plugin type | Answers | Today |
| --- | --- | --- | --- |
| Catalogue | `catalogue` (new) | What a game is: its name, kind, platforms, releases by region, other names. Searched live. | the DATs |
| Verifiers | `index`, shown as Verifiers | Whether some bytes are a known-good dump, a bad one, or an outdated one | the DATs |
| Metadata | `metadata` | What a game is about, covers, pictures, and IDs elsewhere | unchanged |
| Retrievers | `retrieval` (HTTP) | Where to get a copy: asked for a game by name, accepted by name | asked for DAT dumps |

The catalogue decides **identity**: which game a file is. Verifiers decide **trust**: whether the file is a good copy.
Neither decides the other's question.

## Vocabulary

| Term | Means | Today's nearest |
| --- | --- | --- |
| **Platform** | A console or computer, as Romdex knows it (`KnownSystems`). Several DATs, and several of a catalogue's platforms, can feed one. | `CatalogueSystem`, one per DAT |
| **Game** | One work in the catalogue, such as *Sonic Heroes*, across platforms. Kept while something points to it. | `Games`, worked out each time |
| **Edition** | A game on one platform: what the Library lists, what's owned, wished for or requested. | `Title` |
| **Release** | An edition in one region on one date. | implied by dump regions |
| **Dump** | A DAT entry: verifier data. | `Dump` |
| **Copy** | Something the library has of an edition: a verified dump, or an identified set of files. | a whole `Dump` |

## Data model

```
Platform        Id, Key (KnownSystems short name), Name
PlatformSource  Scheme, SourceId → PlatformId, Name                          (several per platform)
Game            Id, Scheme + SourceId (unique), Name, Kind, ParentGameId?, VersionOfGameId?,
                OtherNamesJson, ChangedAt?, LookedUpAt, Local (bool)
Edition         Id, GameId, PlatformId, IgnoredAt?, PreferredCopyId?          (unique: GameId+PlatformId)
EditionRelease  Id, EditionId, Region?, Date?, Status
GameExternalId  GameId, Scheme, Value                (igdb, igdb-slug, …: as Melodex's crosswalk)

CopyLink        Sha1 → EditionId, Regions (catalogue's; empty when a person didn't know), DatRegions (the DATs',
                such as France), Method (Name, Dat, Retriever, Person), Check, CheckedAs?
DatLink         TitleId → EditionId                  a DAT title linked to a game on a platform; its dumps' regions
                                                     fall under the catalogue's. Built (`EditionDumps.LinkAsync`)
IdentifiedCopy  Id, EditionId, Region?, Languages?, Format, Method, CreatedAt
IdentifiedFile  CopyId, Sha1, Role (image, key, update, …)
```

- **What's kept.** A game is fetched live the first time something points to it: a library file identified as it, a
  wishlist entry, a request, an ignore. It's kept while anything points to it, and dropped once nothing does. A kept
  game is looked up again now and then (every 30 days), so renames and new releases reach it.
- **PlatformSource** pairs a catalogue's platforms with Romdex's, so a game's releases land on the right editions.
  It's a list of a few hundred platforms, read when the plugin is added and refreshed now and then; no games come with it.
- **Game.Kind** and `ParentGameId`: DLC, expansions and updates point at their game, which replaces
  `CatalogueImporter`'s "longest start of its name" rule for add-ons. The kind is shown and used for grouping only,
  never to leave a game out: IGDB gets it wrong at times (its Kingdom Hearts for the PS2 is an "Expanded Game"), and it
  splits some games by region (the Japanese PS2 Kingdom Hearts is its own entry). Identifying a file must cope with
  both, and a person can always link a file to another game.
- **CopyLink** is what a file is: its bytes (by SHA-1, as `ManualMatch` keys them) or, for a verified dump, the dump's
  name, so the link survives a rescan, a DAT update and the dump leaving the DAT.
- **IdentifiedCopy** is a copy no DAT vouches for. Today's `ManualMatch` with a `TitleId` ("a version no DAT lists")
  becomes one. `ManualMatch` with a `DumpFileId` is no longer offered: verification is automatic. Existing ones are
  migrated to the link they imply and then dropped.

## File states

What a file in the library is, and whether it's good, are two questions now:

| Which game it is | How |
| --- | --- |
| **Linked** to an edition | matched by name or by hand (see below); the verifiers confirm or contradict it |
| **Unknown** | nothing could say: Review → Matching (today's Games tab) |

| Whether it's good | How |
| --- | --- |
| **Verified** | its hashes are a DAT dump's file |
| **Bad** | named as a dump file, but its hashes differ |
| **Outdated** | a DAT matched it before, and a newer one doesn't |
| **Unverified** | no DAT knows it: a PKG, a NSP, a hack, a dump of a game no DAT has |

So a file can be "Kite Story (PS2), verified", "Kite Story (PS3), unverified" or "unknown, bad". **Corrupted** stays as
it is.

Identifying a file is matching it to a **region of a game** (an edition, and the region it's from); the verifiers
then check the match.

1. **A person**: Review's Search and Link, searching the catalogue live. Always wins.
2. **A retriever's fetch**: files that arrive for a request were asked for as an edition, so they're that edition if
   they pass the platform's checks: a format the platform uses, readable containers, a plausible size and, where the
   format carries one, a matching title ID or serial. Anything that fails goes to Review.
3. **By its format**: an ID the file carries, such as a PS3 or Switch title ID or a disc serial, that the catalogue or
   a DAT knows. (Later: needs readers for each format.)
4. **By its name**: the file's name (or its folder's, for a disc's tracks or a set of files), without tags such as
   `(USA)` or `[!]`, searched live on its platform. A match on the game's name or one of its other names links it.
   Where several games match, as IGDB's two PS2 *Kingdom Hearts* do, the regions in the name pick the one released
   there; a tie, or a close match only, is a suggestion in Review. Its region is its name's tags, or, with none, the
   region of its DAT dump of that game. The name is trusted: a DAT that says otherwise flags it, never relinks it.
5. **By a DAT**, only when nothing above finds a game: the file's hashes match a DAT entry, and that entry's title is
   linked to a game (see [An edition's dumps](#owned-and-1g1r)), or its name finds one; the file is that game, in that
   entry's region.

A file whose region nothing says isn't linked by Romdex: it waits in Review, where a person can link it to a game
with its region, or with none when they don't know it.

Then the **check**, which never changes the link, only says whether to trust it:

| Check | When |
| --- | --- |
| **Confirmed** | a verifier knows the file's hashes, its dump's title is linked to the game (or named as it is, or a metadata plugin such as Hasheous gives it the game's IGDB ID), and the dump's regions are the link's (a link with no region takes any) |
| **Contradicted** | the hashes say it's another game, or another region, than its name does, or than it was fetched as: listed in Review, with what the hashes say offered |
| **Unchecked** | nothing knows the hashes: a hack, a translation, a PKG, a dump no DAT has. Still linked and owned |

A name that matches nothing leaves the file **Unknown**, in Review, where what the verifiers know of it is offered as a
suggestion, never applied by itself.

Each lookup is a live request, so identifying a new library is a burst of them (one per game, not per file: discs and
regions of one DAT clone group are asked about once). Later scans only ask about new files.

## Owned, and 1G1R

An edition is **owned** when the library has a whole copy of it: a whole verified dump (every disc, as today) or an
identified copy. Verified is preferred everywhere a copy is chosen (Play, Open in RomM, the copy a page shows first).

There's no "missing" across a platform: the Library lists what you have. 1G1R still matters, in two places:

- **Getting a game** is for a region of it. The regions offered are the catalogue's releases and, where DATs are
  linked to the game, their dumps' regions, combined and collapsed: each DAT region under its catalogue region, and a
  catalogue region no DAT has still offered. Retrievers are asked for the **game by name** on its platform (its name and other names), never
  for a DAT dump. What they offer is ranked by the regions, languages and revision its name's tags give, against your
  tiers, as dumps are today. What arrives is accepted when it's the game by the same name rules that link a library
  file, and passes the platform's checks; it needn't match a DAT. The verifiers then check it like any other file:
  verified, or unchecked and still yours.
- **What you have**: the region dot on an owned game says whether your copy is the one your tiers want, from its
  releases, as today. Get fills in a wanted region.

**Region vocabulary.** Catalogues are coarser than DATs: IGDB has North America, Europe, Japan, Asia, Australia, New
Zealand, Korea, China, Brazil and Worldwide; DATs have France, Germany, Scandinavia and dozens more. Each of Romdex's
preference regions belongs to one catalogue region (France → Europe, USA and Canada → North America): an edition came
out in France if it has a Europe release. Preferences keep their fine-grained regions, so nobody's tiers change.
Retrieval doesn't use the catalogue's regions either: your tiers rank offers by the regions in their names.

**An edition's dumps.** A game page lists the verifiers' dumps of the edition, with their own regions, revisions and
languages, and a verified badge on those you have: the DAT titles on the platform's systems named as the game is (or
one of its other names, in any word order), or whose dumps Hasheous gives the game's IGDB ID, or that hold a file
linked to the edition. This lays out what the verifiers know of a game; it never says what a file is. Where no DAT has
the edition, the page shows the catalogue's coarse releases instead.

## Finding games

- **Search** searches the catalogue live: every game IGDB has, owned or not, optionally on one platform, with Get and
  Wish on each result. Owned games show as owned.
- **Browse a platform** pages through a platform's games live, for looking around, never stored.
- A game's page for a game you don't own is looked up live, and kept only if you wish for it or request it.

## Local games

Some files a DAT verifies are games no catalogue has: prototypes, betas, unlicensed and homebrew carts, demos, kiosk
discs. They're still yours, so:

- A verified file that can't be linked to a catalogue game becomes a **local game** (`Game.Local`), named and regioned
  from its DAT as titles are today, with a badge saying it's from a DAT. Local games are **hidden** until someone links
  them in Review, where they're listed with the files that have no game.
- Each lookup tries local games again now and then; when one links, it merges into the catalogue's game, with
  everything pointing at it.
- A person can link one by hand in Review.

## Contracts

### Catalogue plugin (contract 1.0)

Built in stage 2a: `src/Romdex.Contracts/Plugins/Catalogue/ICataloguePlugin.cs`.

```csharp
public interface ICataloguePlugin : IPlugin
{
    string Scheme { get; }   // "igdb": the same for the direct and proxy plugins, so either can take over

    Task<IReadOnlyList<CataloguePlatform>> ListPlatformsAsync(CancellationToken ct);

    /// One page of a platform's games, for browsing; `Next` asks for the following one.
    Task<CataloguePage> ListGamesAsync(string platformId, DateTimeOffset? changedSince, string? cursor, CancellationToken ct);

    Task<CatalogueGame?> GetGameAsync(string gameId, CancellationToken ct);

    /// Search and Review's Link, and identifying files by name: by name, optionally on one platform.
    Task<IReadOnlyList<CatalogueGame>> SearchAsync(string text, string? platformId, int limit, CancellationToken ct);
}

record CataloguePlatform(string Id, string Name, string? Abbreviation, IReadOnlyList<string>? AlsoKnownAs);
record CataloguePage(IReadOnlyList<CatalogueGame> Games, string? Next);
record CatalogueGame(string Id, string Name, CatalogueGameKind Kind, IReadOnlyList<CatalogueRelease> Releases,
    IReadOnlyList<CatalogueName>? OtherNames, string? ParentId, string? VersionOfId, IReadOnlyDictionary<string, string>? Ids,
    DateTimeOffset? Changed);
record CatalogueRelease(string PlatformId, string? Region, string? Date, CatalogueReleaseStatus Status);
```

- Platforms are paired with Romdex's (`KnownSystems`) by name, short name and other names. Several of a catalogue's
  platforms can be one of Romdex's (IGDB's NES and Family Computer are both the NES). A way to fix a pairing by hand is
  still to come.
- Same conventions as the other contracts: `null` for not found, `CatalogueUnavailableException` for try later, no
  caching in the plugin, rate limits from the manifest.
- To add when identification needs it: `GetGamesAsync(ids)`, many games in one request, for looking up a new library
  and refreshing kept games without a request per game.

### Verifier plugin (today's index contract)

Unchanged. What the core does with it changes: its dumps verify files, and are no longer imported as the Library's
titles.

### Metadata plugin

Unchanged. `DetailsAsync` and `ImagesAsync` keep working off IDs; `GameImageQuery` gains the platform and edition
names alongside the DAT names, so sources that only know catalogue names can answer.

### Retrieval contract (1.0 → 1.1, additive)

Old plugins ignore the new fields and keep working with `Dumps` as today.

```
RetrievalTarget  + Game:      { Name, OtherNames, Ids }             ids such as igdb, by scheme
                 + Platform:  { Short, Name }
                 + Releases:  [{ Region, Date }]                    wanted regions first
                 + Formats:   ["iso", "pkg+rap", "folder", …]       what the platform accepts, preferred first
                 + VerifiedOnly: bool
                 Dumps        only for plugins that fetch by checksum; may be empty, and nothing depends on it

Candidate        + Region?, + Formats?                              what the plugin thinks it is
```

Retrievers search by the game's name. `Dumps` stays, filled from the edition's DAT dumps where there are some, only so
that a plugin that fetches by checksum keeps working; a target with none goes only to plugins that search by name.
Offers are ranked by your region tiers and languages from their names, then the platform's format order. An arrival is
accepted when its name is the game's and it passes the platform's checks, not when its hashes match a DAT; with
**Verified dumps only** on for the platform, it must also verify.

### Formats per platform

`KnownSystem.Formats` today lists storage formats for filing. It gains **accepted formats** for identified copies,
each a set of file roles, for example:

| Platform | Formats |
| --- | --- |
| PS3 | disc ISO; extracted folder (`PS3_GAME`); PKG + RAP (+ update PKGs) |
| PS Vita | NoNpDrm folder + license; VPK |
| Switch | NSP, NSZ, XCI, XCZ (+ update and DLC NSPs) |
| Wii U | WUA; loadiine folder; WUD/WUX |
| Cartridge systems | the raw ROM, as DATs list it |

Filing and Play learn these formats in stage 5, not before. **Built** (`PlatformFormats`): PS3, PS Vita, Switch and
Wii U have theirs set; every other platform's are what its verifiers' DATs list (a cue sheet as `cue+bin`), with CHD
for discs and RVZ for GameCube and Wii; a platform no DAT lists takes any file but a picture, a text or a web link.
A folder format, such as a PS3 game's, is placed in the library whole by the igir worker's `place`, under the
catalogue's name.

## Settings

- **Plugins → Catalogue**: IGDB (proxy) by default, needing nothing; or IGDB with your own Twitch credentials.
- **Platform preferences**: today's region tiers and languages, plus **Verified dumps only** (default off).
- **Rate each platform separately** (default off): stars and ratings on each edition rather than the game. Turned on,
  each edition starts with its game's; turned off again, the game's are shown and the editions' are kept, not lost.

## Migration

Done once, as a task (`CatalogueMigration`, "Moving what was kept by DAT game to the catalogue's games"), only where there's
something kept by DAT title to move, after the library is first identified with a
catalogue plugin on; what it couldn't do, and where two things became one, is listed for the owner on the Tools page.
**Built** (4d).

| Before | Becomes |
| --- | --- |
| `CatalogueSystem` (one per DAT) | verifier systems, grouped under `Platform` by `KnownSystems` |
| `Title` the library has | an `Edition`, by identifying its files |
| `Title` with a wishlist entry, ignore or mark | its `Edition`: the one a `DatLink` points to, else the catalogue's game of its name on its platform, kept; one it can't find is left as it was and listed |
| Any other `Title` | kept as the verifiers' own grouping of dumps, unseen: what DAT links and checking go by (stage 6) |
| `Title.IgnoredAt` | `Edition.IgnoredAt` |
| `ManualMatch` with `DumpFileId` | a person's `CopyLink` to the dump's edition, in the dump's regions, confirmed |
| `ManualMatch` with `TitleId` | a person's `CopyLink` to the title's edition, in no region |
| `WishlistEntry.TitleId` | `EditionId`; a wished-for dump becomes the catalogue region of its first region |
| `Request.TitleId`, `Download.TitleId` | dropped in stage 6: each takes the edition its title is linked to; a request whose title is linked to none is dropped, its attempts kept as arrivals no request is for |
| `Mark` (kind Game, by title ID) | the game's (`CatalogueGame`) and its edition's (`Edition`, for the per-platform setting); where two titles of one game were marked, a star from either stays and the higher rating is kept, and the owner is told |
| Preferences and filing by DAT system name | by platform; where two DATs of one platform had different ones, the one with the most titles wins and the owner is told |
| `GameAbout` by title | dropped: looked up again by edition, or for a game not kept, by a key made from the catalogue's IDs |
| `Title.PreferredDumpId`, `DumpArt` | kept: pictures and metadata lookups still go by the verifiers' dumps |

Two titles that become the same edition (No-Intro's and Redump's PSP entries of one game, say) merge: an ignore on
either ignores the edition, and their wishlist entries become one.

## Stages

Each ends with the app working and its tests passing.

1. **This design**, agreed.
2. **Catalogue contract and the IGDB plugins**: the plugins, platform pairing, and looking games up live and keeping
   them. No UI beyond the plugins' setup.
   - 2a. **Built, not yet run against live IGDB.** The IGDB plugin with the owner's own Twitch credentials; platform
     pairing; a live search through the API; looking up a game and keeping it, and refreshing what's kept. Done when
     searching and keeping work against live IGDB.
   - 2b. The proxy service and the proxy plugin, run on the owner's server behind a Cloudflare Tunnel. Done when an
     install with no credentials searches and looks up the same as 2a, and repeats are answered from the proxy's cache.
3. **Identifying the library**: files matched to editions by name and by hand, checked by the verifiers, with Review →
   Games searching the catalogue. **Built** (`LibraryIdentifier`, `CopyLink`, `NameLookup`); retrievers' links come in
   stage 5, and local games in stage 4. Not yet run on a real library. Done when most files with clean names on a real library link automatically
   (target: 90% of non-prototype dumps), and the rest are suggestions, contradictions or local games.
4. **Views move to the catalogue**: the Library lists editions you have, game pages show releases and copies, Search
   is live, DATs become verifiers. Migration runs here. The interface stops showing DATs:
   - Review → **Matching** is today's Games tab. The DAT matching tab and matching a file to a dump by hand go; its
     Hidden and Deferred lists move to the new Matching tab.
   - Review's Bad dumps, Outdated, Incomplete and Corrupted tabs merge into one **File problems** tab, worded as
     results, not DAT terms.
   - **Update the catalogue** goes from the Scan menu: the catalogue is live. Verifiers refresh their DATs on their own
     schedule, with a refresh on each verifier's page in Settings → Plugins.
   - The Library, game pages and messages speak of platforms, games and regions, not systems, titles and DATs.
   - Setup asks for a catalogue plugin first; verifiers are optional.
   - A checklist of every page, menu, message and guide page that mentions DATs, dumps or systems, with what each
     becomes. Done when it's empty, and everything owned before is owned after, checked over a migrated copy of a
     real database.

   Built in parts, each behind "a catalogue plugin is on" until the migration makes one required:

   | Part | What | State |
   | --- | --- | --- |
   | 4a | Review: Matching on the catalogue, File problems, defer, no matching to a dump by hand; Update the catalogue off the Scan menu, onto each verifier in Plugins | **Built** |
   | 4b | Library lists the editions you have, by platform; platform pages; covers from the catalogue (contract 1.1), else a metadata plugin's; a first game page | **Built** |
   | 4c | Game pages (releases, combined regions, your copies, verified badges) and Search, live | **Built** |
   | 4d | Migration; a catalogue plugin required, asked for where there's none; setup asks for one first; preferences, filing, marks, wishlist and ignores by platform | **Built** |

   The checklist, by where DATs, dumps or systems show today (✓ done):

   | Where | Becomes |
   | --- | --- |
   | ✓ Review's tabs and texts | Matching, Unverified, Corrupted, Couldn't fetch (4a; File problems split in two later) |
   | ✓ Scan menu: Update the catalogue | gone with a catalogue on; Update on each verifier in Plugins (4a) |
   | ✓ Plugins: Catalogue and Verifiers texts | the catalogue matches by name; verifiers check (4a) |
   | ✓ Setup: last step and Plugins intro | scan to see your games; verifiers check them (4a) |
   | ✓ Setup | asks for a catalogue first; the Games step is the library folder and regions; verifiers are optional, in Plugins (4d) |
   | ✓ Library page and its tabs | Platforms and Games, from file links (4b: `CatalogueLibrary`, `EditionList`) |
   | ✓ `SystemPage` | `PlatformPage` (4b) |
   | ✓ Library's starred filter and region dot | by edition (4d) |
   | ✓ `SystemList`, `TitleTable`, `TileGrid`, `GameTile`, `GameFilters` | removed (stage 6) |
   | ✓ `SystemPage`'s BIOS list (Ready, Needed, Optional) | on `PlatformPage`, from the platform's DATs; `SystemPage` removed (stage 6) |
   | ✓ `TitleDetails`, `LinkDialog` | `GameOnPlatform`, for any game, owned or not; a DAT title linked to a game opens its page. `LinkDialog` is only on the old Review tabs, unreachable with a catalogue on; both removed (4c, stage 6) |
   | ✓ Search | live catalogue search, `CatalogueSearch` (4c) |
   | ✓ Game page: what it's about, marks, wishlist, ignore | keyed by game and platform (4d) |
   | ✓ `WishlistView` | by edition and region (4d) |
   | ✓ `RequestDetail`, `ArrivalDetail`, Activity's fetches | by edition, linked to the game's page; what was filed by its name says so (stage 5) |
   | ✓ `RegionPreferences`, `RegionTiers`, `RegionSettings` | by platform; tiers stay in the DATs' finer regions, which catalogue regions map onto (4d) |
   | ✓ `FetchingSettings` | asked by name, ranked by tiers then formats, filed when verified or by name (stage 5) |
   | ✓ `LibraryFormatPanel`, `FoldersStep`, filing | by platform; filing on the platform page (4d) |
   | ✓ `FormatPreview` | renames what a DAT knows as the DATs do; what was filed by its name keeps it. The whole library only, each move linked to its game (stage 6) |
   | ✓ Tools, About | wording (4d) |
   | ✓ Guide pages | as each part lands (4d) |
5. **Retrieval by name**: retrieval contract 1.1; retrievers asked for a game by name, offers ranked by your tiers from
   their names, arrivals accepted by name and the platform's checks rather than a DAT match; formats per platform;
   the verified-only setting. Filing and Play handle the new formats. **Built**, in one go:

   | Part | What |
   | --- | --- |
   | 5a | Contract 1.1 (`Game`, `Platform`, `Releases`, `Formats`, `VerifiedOnly`; a candidate's `Region` and `Formats`); `PlatformFormats`; **Verified dumps only** on each platform's region tiers; `Request.EditionId`, `Download.EditionId` and `FiledPaths` |
   | 5b | `RetrievalTargets.ForEditionAsync`; search and Get by edition (`POST /editions/{id}/get` and `/offers`, `POST /catalogue/games/{id}/platforms/{platform}/get`); offers ranked by the asked dump, then the region each is of by your tiers (the plugin's, else its name's), then the target's dumps, verified, format and score; requests by edition, each wanted region missing |
   | 5c | The pipeline's by-name path: a verifier's dump that's this game files as before, under the DAT's name; else the arrival must be named as the game (held **Not asked for**), in a format the platform takes (**Wrong format**) and, with Verified dumps only, verified (**Unverified**, kept to accept). It's filed by igir from a one-entry DAT of its own checksums, as `{catalogue name} {its name's tags}`, or placed whole for a folder format, and linked to the game (`LinkMethod.Retriever`) |
   | 5d | Get on the game page, by region; the wishlist and Get them all by edition; Activity and Review link to the game; Play takes a library file's ID, for copies no DAT knows, from the game page |
6. **Remove the old path**: `Title`, the DAT-as-catalogue import, and the deprecated endpoints. **Built**, in one go.
   A DAT's titles stay, as the verifiers' own grouping of dumps: grouped on import by the DAT's parent/clone data,
   then Retool's clone lists (fetched by the Redump and libretro verifiers, or dropped beside DATs in the DAT folder),
   then Romdex's stripping of tags. Each is linked to one game on its platform, by name; a game takes one title, and
   any stray titles of its name. Nothing outside sees them:

   | What | Becomes |
   | --- | --- |
   | `/systems`, `/titles`, `/catalogue/search`, `/titles/{id}/game`, `/library/missing`, `/library/unknown` | removed; a platform's BIOS is `GET /platforms/{key}/bios` |
   | `/review/matching`, `/review/links`, `/review/set-aside` | removed; held arrivals that match nothing are `GET /review/arrivals/unmatched` |
   | Requests, downloads, the wishlist and marks by title; `/titles/{id}/fetch` and `/search`; `/systems/{id}/wishlist` | by edition only; `Request.TitleId` and `Download.TitleId` dropped (migration `TitlesInternal`) |
   | Filing and format preview by DAT system (`/systems/{id}/filing…`) | by platform, and the whole library |
   | `POST /catalogue/refresh` | `POST /verifiers/update`; the task is **Updating the verifiers**, scheduled as **Update the verifiers** |
   | Covers' status (`POST /titles/covers/status`) | `POST /covers/status`, for games' covers on a platform (it only knew titles' before, so a game's cover still being looked up showed none) |
   | Title pages, `LinkDialog`, `SystemPage`, the old Library and Review components, the no-catalogue views | removed |
   | `Games` (titles joined across systems, for search and series), name suggestions | removed |

   Known gap: where the catalogue splits one game by region (IGDB has a Japanese Kingdom Hearts of its own), a DAT
   title links only to the first game it was matched to.

## Catalogue sources

IGDB is the source, through two plugins that speak the same catalogue contract, so the core can't tell them apart:

| Plugin | Needs | Default | Talks to |
| --- | --- | --- | --- |
| **IGDB (proxy)** | nothing | yes | the owner's proxy, over HTTPS |
| **IGDB** | the user's own Twitch client ID and secret (any Twitch account with 2FA on) | no | IGDB directly |

This keeps Romdex, like Melodex, usable with no sign-in, while anyone who'd rather not depend on the owner's server
can use their own credentials. The proxy is also open source, in this repo, so anyone can host their own and point the
proxy plugin at it.

### Why not ship a shared key

A Twitch client secret has to stay secret: Twitch's docs say never to expose it to users "even in an obscured form",
and its developer agreement forbids transferring or sublicensing keys. Anything in an open-source repo or Docker
image can be pulled out, and one person abusing it would get it revoked for every install at once. So the secret lives
only on the owner's server, and installs talk to the proxy instead.

### The proxy

A small ASP.NET service, `Romdex.CatalogueProxy`, that loads the real IGDB plugin with the owner's credentials and
answers the catalogue contract over HTTP. It's a middleman and nothing more: it has no route that passes arbitrary
IGDB queries through, so the credentials can't be used through it for anything else.

```
GET /v1/platforms                                     → CataloguePlatform[]
GET /v1/platforms/{id}/games?cursor=                  → { games: CatalogueGame[], next: cursor? }
GET /v1/games/{id}                                    → CatalogueGame, or 404
GET /v1/search?q=&platform=&limit=                    → CatalogueGame[]
GET /v1/health                                        → HealthReport
```

All `GET`, so they can be cached. Live, but kept cheap:

- **Its own cache.** Each answer the proxy gets from IGDB is kept (SQLite), for a day for games and platform pages
  and an hour for searches. Popular games are looked up by many installs; IGDB is asked once a day.
- **One request at a time for the same thing.** Identical requests in flight wait for the first, rather than each
  going to IGDB.
- **Cloudflare in front.** Served through a Cloudflare Tunnel, so the home server's IP and ports stay hidden.
  Responses carry `Cache-Control` headers, so Cloudflare answers repeats without reaching the home server at all.
- **IGDB's limit kept.** One queue to IGDB at its limit of about 4 requests a second. When the queue is too long, or
  IGDB is down, the proxy answers `503` with `Retry-After`, which the proxy plugin turns into
  `CatalogueUnavailableException`. The core then backs off and keeps the games it has, so an outage only delays
  identifying new files and searching.
- **Fair use.** A rate limit per IP, generous enough for identifying a new library.

Its own domain (a cheap one on Cloudflare) rather than the owner's personal one, so it can move or change hands
without breaking anyone's settings: the proxy plugin's only setting is its URL, defaulting to that domain.

### Before launch

- **Ask IGDB.** Serving IGDB data from one account to other people's installs is redistribution, which the
  per-user plugin isn't. It's non-commercial and credits IGDB, but the owner should describe this setup to IGDB and
  get their agreement before the proxy plugin is the default. If they say no, the per-user plugin still works, and
  the proxy could be rebuilt on another source without changes in Romdex.
- **Attribution.** IGDB credited wherever catalogue data shows, as its terms ask.

### What a source needs to give

For reference, and for any later catalogue plugin:

| Need | Why |
| --- | --- |
| Search by name, on a platform | Search, Review's Link, identifying files by name |
| Games by ID | identifying files by a hash lookup's ID, refreshing kept games |
| Releases with region and date | region tiers and dots, what to ask retrievers for |
| Alternate and regional names | matching DAT names, which are often the Japanese or European title |
| Game kinds and parent games | DLC, bundles, ports |
| IDs others use (IGDB especially) | Hasheous's hash → IGDB lookup, the crosswalk |
| Terms that allow keeping what's looked up | games the library has are kept |

Others considered:

- **Hasheous** proxies IGDB with an app key meant to be shipped, and already gives IGDB IDs by hash. Its IGDB proxy
  only gets games by ID and searches, which was why it was set aside when the plan was to sync whole platforms. Live,
  that's all the catalogue needs, so a Hasheous plugin could be a no-sign-in default that needs no proxy of the owner's
  (open question 1).
- **LaunchBox Games DB** is a free downloadable XML dump that works offline; its licence is unclear and its regional
  data thinner.
- **Wikidata** is openly licensed, but patchy on regional releases.
- **ScreenScraper** and **TheGamesDB** need keys, are rate limited, and are better kept as metadata sources.

## Open questions

1. **The no-sign-in default**: the owner's proxy, or Hasheous's IGDB proxy now that only search and lookups by ID are
   needed? Either way, **IGDB's agreement** for the owner's proxy (see [Before launch](#before-launch)).
2. ~~Regions~~: settled: preferences keep their regions, each under a catalogue region; game pages show the DATs' dumps
   where there are some, else the catalogue's regions. See [Owned, and 1G1R](#owned-and-1g1r).
3. ~~Stars and ratings~~: settled, see [Decisions so far](#decisions-so-far).
4. ~~Accepting identified copies by default~~: settled: files are matched by name and count as owned; verifiers check.
5. ~~Local games' visibility~~: settled: hidden until linked.
