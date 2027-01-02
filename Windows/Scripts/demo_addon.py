"""Nachgespieltes Add-on im Format von Stremio, für die Prüfungen in allen drei Fassungen.

python demo_addon.py --videos <Ordner> [--port 8094]
Adressen zum Eintragen: http://127.0.0.1:8094/demo/manifest.json und für Plugins http://127.0.0.1:8094/plugins/manifest.json. Unter /anfragen steht, was ankam.
"""
import argparse, base64, json, os, re
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import unquote

parser = argparse.ArgumentParser()
parser.add_argument("--videos", required=True)
parser.add_argument("--port", type=int, default=8094)
options = parser.parse_args()
SEEN = []
FILMS = [("tt9000001", "Sternenstaub", 2026), ("tt9000002", "Der stille Kanal", 2025), ("tt9000003", "Papierboote", 2024), ("tt9000004", "Nur als Torrent", 2023)]
SHOW = ("tt9000010", "Die Leuchtturmwärter", 2025)
PLUGINS = {"name": "Demo-Plugins", "version": "1.0.0", "scrapers": [
    {"id": "gut", "name": "Gutes Plugin", "description": "Findet immer etwas", "version": "1.0.0", "filename": "plugins/gut.js", "supportedTypes": ["movie", "tv"], "enabled": True, "contentLanguage": ["de"]},
    {"id": "schlecht", "name": "Kaputtes Plugin", "filename": "plugins/schlecht.js", "supportedTypes": ["movie", "tv"], "enabled": True},
    {"id": "aus", "name": "Ausgeschaltetes Plugin", "filename": "plugins/gut.js", "supportedTypes": ["movie"], "enabled": False},
]}
# Liest eine Seite mit cheerio, rechnet mit crypto-js und wartet einen Moment, so wie echte Plugins.
GOOD = """
const cheerio = require('cheerio-without-node-native'), CryptoJS = require('crypto-js'), axios = require('axios');
async function getStreams(tmdbId, mediaType, season, episode) {
  const base = BASE;
  const page = await fetch(base + '/seite/' + tmdbId + '?' + new URLSearchParams({ art: mediaType, s: season || '', e: episode || '' }), { headers: { 'X-Plugin': 'ja' } });
  const $ = cheerio.load(await page.text());
  await new Promise((done) => setTimeout(done, 50));
  const { data } = await axios.get(base + '/plugin.json');
  return $('a.link').map((_, link) => ({
    name: 'Plugin', title: $(link).text().trim() + ' ' + CryptoJS.MD5('pluuu').toString().slice(0, 6), quality: $(link).attr('data-q'), size: '2.5 GB',
    url: new URL(CryptoJS.enc.Base64.parse($(link).attr('data-url')).toString(CryptoJS.enc.Utf8), base).href, headers: { 'X-Demo': data.kopf },
  })).get();
}
module.exports = { getStreams };
"""
SUBTITLE = "1\n00:00:01,000 --> 00:01:50,000\nUntertitel vom Add-on\n"

MANIFEST = {
    "id": "app.pluuu.demo", "version": "1.2.3", "name": "Demo-Add-on", "description": "Erfundene Filme zum Prüfen.",
    "types": ["movie", "series"], "idPrefixes": ["tt"], "behaviorHints": {"configurable": True},
    "resources": ["catalog", "meta", {"name": "stream", "types": ["movie", "series"], "idPrefixes": ["tt"]}, "subtitles"],
    "catalogs": [
        {"type": "movie", "id": "neu", "name": "Frisch vom Add-on", "extra": [{"name": "search"}, {"name": "skip"}]},
        {"type": "series", "id": "neu", "name": "Frisch vom Add-on", "extra": [{"name": "search"}]},
        {"type": "movie", "id": "nur-suche", "name": "Nur Suche", "extra": [{"name": "search", "isRequired": True}]},
    ],
}


def svg(name, wide=False):
    width, height = (1280, 720) if wide else (400, 600)
    color = "#%06x" % (sum(ord(letter) * 7919 * place for place, letter in enumerate(name, 1)) % 0x909090 + 0x202020)
    return color, width, height


def film(entry, host):
    id, name, year = entry
    picture = f"http://{host}/bild/{id}.png"
    return {"id": id, "type": "series" if entry is SHOW else "movie", "name": name, "poster": picture, "background": picture, "releaseInfo": str(year),
            "imdbRating": "7.8", "moviedb_id": int(id[-3:]), "genres": ["Drama"], "description": f"{name} ist ein erfundener Titel aus dem Demo-Add-on."}


def episodes(host):
    return [{"id": f"{SHOW[0]}:{season}:{number}", "season": season, "episode": number, "name": f"Nacht {number}", "released": "2099-01-01T00:00:00.000Z" if number == 4 else "2025-03-01T00:00:00.000Z",
             "thumbnail": f"http://{host}/bild/{SHOW[0]}.png", "overview": "Der Nebel kommt."} for season in (1, 2) for number in range(1, 5)]


def png(name):
    import struct, zlib
    color, width, height = svg(name)
    width, height = width // 4, height // 4
    red, green, blue = (int(color[place:place + 2], 16) for place in (1, 3, 5))
    rows = b"".join(b"\0" + bytes(part for x in range(width) for part in (min(255, red + y // 2), min(255, green + x // 3), blue)) for y in range(height))
    chunk = lambda kind, data: struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0)) + chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b"")


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, *_): pass

    def reply(self, data, kind="application/json", status=200, headers=()):
        data = data if isinstance(data, bytes) else (data if isinstance(data, str) else json.dumps(data)).encode()
        self.send_response(status)
        for name, value in (("Content-Type", kind), ("Content-Length", str(len(data))), ("Access-Control-Allow-Origin", "*"), *headers): self.send_header(name, value)
        self.end_headers()
        if self.command != "HEAD": self.wfile.write(data)

    do_HEAD = lambda self: self.do_GET()

    def do_GET(self):
        path, host = unquote(self.path.split("?")[0]), self.headers["Host"]
        if path == "/anfragen": return self.reply(SEEN)
        SEEN.append({"Weg": path, "Kopf": {name.lower(): value for name, value in self.headers.items()}})
        if path.startswith("/bild/"): return self.reply(png(path), "image/png")
        if path.startswith("/datei/"): return self.video()
        if path == "/plugins/manifest.json": return self.reply(PLUGINS | {"scrapers": [entry | {"filename": entry["filename"].split("/")[1]} for entry in PLUGINS["scrapers"]]})
        if path == "/plugins/gut.js": return self.reply(GOOD.replace("BASE", json.dumps(f"http://{host}")), "text/javascript")
        if path == "/plugins/schlecht.js": return self.reply("module.exports = { getStreams: () => { throw new Error('absichtlich kaputt'); } };", "text/javascript")
        if path == "/plugin.json": return self.reply({"kopf": "ja"})
        if path.startswith("/seite/"):
            link = base64.b64encode(b"/datei/plugin.mkv").decode()
            return self.reply(f'<html><body><a class="link" data-q="720p" data-url="{link}"> Gefunden f&uuml;r {path[7:]} </a><a href="#">anderes</a></body></html>', "text/html; charset=utf-8")
        if path.startswith("/text/"): return self.reply(SUBTITLE, "text/plain; charset=utf-8")
        if not path.startswith("/demo/"): return self.reply({}, status=404)
        path = path[len("/demo"):]
        if path == "/manifest.json": return self.reply(MANIFEST)
        parts = re.sub(r"\.json$", "", path).strip("/").split("/")
        kind, type, id = parts[:3]
        extra = dict(part.split("=", 1) for part in parts[3].split("&")) if len(parts) > 3 else {}
        if kind == "catalog":
            found = [SHOW] if type == "series" else FILMS
            if "search" in extra: found = [entry for entry in found if extra["search"].lower() in entry[1].lower()]
            return self.reply({"metas": [] if extra.get("skip") else [film(entry, host) for entry in found]})
        if kind == "meta":
            entry = next((entry for entry in [*FILMS, SHOW] if entry[0] == id), None)
            if entry is None: return self.reply({}, status=404)
            return self.reply({"meta": film(entry, host) | ({"videos": episodes(host)} if entry is SHOW else {"runtime": "2 min"})})
        if kind == "subtitles": return self.reply({"subtitles": [{"id": "1", "url": f"http://{host}/text/a.srt", "lang": "ger"}, {"id": "2", "url": f"http://{host}/text/b.srt", "lang": "fra"}]})
        torrent = {"name": "Torrent", "infoHash": "0" * 40}
        if id == "tt9000004": return self.reply({"streams": [torrent]})
        need = {"notWebReady": True, "proxyHeaders": {"request": {"X-Demo": "ja"}}, "videoSize": 4_200_000_000}
        return self.reply({"streams": [
            torrent,
            {"name": "Demo\n4K", "title": "Film.2026.German.DL.2160p.WEB-DL.HDR.HEVC.mkv\nSchnelle Leitung", "url": f"http://{host}/datei/vier.mkv", "behaviorHints": need},
            {"name": "Demo\n1080p", "title": "Film.2026.German.DL.1080p.BluRay.x264.mkv", "url": f"http://{host}/datei/eins.mkv", "behaviorHints": need},
        ]})

    def video(self):
        # Ohne die Kopfzeile aus dem Add-on gibt es nichts, so wie bei manchen echten Anbietern.
        if self.headers.get("X-Demo") != "ja": return self.reply({}, status=403)
        names = sorted(name for name in os.listdir(options.videos) if name.endswith((".mkv", ".mp4")))
        file = os.path.join(options.videos, next((name for name in names if name.startswith("film")), names[0]))
        size, start, end = os.path.getsize(file), 0, None
        wanted = re.match(r"bytes=(\d+)-(\d*)", self.headers.get("Range", ""))
        if wanted: start, end = int(wanted[1]), int(wanted[2]) if wanted[2] else None
        end = min(size - 1, end if end is not None else size - 1)
        self.send_response(206 if wanted else 200)
        for name, value in (("Content-Type", "video/x-matroska"), ("Accept-Ranges", "bytes"), ("Content-Length", str(end - start + 1))): self.send_header(name, value)
        if wanted: self.send_header("Content-Range", f"bytes {start}-{end}/{size}")
        self.end_headers()
        if self.command == "HEAD": return
        try:
            with open(file, "rb") as data:
                data.seek(start)
                rest = end - start + 1
                while rest > 0 and (part := data.read(min(262144, rest))):
                    self.wfile.write(part)
                    rest -= len(part)
        except OSError: pass


print(f"http://127.0.0.1:{options.port}/demo/manifest.json", flush=True)
ThreadingHTTPServer(("0.0.0.0", options.port), Handler).serve_forever()
