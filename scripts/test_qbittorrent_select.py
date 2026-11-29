#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-only
"""Tests for qbittorrent-select.py against a fake qBittorrent Web API.

Run: python3 -m unittest discover -s scripts -p 'test_*.py'
"""

import contextlib
import importlib.util
import io
import json
import os
import pathlib
import tempfile
import threading
import unittest
import urllib.parse
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

HERE = pathlib.Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("qbittorrent_select", HERE / "qbittorrent-select.py")
qs = importlib.util.module_from_spec(spec)
spec.loader.exec_module(qs)

HASH = "a" * 40
PASSWORD = "s3cret-pass"


class FakeQbt:
    """The few Web API calls the script uses, with qBittorrent's login and cookie rules."""

    def __init__(self, files, version5=True):
        self.files = files  # list of (path, size)
        self.prio = [1] * len(files)
        self.version5 = version5
        self.calls = []
        self.started = False
        self.state = "pausedDL"

    def handler(self):
        fake = self

        class Handler(BaseHTTPRequestHandler):
            def log_message(self, *a):
                pass

            def reply(self, status, body="", ctype="text/plain", headers=None):
                data = body.encode()
                self.send_response(status)
                self.send_header("Content-Type", ctype)
                self.send_header("Content-Length", str(len(data)))
                for k, v in (headers or {}).items():
                    self.send_header(k, v)
                self.end_headers()
                self.wfile.write(data)

            def authed(self):
                return "SID=good" in (self.headers.get("Cookie") or "")

            def do_GET(self):
                url = urllib.parse.urlsplit(self.path)
                q = dict(urllib.parse.parse_qsl(url.query))
                fake.calls.append(("GET", url.path, q))
                if not self.authed():
                    return self.reply(403, "Forbidden")
                if url.path == "/api/v2/torrents/info":
                    torrents = [{"hash": HASH, "name": "AnimeThemes Backup 2026", "save_path": "/data/animethemes", "state": fake.state},
                                {"hash": "b" * 40, "name": "Something else", "save_path": "/x", "state": "uploading"}]
                    if "hashes" in q:
                        torrents = [t for t in torrents if t["hash"] in q["hashes"].split("|")]
                    return self.reply(200, json.dumps(torrents), "application/json")
                if url.path == "/api/v2/torrents/files" and q.get("hash") == HASH:
                    out = []
                    for i, (path, size) in enumerate(fake.files):
                        f = {"name": path, "size": size, "priority": fake.prio[i]}
                        if fake.version5:
                            f["index"] = i
                        out.append(f)
                    return self.reply(200, json.dumps(out), "application/json")
                return self.reply(404, "Not Found")

            def do_POST(self):
                url = urllib.parse.urlsplit(self.path)
                n = int(self.headers.get("Content-Length") or 0)
                form = dict(urllib.parse.parse_qsl(self.rfile.read(n).decode()))
                fake.calls.append(("POST", url.path, form))
                if url.path == "/api/v2/auth/login":
                    if not self.headers.get("Referer"):
                        return self.reply(401, "")
                    if form.get("username") == "admin" and form.get("password") == PASSWORD:
                        return self.reply(200, "Ok.", headers={"Set-Cookie": "SID=good; path=/"})
                    return self.reply(200, "Fails.")
                if url.path == "/api/v2/auth/logout":
                    return self.reply(200, "")
                if not self.authed():
                    return self.reply(403, "Forbidden")
                if url.path == "/api/v2/torrents/filePrio" and form.get("hash") == HASH:
                    for i in form["id"].split("|"):
                        fake.prio[int(i)] = int(form["priority"])
                    return self.reply(200, "")
                if url.path == ("/api/v2/torrents/start" if fake.version5 else "/api/v2/torrents/resume"):
                    fake.started = True
                    return self.reply(200, "")
                return self.reply(404, "Not Found")

        return Handler


class SelectTests(unittest.TestCase):
    FILES = [
        ("AnimeThemes/2022/Fall/ChainsawMan-OP1.webm", 1000),
        ("AnimeThemes/2022/Fall/ChainsawMan-ED1.webm", 2000),
        ("AnimeThemes/2006/Spring/Haruhi-OP1.webm", 3000),
        ("AnimeThemes/2009/Spring/Haruhi-OP1v2.webm", 4000),
        ("AnimeThemes/audio/ChainsawMan-OP1.ogg", 50),
    ]

    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        os.environ["QBT_PASSWORD"] = PASSWORD
        self.addCleanup(os.environ.pop, "QBT_PASSWORD", None)

    def serve(self, fake):
        server = ThreadingHTTPServer(("127.0.0.1", 0), fake.handler())
        threading.Thread(target=server.serve_forever, daemon=True).start()
        self.addCleanup(server.server_close)
        self.addCleanup(server.shutdown)
        return "http://127.0.0.1:%d" % server.server_address[1]

    def write_list(self, text, name="needed-files.txt"):
        path = os.path.join(self.tmp.name, name)
        with open(path, "w", encoding="utf-8") as f:
            f.write(text)
        return path

    def run_script(self, *args):
        out, err = io.StringIO(), io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
            code = qs.main(list(args))
        return code, out.getvalue(), err.getvalue()

    def test_selects_only_listed_files_and_reports_counts(self):
        fake = FakeQbt(self.FILES)
        url = self.serve(fake)
        lst = self.write_list("ChainsawMan-OP1.webm\nhARUHI-op1.webm\nNotInTorrent-ED3.webm\n\n")

        code, out, err = self.run_script("--url", url, "--username", "admin", "--torrent", HASH, "--list", lst)

        self.assertEqual(code, 0, err)
        self.assertEqual(fake.prio, [1, 0, 1, 0, 0])
        self.assertIn("Listed:   3", out)
        self.assertIn("Matched:  2", out)
        self.assertIn("Missing:  1", out)
        self.assertIn("NotInTorrent-ED3.webm", out)
        self.assertIn("Extra:    3", out)
        self.assertIn("Selected: 2 file(s), 3.9 KB", out)
        self.assertIn("still paused", out)
        self.assertFalse(fake.started)
        self.assertNotIn(PASSWORD, out + err)
        # Every file to 0 first, then the matched ones to 1.
        prio_calls = [c[2] for c in fake.calls if c[1] == "/api/v2/torrents/filePrio"]
        self.assertEqual([(c["id"], c["priority"]) for c in prio_calls], [("0|1|2|3|4", "0"), ("0|2", "1")])
        self.assertEqual(fake.calls[-1][1], "/api/v2/auth/logout")

    def test_dry_run_changes_nothing(self):
        fake = FakeQbt(self.FILES)
        url = self.serve(fake)
        lst = self.write_list("ChainsawMan-OP1.webm\n")

        code, out, _ = self.run_script("--url", url, "--username", "admin", "--torrent", HASH, "--list", lst, "--dry-run", "--resume")

        self.assertEqual(code, 0)
        self.assertEqual(fake.prio, [1] * 5)
        self.assertFalse(fake.started)
        self.assertNotIn("/api/v2/torrents/filePrio", [c[1] for c in fake.calls])
        self.assertIn("Matched:  1", out)
        self.assertIn("Dry run: nothing changed.", out)

    def test_wrong_password_fails_without_printing_it(self):
        fake = FakeQbt(self.FILES)
        url = self.serve(fake)
        lst = self.write_list("ChainsawMan-OP1.webm\n")
        os.environ["QBT_PASSWORD"] = "wrong-one"

        code, out, err = self.run_script("--url", url, "--username", "admin", "--torrent", HASH, "--list", lst)

        self.assertEqual(code, 1)
        self.assertIn("login failed", err)
        self.assertNotIn("wrong-one", out + err)
        self.assertEqual(fake.prio, [1] * 5)

    def test_name_substring_tsv_list_resume_and_old_api(self):
        fake = FakeQbt(self.FILES, version5=False)
        url = self.serve(fake)
        lst = self.write_list("name\tsize\tanidb\tslug\tseries\nChainsawMan-ED1.webm\t2000\t1\tED1\tChainsaw Man\nChainsawMan-OP1.webm\t999\t1\tOP1\tChainsaw Man\n", "needed-files.tsv")

        code, out, err = self.run_script("--url", url + "/", "--username", "admin", "--torrent", "backup 2026", "--list", lst, "--resume")

        self.assertEqual(code, 0, err)
        self.assertEqual(fake.prio, [1, 1, 0, 0, 0])
        self.assertIn("Listed:   2", out)
        self.assertIn("Size differs from the list: 1", out)
        self.assertIn("Save to:  /data/animethemes", out)
        self.assertTrue(fake.started)

    def test_ambiguous_name_is_refused(self):
        fake = FakeQbt(self.FILES)
        url = self.serve(fake)
        lst = self.write_list("ChainsawMan-OP1.webm\n")

        code, _, err = self.run_script("--url", url, "--username", "admin", "--torrent", "e", "--list", lst)

        self.assertEqual(code, 1)
        self.assertIn("2 torrents match", err)
        self.assertEqual(fake.prio, [1] * 5)

    def test_batches_large_selections(self):
        files = [("AnimeThemes/x/File%04d.webm" % i, 10) for i in range(1203)]
        fake = FakeQbt(files)
        url = self.serve(fake)
        lst = self.write_list("".join("File%04d.webm\n" % i for i in range(0, 1203, 2)))

        code, out, err = self.run_script("--url", url, "--username", "admin", "--torrent", HASH, "--list", lst)

        self.assertEqual(code, 0, err)
        self.assertEqual(fake.prio, [1 if i % 2 == 0 else 0 for i in range(1203)])
        self.assertIn("Matched:  602", out)
        calls = [c for c in fake.calls if c[1] == "/api/v2/torrents/filePrio"]
        self.assertEqual(len(calls), 3 + 2)  # 1203 ids at 500 per call, then 602


if __name__ == "__main__":
    unittest.main()
