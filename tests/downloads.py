"""Run against an isolated server: python tests/downloads.py http://127.0.0.1:5239

Creates two test accounts and requires at least 17 MiB of available quota.
"""
import base64
import hashlib
import http.client
import json
import os
import secrets
import socket
import sys
import time
from urllib.parse import urlencode, urlsplit

base = urlsplit(sys.argv[1].rstrip("/") + "/api/")
connection = http.client.HTTPSConnection if base.scheme == "https" else http.client.HTTPConnection


def request(token, path, method="GET", body=None, expected=200, **headers):
    if token:
        headers["Authorization"] = "Bearer " + token
    if isinstance(body, dict):
        headers["Content-Type"] = "application/json"
        body = json.dumps(body).encode()
    elif isinstance(body, bytes):
        headers["Content-Type"] = "application/octet-stream"
    conn = connection(base.hostname, base.port, timeout=20)
    try:
        conn.request(method, base.path + path, body, headers)
        with conn.getresponse() as response:
            data = response.read()
            allowed = expected if isinstance(expected, tuple) else (expected,)
            assert response.status in allowed, (method, path, response.status, expected, data[:150])
            return data, response.headers
    finally:
        conn.close()


def api(token, *args, **kwargs):
    return json.loads(request(token, *args, **kwargs)[0])


def register():
    return api(None, "auth/register", "POST", {
        "username": "dl-" + secrets.token_hex(8),
        "password": "Test1!" + secrets.token_urlsafe(24),
        "inviteCode": os.getenv("EASYNETDISK_INVITE") or os.getenv("Identity__InviteCode"),
    })["token"]


owner, outsider = register(), register()
created = []


def upload(name, data):
    info = api(owner, "files?" + urlencode({"name": name}), "PUT", data)
    assert info["hash"] == hashlib.sha256(data).hexdigest()
    path = "files/" + info["id"]
    created.append(path)
    return path


def ranges():
    data = bytes(range(256)) * 512 + b"!"
    path = upload("实验文件.bin", data)
    endpoint = path + "/download"
    digest = hashlib.sha256(data).hexdigest()
    tag = '"' + digest + '"'
    empty, head = request(owner, endpoint, "HEAD")
    assert empty == b"" and int(head["Content-Length"]) == len(data)
    assert head["ETag"] == tag and head["X-Content-Sha256"] == digest
    assert head["Accept-Ranges"] == "bytes" and head["X-Transfer-Id"]
    assert head["Content-Disposition"].startswith("attachment")
    assert "filename*=" in head["Content-Disposition"]
    assert request(owner, endpoint)[0] == data
    result = api(owner, path + "/verify", "POST")
    assert result["valid"] and result["hash"] == result["actualHash"] == digest
    for method, suffix in [("GET", "/download"), ("HEAD", "/download"),
                           ("GET", "/preview"), ("POST", "/verify")]:
        request(None, path + suffix, method, expected=401)
        request(outsider, path + suffix, method, expected=404)

    parts = []
    for spec, start, end in [("0-0", 0, 0), ("1-65536", 1, 65536), ("65537-", 65537, len(data)-1)]:
        chunk, headers = request(owner, endpoint, expected=206, Range="bytes=" + spec, **{"If-Range": tag})
        assert headers["Content-Range"] == f"bytes {start}-{end}/{len(data)}"
        assert int(headers["Content-Length"]) == len(chunk) == end - start + 1
        assert headers["ETag"] == tag
        parts.append(chunk)
    assert b"".join(parts) == data
    assert request(owner, endpoint, expected=206, Range="bytes=-17")[0] == data[-17:]
    assert request(owner, endpoint, expected=206, Range="bytes=42-999999")[0] == data[42:]
    assert request(owner, endpoint, Range="bytes=42-", **{"If-Range": '"old"'})[0] == data
    for spec in ["bytes=0-1,4-7", "bytes=99-1", f"bytes={len(data)}-", "bytes=-0", "items=1-2"]:
        _, headers = request(owner, endpoint, expected=416, Range=spec)
        assert headers["Content-Range"] == f"bytes */{len(data)}"
    blank = upload("empty", b"") + "/download"
    assert request(owner, blank)[0] == b""
    assert request(owner, blank, expected=416, Range="bytes=0-")[1]["Content-Range"] == "bytes */0"
    request(owner, path, "DELETE", expected=204)
    request(owner, endpoint, expected=404)
    request(owner, path + "/verify", "POST", expected=404)
    created.remove(path)


def previews():
    # The API recognizes signatures, even without a matching filename extension.
    png = base64.b64decode("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO2eNdEAAAAASUVORK5CYII=")
    for kind, payload in [("png", png), ("jpeg", b"\xff\xd8\xff\xe0JFIF"),
                          ("gif", b"GIF89a\x01\x00\x01\x00"), ("webp", b"RIFF\x04\0\0\0WEBP")]:
        url = upload(kind + ".bin", payload) + "/preview"
        content, headers = request(owner, url)
        assert content == payload and headers["Content-Type"] == "image/" + kind
        assert headers["Content-Disposition"].startswith("inline")
        assert headers["X-Content-Type-Options"] == "nosniff"
        assert "sandbox" in headers["Content-Security-Policy"]
        assert request(owner, url, expected=206, Range="bytes=1-4")[0] == payload[1:5]
    fake = upload("fake.png", b"<svg/>")
    request(owner, fake + "/preview", expected=415)


def pause_and_resume():
    data = secrets.token_bytes(16 * 1024 * 1024 + 19)
    task_id = "pause-" + secrets.token_hex(8)
    task = "transfers/" + task_id
    endpoint = upload("pause.bin", data) + "/download?transferId=" + task_id
    conn = connection(base.hostname, base.port, timeout=15)
    try:
        conn.connect()
        # A small TCP receive window forces backpressure even over loopback. Stop reading
        # while a separate connection checks the server's running task and pauses it.
        conn.sock.setsockopt(socket.SOL_SOCKET, socket.SO_RCVBUF, 32768)
        conn.request("GET", base.path + endpoint, headers={"Authorization": "Bearer " + owner})
        with conn.getresponse() as response:
            assert response.status == 200 and response.headers["X-Transfer-Id"] == task_id
            tag = response.headers["ETag"]
            received = bytearray(response.read(131083))
            assert len(received) == 131083
            state = api(owner, task)
            assert state["direction"] == "download" and state["state"] == "running", state
            assert 0 < state["offset"] < state["total"] == len(data), state
            request(outsider, task, expected=404)
            request(outsider, task + "/pause", "POST", expected=404)
            paused = api(owner, task + "/pause", "POST")
            assert paused["state"] == "paused", paused
            # Some bytes may already be in TCP buffers. The server must terminate the
            # original response before the whole payload arrives.
            try:
                while tail := response.read(65536):
                    received.extend(tail)
            except (ConnectionResetError, ConnectionAbortedError, http.client.IncompleteRead):
                pass
            assert len(received) < len(data) and received == data[:len(received)]
    finally:
        conn.close()

    # The socket can be closed just before the lease is released. Resume returns
    # 409 during that brief interval. Never retry an already-started data request.
    for _ in range(100):
        ready = api(owner, task + "/resume", "POST", expected=(200, 409))
        if ready.get("state") == "ready":
            break
        time.sleep(0.02)
    assert ready.get("state") == "ready", ready
    # The client's byte count may differ from the server's last write offset.
    cursor = len(received)
    tail, headers = request(owner, endpoint, expected=206,
                            Range=f"bytes={cursor}-", **{"If-Range": tag})
    assert headers["Content-Range"] == f"bytes {cursor}-{len(data)-1}/{len(data)}"
    assert headers["ETag"] == tag and received + tail == data
    for _ in range(100):
        final = api(owner, task)
        if final["state"] == "completed":
            break
        time.sleep(0.02)
    assert final["state"] == "completed" and final["offset"] == len(data), final
    print(f"PASS active download pause and exact resume at client byte {cursor}/{len(data)}")


try:
    ranges()
    previews()
    print("PASS HEAD, ranges, If-Range, hash verification, authorization, trash and image signatures")
    pause_and_resume()
finally:
    for file_path in created:
        request(owner, file_path, "DELETE", expected=204)
    request(owner, "trash", "DELETE", expected=204)
