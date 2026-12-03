"""Start InvoiceDesk with ignored local bootstrap/provider settings; needs .NET 10.
Usage: python3 tools/run_local.py [--url http://127.0.0.1:3000] [--no-build]
"""
import argparse
import os
import subprocess
from local_setup import initialize, ROOT

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--url', default='http://127.0.0.1:3000')
parser.add_argument('--no-build', action='store_true')
args = parser.parse_args()
from urllib.parse import urlparse
url = urlparse(args.url)
if url.scheme not in ('http', 'https') or url.hostname not in ('localhost', '127.0.0.1', '::1'):
    parser.error('The local helper accepts loopback URLs only. Configure HTTPS explicitly for other hosts.')
values = initialize()
environment = dict(os.environ)
environment.update({
    'InvoiceDesk__AllowLocalHttp': str(url.scheme == 'http').lower(),
    'InvoiceDesk__Bootstrap__OwnerEmail': values['INVOICEDESK_OWNER_EMAIL'],
    'InvoiceDesk__Bootstrap__OwnerPassword': values['INVOICEDESK_OWNER_PASSWORD'],
    'InvoiceDesk__Extraction__LiveEnabled': values.get('INVOICEDESK_LIVE_ENABLED', 'false'),
    'InvoiceDesk__Extraction__ApiKey': values.get('INVOICEDESK_OPENAI_API_KEY', ''),
    'InvoiceDesk__Extraction__Model': values.get('INVOICEDESK_OPENAI_MODEL', ''),
})
command = ['dotnet', 'run', '--project', 'src/InvoiceDesk', '--configuration', 'Release', '--no-launch-profile']
if args.no_build:
    command.append('--no-build')
print('Local owner credentials: .env.local (never printed).', flush=True)
raise SystemExit(subprocess.call(command + ['--', '--urls', args.url], cwd=ROOT, env=environment))
