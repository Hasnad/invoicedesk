"""Local verification sign-in helpers. Never print credential or cookie values."""
import html
import http.cookiejar
import os
from pathlib import Path
import re
import urllib.parse
import urllib.request

ROOT = Path(__file__).resolve().parents[1]

def credentials():
    values = {}
    file = ROOT / '.env.local'
    if file.exists():
        values = dict(line.split('=', 1) for line in file.read_text().splitlines() if line and not line.startswith('#'))
    email = os.environ.get('INVOICEDESK_TEST_EMAIL', values.get('INVOICEDESK_OWNER_EMAIL', ''))
    password = os.environ.get('INVOICEDESK_TEST_PASSWORD', values.get('INVOICEDESK_OWNER_PASSWORD', ''))
    if not email or not password:
        raise RuntimeError('Set test email/password in environment or run tools/local_setup.py. Credentials will not be printed.')
    return email, password

def browser_login(page, base, email=None, password=None):
    if email is None or password is None:
        email, password = credentials()
    page.goto(base + '/account/login', wait_until='networkidle')
    page.locator('#email').fill(email)
    page.locator('#password').fill(password)
    page.get_by_role('button', name='Sign in', exact=True).click()
    page.wait_for_url('**/invoices')
    page.locator('h1').wait_for()

def http_login(base, email, password):
    opener = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))
    with opener.open(base + '/account/login', timeout=15) as response:
        source = response.read().decode()
    token = html.unescape(re.search(r'name="__RequestVerificationToken"[^>]*value="([^"]+)"', source).group(1))
    data = urllib.parse.urlencode({'email': email, 'password': password, '__RequestVerificationToken': token}).encode()
    with opener.open(urllib.request.Request(base + '/account/signin', data=data), timeout=15) as response:
        if urllib.parse.urlsplit(response.url).path != '/invoices':
            raise RuntimeError('Local sign-in failed; credentials were not printed.')
    return opener
