# AnimeThemes for Shoko

A plugin for [Shoko Server](https://shokoanime.com) 6.0 that fills in the
openings and endings your library lacks with videos from
[AnimeThemes.moe](https://animethemes.moe). Each file becomes the AniDB
**credits** entry it belongs to ("Opening 1", "Ending 2"), so Shoko manages
it like any other file, and Jellyfin shows it through Shokofin as a theme
video of the series.

Your own files always win. A theme you have in any form is never fetched,
nothing is ever overwritten, and a scan is a dry run until you say otherwise.

**Requires Shoko Server 6.0 or later.** Tested on Shoko Server 6.0.1.

SPDX-License-Identifier: GPL-3.0-only

> **Early release.** This plugin is new. It starts off and in dry run: with
> **Enabled** off a scan downloads nothing, and with **Dry run** on it only
> lists what it would fetch. Press **Scan library** and check the **Report**
> before you turn dry run off. Issues are welcome on
> [GitHub](https://github.com/zacaronii/shoko-plugin-animethemes/issues).

## Installing

### From Shoko's plugin repositories

1. In Shoko's Web UI, open **Settings → Plugin Management → Repositories**
   and add:

   ```
   https://raw.githubusercontent.com/zacaronii/shoko-plugin-animethemes/metadata/manifest.json
   ```

2. Browse the plugins, find **AnimeThemes** and install it. New releases are
   offered there as updates.
3. Restart Shoko. The log lists `Initialized plugin "AnimeThemes"`.

### By hand

1. Download `AnimeThemes-v<version>-any.zip` from the
   [releases](https://github.com/zacaronii/shoko-plugin-animethemes/releases), or build the
   plugin (see [Building](#building)).
2. Stop Shoko.
3. Unzip the release, or copy the contents of `out/linux-x64/`, into Shoko's
   data folder under `plugins/AnimeThemes/`. For the Docker image, this is
   `/home/shoko/.shoko/Shoko.CLI/plugins/AnimeThemes/`.
4. Start Shoko. The log lists `Initialized plugin "AnimeThemes"`.

### Then

1. In **Settings → Import**, add `.webm` to the video extensions; Shoko's
   default list does not have it, and the page warns until it does.
2. In **Settings → Hashing & Release**, enable the **AnimeThemes** release
   provider. It answers only for the plugin's own files, so it can stay
   first; then AniDB is never asked about files it cannot know.
3. Open **Settings → Plugins → AnimeThemes**, check the drop folder, and press
   **Scan library**. Read the report. When it looks right, turn **Enabled**
   on and **Dry run** off.

## How it works

1. **Find the anime.** For each Shoko series, the plugin asks AnimeThemes
   which anime lists that AniDB ID. Series AnimeThemes does not know by
   AniDB ID are tried by their AniList, then MyAnimeList IDs, taken from the
   [anibridge mappings](https://github.com/anibridge/anibridge-mappings)
   file (downloaded once a day and cached).
2. **Decide per theme** (OP1, ED2, ...). See *Fill only* below.
3. **Pick the video.** From the version used for most of the episodes you
   have: creditless first, then Blu-ray, then the highest resolution up to
   your limit, then no lyrics, no dialogue subtitles, and no overlap with
   the episode. NSFW versions can be left out; spoiler versions are left out
   by default.
4. **Hand it to Shoko.** The file is written to `AnimeThemes/` in one of
   Shoko's drop source folders (written to a temporary name first, then
   moved into place, never over an existing file) and Shoko is told about it.
   Shoko hashes it and asks its release providers what it is. This plugin is
   also a release provider: it recognises its own downloads (by path and
   size, or by hash) and links each to its AniDB credits entry. Shoko's own
   relocation rules then move the file wherever your other files go.

Every file the plugin writes is recorded (path, size, SHA-256, the AniDB
episode) in its ledger (`ledger.json` in the plugin's data folder). **Undo
all** removes the ones that are unchanged, through Shoko. A record whose
file the plugin cannot find is kept when it has no Shoko file ID (the file
may only have moved) or when its folder cannot be reached (a drive that is
away).

### Fill only

A theme is left alone when any of these holds:

- the AniDB credits entry it would fill already has a file that is not the
  plugin's;
- the series has a creditless file for that slot by name: `NCOP1`, `NCED`,
  `NC OP 2`, `Creditless Opening 2`, `Clean ED`, `Textless OP`,
  `Non-Credit Ending`. This looks at the series' files and at unrecognized
  files in the series' folders and their subfolders (a rip's `Extras/`);
- a file of the series has a release marked creditless whose original name
  says which slot it is;
- the plugin fetched it before.

If your own file for a slot turns up after the plugin filled it, the next
scan removes the plugin's copy (when unchanged), so nothing is doubled. A
dry run only lists it.

The plugin only does this when it can tell its copy from yours: it knows
Shoko's file ID for its copy, or the copy is still where the plugin wrote
it. Otherwise the slot shows as "record kept" and nothing is removed.
Records from before 0.3.1 have no file ID; the plugin fills it in from Shoko
when one location is clearly its copy, and **Rebuild the ledger** does the
rest.

One scan removes at most 10 of the plugin's records, or a fifth of the
ledger when that is fewer (at least 1). A scan that would remove more
removes none, logs a warning and says so on the page ("held back"). If it is
meant, press **Yes, let the next scan remove them**: the next scan may then
remove up to that many.

A slot without an AniDB credits entry (AniDB lists no "Opening 2" for the
anime) is skipped: Shoko would have nowhere to put the file.

## How it shows in Jellyfin (Shokofin)

Shokofin's virtual file system builds each series folder from Shoko's files.
A file linked to an AniDB credits entry is an extra of type *theme video*,
and with Shokofin's default **Add credits as theme videos** it is linked into
the series' `backdrops` folder. Jellyfin plays it in the background of the
series page when **Theme videos** is turned on in your display settings
(per user, per client). With **Add credits as special features** it also
appears under the series' extras.

Files dropped beside a series in the media folder do not reach Jellyfin:
the virtual file system only carries what Shoko knows. That is why the
plugin hands everything to Shoko.

## The page

Shoko 6's Web UI has no settings page for a plugin, so the plugin brings its
own: **Settings → Plugins → AnimeThemes** (admins only).

- **Scan library**: lists, per series, what it would fetch, what you already
  have and why anything else is skipped. With **Enabled** on and **Dry run**
  off it also fetches, up to the per-scan limit, at the import pace (below).
- **Stop**: stops the running scan or undo after its current step, and
  cancels a paced import's remaining batches.
- **Undo all**: removes every unchanged file the plugin wrote (asks first).
- **Rebuild the ledger**: finds the plugin's files Shoko still knows (Shoko
  keeps the release the plugin gave each one) and lists the ones the ledger
  lacks. **Restore** writes their records, so Undo all covers them again. A
  theme the ledger already has is left out, and so is a file Shoko has in
  more than one place when none is clearly the plugin's copy. The slot
  (OP1, ED2) comes from the release (its comment and AnimeThemes name), the
  file name's tag (`[ED1]`) or title (`Ending 1`, `Opening 1a`; a bare
  `Opening` is 1), and the AniDB credits title. A file is restored only when
  at least one of these names the slot and none disagrees. The API is
  `POST /api/plugin/animethemes/rebuild` (`?dryRun=false` to restore).
- **Export the files I need**: the file names the last scan's plan still
  needs, for a torrent first fill (below). Runs a dry run first if there is
  no scan yet.

The **Report** says when the last scan ended and whether it was a dry run or
live ("Last scan: 28/11/2026, 14:02, live"), then sums it up: a dry run in the
future tense (what a live scan would fetch, copy and skip), a live scan in the
past tense (fetched, copied from the local collection, already had, skipped
and failed, with the reasons counted). The last report is kept in the
plugin's data folder (`last-scan.json`), so it survives a Shoko restart. The
per-series list is collapsed; opened, it has a name filter, chips to show one
kind only (with counts), problems (failed, skipped) first, and one row per
series that opens for its themes.

| Setting | Default | Meaning |
|---|---|---|
| Enabled | off | Scans may download. |
| Dry run | on | Scans only list. |
| Openings / Endings / Insert songs | on / on / off | Which kinds. AniDB rarely has credits entries for insert songs. |
| Creditless videos only | off | Skip a theme that has no creditless video instead of taking one with credits. |
| Skip versions marked NSFW | off | AnimeThemes marks many ordinary endings NSFW. |
| Skip versions marked as spoilers | on | Jellyfin plays theme videos before you have watched the series. |
| Audio only (.ogg) | off | Fetch the audio file instead. Not recommended: Shokofin shows credits as theme *videos*, and Shoko must accept `.ogg`. |
| Highest resolution | 1080p | |
| Drop folder | first watched drop source | Where files are put for Shoko to pick up (see *Drop folder* below). |
| Only these / Never these AniDB IDs | empty | Series scope. |
| Local AnimeThemes collection | empty | A folder holding AnimeThemes files (e.g. the backup torrent); a file found there by name and size is copied instead of downloaded. |
| Import pace | Gentle | How fast files go into Shoko's drop folder; see *Import pace*. |
| Most downloads from AnimeThemes per scan | 20 | Politeness to AnimeThemes; copies from the local collection are not limited (still one at a time). Separate from the import pace. |
| Seconds between downloads from AnimeThemes | 15 | |

### Drop folder

Files go into an `AnimeThemes/` folder inside one of Shoko's managed
folders that is a **drop source**. Left at its default, the plugin takes the
first drop source Shoko watches for new files (the one with the lowest ID in
**Settings → Import → Managed folders**); if none is watched, the first drop
source. Pick one on the page to choose it yourself. Shoko must be able to
write there.

Before each file the plugin checks that the folder's drive has room for it
plus 1 GB to spare, and skips the theme (with the reason) when it has not.

## Import pace (sparing AniDB)

Each new credits file Shoko links makes Shoko refresh that anime from AniDB.
A big first import (about a thousand files over some 250 series in a few
minutes) caused hundreds of AniDB refreshes and a temporary AniDB ban. So by
default the plugin writes files into the drop folder in batches:

- **Gentle** (default): at most 25 files per batch, 30 minutes apart. All of
  a show's files go in the same batch when they fit, so Shoko can fold some
  of its refreshes together; a show with more than 25 is split.
- **Custom**: choose the size, the wait, and whether a batch counts files or
  anime (by anime, all of each show's files, at most N shows per batch).
- **Fast**: everything at once, as before 0.3.0. Fine if AniDB is not your
  main provider or you don't mind.

The pace counts files written, whether downloaded or copied from the local
collection. Downloads from AnimeThemes keep their own limits (most downloads
per scan, seconds between downloads).

A scan with more than one batch keeps running in the background; the page
shows "Batch 3 of 10 written, next at 14:30". **Stop** cancels the remaining
batches. There is no saved queue: the next scan plans again from what is on
disk (what was written is "already had"), and its first batch waits until
the pace allows, counted from the last file written, also across Stop and a
Shoko restart. A download that fails (no connection, or nothing coming for a
minute) is listed as failed and the scan goes on; the next scan tries it
again. A scan interrupted by a restart is shown as such; press
**Scan library** to go on.

## Being polite to AnimeThemes

AnimeThemes is run by volunteers. The plugin uses its GraphQL API
(`graphql.animethemes.moe`, 90 requests a minute; the plugin uses at most 20),
looks anime up 25 at a time, downloads one file at a time with a pause
between, and stops at a per-scan limit. AnimeThemes asks people who want
hundreds of themes to use its full backup torrent instead of the site: if
your first dry run lists hundreds, see the next section. AnimeThemes may not
be used for commercial purposes.

Downloads only come from AnimeThemes' own hosts (`animethemes.moe` and its
subdomains, over https). A download stops, and its partial file is deleted,
as soon as it goes past the size AnimeThemes gave for the file, or past
300 MB when no size is given (a theme video is rarely a third of that).

## Big first fill (AnimeThemes torrent)

The plugin has no torrent client in it; it exports a list and a small script
tells qBittorrent to fetch only those files.

1. **Why**: AnimeThemes asks bulk users to take its backup torrent, posted in
   its Discord, rather than hundreds of downloads from the site.
2. Get the `.torrent`. Where to look, in order:
   - **AnimeThemes' Discord** (linked from their FAQ at animethemes.moe/about/faq,
     section "Backup Torrent"): the official place, updated about quarterly.
   - Note: in November 2026 the Discord's torrent link was broken, and people
     asking in their chat were pointed to the same snapshots on **nyaa.si**.
     If that happens to you, search there for the exact title
     *AnimeThemes.moe - OP/ED Collection Video Backup* and take the newest dated
     **Video** one, not the Audio one (that is only for audio-only mode).
   - It's one large snapshot of their whole collection (hundreds of GB); step 6
     downloads only the files your library needs.
3. Add it to qBittorrent **paused** (untick *Start torrent*), saving into a
   folder Shoko can read.
4. On the plugin page, open **Settings**, then the collapsed **More** section,
   set **Local AnimeThemes collection** to that folder (as Shoko sees it; the
   folder may need adding to Shoko's container, read-only is enough) and save.
5. Run a dry-run scan, then **Export the files I need**: it shows the count
   and total size and links the list (`.txt`, one AnimeThemes file name per
   line; `.tsv` adds sizes). The links carry a single-use token valid for a
   minute, never your API key. Scripts can fetch the same from
   `/api/plugin/animethemes/needed-files.txt`, `.tsv` or `needed-files`
   (JSON), with Shoko's API key as the `apikey` header.
6. Run the script (Python 3, no packages), first with `--dry-run`:
   ```sh
   scripts/qbittorrent-select.py --url http://localhost:8080 \
       --username admin --torrent "AnimeThemes" --list animethemes-needed-files.txt --dry-run
   ```
   The qBittorrent password comes from the `QBT_PASSWORD` environment
   variable, or the script asks for it when that is unset. Never write it
   into a file in this repository or into a command you keep (typed inline,
   it lands in your shell history): type it when asked, or set
   `QBT_PASSWORD` from your password manager in that shell.

   It sets every file of the torrent to *do not download* and then the
   listed ones to normal priority, and reports matched, missing and left-out
   counts and the size selected. It never deletes anything.
   qBittorrent then shows more to download than the list's size: a torrent
   is fetched in pieces, and a piece holding the edge of a wanted file also
   holds the edge of its neighbour, so those partial neighbours come along.
   They're never seeded as whole files and can be ignored.
7. Resume the torrent (or run the script again with `--resume`) and wait.
8. Turn **Dry run** off (and **Enabled** on) and scan: each file found in the
   folder by name and size is copied instead of downloaded, with no per-scan
   limit, at the import pace (Gentle by default: hundreds of files take some
   hours, to spare AniDB). Themes missing from the torrent are downloaded from AnimeThemes, up
   to the per-scan download limit.

Other clients: the list is plain text, one file name per line; most clients
can select files by name with a little scripting.

## Changes

- **0.3.3**: the ledger rebuild works for older releases. Shoko keeps no
  release metadata, so 0.3.2 found no theme slug and restored nothing. The
  slot now comes from the release's comment and AnimeThemes name, the file
  name's `[OP1]` tag or `Opening 1` title, and the AniDB credits title. A
  file whose sources disagree is left out, with the reason.
- **0.3.2**: the ledger is never emptied by a guess. A record without a
  Shoko file ID whose file is not at its path is kept ("record kept"),
  never taken as replaced by your own file: 0.3.1 dropped such records when
  Shoko's renamer had moved the files (no files were lost). One scan removes
  at most 10 records (or a fifth of the ledger) unless you confirm on the
  page. New **Rebuild the ledger** restores the records of the plugin's files
  Shoko still knows, after a dry run, and skips themes the ledger already has.

- **0.3.1**: Undo removes only the plugin's own copy of a file, never your
  byte-identical copy elsewhere (it follows the exact Shoko file location the
  plugin wrote, also after Shoko's renamer moves it). Downloads come only
  from AnimeThemes' own hosts over https, stop at the expected size (300 MB
  when none is given), and wait for 1 GB of free space beyond the file on
  the drop folder's drive.
- **0.3.0**: the report says what happened and when; paced imports to spare
  AniDB.

## Building

The .NET 10 SDK is needed; `dotnet.sh` runs it in Docker
(`mcr.microsoft.com/dotnet/sdk:10.0`) as the current user.

```sh
./dotnet.sh build Shoko.Plugin.AnimeThemes.slnx -c Release
./dotnet.sh test tests/Shoko.Plugin.AnimeThemes.Tests
python3 -m unittest discover -s scripts -p 'test_*.py'
./dotnet.sh publish source/Shoko.Plugin.AnimeThemes -c Release -r linux-x64 --self-contained false -o out/linux-x64
```

If Docker runs on a host that sees this folder at another path, set
`HOST_ROOT` (this folder) and `HOST_NUGET` (a NuGet cache folder) to their
host paths.

The tests never contact AnimeThemes: a fake HTTP handler stands in for the
API and the file hosts, and a fake library stands in for Shoko.

## Releasing

Pushing a tag `v<version>` runs `.github/workflows/release.yml`. It checks
that the tag matches `<Version>` in `Directory.Build.props` and is on `main`,
builds and tests, packs the plugin with `shoko-build` (pinned in
`.config/dotnet-tools.json`), creates the GitHub release with the zip, and
writes the release entry (download URL, sha256 checksum, sizes) into
`manifest.json` on the `metadata` branch, the repository URL above. The
`manifest.json` on `main` is only a stub; the workflow never commits to
`main`. The release notes are the annotated tag's message, else the version's entry under "Changes" in this README.

```sh
git tag -a v1.2.3 -m "What changed"   # after bumping <Version> and merging
git push origin v1.2.3
```

The `metadata` branch is seeded once by hand, with the plugin's identity
and no releases; the workflow stops before building if it is missing.

To try the packaging without publishing anything (.NET 10 SDK):

```sh
dotnet tool restore
mkdir -p out/proof && cp manifest.json out/proof/
cd source/Shoko.Plugin.AnimeThemes
dotnet shoko-build -c Release --channel Stable \
  --tag "v$(dotnet msbuild -getProperty:Version -nologo)" \
  --manifest ../../out/proof/manifest.json \
  --output '../../out/proof/AnimeThemes-{tag}-{runtime}.zip' \
  --url 'https://example.invalid/{tag}/AnimeThemes-{tag}-{runtime}.zip'
```

## License

GPL-3.0-only. See [COPYING](COPYING).
