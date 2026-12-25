"""Tests what happens to the items made by a version whose item ids are no longer valid.

Usage: test_upgrade.py JELLYFIN_URL MOCK_URL FOLDER USER before|after
Run it before and after replacing the plugin. FOLDER keeps notes in between.
"""
import json, sys, time
from pathlib import Path

from client import User, check, finish, ok, state, wait

notes = Path(sys.argv[3]) / "upgrade.json"
alice = User(sys.argv[4], "a")
CHANNEL, FOLDERS = "Nebula (alice)", (["Latest Videos"], ["Followed Channels", "Channel 0"], ["Explore", "Latest on Nebula"])


def videos():
    """Gets the videos of each folder by name."""
    return [{v["Name"]: v for v in alice.open(CHANNEL, *folder)} for folder in FOLDERS]


def progress(folder):
    return {name: (v["UserData"]["Played"], v["UserData"]["PlaybackPositionTicks"]) for name, v in folder.items()
            if v["UserData"]["Played"] or v["UserData"]["PlaybackPositionTicks"]}


if sys.argv[5] == "before":
    old = videos()
    check("there is progress to keep", len(progress(old[0])) >= 2, progress(old[0]))
    notes.write_text(json.dumps({"ids": [v["Id"] for f in old for v in f.values()], "progress": [progress(f) for f in old], "state": state()}))
    finish()

saved = json.loads(notes.read_text())
gone = lambda: all(alice.api("GET", f"/Items/{i}?userId={alice.id}")[0] == 404 for i in saved["ids"])
check("old items are removed without opening the channel", wait(gone))
new = videos()
check("the channel has the same videos", sum(map(len, new)) == len(saved["ids"]), [len(f) for f in new])
check("with new ids", not {v["Id"] for f in new for v in f.values()} & set(saved["ids"]))
expected = [{name: tuple(p) for name, p in f.items()} for f in saved["progress"]]
check("and the same progress", wait(lambda: [progress(f) for f in videos()] == expected, 30), ([progress(f) for f in videos()], expected))
item = new[0]["Video 0"]["Id"]
check("they play", len(ok(alice.api("POST", f"/Items/{item}/PlaybackInfo?userId={alice.id}", {}))["MediaSources"]) == 1)
time.sleep(5)
check("nothing was sent to Nebula", state() == saved["state"], state()["log"][len(saved["state"]["log"]):])
finish()
