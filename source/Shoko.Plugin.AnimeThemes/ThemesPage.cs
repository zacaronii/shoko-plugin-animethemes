// SPDX-License-Identifier: GPL-3.0-only
namespace Shoko.Plugin.AnimeThemes;

/// <summary>The plugin page's HTML: settings, the three buttons and the per-series report.</summary>
internal static class ThemesPage
{
    public const string Html = """
        <!doctype html>
        <html lang="en">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>AnimeThemes</title>
        <style>
          :root { color-scheme: light dark; --bg: #f6f7f9; --fg: #1d2129; --muted: #5d6573; --card: #fff; --line: #d9dde3; --accent: #2b6cb0; --ok: #23824a; --warn: #9a6700; --bad: #b42318; }
          @media (prefers-color-scheme: dark) { :root { --bg: #16181d; --fg: #e6e8eb; --muted: #9aa3ae; --card: #1f2229; --line: #343944; --accent: #63a4ff; --ok: #4cc27a; --warn: #d4a72c; --bad: #ff7b72; } }
          body { margin: 0; background: var(--bg); color: var(--fg); font: 15px/1.5 system-ui, sans-serif; }
          main { max-width: 900px; margin: 0 auto; padding: 24px 16px; }
          h1 { font-size: 1.4em; margin: 0 0 4px; } h2 { font-size: 1.1em; margin: 0 0 8px; }
          .card { background: var(--card); border: 1px solid var(--line); border-radius: 8px; padding: 16px; margin: 12px 0; }
          .muted { color: var(--muted); } .ok { color: var(--ok); } .warn { color: var(--warn); } .bad { color: var(--bad); }
          button { font: inherit; padding: 6px 14px; border-radius: 6px; border: 1px solid var(--line); background: var(--card); color: var(--fg); cursor: pointer; margin: 4px 8px 4px 0; }
          button.primary { background: var(--accent); border-color: var(--accent); color: #fff; }
          button.danger { border-color: var(--bad); color: var(--bad); }
          button:disabled { opacity: 0.45; cursor: not-allowed; }
          .grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(240px, 1fr)); gap: 4px 24px; }
          label.check { display: block; margin: 4px 0; }
          label.field { display: block; margin: 8px 0; } label.field span { display: block; margin-bottom: 2px; }
          input[type=text], input[type=number], select, textarea { width: 100%; box-sizing: border-box; font: inherit; padding: 5px 8px; border-radius: 6px; border: 1px solid var(--line); background: var(--bg); color: var(--fg); }
          textarea { min-height: 2.6em; }
          .series { border-top: 1px solid var(--line); padding: 3px 0; }
          .series > summary { padding: 2px 0; } .series > summary strong { font-weight: 600; }
          .series .chip { font-size: 0.78em; padding: 0 6px; margin-left: 4px; }
          .tools { display: flex; flex-wrap: wrap; gap: 6px 12px; align-items: center; margin: 8px 0; }
          .tools input[type=search] { width: auto; flex: 1 1 200px; }
          #kinds button { margin: 0; padding: 2px 10px; border-radius: 12px; font-size: 0.9em; }
          #kinds button[aria-pressed=true] { background: var(--accent); border-color: var(--accent); color: #fff; }
          #kinds { display: flex; flex-wrap: wrap; gap: 6px; }
          .series:first-child { border-top: 0; }
          .series summary, #settingsBox > summary, #reportBox > summary { cursor: pointer; }
          #reportBox > summary { margin: 4px 0; }
          fieldset { border: 1px solid var(--line); border-radius: 6px; margin: 12px 0; padding: 4px 12px 8px; } legend { padding: 0 4px; font-weight: 600; }
          .chip.bad { border-color: var(--bad); color: var(--bad); }
          .chip { display: inline-block; font-size: 0.85em; padding: 0 8px; border-radius: 10px; border: 1px solid var(--line); margin-left: 6px; }
          .chip.fetch { border-color: var(--accent); color: var(--accent); } .chip.owned { border-color: var(--ok); color: var(--ok); }
          table { border-collapse: collapse; width: 100%; font-size: 0.93em; margin-top: 6px; }
          td { padding: 3px 6px; vertical-align: top; border-top: 1px solid var(--line); }
          td.slug { white-space: nowrap; font-weight: 600; }
          .bar { height: 6px; background: var(--line); border-radius: 3px; overflow: hidden; margin: 6px 0; }
          .bar > div { height: 100%; background: var(--accent); width: 0; }
          code { word-break: break-all; }
        </style>
        </head>
        <body>
        <main>
          <h1>AnimeThemes</h1>
          <p class="muted">Fills in the openings and endings your library lacks, from <a href="https://animethemes.moe" target="_blank" rel="noopener noreferrer">AnimeThemes.moe</a>. Your own OP/ED files always win: a theme you have in any form is never fetched, and nothing is ever overwritten.</p>

          <div class="card">
            <h2>Run</h2>
            <p id="mode"></p>
            <button id="scan" class="primary">Scan library</button>
            <button id="stop">Stop</button>
            <button id="undo" class="danger">Undo all</button>
            <div id="undoConfirm" hidden><p>Remove every unchanged file this plugin wrote? Your own files are never touched.</p><button id="undoYes" class="danger">Yes, remove them</button><button id="undoNo">Cancel</button></div>
            <div class="bar" id="barBox" hidden><div id="bar"></div></div>
            <p id="pace" hidden></p>
            <p id="message" class="muted">Loading…</p>
            <div id="heldBox" hidden>
              <p id="heldText" class="warn"></p>
              <button id="heldYes" class="danger">Yes, let the next scan remove them</button>
            </div>
            <p id="ledger" class="muted"></p>
          </div>

          <div class="card">
            <h2>Ledger</h2>
            <p class="muted">The plugin keeps a record of every file it wrote, so Undo all can remove them. If records went missing, a rebuild finds the plugin's files Shoko still knows (by the release the plugin gave them) and restores their records. It lists first; nothing changes until you press Restore.</p>
            <button id="rebuild">Rebuild the ledger</button>
            <button id="rebuildYes" class="primary" hidden>Restore</button>
            <p id="rebuildSummary" hidden></p>
            <details id="rebuildBox" hidden><summary id="rebuildCount"></summary><table id="rebuildList"></table></details>
          </div>

          <div class="card">
            <h2>Big first fill (AnimeThemes torrent)</h2>
            <p class="muted">For hundreds of themes, AnimeThemes asks you to use its backup torrent. Export the exact file names the plan needs, select only those in your torrent client (see <code>scripts/qbittorrent-select.py</code>), save into the folder set as Local AnimeThemes collection, and the next scan copies from there.</p>
            <button id="export">Export the files I need</button>
            <p id="exportMessage" class="muted" hidden></p>
            <div id="exportBox" hidden>
              <p><a id="exportTxt" target="_blank" rel="noopener">Download the list (.txt)</a> · <a id="exportTsv" target="_blank" rel="noopener">with sizes (.tsv)</a> · <button id="exportCopy" type="button">Copy list</button></p>
              <textarea id="exportText" rows="8" readonly hidden></textarea>
            </div>
          </div>

          <form class="card" id="settings">
            <details id="settingsBox" open>
            <summary><strong>Settings</strong> <span id="settingsSummary" class="muted"></span></summary>
            <div class="grid">
              <div>
                <label class="check"><input type="checkbox" id="Enabled"> Enabled: scans may download</label>
                <label class="check"><input type="checkbox" id="DryRun"> Dry run: only list what would be fetched</label>
                <label class="check"><input type="checkbox" id="IncludeOpenings"> Openings</label>
                <label class="check"><input type="checkbox" id="IncludeEndings"> Endings</label>
                <label class="check"><input type="checkbox" id="IncludeInserts"> Insert songs</label>
              </div>
              <div>
                <label class="check"><input type="checkbox" id="CreditlessOnly"> Creditless videos only</label>
                <label class="check"><input type="checkbox" id="SkipNsfw"> Skip versions marked NSFW</label>
                <label class="check"><input type="checkbox" id="SkipSpoilers"> Skip versions marked as spoilers (theme videos play before you watch)</label>
                <label class="check"><input type="checkbox" id="AudioOnly"> Audio only (.ogg)</label>
                <p class="muted" id="audioNote" hidden>Shokofin shows credits as theme videos, which Jellyfin plays from video files only, and Shoko must accept .ogg as a video extension. Leave this off unless you know you want it.</p>
                <label class="field"><span>Highest resolution</span>
                  <select id="MaxResolution"><option value="480">480p</option><option value="720">720p</option><option value="1080">1080p</option><option value="2160">2160p</option></select></label>
              </div>
            </div>
            <fieldset>
              <legend>Import pace</legend>
              <label class="field"><span>How fast files go into Shoko's drop folder (downloaded or copied)</span>
                <select id="ImportPace"><option value="Gentle">Gentle (default): 25 files per batch, 30 minutes apart</option><option value="Custom">Custom</option><option value="Fast">Fast: everything at once</option></select></label>
              <div class="grid" id="paceCustom" hidden>
                <label class="field"><span>A batch counts</span><select id="BatchUnit"><option value="Files">files (a show's files kept together when they fit)</option><option value="Anime">anime (all of each show's files)</option></select></label>
                <label class="field"><span>At most per batch</span><input type="number" id="BatchSize" min="1" max="500"></label>
                <label class="field"><span>Minutes between batches</span><input type="number" id="BatchMinutes" min="1" max="1440"></label>
              </div>
              <p class="muted">Each new credits file makes Shoko refresh its anime from AniDB. Hundreds of refreshes in a few minutes can get your AniDB account banned for a while, so Gentle spreads the files out: a big import keeps running in the background, batch after batch, and Stop cancels the rest (the next scan picks them up, still at the pace). If AniDB is not your main provider, or you don't mind, choose Fast. Downloads from AnimeThemes have their own, separate limits under More.</p>
            </fieldset>
            <label class="field"><span>Drop folder (Shoko moves the files from here by its own rules)</span><select id="DropFolderID"></select></label>
            <label class="field"><span>Only these AniDB anime IDs (empty: every series)</span><textarea id="IncludeAnidbIDs" placeholder="e.g. 7729, 10407"></textarea></label>
            <label class="field"><span>Never these AniDB anime IDs</span><textarea id="ExcludeAnidbIDs"></textarea></label>
            <details>
              <summary>More</summary>
              <label class="field"><span>Local AnimeThemes collection (a folder with the backup torrent's files; matching files are copied instead of downloaded)</span><input type="text" id="LocalCollectionPath" autocomplete="off"></label>
              <div class="grid">
                <label class="field"><span>Most downloads from AnimeThemes per scan (politeness to AnimeThemes; copies from the local collection are not limited; the import pace is separate)</span><input type="number" id="MaxFetchesPerScan" min="1" max="500"></label>
                <label class="field"><span>Seconds between downloads from AnimeThemes</span><input type="number" id="SecondsBetweenDownloads" min="1" max="600"></label>
              </div>
            </details>
            <button type="submit" class="primary">Save</button> <span id="saved" class="ok" hidden>Saved.</span>
            <p id="extNote" class="warn" hidden></p>
            </details>
          </form>

          <div class="card">
            <h2>Report</h2>
            <p id="lastScan"></p>
            <p id="reportSummary" class="muted"></p>
            <details id="reportBox">
              <summary><strong>Per series</strong> <span id="reportCount" class="muted"></span></summary>
              <div class="tools">
                <input type="search" id="filter" placeholder="Filter by name" autocomplete="off" aria-label="Filter series by name">
                <div id="kinds" role="group" aria-label="Show only"></div>
              </div>
              <p id="shown" class="muted"></p>
              <div id="report"></div>
            </details>
          </div>
          <p id="error" class="bad" hidden></p>
        </main>
        <script>
        (function () {
          "use strict";
          var base = "../../api/plugin/animethemes";
          var actions = ["Fetch", "Owned", "AlreadyFetched", "Skip", "Superseded", "Unknown"];
          var rebuildActions = ["Restore", "Match", "Duplicate", "LeftOut"];
          var rebuildLabels = { Restore: "restore", Match: "match", Duplicate: "already has the theme", LeftOut: "left out" };
          var outcomes = ["None", "Downloaded", "Copied", "Failed", "Deferred", "Pending"];
          function apiKey() {
            var q = new URLSearchParams(location.search).get("apikey");
            if (q) { try { history.replaceState(null, "", location.pathname); } catch (e) {} return q; }
            try { var s = JSON.parse(sessionStorage.getItem("state") || "{}"); if (s.apiSession && s.apiSession.apikey) return s.apiSession.apikey; } catch (e) {}
            try { var l = JSON.parse(localStorage.getItem("apiSession") || "{}"); if (l.apikey) return l.apikey; } catch (e) {}
            return null;
          }
          var key = apiKey();
          var state = null, timer = null, timerEvery = 0, formFilled = false, scanned = false;
          function $(id) { return document.getElementById(id); }
          function g(o, k) { if (!o) return undefined; return o[k] !== undefined ? o[k] : o[k.charAt(0).toLowerCase() + k.slice(1)]; }
          function el(tag, text, cls) { var e = document.createElement(tag); if (text !== undefined && text !== null) e.textContent = text; if (cls) e.className = cls; return e; }
          function fail(m) { var e = $("error"); e.textContent = m; e.hidden = !m; }
          function call(method, path, body) {
            var init = { method: method, headers: { "apikey": key, "Accept": "application/json" }, credentials: "same-origin" };
            if (body !== undefined) { init.headers["Content-Type"] = "application/json"; init.body = JSON.stringify(body); }
            return fetch(base + path, init).then(function (r) {
              if (r.status === 401) throw new Error("Shoko did not accept the sign-in. Open this page from Shoko's Web UI while signed in.");
              if (r.status === 403) throw new Error("This page is for Shoko admins.");
              if (r.status === 204 || r.status === 202) return null;
              return r.json().then(function (b) { if (!r.ok) throw new Error(g(b, "Message") || ("HTTP " + r.status)); return b; });
            });
          }
          function size(n) { var u = ["bytes", "KB", "MB", "GB", "TB"], i = 0; while (n >= 1024 && i < u.length - 1) { n /= 1024; i++; } return (i ? n.toFixed(1) : String(n)) + " " + u[i]; }
          var exportPending = false, linkAt = {}, linkTimer = null;
          // The links carry a single-use token valid for a minute, never the API key. A token is fetched
          // ahead of the click (a link clicked from script after a request would be blocked as a popup),
          // renewed after each use and before it expires while the list is shown.
          function linkFor(format) { return $(format === "tsv" ? "exportTsv" : "exportTxt"); }
          function renewLink(format) {
            var a = linkFor(format);
            a.removeAttribute("href"); linkAt[format] = 0;
            return call("POST", "/needed-files/token?format=" + format).then(function (t) {
              a.href = base + "/needed-files/download?token=" + encodeURIComponent(g(t, "Token"));
              linkAt[format] = Date.now();
            }).catch(function (e) { fail(e.message); });
          }
          function onLink(format, ev) {
            if (!linkAt[format] || Date.now() - linkAt[format] > 50000) {
              ev.preventDefault();
              $("exportMessage").textContent = "The link was renewed; press it again.";
              renewLink(format);
              return;
            }
            linkAt[format] = 0;
            setTimeout(function () { renewLink(format); }, 1000);
          }
          function showExport() {
            return call("GET", "/needed-files").then(function (list) {
              exportPending = false;
              var files = g(list, "Files") || [], count = g(list, "Count") || 0, msg = $("exportMessage");
              msg.hidden = false;
              if (!g(list, "Scanned")) { msg.textContent = "No scan yet."; $("exportBox").hidden = true; return; }
              msg.textContent = count
                ? count + " file(s), " + size(g(list, "TotalSize") || 0) + " in all, from the scan that ended " + new Date(g(list, "ScannedAt")).toLocaleString() + "."
                : "The last scan's plan needs no files.";
              if (count) { renewLink("txt"); renewLink("tsv"); }
              $("exportText").value = files.map(function (f) { return g(f, "Name"); }).join("\n") + (count ? "\n" : "");
              $("exportBox").hidden = !count;
              if (count && !linkTimer) linkTimer = setInterval(function () { if (!$("exportBox").hidden) { renewLink("txt"); renewLink("tsv"); } }, 45000);
            });
          }
          function action(t) { var a = g(t, "Action"); return typeof a === "number" ? actions[a] : a; }
          function outcome(t) { var o = g(t, "Outcome"); return typeof o === "number" ? outcomes[o] : (o || "None"); }
          function when(iso) { return new Date(iso).toLocaleString(); }
          function clock(iso) { return new Date(iso).toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" }); }
          function showPace() { $("paceCustom").hidden = $("ImportPace").value !== "Custom"; }
          function ids(text) { return (text || "").split(/[^0-9]+/).filter(Boolean).map(Number).filter(function (n) { return n > 0; }); }
          var checks = ["Enabled", "DryRun", "IncludeOpenings", "IncludeEndings", "IncludeInserts", "CreditlessOnly", "SkipNsfw", "SkipSpoilers", "AudioOnly"];
          function fillForm(s, folders) {
            checks.forEach(function (k) { $(k).checked = !!g(s, k); });
            $("MaxResolution").value = String(g(s, "MaxResolution") || 1080);
            var sel = $("DropFolderID"); sel.textContent = "";
            var auto = el("option", "Automatic: the first watched drop source"); auto.value = "0"; sel.appendChild(auto);
            (folders || []).forEach(function (f) { var o = el("option", g(f, "Name") + " (" + g(f, "Path") + ")" + (g(f, "Watched") ? "" : ", not watched")); o.value = String(g(f, "ID")); sel.appendChild(o); });
            sel.value = String(g(s, "DropFolderID") || 0);
            $("IncludeAnidbIDs").value = (g(s, "IncludeAnidbIDs") || []).join(", ");
            $("ExcludeAnidbIDs").value = (g(s, "ExcludeAnidbIDs") || []).join(", ");
            $("LocalCollectionPath").value = g(s, "LocalCollectionPath") || "";
            $("MaxFetchesPerScan").value = g(s, "MaxFetchesPerScan");
            $("SecondsBetweenDownloads").value = g(s, "SecondsBetweenDownloads");
            $("ImportPace").value = g(s, "ImportPace") || "Gentle";
            $("BatchUnit").value = g(s, "BatchUnit") || "Files";
            $("BatchSize").value = g(s, "BatchSize") || 25;
            $("BatchMinutes").value = g(s, "BatchMinutes") || 30;
            showPace();
            $("audioNote").hidden = !$("AudioOnly").checked;
            var folder = (folders || []).filter(function (f) { return String(g(f, "ID")) === String(g(s, "DropFolderID") || 0); })[0];
            $("settingsSummary").textContent = (g(s, "Enabled") ? "On" : "Off") + " · " + (g(s, "DryRun") ? "dry run" : "fetching") +
              " · " + (folder ? g(folder, "Name") : "automatic drop folder") + (g(s, "LocalCollectionPath") ? " · local collection set" : "") +
              " · pace: " + String(g(s, "ImportPace") || "Gentle").toLowerCase() + " (click to change)";
            var configured = g(s, "Enabled") || g(s, "DropFolderID") || g(s, "LocalCollectionPath");
            if (!settingsShownOnce) { $("settingsBox").open = !configured; settingsShownOnce = true; }
          }
          var settingsShownOnce = false;
          function readForm() {
            var body = {};
            checks.forEach(function (k) { body[k] = $(k).checked; });
            body.MaxResolution = Number($("MaxResolution").value);
            body.DropFolderID = Number($("DropFolderID").value);
            body.IncludeAnidbIDs = ids($("IncludeAnidbIDs").value);
            body.ExcludeAnidbIDs = ids($("ExcludeAnidbIDs").value);
            body.LocalCollectionPath = $("LocalCollectionPath").value;
            body.MaxFetchesPerScan = Number($("MaxFetchesPerScan").value) || 20;
            body.SecondsBetweenDownloads = Number($("SecondsBetweenDownloads").value) || 15;
            body.ImportPace = $("ImportPace").value;
            body.BatchUnit = $("BatchUnit").value;
            body.BatchSize = Number($("BatchSize").value) || 25;
            body.BatchMinutes = Number($("BatchMinutes").value) || 30;
            return body;
          }
          function render(st) {
            state = st;
            var s = g(st, "Settings"), run = g(st, "Run");
            if (!formFilled) { fillForm(s, g(st, "DropFolders")); formFilled = true; }
            var fetching = g(s, "Enabled") && !g(s, "DryRun");
            $("mode").innerHTML = "";
            $("mode").appendChild(el("strong", fetching ? "Scan library downloads what is missing." : "Scan library is a dry run: it lists what it would fetch and writes nothing.", fetching ? "warn" : "ok"));
            var running = g(run, "State") !== "Idle";
            $("scan").disabled = running; $("undo").disabled = running || !g(run, "LedgerCount"); $("stop").disabled = !running;
            $("rebuild").disabled = running; $("rebuildYes").disabled = running;
            var held = g(run, "HeldRemovals") || 0;
            $("heldBox").hidden = running || !held;
            if (held) {
              $("heldText").textContent = "The last scan held back " + held + " removal(s) of the plugin's copies: one scan removes at most " + g(run, "RemovalLimit") + " without asking. Check the report (the \"held back\" chip). If it is meant, confirm and the next scan removes them.";
              $("heldYes").textContent = "Yes, let the next scan remove " + held;
              $("heldYes").dataset.count = String(held);
            }
            renderRebuild(g(run, "Rebuild"), running);
            $("message").textContent = g(run, "Message") || "";
            var total = g(run, "Total") || 0, done = g(run, "Done") || 0;
            $("barBox").hidden = !running; $("bar").style.width = total ? Math.round(100 * done / total) + "%" : "15%";
            var batches = g(run, "Batches") || 0, batch = g(run, "Batch") || 0, next = g(run, "NextBatchAt");
            var paced = running && g(run, "Kind") === "Scan" && !g(run, "DryRun") && (batches > 1 || next);
            $("pace").hidden = !paced;
            if (paced) $("pace").textContent = (next
                ? (batch ? "Batch " + batch + " of " + batches + " written, next at " + clock(next) + "." : "First batch at " + clock(next) + " (the pace counts from the last batch written).")
                : "Writing batch " + batch + " of " + batches + ".") + " Import pace " + (g(run, "Pace") || "") + ".";
            $("ledger").textContent = "Files this plugin has written and not removed: " + (g(run, "LedgerCount") || 0) + ".";
            var notes = [];
            if (!g(st, "WebmAllowed")) notes.push("Shoko does not import .webm files yet: add webm to Shoko's video extensions, or fetched files would be ignored.");
            if (g(s, "AudioOnly") && !g(st, "OggAllowed")) notes.push("Audio only is on, but Shoko does not import .ogg files.");
            if (!(g(st, "DropFolders") || []).length) notes.push("Shoko has no drop source folder; downloads need one.");
            $("extNote").textContent = notes.join(" "); $("extNote").hidden = !notes.length;
            scanned = g(run, "Kind") === "Scan" || (g(run, "Report") || []).length > 0;
            renderReport(run);
            $("export").disabled = running;
            if (!running && exportPending) showExport().catch(function (e) { exportPending = false; fail(e.message); });
            // Poll every 2 s while work is going on, every 15 s while a paced scan waits for its next batch.
            var every = !running ? 0 : (next ? 15000 : 2000);
            if (timer && every !== timerEvery) { clearInterval(timer); timer = null; }
            if (every && !timer) { timer = setInterval(load, every); timerEvery = every; }
          }
          // The per-series list: a name filter, one status chip at a time, problems first, rows that open for their themes.
          var shownKind = "all", openSeries = {};
          var kindsDry = [["fetch", "to fetch"], ["later", "later scan"], ["have", "have"], ["skipped", "skipped"], ["superseded", "superseded"], ["held", "held back"], ["unknown", "record kept"], ["missing", "not on AnimeThemes"]];
          var kindsLive = [["fetched", "fetched"], ["copied", "copied"], ["had", "already had"], ["skipped", "skipped"], ["failed", "failed"], ["waiting", "waiting"], ["later", "next scan"], ["superseded", "superseded"], ["held", "held back"], ["unknown", "record kept"], ["missing", "not on AnimeThemes"]];
          function kindOf(t, dry, running) {
            var a = action(t), o = outcome(t);
            if (a === "Owned" || a === "AlreadyFetched") return dry ? "have" : "had";
            if (a === "Superseded") return g(t, "HeldBack") ? "held" : "superseded";
            if (a === "Unknown") return "unknown";
            if (o === "Deferred") return "later";
            if (dry) return a === "Fetch" ? "fetch" : "skipped";
            if (o === "Downloaded") return "fetched";
            if (o === "Copied") return "copied";
            if (o === "Failed") return "failed";
            if (o === "Pending") return "waiting";
            return a === "Fetch" ? "waiting" : "skipped";
          }
          function renderReport(run) {
            var report = g(run, "Report") || [], running = g(run, "State") !== "Idle" && g(run, "Kind") === "Scan";
            var dry = running ? g(run, "DryRun") : g(run, "LastScanDryRun"), end = g(run, "LastScanEnd");
            var ends = { Stopped: ", stopped", Interrupted: ", interrupted when Shoko stopped", Failed: ", ended by an error" };
            $("lastScan").textContent = running
              ? "Scan running (" + (dry ? "dry run" : "live") + "), started " + when(g(run, "StartedAt")) + "."
              : (end ? "Last scan: " + when(g(run, "LastScanAt")) + ", " + (dry ? "dry run" : "live") + (ends[end] || "") + "." : "No scan yet.");
            var kinds = dry ? kindsDry : kindsLive;
            var labels = {}; kinds.forEach(function (k) { labels[k[0]] = k[1]; });
            if (!running) labels.waiting = "not written";
            // Count each series' themes by kind, once.
            var totals = {}, rows = report.map(function (p) {
              var themes = g(p, "Themes") || [], n = {};
              themes.forEach(function (t) { var k = kindOf(t, dry, running); n[k] = (n[k] || 0) + 1; totals[k] = (totals[k] || 0) + 1; });
              if (!themes.length) { n.missing = 1; totals.missing = (totals.missing || 0) + 1; }
              return { p: p, n: n, title: String(g(p, "Title") || ""), rank: n.failed ? 0 : n.skipped ? 1 : 2 };
            });
            if (shownKind !== "all" && !totals[shownKind]) shownKind = "all";
            var bar = $("kinds"); bar.textContent = "";
            [["all", "all"]].concat(kinds).forEach(function (k) {
              if (k[0] !== "all" && !totals[k[0]]) return;
              var b = el("button", (k[0] === "all" ? "all " + report.length + " series" : labels[k[0]] + " " + totals[k[0]]));
              b.type = "button"; b.setAttribute("aria-pressed", String(shownKind === k[0]));
              b.addEventListener("click", function () { shownKind = k[0]; renderReport(run); });
              bar.appendChild(b);
            });
            var q = $("filter").value.trim().toLowerCase();
            rows = rows.filter(function (r) { return (shownKind === "all" || r.n[shownKind]) && (!q || r.title.toLowerCase().indexOf(q) >= 0); });
            rows.sort(function (x, y) { return x.rank - y.rank || x.title.localeCompare(y.title); });
            var box = $("report"); box.textContent = "";
            rows.forEach(function (r) {
              var p = r.p, id = String(g(p, "AnidbAnimeID")), themes = g(p, "Themes") || [];
              var d = el("details", null, "series");
              d.open = !!openSeries[id];
              d.addEventListener("toggle", function () { if (d.open) openSeries[id] = true; else delete openSeries[id]; });
              var sum = el("summary");
              sum.appendChild(el("strong", r.title));
              var cls = { fetch: "fetch", fetched: "fetch", copied: "fetch", have: "owned", had: "owned", failed: "bad", held: "bad" };
              kinds.forEach(function (k) { if (r.n[k[0]] && k[0] !== "missing") sum.appendChild(el("span", r.n[k[0]] + " " + labels[k[0]], "chip " + (cls[k[0]] || ""))); });
              if (g(p, "Note")) sum.appendChild(el("span", " " + g(p, "Note"), "muted"));
              d.appendChild(sum);
              var links = el("p", null, "muted");
              var anidb = el("a", "AniDB " + id); anidb.href = "https://anidb.net/anime/" + id; anidb.target = "_blank"; anidb.rel = "noopener noreferrer"; links.appendChild(anidb);
              if (g(p, "AnimeThemesSlug")) { links.appendChild(document.createTextNode(" · ")); var at = el("a", "AnimeThemes"); at.href = "https://animethemes.moe/anime/" + encodeURIComponent(g(p, "AnimeThemesSlug")); at.target = "_blank"; at.rel = "noopener noreferrer"; links.appendChild(at); if (g(p, "FoundBy")) links.appendChild(document.createTextNode(" (found by " + g(p, "FoundBy") + ")")); }
              d.appendChild(links);
              if (themes.length) {
                var table = el("table");
                themes.forEach(function (t) {
                  var tr = el("tr"), k = kindOf(t, dry, running);
                  tr.appendChild(el("td", g(t, "Slug"), "slug"));
                  tr.appendChild(el("td", g(t, "Song") || ""));
                  tr.appendChild(el("td", g(t, "Reason"), k === "failed" ? "bad" : (k === "fetched" || k === "copied" || k === "have" || k === "had") ? "ok" : (k === "fetch" ? "" : "muted")));
                  table.appendChild(tr);
                });
                d.appendChild(table);
              }
              box.appendChild(d);
            });
            $("shown").textContent = report.length ? "Showing " + rows.length + " of " + report.length + " series" + (rows.length && rows[0].rank < 2 ? "; problems (failed, skipped) first." : ".") : "";
            $("reportSummary").textContent = g(run, "Summary") || (report.length ? "" : (running ? "Reading the library…" : (scanned ? "The last scan found no series in scope." : "")));
            $("reportCount").textContent = report.length ? report.length + " series (click to open)" : "";
            $("reportBox").hidden = !report.length;
          }
          function renderRebuild(r, running) {
            $("rebuildSummary").hidden = !r; $("rebuildBox").hidden = true; $("rebuildYes").hidden = true;
            if (!r) return;
            $("rebuildSummary").textContent = g(r, "Summary") || "";
            var items = g(r, "Items") || [];
            $("rebuildYes").hidden = running || !g(r, "DryRun") || !((g(r, "Restore") || 0) + (g(r, "Match") || 0));
            var list = $("rebuildList"); list.textContent = "";
            items.forEach(function (i) {
              var a = g(i, "Action"); a = typeof a === "number" ? rebuildActions[a] : a;
              var tr = el("tr");
              tr.appendChild(el("td", "AniDB " + g(i, "AnidbAnimeID") + " " + g(i, "Slug"), "slug"));
              tr.appendChild(el("td", rebuildLabels[a] || a));
              tr.appendChild(el("td", (g(i, "Path") ? g(i, "Path") + ": " : "") + g(i, "Reason"), a === "LeftOut" ? "muted" : ""));
              list.appendChild(tr);
            });
            $("rebuildCount").textContent = items.length + " file(s) not already in the ledger (click to open)";
            $("rebuildBox").hidden = !items.length;
          }
          function load() { return call("GET", "/status").then(function (st) { fail(""); render(st); }).catch(function (e) { fail(e.message); }); }
          $("filter").addEventListener("input", function () { if (state) renderReport(g(state, "Run")); });
          $("ImportPace").addEventListener("change", showPace);
          $("AudioOnly").addEventListener("change", function () { $("audioNote").hidden = !this.checked; });
          $("settings").addEventListener("submit", function (ev) {
            ev.preventDefault();
            call("PUT", "/settings", readForm()).then(function () { $("saved").hidden = false; setTimeout(function () { $("saved").hidden = true; }, 2000); formFilled = false; return load(); }).catch(function (e) { fail(e.message); });
          });
          $("scan").addEventListener("click", function () { call("POST", "/scan").then(load).catch(function (e) { fail(e.message); }); });
          $("export").addEventListener("click", function () {
            if (scanned) { showExport().catch(function (e) { fail(e.message); }); return; }
            // No plan yet: make one with a dry run, whatever the settings say, and show the list when it ends.
            exportPending = true;
            $("exportMessage").hidden = false; $("exportMessage").textContent = "No scan yet: running a dry run first…";
            call("POST", "/scan?dryRun=true").then(load).catch(function (e) { exportPending = false; fail(e.message); });
          });
          $("exportTxt").addEventListener("click", function (ev) { onLink("txt", ev); });
          $("exportTsv").addEventListener("click", function (ev) { onLink("tsv", ev); });
          $("exportCopy").addEventListener("click", function () {
            var t = $("exportText"); t.hidden = false; t.focus(); t.select();
            try { if (navigator.clipboard) navigator.clipboard.writeText(t.value).catch(function () {}); } catch (e) {}
          });
          $("heldYes").addEventListener("click", function () {
            call("POST", "/scan?confirmRemovals=" + encodeURIComponent($("heldYes").dataset.count || "0")).then(load).catch(function (e) { fail(e.message); });
          });
          $("rebuild").addEventListener("click", function () { call("POST", "/rebuild?dryRun=true").then(load).catch(function (e) { fail(e.message); }); });
          $("rebuildYes").addEventListener("click", function () { call("POST", "/rebuild?dryRun=false").then(load).catch(function (e) { fail(e.message); }); });
          $("stop").addEventListener("click", function () { call("POST", "/stop").then(load).catch(function (e) { fail(e.message); }); });
          // Shoko's frame does not allow dialogs (no allow-modals), so the confirmation is inline.
          $("undo").addEventListener("click", function () { $("undoConfirm").hidden = false; $("undo").hidden = true; });
          $("undoNo").addEventListener("click", function () { $("undoConfirm").hidden = true; $("undo").hidden = false; });
          $("undoYes").addEventListener("click", function () {
            $("undoConfirm").hidden = true; $("undo").hidden = false;
            call("POST", "/undo").then(load).catch(function (e) { fail(e.message); });
          });
          if (!key) { $("message").textContent = ""; fail("Open this page from Shoko's Web UI while signed in (or add ?apikey=YOUR_KEY to the address)."); return; }
          load();
        })();
        </script>
        </body>
        </html>
        """;
}
