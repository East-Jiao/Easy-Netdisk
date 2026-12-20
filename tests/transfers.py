"""Black-box upload tests. Use only with an isolated test store (creates two users).
Run with --queue to test FIFO behavior on a server configured with Transfers__Concurrency=1.
"""
import hashlib
import http.client
import json
import os
import secrets
import sys
import time
import urllib.error
import urllib.parse
import urllib.request

base = sys.argv[1].rstrip('/') + '/api'
seed = secrets.token_hex(6)


def request(method, path, body=None, token=None, status=200, **headers):
    if token:
        headers['Authorization'] = 'Bearer ' + token
    if isinstance(body, dict):
        body = json.dumps(body).encode()
        headers['Content-Type'] = 'application/json'
    if isinstance(body, bytes):
        headers.setdefault('Content-Type', 'application/octet-stream')
    req = urllib.request.Request(base + path, data=body, headers=headers, method=method)
    try:
        response = urllib.request.urlopen(req, timeout=8)
    except urllib.error.HTTPError as e:
        response = e
    with response:
        data = response.read()
        assert response.status == status, (method, path, response.status, data[:180])
        return json.loads(data) if data and status == 200 else None


def signup(suffix):
    account = dict(username='u' + seed + suffix, password=secrets.token_urlsafe(24),
                   inviteCode=os.getenv('EASYNETDISK_INVITE'))
    return request('POST', '/auth/register', account)['token']


def digest(data):
    return hashlib.sha256(data).hexdigest()


a, b = signup('a'), signup('b')


def start(user=a, **kwargs):
    return request('POST', '/uploads', kwargs, user)


def direct(data, name, status=200, transfer='', **headers):
    query = urllib.parse.urlencode({'name': name, 'transferId': transfer or secrets.token_hex(12)})
    return request('PUT', '/files?' + query, data, a, status, **headers)


payload = secrets.token_bytes(140_000)
sha = digest(payload)
assert direct(b'', 'empty')['hash'] == digest(b'')
direct(payload, 'check', 422, **{'X-Content-Sha256': '0' * 64})
file = direct(payload, 'check', transfer='stream1', **{'X-Content-Sha256': sha.upper()})
assert file['hash'] == sha and file['size'] == len(payload)
direct(payload, 'CHECK', 409)
direct(payload, '../unsafe', 400)
request('POST', '/uploads', dict(name='negative', size=-1), a, 400)
request('POST', '/uploads', dict(name='overflow', size=2**63-1), a, 507)
request('POST', '/uploads', dict(name='missing', parentId='missing', size=2), a, 404)
assert request('GET', '/transfers/stream1', token=a)['state'] == 'completed'
request('GET', '/transfers/stream1', token=b, status=404)
copy = start(name='copy', size=len(payload), hash=sha)
assert copy['instant'] and copy['hash'] == sha and copy['id'] != file['id']

# Another account cannot reuse the digest or touch the first account's queue.
other = start(b, name='copy', size=len(payload), hash=sha)
assert not other['instant']
path = '/uploads/' + other['id']
task = '/transfers/' + other['id']
for method, endpoint in [('GET', path), ('DELETE', path), ('POST', task+'/pause'), ('DELETE', task)]:
    request(method, endpoint, token=a, status=404)
assert request('GET', task, token=b)['state'] == 'ready'
request('DELETE', task, token=b, status=204)
request('GET', path, token=b, status=404)

# A wrong chunk checksum, stale offset or paused request must never advance the durable cursor.
part = secrets.token_bytes(151_123)
session = start(name='parts.bin', hash=digest(part), size=len(part))
path = '/uploads/' + session['id']
task = '/transfers/' + session['id']
request('POST', path+'/complete', token=a, status=409)
request('PUT', path+'?offset=0', part, a, 422, **{'X-Chunk-Sha256': '0' * 64})
assert request('GET', path, token=a)['offset'] == 0
first = part[:8193]
info = request('PUT', path+'?offset=0', first, a, **{'X-Chunk-Sha256': digest(first)})
assert info['offset'] == len(first)
request('PUT', path+'?offset=0', part, a, 409)
tail = path + '?offset=' + str(len(first))
request('PUT', tail, part, a, 400)
assert request('POST', task+'/pause', token=a)['state'] == 'paused'
request('PUT', tail, part[len(first):], a, 409)
assert request('POST', task+'/resume', token=a)['state'] == 'ready'
request('PUT', tail, part[len(first):], a)
assert request('GET', task, token=a)['state'] == 'staged'
request('POST', path+'/complete', token=a, status=422, **{'X-Content-Sha256': 'f' * 64})
result = request('POST', path+'/complete', token=a)
assert result['hash'] == digest(part)
assert not request('GET', '/uploads', token=a)
assert request('GET', task, token=a)['state'] == 'completed'
bad = start(name='bad.bin', hash='0' * 64, size=1)
path = '/uploads/' + bad['id']
request('PUT', path+'?offset=0', b'x', a)
request('POST', path+'/complete', token=a, status=422)
request('DELETE', path, token=a, status=204)
print('PASS stream, deduplication, isolation, quota, checksum, resume and cancellation')


def hold_open(task_id):
    url = urllib.parse.urlsplit(base)
    cls = http.client.HTTPSConnection if url.scheme == 'https' else http.client.HTTPConnection
    conn = cls(url.hostname, url.port, timeout=8)
    conn.putrequest('PUT', url.path + '/uploads/' + task_id + '?offset=0')
    conn.putheader('Authorization', 'Bearer ' + a)
    conn.putheader('Content-Length', '4096')
    conn.putheader('Content-Type', 'application/octet-stream')
    conn.endheaders(b'a' * 1024)
    return conn


def wait_for(task_id, state):
    for _ in range(80):
        info = request('GET', '/transfers/' + task_id, token=a)
        if info['state'] == state and (state != 'running' or info['offset'] > 0):
            return info
        time.sleep(0.025)
    raise AssertionError((task_id, state, info))


if '--queue' in sys.argv:
    x = start(name='fifo-x', size=4096)['id']
    y = start(name='fifo-y', size=4096)['id']
    first = hold_open(x)
    assert wait_for(x, 'running')['offset'] == 1024
    second = hold_open(y)
    assert wait_for(y, 'queued')['position'] == 1
    request('POST', '/transfers/' + x + '/pause', token=a)
    assert wait_for(y, 'running')['offset'] == 1024
    first.close()
    assert request('GET', '/uploads/' + x, token=a)['offset'] == 0
    second.send(b'b' * 3072)
    assert second.getresponse().status == 200
    second.close()
    request('POST', '/transfers/' + x + '/resume', token=a)
    for item in x, y:
        request('DELETE', '/uploads/' + item, token=a, status=204)
    print('PASS live progress, FIFO scheduling and active pause')
