"""Helpers to drive Jellyfin and mock_nebula.py. The first two arguments of every test are their addresses."""
import json, sys, time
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


def finish():
    print(f"\n{check.failed} failed")
    sys.exit(1 if check.failed else 0)
