"""Run an isolated restricted demo on loopback, without loading account/provider credentials."""
import argparse
import os
from pathlib import Path
import subprocess
from urllib.parse import urlparse

ROOT = Path(__file__).resolve().parents[1]
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--url', default='http://127.0.0.1:3000')
parser.add_argument('--data-dir', default=str(ROOT / 'src/InvoiceDesk/App_Data/public-demo'))
parser.add_argument('--no-build', action='store_true')
args = parser.parse_args()
url = urlparse(args.url)
if url.scheme not in ('http', 'https') or url.hostname not in ('localhost', '127.0.0.1', '::1'):
    parser.error('Use a loopback URL for this local helper. Follow deployment instructions for another host.')
environment = {**os.environ, 'ASPNETCORE_ENVIRONMENT': 'Production', 'InvoiceDesk__Demo__Enabled': 'true',
               'AllowedHosts': url.hostname, 'InvoiceDesk__DataDirectory': str(Path(args.data_dir).resolve()), 'InvoiceDesk__AllowLocalHttp': str(url.scheme == 'http').lower()}
command = ['dotnet', 'run', '--project', 'src/InvoiceDesk', '--configuration', 'Release', '--no-launch-profile']
if args.no_build:
    command.append('--no-build')
print('Restricted demo: ' + args.url + '/demo', flush=True)
raise SystemExit(subprocess.call(command + ['--', '--urls', args.url], cwd=ROOT, env=environment))
