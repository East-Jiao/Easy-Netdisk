"""Integration test. Use a disposable instance: this creates two temporary accounts."""
import json
import os
import secrets
import sys
from concurrent.futures import ThreadPoolExecutor
from urllib.error import HTTPError
from urllib.parse import urlencode
from urllib.request import Request, urlopen

BASE = sys.argv[1].rstrip("/") + "/api/"


def api(token, method, route, body=None, expected=200):
    headers = {"Authorization": "Bearer " + token} if token else {}
    if isinstance(body, bytes):
        headers["Content-Type"] = "application/octet-stream"
    elif body is not None:
        headers["Content-Type"] = "application/json"
        body = json.dumps(body).encode()
    req = Request(BASE + route, data=body, headers=headers, method=method)
    try:
        response = urlopen(req, timeout=15)
    except HTTPError as err:
        response = err
    with response:
        content = response.read()
        allowed = expected if isinstance(expected, tuple) else (expected,)
        assert response.status in allowed, (method, route, response.status, expected, content[:300])
        return json.loads(content) if content and response.status < 400 else None


def register():
    credentials = {"username": "catalog-" + secrets.token_hex(8),
                   "password": "Tt1!" + secrets.token_urlsafe(20),
                   "inviteCode": os.getenv("Identity__InviteCode")}
    return api(None, "POST", "auth/register", credentials)["token"]


def folder(name, parent=None, status=201):
    result = api(a, "POST", "folders", {"name": name, "parentId": parent}, status)
    return result["id"] if result else None


def batch(action, ids, parent=None, status=200):
    result = api(a, "POST", "files/batch", {"action": action, "ids": ids, "parentId": parent}, status)
    return result["ids"] if result else None


def get(route):
    return api(a, "GET", route)


def ids(route):
    return [item["id"] for item in get(route)["items"]]


api(None, "GET", "files", expected=401)
a, b = register(), register()
folder("../bad", status=400)
top = folder("Top")
folder("top", status=409)
nested = folder("内层", top)
target = folder("target")
assert ids("files?offset=1&limit=1") == [top]
api(a, "GET", "files?limit=201", expected=400)

# Distinct simultaneous requests cannot bypass same-folder uniqueness.
def race(_):
    return folder("parallel", status=(201, 409))


with ThreadPoolExecutor(max_workers=2) as pool:
    winners = [result for result in pool.map(race, range(2)) if result]
assert len(winners) == 1
content = b"an immutable blob"
doc = api(a, "PUT", "files?" + urlencode({"name": "中文%_a.txt", "parentId": nested}), content)
file_id = doc["id"]
assert ids("files?" + urlencode({"q": "%_A", "parentId": top})) == [file_id]
assert ids("files?" + urlencode({"q": "中文"})) == [file_id]
assert not ids("files?q=txt&parentId=" + target)
folder("child", file_id, status=400)
assert api(a, "PATCH", "files/" + file_id, {"name": "file.txt"})["name"] == "file.txt"
assert get("storage")["activeBytes"] == len(content)
pending = api(a, "POST", "uploads", {"name": "pending.txt", "size": 23})
assert get("storage")["uploadBytes"] == 23
api(a, "DELETE", "uploads/" + pending["id"], expected=204)
assert get("storage")["uploadBytes"] == 0

# A foreign ID is indistinguishable from a missing one.
assert api(b, "GET", "files?q=txt")["total"] == 0
for verb, path, body in [
    ("GET", "files/" + file_id, None), ("DELETE", "files/" + top, None),
    ("PATCH", "files/" + file_id, {"name": "theft"}),
    ("POST", "folders", {"parentId": top, "name": "child"}),
    ("GET", "files?parentId=" + top, None),
    ("POST", "files/batch", {"action": "delete", "ids": [top]})
]:
    api(b, verb, path, body, 404)

batch("move", [top], nested, 409)
batch("delete", [top, nested], status=409)
batch("move", [nested, nested], status=400)
batch("copy", [top], nested, 409)
collision = folder("Top", target)
batch("move", [winners[0], top], target, 409)
assert get("files/" + winners[0])["parentId"] is None  # earlier update rolled back
api(a, "DELETE", "files/" + collision, expected=204)
api(a, "DELETE", "trash/" + collision, expected=204)
batch("move", [top, winners[0]], target)
assert get("files/" + top)["parentId"] == target

copied, = batch("copy", [top])
assert copied != top and get("storage")["activeBytes"] == 2 * len(content)
other, = ids("files?q=txt&parentId=" + copied)
assert other != file_id and get("files/" + other)["hash"] == doc["hash"]
batch("delete", [copied, winners[0]])
assert set(ids("trash")) == {copied, winners[0]}
assert get("storage")["trashBytes"] == len(content)
assert get("storage")["usedBytes"] == 2 * len(content)
api(a, "GET", "files/" + other, expected=404)
api(b, "POST", "trash/" + copied + "/restore", expected=404)
api(b, "DELETE", "trash/" + copied, expected=404)
api(b, "DELETE", "trash", expected=204)
batch("restore", [copied, winners[0]])
assert get("files/" + other)["name"] == "file.txt"
api(a, "DELETE", "files/" + winners[0], expected=204)
api(a, "POST", "trash/" + winners[0] + "/restore?parentId=" + nested)
assert get("files/" + winners[0])["parentId"] == nested
batch("delete", [copied, winners[0]])
batch("purge", [copied, winners[0]])
assert get("storage")["usedBytes"] == len(content)

# Independently deleted children must not be purged or resurrected with a parent.
api(a, "DELETE", "files/" + nested, expected=204)
api(a, "DELETE", "files/" + top, expected=204)
api(a, "POST", "trash/" + top + "/restore")
assert ids("files?parentId=" + top) == []
api(a, "DELETE", "files/" + top, expected=204)
api(a, "DELETE", "trash/" + top, expected=204)
assert ids("trash") == [nested]
clash = folder("内层")
api(a, "POST", "trash/" + nested + "/restore", expected=409)
assert ids("trash") == [nested]
api(a, "DELETE", "files/" + clash, expected=204)
assert api(a, "POST", "trash/" + nested + "/restore")["parentId"] is None
assert get("files/" + file_id)["parentId"] == nested
batch("delete", [nested, target])
api(a, "DELETE", "trash", expected=204)
assert not ids("trash") and not ids("files") and get("storage")["usedBytes"] == 0
print("catalog OK: isolation, pagination, literal search, concurrent writes, atomic batches, storage and trash")
