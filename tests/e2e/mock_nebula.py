"""A stand-in for the parts of Nebula's API that the plugin uses.

Usage: mock_nebula.py PORT MEDIA_DIR   (MEDIA_DIR is filled by make_media.sh)
Accounts: alice@example.com and bob@example.com, password "nebula".
GET /_state returns all progress and the requests that changed it.
"""
import base64, json, sys, time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from urllib.parse import parse_qs, urlsplit

PORT, MEDIA = int(sys.argv[1]), Path(sys.argv[2])
BASE = f"http://127.0.0.1:{PORT}"
CHANNELS = [{"id": f"video_channel:c{i}", "slug": f"chan{i}", "title": f"Channel {i}", "description": "About", "images": {"avatar": None}} for i in range(3)]
VIDEOS = [{
    "id": f"video_episode:v{i}", "slug": f"v{i}", "title": f"Video {i}", "description": f"Description {i}",
    "channel_title": f"Channel {i % 3}", "channel_slug": f"chan{i % 3}", "published_at": f"2026-01-{28 - i % 28:02}T12:00:00Z",
    "duration": 600, "attributes": ["is_nebula_original"] if i % 5 == 0 else [],
    "images": {"thumbnail": {"src": f"{BASE}/media/thumb.jpg"}}} for i in range(120)]
FOLLOWING = {"alice": [0], "bob": [1]}
PROGRESS = {"alice": {"video_episode:v0": {"value": 25, "completed": False}, "video_episode:v3": {"value": 600, "completed": True}}, "bob": {}}
WATCH_LATER = {"alice": ["video_episode:v5"], "bob": []}
LOG, FAIL = [], {"patches": 0}


def b64(value):
    return base64.urlsafe_b64encode(json.dumps(value).encode()).decode().rstrip("=")


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, *args):
        pass

    def reply(self, status, body=b"", kind="application/json", headers=()):
        if not isinstance(body, bytes):
            body = json.dumps(body).encode()
        self.send_response(status)
        self.send_header("Content-Type", kind)
        self.send_header("Content-Length", str(len(body)))
        for name, value in headers:
            self.send_header(name, value)
        self.end_headers()
        self.wfile.write(body)

    def user(self, token):
        try:
            payload = token.split(".")[1]
            claims = json.loads(base64.urlsafe_b64decode(payload + "=" * (-len(payload) % 4)))
            return claims["sub"] if claims["exp"] > time.time() else None
        except Exception:
            return None

    def body(self):
        return json.loads(self.rfile.read(int(self.headers.get("Content-Length") or 0)) or b"{}")

    def page(self, items, query):
        size, number = min(int(query.get("page_size", 24)), 50), int(query.get("page", 1))
        chunk, more = items[(number - 1) * size:number * size], len(items) > number * size
        rest = "&".join(f"{k}={v}" for k, v in query.items() if k != "page")
        self.reply(200, {"results": chunk, "next": f"{BASE}{urlsplit(self.path).path}?{rest}&page={number + 1}" if more else None})

    def do_POST(self):
        path = urlsplit(self.path).path
        body = self.body()
        if path == "/auth/login/":
            name = body.get("email", "").split("@")[0]
            if name in FOLLOWING and body.get("password") == "nebula":
                return self.reply(200, {"key": f"key-{name}"})
            return self.reply(400, {"non_field_errors": ["bad"]})
        if path == "/authorization/":
            name = self.headers.get("Authorization", "").removeprefix("Token key-")
            known = name in FOLLOWING
            return self.reply(200, {"token": f"e30.{b64({'sub': name, 'exp': time.time() + 600, 'is_anonymous': not known})}.sig"})
        if path == "/_fail":
            FAIL.update(body)
            return self.reply(200, {})
        if path == "/_progress":
            PROGRESS[body["user"]][body["id"]] = body["progress"]
            return self.reply(200, {})
        self.reply(404, {})

    def do_PATCH(self):
        body = self.body()
        user = self.user(self.headers.get("Authorization", "").removeprefix("Bearer "))
        parts = urlsplit(self.path).path.strip("/").replace("%3A", ":").split("/")
        if not user or parts[0] != "video_episodes" or parts[2] != "progress":
            return self.reply(401, {})
        if FAIL["patches"] > 0:
            FAIL["patches"] -= 1
            return self.reply(503, {})
        current = PROGRESS[user].setdefault(parts[1], {"value": 0, "completed": False})
        if "value" in body and "completed" not in body:
            current["completed"] = False
        current.update(body)
        LOG.append([user, parts[1], body])
        self.reply(200, current)

    def do_GET(self):
        url = urlsplit(self.path)
        path, query = url.path.replace("%3A", ":"), {k: v[0] for k, v in parse_qs(url.query).items()}
        if path == "/_state":
            return self.reply(200, {"progress": PROGRESS, "log": LOG})
        if path.startswith("/media/"):
            file = MEDIA / path.removeprefix("/media/")
            if not file.resolve().is_relative_to(MEDIA.resolve()) or not file.is_file():
                return self.reply(404)
            kinds = {".m3u8": "application/vnd.apple.mpegurl", ".vtt": "text/vtt", ".jpg": "image/jpeg"}
            return self.reply(200, file.read_bytes(), kinds.get(file.suffix, "video/mp2t"))
        if path.endswith("/manifest.m3u8"):
            if not self.user(query.get("token", "")):
                return self.reply(403, {})
            return self.reply(302, headers=[("Location", f"{BASE}/media/master.m3u8")])
        user = self.user(self.headers.get("Authorization", "").removeprefix("Bearer "))
        if not user:
            return self.reply(401, {})
        progress = PROGRESS[user]
        if path == "/categories/":
            return self.page([{"id": "1", "slug": "science", "title": "Science"}, {"id": "2", "slug": "history", "title": "History"}], query)
        if path == "/video_channels/":
            return self.page([CHANNELS[i] for i in FOLLOWING[user]] if "following" in query else CHANNELS, query)
        if path == "/video_episodes/engagement/":
            return self.page([{"id": i, "progress": progress.get(i)} for i in query["ids"].split(",")], query)
        if path == "/user_playlists/watch-later/video_episodes/":
            return self.page([v for v in VIDEOS if v["id"] in WATCH_LATER[user]], query)
        if path.startswith("/video_channels/") and path.endswith("/video_episodes/"):
            index = int(path.split("/")[2].removeprefix("video_channel:c"))
            return self.page([v for i, v in enumerate(VIDEOS) if i % 3 == index], query)
        if path == "/video_episodes/":
            videos = VIDEOS
            if "following" in query:
                videos = [v for i, v in enumerate(VIDEOS) if i % 3 in FOLLOWING[user]]
            if "progress" in query:
                videos = [v for v in VIDEOS if v["id"] in progress]
            if "exclusivity" in query:
                videos = [v for v in VIDEOS if "is_nebula_" + query["exclusivity"] in v["attributes"]]
            if "category" in query:
                videos = VIDEOS[:7]
            return self.page(videos, query)
        self.reply(404, {})


ThreadingHTTPServer(("127.0.0.1", PORT), Handler).serve_forever()
