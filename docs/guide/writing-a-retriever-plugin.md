# Writing a retriever

A retriever is a small web service, in its own container, that brings dumps to Romdex. It can do either or both
of these:

- **search:** offer dumps of a game someone asks for, such as with **Get**;
- **list:** hand over what arrived by itself, such as files dropped into a folder.

Either way, it writes the files into a folder Romdex gives it, and Romdex works out what they are. A plugin never has
to identify anything. What a verifier knows by its checksums is filed as that dump. For a game asked for by its name,
a copy no verifier knows is filed when its name says it's the game and it's in a format the platform takes, unless
the platform takes verified dumps only. Whatever the plugin says, nothing else is filed unless someone accepts it.

Romdex's own retrievers are short examples to start from, each in a repository of its own:

- [`romdex-retriever-inbox`](https://github.com/dextrd/romdex-retriever-inbox) (Python) lists and searches a folder;
- [`romdex-retriever-dumps`](https://github.com/dextrd/romdex-retriever-dumps) lists what dumping tools write;
- [`romdex-retriever-prowlarr`](https://github.com/dextrd/romdex-retriever-prowlarr) searches Prowlarr and downloads
  with qBittorrent, with a check of its own;
- [`romdex-retriever-archive`](https://github.com/dextrd/romdex-retriever-archive) searches an index of archive.org
  items it keeps itself, refreshed on a schedule or by a check;
- [`romdex-retriever-minerva`](https://github.com/dextrd/romdex-retriever-minerva) finds dumps in Minerva Archive's
  collection torrents and downloads just them with qBittorrent.

They're built on two Python libraries you can use too, installed from their release tarballs:

- [`romdex-retriever-kit`](https://github.com/dextrd/romdex-retriever-kit) is the contract: its models, the HTTP API
  built from the handlers you register (`@retriever.on_search`, `on_list`, `on_fetch`, `check`), the manifest's
  capabilities and checks worked out from them, fetch jobs with progress and cancelling, and the staging volume's
  rules;
- [`romdex-retriever-qbit-kit`](https://github.com/dextrd/romdex-retriever-qbit-kit), on top of it, for plugins that
  download with qBittorrent: reading torrents, the qBittorrent settings and their health, and fetching only the
  files of a dump from a torrent into staging, as reflinks where the disk can.

Neither is needed: any language that serves the contract below will do.

You're responsible for what your plugin fetches.

## The contract (version 1.2)

Bodies are JSON, with camelCase names. Romdex sends the instance's settings with every call, so a plugin keeps no
setup of its own; the only state it keeps is the fetches it's running.

| Call | Body | Answer |
|---|---|---|
| `GET /v1/manifest` | | the manifest |
| `POST /v1/health` | `{settings}` | `{status, message}` |
| `POST /v1/checks/{id}` | `{settings}` | `{passed, message}`, for each check the manifest offers |
| `POST /v1/search` | `{settings, target, limit}` | `{candidates}`, with the `search` capability |
| `POST /v1/list` | `{settings}` | `{candidates}`, with the `list` capability |
| `POST /v1/fetch` | `{settings, jobId, target, candidate, stagingDirectory}` | a fetch status, as soon as the fetch is accepted (202) |
| `GET /v1/fetch/{jobId}` | | a fetch status |
| `DELETE /v1/fetch/{jobId}` | | 204, with the `cancel` capability |

An error is `{"error": "…", "code": "…"}` with a 4xx or 5xx status. The message is shown to people, so say what's
wrong in words. `code` is optional; `source-unavailable` (503) says the plugin's source, such as its folder, isn't
there.

### The manifest

```json
{
  "id": "example.retrieval.folder",
  "name": "My folder",
  "version": "0.1.0",
  "type": "retrieval",
  "contractVersion": "1.2",
  "description": "One sentence, shown when it's added.",
  "homepage": "https://…",
  "capabilities": ["search", "list", "cancel"],
  "settingsSchema": { "type": "object", "properties": { … } },
  "access": { "network": ["example.org"], "files": ["staging (write)"] },
  "checks": [{ "id": "login", "title": "Test login", "description": "…" }]
}
```

`settingsSchema` is a JSON Schema object. Romdex draws a form from it under **Settings → Plugins**, with each
property's `title`, `description` and `default`. `access` says what the plugin reaches, for people deciding whether to
run it.

`health.status` is `healthy`, `degraded` or `unhealthy`.

### The target

Search and fetch get the game Romdex wants, by its name on a platform, as the catalogue of games has it, and with
every dump the verifiers' DATs list of it, the one the user prefers first:

```json
{
  "system": "Nintendo - Game Boy",
  "title": "Pixel Pond",
  "game": { "name": "Pixel Pond", "otherNames": ["ピクセルポンド"], "ids": { "igdb": "12345" } },
  "platform": { "short": "GB", "name": "Game Boy" },
  "releases": [{ "region": "USA", "date": "1990-04-01" }, { "region": "Japan" }],
  "formats": ["gb"],
  "verifiedOnly": false,
  "dumps": [
    {
      "name": "Pixel Pond (USA)",
      "regions": ["USA"],
      "serial": "DMG-XXXX-USA",
      "files": [{ "name": "Pixel Pond (USA).gb", "size": 32768, "crc32": "…", "md5": "…", "sha1": "…" }]
    }
  ],
  "dumpName": null,
  "addOn": null
}
```

- Search by `game.name`, or one of its `otherNames`, on `platform`. `releases` are the regions it came out in, as
  DATs name regions, the most wanted first; a request for some regions sends only those.
- `formats` are what the platform takes, the most wanted first, such as `iso`, `folder`, `pkg+rap`, `cue+bin` or
  `chd`; `any` for a platform that takes any game file.
- `dumps` may be empty, when no verifier lists the game. A plugin that fetches by checksum has nothing to look for
  then; one that searches by name does. Any of the dumps will do, unless `dumpName` names the one wanted.
- With `verifiedOnly`, offer only what matches one of `dumps` by its checksums.
- `game`, `platform`, `releases`, `formats` and `verifiedOnly` are new in 1.1. A 1.0 plugin ignores them; a request
  started before Romdex had them sends none.
- `addOn` (1.2) is set when the target is a game's update or DLC rather than the game itself:

  ```json
  { "kind": "Update", "game": "Pixel Pond", "version": "v65536", "titleIds": ["0100AAAA00000800"], "files": [] }
  ```

  `title` is then the update's or DLC's own name, which for an update is the game's. Search for one of `titleIds`, and
  for an update its `version`, where your source can; `files` has what checksums its catalogue gives. Romdex passes
  over an offer whose `name` (or `dumpName`) doesn't have one of the `titleIds`, and for an update the version, as
  in `Pixel Pond [0100AAAA00000800][v65536].nsp`, so a plugin that knows nothing of add-ons can't fetch the game in
  its place.

A listed candidate is fetched with no target.

### Candidates

```json
{
  "candidateId": "anything the plugin needs to fetch it",
  "name": "Pixel Pond (USA)",
  "source": "Where it's from, for people",
  "dumpName": "Pixel Pond (USA)",
  "url": "https://…",
  "format": "zip",
  "size": 32768,
  "verified": true,
  "score": 0.9,
  "notes": "A dumper's log, or anything else that helps whoever reviews it",
  "region": "USA",
  "formats": ["gb"]
}
```

Only `candidateId`, `name` and `source` are needed.

- `candidateId` is opaque to Romdex and comes back unchanged to `/v1/fetch`, so put everything the fetch needs in it.
- `verified` says the source's own checksums match the target's.
- `score` is from 0 to 1.
- `notes` is plain text.
- `region` (1.1) is the region it's from, as DATs name regions. Without it, Romdex reads the region from `name`, as a
  No-Intro or Redump name gives it, such as `(USA)`: name a candidate so where you can.
- `formats` (1.1) are which of the target's it holds.

Romdex tries offers in the order of the platform's region tiers, by each one's region, then those whose `verified`
is true, then by the platform's formats, then `score`; among equals, in each plugin's own order. It passes over one of
a region never to be fetched, and, with `verifiedOnly`, one whose `verified` is false.

Romdex stages each listed candidate once, by its ID. A plugin that keeps something in place after staging it, and
lists it again, should give it a new ID only when it changes.

### Fetching

Romdex creates `stagingDirectory`, relative to the staging volume (`/staging`), and makes it writable by anyone. Write
the files there, then answer status calls until the fetch is done:

```json
{ "jobId": "…", "state": "completed", "progress": 1, "files": [{ "path": "Pixel Pond (USA).gb", "size": 32768 }] }
```

`state` is `queued`, `running`, `completed`, `failed` (with `error`) or `cancelled`. `progress`, from 0 to 1, is
shown while it runs. `files` are relative to `stagingDirectory`.

- Refuse a `stagingDirectory` that would leave the staging volume.
- Make the files readable and writable by others, since the core and the igir worker run as other users.
- If the plugin restarts, a status call for a job it doesn't know gets a 404. Romdex marks the arrival failed, and
  **Retry** fetches it again.

Archives can stay archives: Romdex reads zips and 7z archives, CHDs and RVZs. A disc should keep its cue sheet with its
tracks, in one folder. A game that's a folder, such as a PS3 game's (`PS3_GAME` inside it), a Vita game's (`sce_sys`)
or a Wii U game's (`meta`), is written unpacked, as that folder: Romdex places it in the library whole.

A copy no verifier knows is filed under the catalogue's name for the game, with the tags in brackets from the name
it came with, such as `(USA) (Rev 1)`. Its file names, or the name of the folder holding them, are what Romdex reads
it by, so keep the game's name in them.

## Adding it

Run the container on the same network as Romdex, then add it under **Settings → Plugins → Retrievers → Another plugin**,
by its address, such as `http://my-plugin:8080`. Mount the staging volume into it at `/staging`.

Next: [Configuration](configuration.md).
