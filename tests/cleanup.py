"""Start an isolated local server and test recovery, retention, and active-upload races.
Usage: python tests/cleanup.py EasyNetdisk.Server/bin/Release/net10.0/EasyNetdisk.Server.dll
"""
from contextlib import closing, contextmanager
from hashlib import sha256
from http.client import HTTPConnection
import json
import os
from pathlib import Path
import secrets
import socket
import sqlite3
import subprocess
import sys
from tempfile import TemporaryDirectory
import time
from urllib.request import Request, urlopen


def wait_for(predicate, seconds=10):
    until = time.monotonic() + seconds
    while time.monotonic() < until:
        if predicate():
            return
        time.sleep(0.05)
    raise AssertionError('Timed out waiting for server or cleanup pass')


@contextmanager
def server(root):
    with socket.socket() as sock:
        sock.bind(('127.0.0.1', 0))
        port = sock.getsockname()[1]
    base = f'http://127.0.0.1:{port}/api'
    env = dict(os.environ, ASPNETCORE_ENVIRONMENT='Development', DOTNET_ENVIRONMENT='Development',
               Disk__Root=str(root), Disk__CleanupSeconds='1', Identity__InviteCode='',
               Logging__LogLevel__Default='Warning')
    with subprocess.Popen(['dotnet', dll, '--urls', base[:-4]], env=env, cwd=root,
                          creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0)) as proc:
        def ready():
            assert proc.poll() is None, 'Server failed to start'
            try:
                with urlopen(base + '/health', timeout=1) as response:
                    return response.status == 200
            except OSError:
                return False

        try:
            wait_for(ready, seconds=20)
            yield base, port
        finally:
            if proc.poll() is None:
                proc.terminate()
                try:
                    proc.wait(timeout=5)
                except subprocess.TimeoutExpired:
                    proc.kill()


def call(path, body=None):
    payload = None if body is None else json.dumps(body).encode()
    with urlopen(Request(base + path, payload, headers=headers), timeout=4) as response:
        return json.load(response)


def seed(db, mode, updated, paused=False):
    key = secrets.token_hex(16)
    db.execute('INSERT INTO uploads(id,user_id,name,size,offset,updated,paused,mode) VALUES (?,?,?,?,?,?,?,?)',
               (key, identity['userId'], key, 10, 0, updated, paused, mode))
    path = tmp / key
    path.write_bytes(b'')
    return path


def physical_blob(content):
    path = blobs / sha256(content).hexdigest()
    path.write_bytes(content)
    return path


dll = Path(sys.argv[1]).resolve(strict=True)
with TemporaryDirectory() as folder:
    root = Path(folder)
    tmp = root / 'tmp'
    blobs = root / 'blobs'
    headers = {'Content-Type': 'application/json'}
    with server(root) as (base, _):
        identity = call('/auth/register', {'username': 'cleanup', 'password': secrets.token_urlsafe(24)})
    headers['Authorization'] = 'Bearer ' + identity['token']

    with closing(sqlite3.connect(root / 'disk.db')) as db, db:
        now = int(time.time() * 1000)
        single = seed(db, 'single', now)
        stale = seed(db, 'chunk', now - 25 * 3600 * 1000)
        recent = seed(db, 'chunk', now - 23 * 3600 * 1000, paused=True)
        stray = tmp / secrets.token_hex(16)
        stray.write_bytes(b'')
        missing_ref = physical_blob(b'orphan')
        keep = physical_blob(b'live')
        recycled = physical_blob(b'trash')
        unknown = tmp / 'not-managed'
        unknown.write_bytes(b'user')
        nested = blobs / 'subdir'
        nested.mkdir()
        protected = nested / secrets.token_hex(32)
        protected.write_bytes(b'user')
        interrupted = blobs / (secrets.token_hex(32) + '.retired')
        interrupted.write_bytes(b'orphan')
        for item, deletion in ((keep, None), (recycled, now)):
            db.execute('INSERT INTO nodes(id,user_id,name,size,is_dir,hash,created,updated,deleted) '
                       'VALUES(?,?,?,?,0,?,?,?,?)',
                       (item.name, identity['userId'], item.name, item.stat().st_size, item.name, now, now, deletion))

    with server(root) as (base, port):
        wait_for(lambda: not any(p.exists() for p in (single, stale, stray, missing_ref, interrupted)))
        assert [s['id'] for s in call('/uploads')] == [recent.name]
        assert all(p.exists() for p in (unknown, recent, protected, keep, recycled))
        print('PASS startup recovery, expiry, orphan cleanup, trash and unrelated file retention')

        # Keep part of a request body outstanding while another expired session is reclaimed.
        active = call('/uploads', {'name': 'held.bin', 'size': 4096})['id']
        with closing(HTTPConnection('127.0.0.1', port, timeout=8)) as conn:
            conn.putrequest('PUT', f'/api/uploads/{active}?offset=0')
            conn.putheader('Authorization', headers['Authorization'])
            conn.putheader('Content-Type', 'application/octet-stream')
            conn.putheader('Content-Length', '4096')
            conn.endheaders(b'a' * 1024)
            wait_for(lambda: call('/transfers/' + active)['offset'] == 1024)
            with closing(sqlite3.connect(root / 'disk.db')) as db, db:
                db.execute('UPDATE uploads SET updated=0 WHERE id=?', (active,))
                marker = seed(db, 'chunk', 0)
            wait_for(lambda: not marker.exists(), seconds=4)
            assert (tmp / active).exists()
            conn.send(b'b' * 3072)
            assert conn.getresponse().status == 200
        assert call('/uploads/' + active)['offset'] == 4096
        print('PASS periodic pass leaves an active, aged upload intact')
