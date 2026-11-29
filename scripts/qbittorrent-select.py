#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-only
"""Select only the files the AnimeThemes plugin needs in the AnimeThemes backup torrent.

The backup torrent holds every theme AnimeThemes has (several terabytes). The
plugin's page can export the exact file names its plan needs ("Export the files
I need", or GET /api/plugin/animethemes/needed-files.txt). This script tells
qBittorrent to download only those.

Usage:
  1. Add the .torrent to qBittorrent PAUSED (untick "Start torrent"), with its
     save path set to the folder the plugin's "Local AnimeThemes collection"
     points at (a folder Shoko can read).
  2. Export the list from the plugin page (needed-files.txt or .tsv).
  3. Run:
       QBT_PASSWORD=... scripts/qbittorrent-select.py \\
           --url http://localhost:8080 --username admin \\
           --torrent AnimeThemes --list animethemes-needed-files.txt --dry-run
     then again without --dry-run, and with --resume to start the torrent.

What it does: logs in (/api/v2/auth/login), lists the torrent's files
(/api/v2/torrents/files), sets every file's priority to 0 ("do not
download"), then priority 1 for each file whose name (without folders,
ignoring case) is in the list (/api/v2/torrents/filePrio, in batches). It
reports how many listed names were matched and missing, how many torrent
files were left out, and the total size selected. With a .tsv list it also
counts files whose size differs from what AnimeThemes reported (the plugin
downloads those instead of copying).

--torrent takes the torrent's info hash, or a part of its name that matches
exactly one torrent.

The password comes from the QBT_PASSWORD environment variable, or is asked
for; it is never printed. The script never deletes a torrent or a file, and
never changes the save path. Python 3.8+, standard library only.
"""

import argparse
import getpass
import http.cookiejar
import json
import os
import re
import sys
import urllib.error
import urllib.parse
import urllib.request

BATCH = 500


class QbtError(Exception):
    pass


class Client:
    def __init__(self, url):
        self.base = url.rstrip("/") + "/"
        parts = urllib.parse.urlsplit(self.base)
        if parts.scheme not in ("http", "https") or not parts.netloc:
            raise QbtError("--url must look like http://host:8080")
        # qBittorrent's CSRF check wants a Referer/Origin of the Web UI itself.
        self.origin = "%s://%s" % (parts.scheme, parts.netloc)
        self.opener = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))

    def request(self, path, data=None, query=None):
        url = urllib.parse.urljoin(self.base, path.lstrip("/"))
        if query:
            url += "?" + urllib.parse.urlencode(query)
        body = urllib.parse.urlencode(data).encode() if data is not None else None
        req = urllib.request.Request(url, data=body, headers={"Referer": self.base, "Origin": self.origin})
        try:
            with self.opener.open(req, timeout=60) as resp:
                return resp.status, resp.read().decode("utf-8", "replace")
        except urllib.error.HTTPError as e:
            return e.code, e.read().decode("utf-8", "replace")
        except urllib.error.URLError as e:
            raise QbtError("cannot reach qBittorrent at %s: %s" % (self.base, e.reason))

    def call(self, path, data=None, query=None):
        status, text = self.request(path, data, query)
        if status == 403:
            raise QbtError("qBittorrent refused %s (403): not logged in?" % path)
        if status >= 400:
            raise QbtError("qBittorrent answered %d to %s: %s" % (status, path, text.strip()[:200]))
        return status, text

    def login(self, username, password):
        status, text = self.request("api/v2/auth/login", {"username": username, "password": password})
        if status == 403:
            raise QbtError("qBittorrent refused the login (403): too many failed attempts, or the address is banned")
        if status >= 400 or (status == 200 and text.strip() != "Ok."):
            raise QbtError("login failed: wrong username or password")

    def logout(self):
        try:
            self.request("api/v2/auth/logout", {})
        except QbtError:
            pass

    def torrents(self, hashes=None):
        _, text = self.call("api/v2/torrents/info", query={"hashes": hashes} if hashes else None)
        return json.loads(text)

    def files(self, torrent_hash):
        _, text = self.call("api/v2/torrents/files", query={"hash": torrent_hash})
        return json.loads(text)

    def set_priority(self, torrent_hash, ids, priority):
        for i in range(0, len(ids), BATCH):
            chunk = ids[i:i + BATCH]
            self.call("api/v2/torrents/filePrio", {"hash": torrent_hash, "id": "|".join(str(n) for n in chunk), "priority": str(priority)})

    def start(self, torrent_hash):
        # qBittorrent 5 renamed resume to start.
        status, _ = self.request("api/v2/torrents/start", {"hashes": torrent_hash})
        if status == 404:
            status, _ = self.request("api/v2/torrents/resume", {"hashes": torrent_hash})
        if status >= 400:
            raise QbtError("qBittorrent did not start the torrent (%d)" % status)


def read_list(path):
    """Returns {lowercased name: (name, size or None)} from a .txt (one name per line) or .tsv list."""
    wanted = {}
    with open(path, encoding="utf-8-sig") as f:
        for line in f:
            line = line.rstrip("\r\n")
            if not line.strip() or line.lstrip().startswith("#"):
                continue
            fields = line.split("\t")
            name = fields[0].strip().replace("\\", "/").rsplit("/", 1)[-1]
            if len(fields) > 1 and name == "name":
                continue  # the .tsv header
            size = None
            if len(fields) > 1 and fields[1].strip().isdigit():
                size = int(fields[1])
                size = size if size > 0 else None
            if name:
                wanted.setdefault(name.lower(), (name, size))
    return wanted


def find_torrent(client, spec):
    if re.fullmatch(r"[0-9a-fA-F]{40}|[0-9a-fA-F]{64}", spec):
        found = client.torrents(spec.lower())
        if found:
            return found[0]
    needle = spec.lower()
    found = [t for t in client.torrents() if needle in t.get("name", "").lower()]
    if not found:
        raise QbtError("no torrent matches %r" % spec)
    if len(found) > 1:
        names = ", ".join(t.get("name", "?") for t in found[:5])
        raise QbtError("%d torrents match %r (%s); give the hash instead" % (len(found), spec, names))
    return found[0]


def plan(files, wanted):
    """Returns (selected ids, matched lowercased names, size mismatches, selected bytes, duplicate count)."""
    selected, matched, mismatched, total, dupes = [], set(), 0, 0, 0
    for pos, f in enumerate(files):
        fid = f.get("index", pos)
        base = f.get("name", "").replace("\\", "/").rsplit("/", 1)[-1].lower()
        if base not in wanted:
            continue
        if base in matched:
            dupes += 1
        matched.add(base)
        selected.append(fid)
        total += int(f.get("size", 0))
        size = wanted[base][1]
        if size is not None and int(f.get("size", 0)) != size:
            mismatched += 1
    return selected, matched, mismatched, total, dupes


def human(n):
    for unit in ("bytes", "KB", "MB", "GB", "TB"):
        if n < 1024 or unit == "TB":
            return ("%d %s" % (n, unit)) if unit == "bytes" else ("%.1f %s" % (n, unit))
        n /= 1024.0


def main(argv=None):
    ap = argparse.ArgumentParser(description="Select only the files the AnimeThemes plugin needs in the AnimeThemes backup torrent (qBittorrent).")
    ap.add_argument("--url", required=True, help="qBittorrent Web UI address, e.g. http://localhost:8080")
    ap.add_argument("--username", required=True, help="Web UI user name (password: QBT_PASSWORD, or asked for)")
    ap.add_argument("--torrent", required=True, help="the torrent's info hash, or part of its name")
    ap.add_argument("--list", required=True, help="the plugin's needed-files .txt or .tsv")
    ap.add_argument("--dry-run", action="store_true", help="report only; change nothing")
    ap.add_argument("--resume", action="store_true", help="start the torrent after selecting")
    args = ap.parse_args(argv)

    try:
        wanted = read_list(args.list)
    except OSError as e:
        print("error: cannot read the list: %s" % e, file=sys.stderr)
        return 1
    if not wanted:
        print("error: the list is empty", file=sys.stderr)
        return 1

    password = os.environ.get("QBT_PASSWORD")
    if password is None:
        password = getpass.getpass("qBittorrent password for %s: " % args.username)

    try:
        client = Client(args.url)
        client.login(args.username, password)
        try:
            torrent = find_torrent(client, args.torrent)
            thash = torrent["hash"]
            files = client.files(thash)
            selected, matched, mismatched, total, dupes = plan(files, wanted)
            missing = [wanted[k][0] for k in sorted(wanted) if k not in matched]

            print("Torrent:  %s" % torrent.get("name", thash))
            print("Save to:  %s" % torrent.get("save_path", "?"))
            print("Listed:   %d name(s)" % len(wanted))
            print("Matched:  %d" % len(matched) + (" (%d more files share a matched name)" % dupes if dupes else ""))
            print("Missing:  %d (not in the torrent; the plugin downloads these from AnimeThemes)" % len(missing))
            for name in missing[:20]:
                print("            %s" % name)
            if len(missing) > 20:
                print("            ... and %d more" % (len(missing) - 20))
            print("Extra:    %d torrent file(s) left out" % (len(files) - len(selected)))
            if mismatched:
                print("Size differs from the list: %d (the plugin downloads these instead of copying)" % mismatched)
            print("Selected: %d file(s), %s" % (len(selected), human(total)))

            if args.dry_run:
                print("Dry run: nothing changed.")
                return 0
            all_ids = [f.get("index", pos) for pos, f in enumerate(files)]
            client.set_priority(thash, all_ids, 0)
            client.set_priority(thash, selected, 1)
            print("Priorities set: %d file(s) to download, the rest skipped." % len(selected))
            if args.resume:
                client.start(thash)
                print("Torrent started.")
            elif torrent.get("state", "").startswith(("paused", "stopped")):
                print("The torrent is still paused; start it when ready (or run again with --resume).")
            return 0
        finally:
            client.logout()
    except QbtError as e:
        print("error: %s" % e, file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
