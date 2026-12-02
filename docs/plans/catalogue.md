# Plan: a catalogue of games, with DATs as verifiers

Status: **draft for discussion**. Nothing here is built. The catalogue source is still to be chosen (see
[Choosing a source](#choosing-a-source)); everything else is written so that choice can be made late.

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

## Goals

1. A **catalogue** that is exhaustive for the platforms the owner enables and **atomic**: one entry per game, however
   many DATs, regions, revisions and platforms it has.
2. DATs kept, in a narrower role: **verifiers**. A file in a DAT is a verified dump of a catalogue release; a file not in
   any DAT can still be a copy of a game.
3. Retrievers ask for **a game on a platform**, in any format that platform uses, preferring verified dumps.
4. No library loses what it has: owned stays owned, and ignores, preferences, links, wishlists and requests carry over.

Not goals: changing how files are hashed, filed or played; changing metadata plugins beyond where their IDs feed linking.

## Decisions so far

| Question | Answer |
| --- | --- |
| Keep a permanent "DATs only, no online catalogue" mode? | **No.** The DAT-derived catalogue stays only through migration; afterwards a catalogue plugin is required. DAT entries no catalogue has still show (see [Local games](#local-games)). |
| Default for dumps no DAT lists ("identified")? | **Accept by default.** A verified dump is always preferred when one is offered; each platform can be set to verified only. |
| Catalogue source | **IGDB**, through two plugins: one that uses the user's own Twitch credentials, and one, the default, that goes through a proxy the owner hosts, so nobody has to sign in. See [Catalogue sources](#catalogue-sources). |
| Proxy: live or snapshots? | **Live**: the proxy answers each request as it comes, through a Cloudflare Tunnel, with caching to keep IGDB's load down. |

## Layers

| Layer | Plugin type | Answers | Today |
| --- | --- | --- | --- |
| Catalogue | `catalogue` (new) | What games exist, on which platforms, released where and when, under what names | the DATs |
| Verifiers | `verifier` (today's `index`) | Whether some bytes are a known-good dump, and which | the DATs |
| Metadata | `metadata` | What a game is about, covers, pictures, and IDs elsewhere | unchanged |
| Retrievers | `retrieval` (HTTP) | Where to get a copy | asked for DAT dumps |

The catalogue decides **existence** (owned, missing, ignored, 1G1R's unit). Verifiers decide **trust** (verified,
bad, outdated). Neither decides the other's question.

Naming: Melodex calls its catalogue plugins *index* plugins, so in the long run `index` is the natural name for the new
type. Renaming the existing contract now would break every DAT plugin's manifest, so the proposal is: new type
`catalogue`, today's `index` type shown as **Verifiers** in the UI and accepted under both names in manifests. Worth a
decision (open question 4).

## Vocabulary

| Term | Means | Today's nearest |
| --- | --- | --- |
| **Platform** | A console or computer, as Romdex knows it (`KnownSystems`). Several DATs can feed one platform. | `CatalogueSystem`, one per DAT |
| **Game** | One work in the catalogue, such as *Sonic Heroes*. Atomic across platforms. | `Games`, worked out each time |
| **Edition** | A game on one platform: what a platform page lists, what's owned or missing. | `Title` |
| **Release** | An edition in one region on one date, under the name it had there. | implied by dump regions |
| **Dump** | A DAT entry. Verifier data, linked to an edition. | `Dump` |
| **Copy** | Something the library has of an edition: a verified dump, or an identified set of files. | a whole `Dump` |

*Edition* is the word for "game on a platform" so that *title* can go; open to a better word.

## Data model

New tables, beside today's (which keep working until stage 6):

```
Platform        Id, Key (KnownSystems short name), Name
PlatformSource  Scheme, SourceId → PlatformId, Name, SyncedAt?, FullSyncAt?        (several per platform)
Game            Id, Scheme + SourceId (unique), Name, SortName, Kind, ParentGameId?, FirstReleased?,
                AlternateNamesJson, ExternalIdsJson, Local (bool), UpdatedAt
Edition         Id, GameId, PlatformId, Name?, IgnoredAt?, PreferredCopyId?          (unique: GameId+PlatformId)
Release         Id, EditionId, Region, Date?, Name?, Status                           (released, cancelled, …)
Crosswalk       Scheme, Value → GameId            (igdb:…, launchbox:…, wikidata:…, as Melodex's Crosswalk)

DumpLink        SystemName, TitleKey, DumpName? → EditionId, Method, Score, ConfirmedAt?
IdentifiedCopy  Id, EditionId, Region?, Languages?, Format, Method, CreatedAt
IdentifiedFile  CopyId, Sha1, Role (image, key, update, …)
```

As built in stage 2a, `Release` is `EditionRelease`, `Crosswalk` is `GameExternalIds`, and `SortName`,
`FirstReleased`, `Local`, `IgnoredAt` and `PreferredCopyId` wait for the stages that use them.

Notes:

- **ProviderId** as in Melodex: `igdb:1234`. A second catalogue plugin later merges through `Crosswalk`, so the
  schema doesn't assume one source. Version 1 runs one catalogue plugin at a time.
- **Game.Kind**: main game, DLC, expansion, bundle, remake, remaster, port, mod, episode, as the source has them.
  DLC and expansions point at their game with `ParentGameId`, which replaces `CatalogueImporter`'s "longest start of
  its name" rule for add-ons.
- **DumpLink** is keyed on names, like `PastMatch`, so links survive a DAT re-import, a DAT being replaced by another
  source's, and the dump leaving the DAT. A link without `DumpName` covers a whole clone group (today's `Title.Key`);
  one with it overrides for a single dump, for clone groups that mix games.
- **IdentifiedCopy** is a copy no DAT vouches for: the files, by SHA-1 as `ManualMatch` keys them, and what they are.
  Today's `ManualMatch` with a `TitleId` ("a version no DAT lists") becomes one; `ManualMatch` with a `DumpFileId`
  stays as it is, since it's a statement about a dump.

## File states

| State | Means | How |
| --- | --- | --- |
| **Verified** | Its hashes are a DAT dump's file, and the dump is linked to an edition | `LibraryMatcher`, unchanged |
| **Identified** | Part of an identified copy of an edition, but in no DAT | hash lookup, retriever, name match, or a person |
| **Unknown** | Neither | today's Review → Matching |
| **Bad** | Named as a dump file, but its hashes differ | unchanged |

**Outdated** and **Corrupted** stay as they are. A verified dump whose clone group isn't linked yet counts as owned of
a [local game](#local-games), never as unknown, so nothing a DAT recognises today drops out of the library.

Identification, in order of trust:

1. **A person**: Review's Search and Link, as today, but to an edition rather than a dump.
2. **A retriever's fetch**: files that arrive for a request were asked for as an edition. If no DAT matches them, they
   become an identified copy of it, provided they pass the platform's checks: a format the platform uses, readable
   containers, a plausible size and, where the format carries one, a matching title ID or serial. Anything that fails
   goes to Review as today.
3. **Hash lookup**: a metadata plugin's `LookUpAsync` already returns IGDB IDs for hashes (Hasheous); with the
   catalogue's crosswalk that names an edition.
4. **Name**: a file named as an edition's release, by `NameSuggestions`' word matching. Only ever a **suggestion** in
   Review, never automatic, since names are what hacks and translations borrow.

## Ownership and 1G1R

An edition is **owned** when the library has a whole copy of it: a whole verified dump (every disc, as today) or an
identified copy. Verified is preferred everywhere a copy is chosen (Play, Open in RomM, the copy a page shows first).

1G1R splits in two:

- **Which regions an edition came out in** comes from its catalogue releases, not from which dumps happen to exist.
  This is what the region dots and *wanted missing* use, and it's more accurate than today: a game released in Europe
  with no Europe dump yet is now visibly missing there.
- **Which copy within a region** is still chosen among dumps by `DumpNames` (revision, languages, kinds), since those
  details only exist in DAT names. `DumpNames` doesn't go away; it becomes verifier-side parsing.

**Region vocabulary.** Catalogues are coarser than DATs: IGDB has North America, Europe, Japan, Asia, Australia, New
Zealand, Korea, China, Brazil and Worldwide; DATs have France, Germany, Scandinavia and dozens more. Proposal: the
catalogue contract uses a small fixed list of **catalogue regions**, and each of Romdex's preference regions belongs to
one (France → Europe, USA and Canada → North America). An edition "came out in France" if it has a Europe release; a
dump of `(France)` covers the Europe release. Preferences keep their current fine-grained regions, so nobody's tiers
change. (Open question 5.)

## Local games

The catalogue won't have everything the DATs do: prototypes, betas, unlicensed and homebrew carts, demos, kiosk discs,
and plenty of obscure Japanese releases. Since the DAT-only mode goes, these need a home:

- A clone group that can't be linked becomes a **local game** (`Game.Local`): named, kinded and regioned from its DAT
  as titles are today, on its platform, with a badge saying it's from a DAT rather than the catalogue.
- Local games follow the platform's preferences like any other (prototypes and betas hidden by default, as now).
- Each catalogue sync tries to link local games again; when one links, it merges into the catalogue's game and
  everything pointing at it (ignores, wishlist, requests) moves with it.
- A person can link or merge one by hand in Review (see [Linking](#linking-dats-to-the-catalogue)).

This also means migration loses nothing: before any linking, every title is a local game.

## Linking DATs to the catalogue

Each DAT clone group (or single dump, for overrides) is linked to an edition. Methods, most trusted first, each
recorded on the `DumpLink` with a score:

1. **Person.** Always wins and is never undone by a sync.
2. **Crosswalk ID.** A metadata plugin gave a dump an ID the catalogue knows, such as Hasheous's IGDB ID (already in
   `DumpArt.IdsJson`). Automatic.
3. **Clone group.** Dumps Retool's or the DAT's clone lists put together share a link. A group whose dumps' IDs
   disagree is not linked automatically and goes to Review.
4. **Exact name.** The DAT title's key (`Games.Key`) equals the name or an alternate name of exactly one game released
   on that platform. Automatic.
5. **Close name.** `NameSuggestions`' word match against names and alternate names on that platform. A **suggestion**
   only, in a new Review tab.

**Review → Links** (new tab): clone groups with a suggestion or a conflict, each with the DAT name, its suggested
edition, how alike they are, and Accept, Search, Make local and Ignore. **Accept all** works as under Matching, with
the same warning below 65%.

Compilations (one dump, several games) link to the catalogue's bundle game where it has one, otherwise stay local.

## Contracts

### Catalogue plugin (new, contract 1.0)

Built in stage 2a: `src/Romdex.Contracts/Plugins/Catalogue/ICataloguePlugin.cs`.

```csharp
public interface ICataloguePlugin : IPlugin
{
    string Scheme { get; }   // "igdb": the same for the direct and proxy plugins, so either can take over

    Task<IReadOnlyList<CataloguePlatform>> ListPlatformsAsync(CancellationToken ct);

    /// One page of the platform's games, changed since `changedSince` (all when null); `Next` asks for the following one.
    Task<CataloguePage> ListGamesAsync(string platformId, DateTimeOffset? changedSince, string? cursor, CancellationToken ct);

    Task<CatalogueGame?> GetGameAsync(string gameId, CancellationToken ct);

    /// For Review's Search and Link: by name, optionally on one platform.
    Task<IReadOnlyList<CatalogueGame>> SearchAsync(string text, string? platformId, int limit, CancellationToken ct);
}

record CataloguePlatform(string Id, string Name, string? Abbreviation, IReadOnlyList<string>? AlsoKnownAs);
record CataloguePage(IReadOnlyList<CatalogueGame> Games, string? Next);
record CatalogueGame(string Id, string Name, CatalogueGameKind Kind, IReadOnlyList<CatalogueRelease> Releases,
    IReadOnlyList<CatalogueName>? OtherNames, string? ParentId, string? VersionOfId, IReadOnlyDictionary<string, string>? Ids,
    DateTimeOffset? Changed);
record CatalogueRelease(string PlatformId, string? Region, string? Date, CatalogueReleaseStatus Status);
```

- Platforms are mapped to Romdex's platforms (`KnownSystems`) by name, short name and other names. Several of a
  catalogue's platforms can be one of Romdex's (IGDB's NES and Family Computer are both the NES). A way for the owner
  to fix a mapping is still to come.
- Paged with a cursor rather than an async stream, so the contract maps straight onto the proxy's `GET` requests and a
  platform of several thousand games never sits in memory. `changedSince` lets a refresh fetch only what changed; every
  30 days all of a platform's games are read again, for what that misses.
- Same conventions as the other contracts: `null` for not found, `CatalogueUnavailableException` for try later, no
  caching in the plugin, rate limits from the manifest.
- Not yet done: a game the catalogue deletes isn't removed from Romdex's copy. Nothing refers to games yet, so this
  waits for stage 3.

### Verifier plugin (today's index contract, 1.0 → 1.1)

Unchanged in shape. 1.1 only adds an optional `IndexSystem.Platform` hint (a `KnownSystems` short name), so a DAT whose
name Romdex doesn't recognise can still be put under the right platform. Manifests may say `verifier` or `index`.

### Metadata plugin

Unchanged. `DetailsAsync` and `ImagesAsync` keep working off IDs; `GameImageQuery` gains the platform and edition
names alongside the DAT names, so sources that only know catalogue names can answer.

### Retrieval contract (1.0 → 1.1, additive)

Old plugins ignore the new fields and keep working with `Dumps` as today.

```
RetrievalTarget  + Game:      { Name, AlternateNames, Ids }          ids such as igdb, by scheme
                 + Platform:  { Short, Name }
                 + Releases:  [{ Region, Name, Date }]              wanted regions first
                 + Formats:   ["iso", "pkg+rap", "folder", …]       what the platform accepts, preferred first
                 + VerifiedOnly: bool
                 Dumps        unchanged: the verifier's dumps, may now be empty

Candidate        + Region?, + Formats?                              what the plugin thinks it is
```

A target with no dumps (a game no DAT lists, or a platform with no DAT) is only sent to plugins whose manifest says
they search by game (`search-by-game` capability), so a hash-only retriever is never asked for something it can't
verify. Ranking keeps today's order and adds: verified before identified, then the platform's format order.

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

Filing and Play learn these formats in stage 5, not before.

## Settings

- **Plugins → Catalogue**: IGDB (proxy) by default, needing nothing; or IGDB with your own Twitch credentials. Which platforms to sync (default: those with a DAT or with games
  in the library), and how often to refresh (default weekly).
- **Platform preferences**: today's region tiers and languages, plus **Verified dumps only** (default off, per the
  decision above).

## Size and syncing

Only enabled platforms are synced. For scale: IGDB has a few hundred thousand games overall, but a single platform is
hundreds to low thousands (PS2 about 4,000), so a full first sync of a typical setup is tens of thousands of games: a
few minutes at a source's usual rate limit, and a few MB in SQLite. Later syncs ask only for what changed. A sync is a
scheduled task, like today's DAT refresh, and runs the linker afterwards.

## Migration

Done once, as a scheduled task with a summary, after stage 4 is in:

| Today | Becomes |
| --- | --- |
| `CatalogueSystem` (one per DAT) | verifier systems, grouped under `Platform` by `KnownSystems` |
| `Title` | an `Edition`, via its `DumpLink`; a local game where unlinked |
| `Title.IgnoredAt` | `Edition.IgnoredAt` |
| `Title.PreferredDumpId` | `Edition.PreferredCopyId`, pointing at that dump's copy |
| `ManualMatch` with `TitleId` | an `IdentifiedCopy` of the edition |
| `ManualMatch` with `DumpFileId` | unchanged |
| `WishlistEntry.TitleId` | its edition; `DumpId` unchanged |
| `Request.TitleId`, `Download.TitleId` | its edition |
| `DownloadDump.DumpId`, `Download.WantedDumpId` | unchanged |
| `Mark` (kind Game, by title ID) | the edition, or the game: open question 7 |
| Preferences by DAT system name | by platform; where two DATs of one platform had different preferences, the one with the most titles wins and the owner is told |
| `GameAbout`, `DumpArt` | `GameAbout` keyed by game; `DumpArt` unchanged |

Two titles that link to the same edition (No-Intro and Redump PSP entries of one game, say) merge: an ignore on either
ignores both, wishlists merge, the most recent preference wins. The summary lists every merge.

API: endpoints keyed by title ID keep answering for a release, mapping old IDs to editions, and are marked deprecated.

## Stages

Each ends with the app working and its tests passing.

1. **This design**, agreed.
2. **Catalogue contract and the IGDB plugins**, syncing into the new tables beside the DAT catalogue. No UI beyond the
   plugins' setup and a sync count.
   - 2a. **Built, but not yet run against live IGDB.** The IGDB plugin, with the owner's own Twitch credentials. Done when a sync of the owner's platforms is
     complete and refreshes incrementally.
   - 2b. The proxy service and the proxy plugin, run on the owner's server behind a Cloudflare Tunnel. Done when an
     install with no credentials syncs the same catalogue as 2a, and a second sync of the same platform reaches IGDB
     only for what changed.
3. **Linking**, with Review → Links. Done when most clone groups link automatically on a real library (target: 90%
   of verified, non-prototype dumps) and the rest show as suggestions or local games.
4. **Views move to the catalogue**: platform pages list editions, game pages list releases and copies, 1G1R and region
   dots use catalogue releases, DATs become verifiers. Migration runs here. Done when every owned title before is
   owned after, checked by a test over a migrated copy of a real database.
5. **Retrieval and identified copies**: retrieval contract 1.1, formats per platform, verified-only setting, identified
   copies from retrievers, hash lookup and Review. Filing and Play handle the new formats.
6. **Remove the old path**: `Title`, the DAT-as-catalogue import, and the deprecated endpoints.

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
GET /v1/platforms/{id}/games?since=&cursor=           → { games: CatalogueGame[], next: cursor? }
GET /v1/games/{id}                                    → CatalogueGame, or 404
GET /v1/search?q=&platform=&limit=                    → CatalogueGame[]
GET /v1/health                                        → HealthReport
```

All `GET`, so they can be cached. Live, but kept cheap:

- **Its own cache.** Each answer the proxy gets from IGDB is kept (SQLite), for a day for platform pages and games
  and an hour for searches. A thousand installs syncing PS2 the same week cost IGDB one sync, not a thousand.
- **One request at a time for the same thing.** Identical requests in flight wait for the first, rather than each
  going to IGDB.
- **Cloudflare in front.** Served through a Cloudflare Tunnel, so the home server's IP and ports stay hidden.
  Responses carry `Cache-Control` headers (a day for platform pages and games), so Cloudflare answers repeats without
  reaching the home server at all.
- **IGDB's limit kept.** One queue to IGDB at its limit of about 4 requests a second. When the queue is too long, or
  IGDB is down, the proxy answers `503` with `Retry-After`, which the proxy plugin turns into
  `CatalogueUnavailableException`. The core then backs off and keeps the catalogue it has, so an outage only delays
  updates.
- **Fair use.** A rate limit per IP, generous enough for a first sync of every platform.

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
| Games per platform, listable in full | sync and "missing" |
| Releases with region and date | region tiers and dots |
| Alternate and regional names | linking DAT names, which are often the Japanese or European title |
| Game kinds and parent games | DLC, bundles, ports |
| A changed-since query | weekly refresh |
| IDs others use (IGDB especially) | Hasheous's hash → IGDB lookup, the crosswalk |
| Terms that allow storing it locally in a self-hosted app | the whole design keeps a local copy |

Others considered:

- **Hasheous** proxies IGDB with an app key meant to be shipped, and already gives IGDB IDs by hash, but its IGDB proxy
  only gets games by ID and searches; it can't list a platform's games, so it can't make the catalogue exhaustive.
- **LaunchBox Games DB** is a free downloadable XML dump that works offline; its licence is unclear and its regional
  data thinner.
- **Wikidata** is openly licensed, but patchy on regional releases.
- **ScreenScraper** and **TheGamesDB** need keys, are rate limited, and are better kept as metadata sources.

## Open questions

1. **IGDB's agreement** to the proxy (see [Before launch](#before-launch)).
2. **Word for "game on a platform"**: edition, or something else?
3. **Accepting identified copies by default**: the checks in [File states](#file-states) are the guard. Is a
   retriever's word plus those checks enough, or should identified fetches wait in Review the first time a retriever
   brings one?
4. **Renaming**: new type `catalogue` and today's `index` shown as Verifiers (proposed), or rename now?
5. **Regions**: catalogue regions with Romdex's regions under them (proposed), or teach preferences catalogue regions?
6. **Local games' visibility**: should prototypes, betas and demos with no catalogue entry show by default, as they do
   today when the preferences allow, or be hidden until linked?
7. **Stars and ratings**: on a game across platforms, or on each edition as today?
