"""Tests the plugin in a real Jellyfin server running against mock_nebula.py. Needs a fresh data folder.

Usage: test_plugin.py JELLYFIN_URL MOCK_URL
"""
import json, subprocess, time
from hashlib import md5
from uuid import UUID

from client import JELLYFIN, MOCK, User, call, check, finish, ok, state, wait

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
empty = alice.api("POST", "/Nebula/Account", {"ApiKey": " "})
check("empty key is reported", empty[0] == 400, empty)
unknown = alice.api("POST", "/Nebula/Account", {"ApiKey": "key-nobody"})
check("unknown API key is reported", unknown[0] == 400 and "did not accept" in str(unknown[1]), unknown)
malformed = alice.api("POST", "/Nebula/Account", {"ApiKey": "key%0Aalice"})
check("malformed key is reported", malformed[0] == 400 and "did not accept" in str(malformed[1]), malformed)
linked = alice.api("POST", "/Nebula/Account", {"ApiKey": 'nebula_auth.apiToken="key-alice"; other=1'})
check("link with a copied cookie", linked == (200, {"Linked": True, "RestartRequired": False}), linked)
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
def item_id(kind, name):
    """Gets the id Jellyfin gives an item."""
    return UUID(bytes_le=md5((kind + name + "16").encode("utf-16-le")).digest()).hex


PROFILE = {"DeviceProfile": {
    "MaxStreamingBitrate": 20000000, "DirectPlayProfiles": [{"Type": "Video", "Container": "mp4", "VideoCodec": "h264", "AudioCodec": "aac"}],
    "TranscodingProfiles": [{"Type": "Video", "Container": "ts", "Protocol": "hls", "VideoCodec": "h264", "AudioCodec": "aac", "Context": "Streaming"}],
    "SubtitleProfiles": [{"Format": "vtt", "Method": "External"}]}}


def sources_for(user, item_id):
    status, answer = user.api("POST", f"/Items/{item_id}/PlaybackInfo?userId={user.id}", PROFILE)
    return answer["MediaSources"] if status == 200 else status


def stream_answers(token=None):
    """Gets the status of the requests for a stream that Jellyfin accepts without a login."""
    paths = [f"/{kind}/{v0['Id']}/stream{rest}mediaSourceId={v0['Id']}" for kind, rest in (
        ("Videos", ".ts?"), ("Videos", "?"), ("Videos", "?static=true&"), ("Videos", ".mp4?static=true&"), ("Audio", ".mp3?"), ("Audio", "?static=true&"))]
    return [call(method, JELLYFIN + path, token=token, raw=True)[0] for path in paths for method in ("GET", "HEAD")]


def refuses_streams(token=None):
    return all(status >= 400 for status in stream_answers(token))


check("requests without a login get no stream", refuses_streams(), stream_answers())
check("others get no media source", sources_for(carol, v0["Id"]) == [], sources_for(carol, v0["Id"]))
info = ok(alice.api("POST", f"/Items/{v0['Id']}/PlaybackInfo?userId={alice.id}&startTimeTicks=250000000&subtitleStreamIndex=0", PROFILE))
check("nor after the owner played it", sources_for(carol, v0["Id"]) == [], sources_for(carol, v0["Id"]))
check("nor a stream", refuses_streams(carol.token), stream_answers(carol.token))
check("nor do requests without a login", refuses_streams(), stream_answers())
check("the owner still gets one", len(sources_for(alice, v0["Id"])) == 1)
# Jellyfin names either of an item's keys once there is progress for it, but always the first, the id from the plugin, before that.
unwatched = next(v for v in latest if v["Name"] == "Video 12")
external_id = unwatched["UserData"]["Key"]
check("item ids are made as expected", item_id("MediaBrowser.Controller.Entities.Video", external_id + A) == unwatched["Id"], external_id)
known = [item_id("MediaBrowser.Controller.Entities.Video", f"{alice.id}/following/v=video_episode:v0" + A),
         item_id("MediaBrowser.Controller.Entities.Folder", f"{alice.id}/following" + A)]
check("items can't be found from public data", all(u.api("GET", f"/Items/{i}?userId={u.id}")[0] == 404 for u in (alice, carol) for i in known), known)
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
check("subtitles need a login", call("GET", JELLYFIN + subtitle["DeliveryUrl"].split("?")[0], raw=True)[0] >= 400)
check("streams still do after the owner's playback", refuses_streams() and refuses_streams(carol.token), (stream_answers(), stream_answers(carol.token)))
file_profile = {"DeviceProfile": {**PROFILE["DeviceProfile"], "TranscodingProfiles": [
    {"Type": "Video", "Container": "ts", "Protocol": "http", "VideoCodec": "h264", "AudioCodec": "aac", "Context": "Streaming"}]}}
file = ok(alice.api("POST", f"/Items/{v0['Id']}/PlaybackInfo?userId={alice.id}", file_profile))["MediaSources"][0]["TranscodingUrl"]
probe = subprocess.run(["ffmpeg", "-v", "error", "-i", JELLYFIN + file, "-t", "4", "-f", "null", "-"], capture_output=True, text=True, timeout=120)
check("plays as a single file", "/stream" in file and probe.returncode == 0, (file, probe.stderr[-600:]))
ok(alice.api("POST", "/Auth/Keys?app=e2e"))
key = ok(alice.api("GET", "/Auth/Keys"))["Items"][0]["AccessToken"]
played = call("POST", f"{JELLYFIN}/Items/{v0['Id']}/PlaybackInfo?userId={alice.id}", PROFILE, key)
check("a server API key can play", played[0] == 200 and len(played[1]["MediaSources"]) == 1, played)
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



def watch(name, positions, stop=True):
    """Plays a video up to the last position in seconds, and returns what Jellyfin and Nebula then have."""
    video = next(v for v in latest if v["Name"] == name)
    played = {"ItemId": video["Id"], "MediaSourceId": video["Id"], "PlaySessionId": name, "PlayMethod": "Transcode", "CanSeek": True}
    ok(alice.api("POST", "/Sessions/Playing", {**played, "PositionTicks": 0}))
    for position in positions:
        ok(alice.api("POST", "/Sessions/Playing/Progress", {**played, "PositionTicks": position * 10**7}))
    ok(alice.api("POST", "/Sessions/Playing/Stopped", {**played, **({"PositionTicks": positions[-1] * 10**7} if stop else {})}))
    time.sleep(2)
    user_data = ok(alice.api("GET", f"/Items/{video['Id']}?userId={alice.id}"))["UserData"]
    return user_data["Played"], user_data["PlaybackPositionTicks"] // 10**7, state()["progress"]["alice"].get("video_episode:v" + name.split()[1])


for case, name, positions, stop, expected in (
        ("partly watched", "Video 21", [0, 200], True, (False, 200, {"value": 200, "completed": False})),
        ("partly watched, of unknown length", "Video 24", [0, 200], True, (False, 200, {"value": 200, "completed": False})),
        ("partly watched, short", "Video 27", [0, 50], True, (False, 50, {"value": 50, "completed": False})),
        ("partly watched, stopped without a position", "Video 30", [0, 200], False, (False, 200, {"value": 200, "completed": False})),
        ("barely started, stopped without a position", "Video 33", [0, 5], False, (False, 0, None)),
        ("watched", "Video 36", [0, 580], True, (True, 0, {"value": 0, "completed": True})),
        ("watched before, barely started again", "Video 36", [0, 5], False, (True, 0, {"value": 0, "completed": True}))):
    result = watch(name, positions, stop)
    check(case, result == expected, result)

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


# --- Names and limits
ok(alice.api("POST", f"/Users?userId={alice.id}", {**ok(alice.api("GET", f"/Users/{alice.id}")), "Name": "alison"}))
ok(alice.api("POST", "/Users/New", {"Name": "Alice", "Password": "b"}))
namesake = User("Alice", "b")
ok(namesake.api("POST", "/Nebula/Account", {"ApiKey": "key-bob"}))
check("a name freed by renaming gets a channel of its own", (list(alice.views()), list(namesake.views())) == ([A], ["Nebula (Alice 2)"]), (alice.views(), namesake.views()))
check("and its own videos", len(namesake.open("Nebula (Alice 2)", "Latest Videos")) == 40 and len(alice.open(A, "Latest Videos")) == 40)
attempts = [bob.api("POST", "/Nebula/Account", {"ApiKey": "key-nobody"}) for _ in range(12)]
check("too many attempts are refused", attempts[0][0] == 400 and attempts[-1][0] == 429 and "too often" in str(attempts[-1][1]), attempts)

finish()
