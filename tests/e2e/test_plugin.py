"""Drives a real Jellyfin server running the plugin against mock_nebula.py. Needs a fresh data folder.

Usage: test_plugin.py JELLYFIN_URL MOCK_URL
"""
import json, re, subprocess, sys, time
from urllib.error import HTTPError
from urllib.request import Request, urlopen

JELLYFIN, MOCK = sys.argv[1:3]


def call(method, url, body=None, token=None, raw=False):
    auth = f'MediaBrowser Client="e2e", Device="e2e", DeviceId="e2e-{token or 0}", Version="1"' + (f', Token="{token}"' if token else "")
    request = Request(url, None if body is None else json.dumps(body).encode(), {"Authorization": auth, "Content-Type": "application/json"}, method=method)
    try:
        with urlopen(request, timeout=120) as response:
            data = response.read()
            return response.status, data if raw else json.loads(data or b"null")
    except HTTPError as error:
        data = error.read()
        try:
            return error.code, json.loads(data)
        except ValueError:
            return error.code, data


def ok(result):
    assert result[0] in (200, 204), result
    return result[1]


def check(name, condition, detail=""):
    print(("ok   " if condition else "FAIL ") + name, "" if condition else detail)
    if not condition:
        check.failed += 1


check.failed = 0


def wait(condition, seconds=20):
    end = time.time() + seconds
    while time.time() < end:
        if condition():
            return True
        time.sleep(0.5)
    return False


class User:
    def __init__(self, name, password):
        login = ok(call("POST", f"{JELLYFIN}/Users/AuthenticateByName", {"Username": name, "Pw": password}))
        self.name, self.id, self.token = name, login["User"]["Id"], login["AccessToken"]

    def api(self, method, path, body=None, raw=False):
        return call(method, JELLYFIN + path, body, self.token, raw)

    def views(self):
        return {v["Name"]: v["Id"] for v in ok(self.api("GET", f"/UserViews?userId={self.id}"))["Items"]}

    def items(self, parent, extra=""):
        return ok(self.api("GET", f"/Items?userId={self.id}&parentId={parent}&fields=Overview,ProviderIds,DateCreated{extra}"))["Items"]

    def open(self, *names):
        parent = self.views()[names[0]]
        for name in names[1:]:
            parent = next(i["Id"] for i in self.items(parent) if i["Name"] == name)
        return self.items(parent)


def state():
    return ok(call("GET", MOCK + "/_state"))


# --- Set up users
for _ in range(60):
    if call("GET", f"{JELLYFIN}/Startup/User")[0] == 200:
        break
    time.sleep(1)
ok(call("POST", f"{JELLYFIN}/Startup/User", {"Name": "alice", "Password": "a"}))
ok(call("POST", f"{JELLYFIN}/Startup/Complete"))
alice = User("alice", "a")
for name in ("bob", "carol"):
    ok(alice.api("POST", "/Users/New", {"Name": name, "Password": "b"}))
bob, carol = User("bob", "b"), User("carol", "b")

# --- Linking
check("no channel before linking", alice.views() == {}, alice.views())
check("link page is served", b"Link Nebula" in ok(call("GET", f"{JELLYFIN}/Nebula/Link", raw=True)))
check("account needs a Jellyfin login", call("GET", f"{JELLYFIN}/Nebula/Account")[0] == 401)
wrong = alice.api("POST", "/Nebula/Account", {"Email": "alice@example.com", "Password": "wrong"})
check("wrong password is reported", wrong[0] == 400 and "did not accept" in str(wrong[1]), wrong)
unknown = alice.api("POST", "/Nebula/Account", {"ApiKey": "key-nobody"})
check("unknown API key is reported", unknown[0] == 400, unknown)
linked = alice.api("POST", "/Nebula/Account", {"Email": "alice@example.com", "Password": "nebula"})
check("link with password", linked == (200, {"Linked": True, "RestartRequired": False}), linked)
linked = bob.api("POST", "/Nebula/Account", {"ApiKey": "key-bob"})
check("link with API key", linked[0] == 200 and linked[1]["Linked"], linked)
check("each user sees only their own channel", (list(alice.views()), list(bob.views()), list(carol.views())) == (["Nebula (alice)"], ["Nebula (bob)"], []),
      (alice.views(), bob.views(), carol.views()))

# --- Browsing
A, B = "Nebula (alice)", "Nebula (bob)"
check("root folders", {i["Name"] for i in alice.open(A)} == {"Latest Videos", "Followed Channels", "Watch Later", "Watch History", "Explore"})
latest = alice.open(A, "Latest Videos")
check("latest videos, followed channels only", len(latest) == 40 and all(int(v["Name"][6:]) % 3 == 0 for v in latest), len(latest))
check("bob gets his own latest videos", {v["Name"] for v in bob.open(B, "Latest Videos")} == {f"Video {i}" for i in range(1, 120, 3)})
check("alice's are unchanged", len(alice.open(A, "Latest Videos")) == 40)
check("followed channel", len(alice.open(A, "Followed Channels", "Channel 0")) == 40)
check("watch later", [v["Name"] for v in alice.open(A, "Watch Later")] == ["Video 5"])
check("history", {v["Name"] for v in alice.open(A, "Watch History")} == {"Video 0", "Video 3"})
check("explore, several pages", len(alice.open(A, "Explore", "Latest on Nebula")) == 120)
check("originals", len(alice.open(A, "Explore", "Nebula Originals")) == 24)
check("all channels", len(alice.open(A, "Explore", "All Channels")) == 3)
check("category", len(alice.open(A, "Explore", "Categories", "Science")) == 8)
check("category channels", len(alice.open(A, "Explore", "Categories", "Science", "Channels")) == 3)
others = carol.api("GET", f"/Items?userId={carol.id}&parentId={alice.views()[A]}")
check("others can't list alice's channel", others[0] in (403, 404) or others[1]["Items"] == [], others)
check("alice still can", len(alice.open(A)) == 5)
found = ok(bob.api("GET", f"/Items?userId={bob.id}&recursive=true&searchTerm=Video%205"))["Items"]
check("search stays within one's own channel", found == [] or all(v["ChannelId"] == bob.views()[B] for v in found), found[:1])
v0 = next(v for v in latest if v["Name"] == "Video 0")
check("metadata", v0.get("Overview") == "Description 0" and v0["RunTimeTicks"] == 6000000000 and v0["PremiereDate"].startswith("2026-01-28"), v0)
check("thumbnail", ok(alice.api("GET", f"/Items/{v0['Id']}/Images/Primary", raw=True))[:2] == b"\xff\xd8")

# --- Progress from Nebula
def data(folder, name):
    return next(v for v in alice.open(A, *folder) if v["Name"] == name)["UserData"]


check("position imported", wait(lambda: data(["Latest Videos"], "Video 0")["PlaybackPositionTicks"] == 250000000), v0["UserData"])
check("watched imported", wait(lambda: data(["Latest Videos"], "Video 3")["Played"]))
check("position imported in every folder", wait(lambda: all(
    data(f, "Video 0")["PlaybackPositionTicks"] == 250000000 for f in (["Watch History"], ["Followed Channels", "Channel 0"], ["Explore", "Latest on Nebula"]))))


def resume():
    return ok(alice.api("GET", f"/UserItems/Resume?userId={alice.id}"))["Items"]


check("continue watching shows a video once", wait(lambda: [v["Name"] for v in resume()] == ["Video 0"], 5), [v["Name"] for v in resume()])

# --- Playback
PROFILE = {"DeviceProfile": {
    "MaxStreamingBitrate": 20000000, "DirectPlayProfiles": [{"Type": "Video", "Container": "mp4", "VideoCodec": "h264", "AudioCodec": "aac"}],
    "TranscodingProfiles": [{"Type": "Video", "Container": "ts", "Protocol": "hls", "VideoCodec": "h264", "AudioCodec": "aac", "Context": "Streaming"}],
    "SubtitleProfiles": [{"Format": "vtt", "Method": "External"}]}}
info = ok(alice.api("POST", f"/Items/{v0['Id']}/PlaybackInfo?userId={alice.id}&startTimeTicks=250000000&subtitleStreamIndex=0", PROFILE))
sources = info["MediaSources"]
check("one media source at the highest quality", len(sources) == 1 and sources[0]["MediaStreams"][0]["Height"] == 720, sources)
check("no Nebula token in the media source", "e30." not in json.dumps(sources) and MOCK not in json.dumps(sources))
start = time.time()
probe = subprocess.run(["ffmpeg", "-v", "error", "-i", JELLYFIN + sources[0]["TranscodingUrl"], "-t", "4", "-f", "null", "-"], capture_output=True, text=True, timeout=120)
check("plays through Jellyfin", probe.returncode == 0 and not probe.stderr, probe.stderr[-600:])
streams = subprocess.run(["ffprobe", "-v", "error", "-show_entries", "stream=codec_name,height", "-of", "csv=p=0", JELLYFIN + sources[0]["TranscodingUrl"]], capture_output=True, text=True, timeout=120).stdout
check("has video and audio", "h264,720" in streams and "aac" in streams, streams)
subtitle = next(s for s in sources[0]["MediaStreams"] if s["Type"] == "Subtitle")
check("subtitles go through Jellyfin", subtitle["DeliveryUrl"].startswith("/Videos/"), subtitle)
text = ok(call("GET", JELLYFIN + subtitle["DeliveryUrl"], raw=True)).decode()
check("subtitles, joined", "Hello from Nebula" in text and "Second half" in text, text)
check("tickets can't be guessed", call("GET", f"{JELLYFIN}/Nebula/Stream/{'0' * 64}/master.m3u8")[0] == 404)
policy = ok(alice.api("GET", f"/Users/{carol.id}"))["Policy"]
ok(alice.api("POST", f"/Users/{carol.id}/Policy", {**policy, "EnableAllChannels": False, "EnabledChannels": []}))
denied = carol.api("POST", f"/Items/{v0['Id']}/PlaybackInfo?userId={carol.id}", PROFILE)
check("without channel access others can't play alice's items", denied[0] in (403, 404), denied)
ok(alice.api("POST", f"/Users/{carol.id}/Policy", {**policy, "EnableAllChannels": True}))

# --- Progress to Nebula
play = {"ItemId": v0["Id"], "MediaSourceId": sources[0]["Id"], "PlaySessionId": info["PlaySessionId"], "PlayMethod": "Transcode", "CanSeek": True}
ok(alice.api("POST", "/Sessions/Playing", play))
ok(alice.api("POST", "/Sessions/Playing/Progress", {**play, "PositionTicks": 1000000000}))
check("position sent while playing", wait(lambda: state()["progress"]["alice"]["video_episode:v0"]["value"] == 100), state()["log"])
ok(alice.api("POST", "/Sessions/Playing/Progress", {**play, "PositionTicks": 1100000000}))
ok(call("POST", MOCK + "/_fail", {"patches": 1}))
ok(alice.api("POST", "/Sessions/Playing/Stopped", {**play, "PositionTicks": 2000000000}))
time.sleep(2)
check("rejected update isn't lost yet", state()["progress"]["alice"]["video_episode:v0"]["value"] == 100)
check("position sent after a failure", wait(lambda: state()["progress"]["alice"]["video_episode:v0"]["value"] == 200, 75), state()["log"])
check("frequent updates are thinned out", len(state()["log"]) == 2, state()["log"])
other = next(v for v in alice.open(A, "Explore", "Latest on Nebula") if v["Name"] == "Video 0")
check("continue watching shows the copy that was played", [v["Id"] for v in resume()] == [v0["Id"]], [v["Id"] for v in resume()])
check("same video in another folder follows", other["Id"] != v0["Id"] and other["UserData"]["PlaybackPositionTicks"] == 2000000000, other["UserData"])

v6 = next(v for v in latest if v["Name"] == "Video 6")
ok(alice.api("POST", f"/UserPlayedItems/{v6['Id']}?userId={alice.id}"))
check("mark watched", wait(lambda: state()["progress"]["alice"].get("video_episode:v6", {}).get("completed")), state()["log"])
ok(alice.api("DELETE", f"/UserPlayedItems/{v6['Id']}?userId={alice.id}"))
check("mark unwatched", wait(lambda: state()["progress"]["alice"]["video_episode:v6"] == {"value": 0, "completed": False}), state()["log"])
ok(alice.api("POST", f"/UserFavoriteItems/{v6['Id']}?userId={alice.id}"))
check("bob's progress is untouched", state()["progress"]["bob"] == {})

# --- Import of what was watched elsewhere
ok(call("POST", MOCK + "/_progress", {"user": "alice", "id": "video_episode:v9", "progress": {"value": 17, "completed": False}}))
before = len(state()["log"])
task = next(t for t in ok(alice.api("GET", "/ScheduledTasks")) if t["Key"] == "NebulaSyncProgress")
ok(alice.api("POST", f"/ScheduledTasks/Running/{task['Id']}"))
check("scheduled import", wait(lambda: next(v for v in alice.open(A, "Latest Videos") if v["Name"] == "Video 9")["UserData"]["PlaybackPositionTicks"] == 170000000))
time.sleep(2)
check("imports aren't echoed back", len(state()["log"]) == before, state()["log"][before:])

# --- Unlinking
check("unlink", bob.api("DELETE", "/Nebula/Account") == (200, {"Linked": False, "RestartRequired": False}))
check("channel is gone after unlinking", bob.views() == {}, bob.views())
ok(carol.api("POST", "/Nebula/Account", {"ApiKey": "key-bob"}))
check("freed slot is reused", list(carol.views()) == ["Nebula (carol)"] and len(carol.open("Nebula (carol)", "Latest Videos")) == 40)

print(f"\n{check.failed} failed")
sys.exit(1 if check.failed else 0)
