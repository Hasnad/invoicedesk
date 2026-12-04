"""Exercise direct public-demo requests using only Python's standard library."""
import argparse
import copy
import html
import http.cookiejar
import json
import os
from pathlib import Path
import re
import subprocess
import urllib.error
import urllib.parse
import urllib.request

ROOT = Path(__file__).resolve().parents[1]

class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None

class Visitor:
    def __init__(self, base):
        self.base = base; self.jar = http.cookiejar.CookieJar()
        self.opener = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(self.jar), NoRedirect())
    def request(self, path, fields=None, method=None):
        data = urllib.parse.urlencode(fields).encode() if fields is not None else None
        request = urllib.request.Request(self.base + path, data=data, method=method)
        try: response = self.opener.open(request, timeout=30)
        except urllib.error.HTTPError as error: response = error
        with response: return response.status, response.headers, response.read()
    def form(self, path, fields=None):
        status, _, body = self.request('/demo'); assert status == 200
        token = html.unescape(re.search(rb'name="__RequestVerificationToken"[^>]*value="([^"]+)"', body).group(1).decode())
        return self.request(path, {**(fields or {}), '__RequestVerificationToken': token})
    def start(self):
        status, headers, _ = self.form('/demo/start'); assert status == 302 and headers['Location'] == '/invoices'
        body = self.request('/invoices')[2]; ids = set(re.findall(rb'/invoices/([0-9a-f-]{36})', body)); assert len(ids) == 4
        return ids

def verify(base):
    a, b = Visitor(base), Visitor(base)
    assert a.request('/invoices')[0] == 302
    assert json.loads(a.request('/health/ready')[2]) == {'status': 'ready'}
    ia, ib = a.start(), b.start(); assert ia.isdisjoint(ib)
    foreign = next(iter(ia)).decode(); assert b.request('/documents/' + foreign)[0] == 404
    for path in ['/settings', '/members']: assert a.request(path)[0] == 403
    assert a.request('/account/login')[0] == 404
    assert a.request('/demo/fixtures', {'fixture': 'unknown.pdf'})[0] == 400
    assert a.form('/demo/fixtures', {'fixture': '../../appsettings.json'})[0] == 400
    assert a.form('/demo/fixtures', {'fixture': 'unknown.pdf', 'live': 'true'})[0] == 400
    assert a.form('/demo/fixtures', {'fixture': 'unknown.pdf'})[0] == 302
    stale = Visitor(base)
    for cookie in a.jar: stale.jar.set_cookie(copy.copy(cookie))
    assert a.form('/demo/reset')[0] == 302
    assert stale.request('/documents/' + foreign)[0] == 401
    current = a.request('/invoices')[2]; reset_ids = set(re.findall(rb'/invoices/([0-9a-f-]{36})', current)); assert len(reset_ids) == 4 and reset_ids.isdisjoint(ia)
    assert set(re.findall(rb'/invoices/([0-9a-f-]{36})', b.request('/invoices')[2])) == ib
    assert a.form('/demo/leave')[0] == 302 and b.form('/demo/leave')[0] == 302
    print('PASS restricted demo: isolated seeds, protected direct requests, sample-only intake, reset replay rejection and end-visit cleanup.')

if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__); parser.add_argument('--base', default='http://127.0.0.1:5081'); parser.add_argument('--recreate', action='store_true'); args = parser.parse_args()
    verify(args.base)
    compose = ['docker', 'compose', '-f', 'compose.demo.yaml']
    config = json.loads(subprocess.check_output(compose + ['config', '--format', 'json'], cwd=ROOT, text=True))
    assert config['networks']['demo']['internal'] is True
    assert set(config['services']['app']['networks']) == {'demo'}
    assert not config['services']['app'].get('ports')
    for service, memory, cpu, pids in [('app', 512 * 1024 * 1024, 1_000_000_000, 128), ('ingress', 64 * 1024 * 1024, 250_000_000, 32)]:
        container = subprocess.check_output(compose + ['ps', '-q', service], cwd=ROOT, text=True).strip()
        limits = json.loads(subprocess.check_output(['docker', 'inspect', container, '--format', '{{json .HostConfig}}'], text=True))
        assert limits['Memory'] == memory and limits['NanoCpus'] == cpu and limits['PidsLimit'] == pids
    info = json.loads(subprocess.check_output(['docker', 'info', '--format', '{{json .}}'], text=True))
    if info['CgroupDriver'] != 'none' and info['CgroupVersion'] == '2':
        for service, memory, cpu, pids in [('app', 512 * 1024 * 1024, 1_000_000_000, 128), ('ingress', 64 * 1024 * 1024, 250_000_000, 32)]:
            actual = subprocess.check_output(compose + ['exec', '-T', service, 'cat', '/sys/fs/cgroup/memory.max', '/sys/fs/cgroup/cpu.max', '/sys/fs/cgroup/pids.max'], cwd=ROOT, text=True).split()
            assert int(actual[0]) == memory and int(actual[1]) * 1_000_000_000 == cpu * int(actual[2]) and int(actual[3]) == pids
        print('PASS kernel cgroup-v2 memory, CPU and PID limits for app and ingress.')
    elif os.environ.get('CI') == 'true':
        raise SystemExit('Release CI requires cgroup-v2 limit enforcement; this daemon cannot verify it.')
    else:
        print('LIMITATION kernel resource-cap enforcement unavailable on this local daemon; declared settings only verified.')
    uid = subprocess.check_output(compose + ['exec', '-T', 'app', 'id', '-u'], cwd=ROOT, text=True).strip(); assert uid != '0'
    ingress_uid = subprocess.check_output(compose + ['exec', '-T', 'ingress', 'id', '-u'], cwd=ROOT, text=True).strip(); assert ingress_uid != '0'
    routes = subprocess.check_output(compose + ['exec', '-T', 'app', 'cat', '/proc/net/route'], cwd=ROOT, text=True)
    assert all(line.split()[1] != '00000000' for line in routes.splitlines()[1:] if line.strip()), 'Application must have no IPv4 default route'
    subprocess.run(compose + ['exec', '-T', 'app', 'dotnet', 'InvoiceDesk.dll', '--check-image-codecs'], cwd=ROOT, check=True)
    print('PASS non-root restricted container, native image decoding and internal-only network configuration.')
    if args.recreate:
        subprocess.run(compose + ['down'], cwd=ROOT, check=True); subprocess.run(compose + ['up', '-d', '--wait', '--wait-timeout', '180'], cwd=ROOT, check=True)
        verify(args.base); print('PASS restricted profile recreated successfully with its dedicated demo volume.')
