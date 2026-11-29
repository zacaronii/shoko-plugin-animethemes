# AnimeThemes for Shoko

A plugin for [Shoko Server](https://shokoanime.com) 6.0 that fills in the
openings and endings your library lacks with videos from
[AnimeThemes.moe](https://animethemes.moe). Each file becomes the AniDB
**credits** entry it belongs to ("Opening 1", "Ending 2"), so Shoko manages
it like any other file, and Jellyfin shows it through Shokofin as a theme
video of the series.

Your own files always win. A theme you have in any form is never fetched,
nothing is ever overwritten, and a scan is a dry run until you say otherwise.

SPDX-License-Identifier: GPL-3.0-only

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
episode). **Undo all** removes the ones that are unchanged, through Shoko.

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
  off it also fetches, up to the per-scan limit.
- **Stop**: stops the running scan or undo after its current step.
- **Undo all**: removes every unchanged file the plugin wrote (asks first).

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
| Drop folder | first watched drop source | Where files are put for Shoko to pick up. |
| Only these / Never these AniDB IDs | empty | Series scope. |
| Local AnimeThemes collection | empty | A folder holding AnimeThemes files (e.g. the backup torrent); a file found there by name and size is copied instead of downloaded. |
| Most files per scan | 20 | |
| Seconds between downloads | 15 | |

## Being polite to AnimeThemes

AnimeThemes is run by volunteers. The plugin uses its GraphQL API
(`graphql.animethemes.moe`, 90 requests a minute; the plugin uses at most 20),
looks anime up 25 at a time, downloads one file at a time with a pause
between, and stops at a per-scan limit. AnimeThemes asks people who want
hundreds of themes to use its full backup torrent instead of the site: if
your first dry run lists hundreds, get the torrent, point **Local AnimeThemes
collection** at it, and the plugin copies from there. AnimeThemes may not be
used for commercial purposes.

## Building

The .NET 10 SDK is needed; `dotnet.sh` runs it in Docker
(`mcr.microsoft.com/dotnet/sdk:10.0`) as the current user.

```sh
./dotnet.sh build Shoko.Plugin.AnimeThemes.slnx -c Release
./dotnet.sh test tests/Shoko.Plugin.AnimeThemes.Tests
./dotnet.sh publish source/Shoko.Plugin.AnimeThemes -c Release -r linux-x64 --self-contained false -o out/linux-x64
```

If Docker runs on a host that sees this folder at another path, set
`HOST_ROOT` (this folder) and `HOST_NUGET` (a NuGet cache folder) to their
host paths.

The tests never contact AnimeThemes: a fake HTTP handler stands in for the
API and the file hosts, and a fake library stands in for Shoko.

## Installing

1. Stop Shoko.
2. Copy the contents of `out/linux-x64/` into Shoko's data folder, under
   `plugins/AnimeThemes/`. For the Docker image, this is
   `/home/shoko/.shoko/Shoko.CLI/plugins/AnimeThemes/`.
3. Start Shoko. The log lists `Initialized plugin "AnimeThemes"`.
4. In **Settings → Import**, add `.webm` to the video extensions; Shoko's
   default list does not have it, and the page warns until it does.
5. In **Settings → Hashing & Release**, enable the **AnimeThemes** release
   provider. It answers only for the plugin's own files, so it can stay
   first; then AniDB is never asked about files it cannot know.
6. Open **Settings → Plugins → AnimeThemes**, check the drop folder, and press
   **Scan library**. Read the report. When it looks right, turn **Enabled**
   on and **Dry run** off.

## License

GPL-3.0-only. See [COPYING](COPYING).
