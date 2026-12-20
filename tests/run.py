"""Run black-box suites against a fresh local SQLite store per module."""
from pathlib import Path
import json
import os
import socket
import subprocess
import sys
import tempfile
import time
from urllib.request import urlopen

root = Path(__file__).resolve().parents[1]
dll = root / 'EasyNetdisk.Server/bin/Release/net10.0/EasyNetdisk.Server.dll'


def suite(name):
    with tempfile.TemporaryDirectory() as tmp, socket.socket() as s:
        s.bind(('127.0.0.1', 0))
        url = f'http://127.0.0.1:{s.getsockname()[1]}'
        s.close()
        env = dict(os.environ, ASPNETCORE_ENVIRONMENT='Development', DOTNET_ENVIRONMENT='Development',
                   ASPNETCORE_URLS=url, Disk__Root=tmp, Transfers__Concurrency='1' if name == 'transfers' else '3',
                   Identity__InviteCode='', Logging__LogLevel__Default='Warning')
        env.pop('EASYNETDISK_INVITE', None)
        server = subprocess.Popen(['dotnet', str(dll)], env=env, cwd=dll.parent)
        try:
            for _ in range(100):
                if server.poll() is not None:
                    raise RuntimeError('application failed to start')
                try:
                    with urlopen(url + '/api/health', timeout=3) as response:
                        assert json.load(response)['status'] == 'ok'
                    break
                except OSError:
                    time.sleep(0.1)
            else:
                raise TimeoutError(url)
            with urlopen(url + '/openapi/v1.json', timeout=10) as response:
                paths = json.load(response)['paths']
                assert '/api/auth/register' in paths and '/api/files' in paths
            options = {'identity': ['--limits'], 'transfers': ['--queue']}
            subprocess.run([sys.executable, str(root / 'tests' / (name + '.py')), url,
                            *options.get(name, [])], env=env, check=True, timeout=160)
        finally:
            server.terminate()
            server.wait(15)


if __name__ == '__main__':
    for module in sys.argv[1:] or ['identity', 'catalog', 'transfers', 'downloads']:
        suite(module)
