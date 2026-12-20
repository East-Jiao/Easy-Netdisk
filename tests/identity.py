"""Run against a disposable Easy-Netdisk server. No third-party dependencies."""
import argparse
import json
import os
import secrets
from urllib.error import HTTPError
from urllib.request import Request, urlopen


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("url")
    parser.add_argument("--limits", action="store_true", help="exercise throttling last")
    args = parser.parse_args()
    auth = args.url.rstrip("/") + "/api/auth/"

    def call(endpoint, payload=None, token=None, status=200):
        headers = {"Content-Type": "application/json"}
        if token:
            headers["Authorization"] = "Bearer " + token
        body = json.dumps(payload).encode() if payload is not None else None
        req = Request(auth + endpoint, data=body, headers=headers,
                      method="GET" if endpoint == "me" else "POST")
        try:
            response = urlopen(req, timeout=15)
        except HTTPError as error:
            response = error
        with response:
            if response.status != status:
                raise AssertionError(f"{endpoint} expected {status}, got {response.status}")
            if status == 429:
                assert int(response.headers["Retry-After"]) > 0
            if status == 200:
                return json.load(response)

    name = "网盘_test" + secrets.token_hex(6)
    login = {"username": name, "password": secrets.token_urlsafe(24)}
    register = dict(login)
    invite = os.environ.get("Identity__InviteCode")
    if invite:
        call("register", login, status=403)
        register["inviteCode"] = invite

    call("me", status=401)
    call("me", token=secrets.token_urlsafe(32), status=401)
    call("register", {**register, "username": "x/y"}, status=400)
    call("register", {**register, "password": "short"}, status=400)
    result = call("register", register)
    assert result["username"] == name
    token = result["token"]
    assert len(token) == 43
    expected = {"username": name, "userId": result["userId"]}
    assert call("me", token=token) == expected
    call("register", {**register, "username": name.upper()}, status=409)
    call("login", {**login, "password": secrets.token_urlsafe(24)}, status=401)
    call("login", {**login, "username": "unknown_" + name}, status=401)

    second = call("login", {**login, "username": name.upper()})["token"]
    assert token != second
    call("logout", token=token, status=204)
    call("me", token=token, status=401)
    assert call("me", token=second) == expected

    third = call("login", login)["token"]
    change = {"currentPassword": login["password"], "newPassword": secrets.token_urlsafe(24)}
    call("password", {**change, "currentPassword": secrets.token_urlsafe(24)}, second, 403)
    call("password", change, second, 204)
    for revoked in (second, third):
        call("me", token=revoked, status=401)
    call("login", login, status=401)
    login["password"] = change["newPassword"]
    current = call("login", login)["token"]
    other = call("login", login)["token"]
    call("logout-all", token=current, status=204)
    for revoked in (current, other):
        call("me", token=revoked, status=401)
    print("PASS registration, login, token isolation, password rotation and revocation")

    if args.limits:
        # Run only on a freshly started server with no other users or tests.
        used = 13 + bool(invite)
        for _ in range(20 - used):
            call("login", {}, status=400)
        call("login", {}, status=429)
        print("PASS credential rate limit")


if __name__ == "__main__":
    main()
