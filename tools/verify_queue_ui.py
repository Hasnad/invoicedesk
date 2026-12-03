from auth_helpers import browser_login
"""Exercise queue controls and restart recovery in an isolated, disposable demo.

Run after a Release build: python3 tools/verify_queue_ui.py
Requires dotnet on PATH, Python Playwright, and Chromium. Injects documented
synthetic persisted job states while its own app is stopped; never uses user data.
"""
import datetime as dt
import json
import os
from pathlib import Path
import socket
import sqlite3
import subprocess
import tempfile
import time
import urllib.request
import uuid
import secrets
from playwright.sync_api import sync_playwright, expect

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / 'docs/screenshots'
DLL = ROOT / 'src/InvoiceDesk/bin/Release/net10.0/InvoiceDesk.dll'
checks = []
TEST_EMAIL = 'queue-owner@invoicedesk.example'
TEST_PASSWORD = 'Queue-Aa1!' + secrets.token_urlsafe(24)
errors = []


def check(name):
    checks.append(name)
    print('PASS', name, flush=True)


def stamp(delta=0):
    return (dt.datetime.now(dt.timezone.utc) + dt.timedelta(seconds=delta)).strftime('%Y-%m-%d %H:%M:%S.%f')


with tempfile.TemporaryDirectory(prefix='invoicedesk-queue-browser-') as temp:
    with socket.socket() as sock:
        sock.bind(('127.0.0.1', 0))
        port = sock.getsockname()[1]
    base = f'http://127.0.0.1:{port}'
    database = Path(temp) / 'invoicedesk.db'
    process = None
    log = open(Path(temp) / 'app.log', 'w+')

    def stop():
        global process
        if process is not None:
            process.terminate()
            try:
                process.wait(timeout=10)
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait()
            process = None

    def start():
        global process
        process = subprocess.Popen(['dotnet', str(DLL), '--urls', base], cwd=ROOT / 'src/InvoiceDesk',
                                   env={**os.environ, 'InvoiceDesk__DataDirectory': temp, 'InvoiceDesk__AllowLocalHttp': 'true', 'InvoiceDesk__Bootstrap__OwnerEmail': TEST_EMAIL, 'InvoiceDesk__Bootstrap__OwnerPassword': TEST_PASSWORD}, stdout=log, stderr=log)
        for _ in range(100):
            try:
                with urllib.request.urlopen(base + '/health/ready', timeout=1) as response:
                    if response.status == 200:
                        return
            except (OSError, TimeoutError):
                if process.poll() is not None:
                    log.seek(0)
                    raise AssertionError(log.read())
                time.sleep(.1)
        raise AssertionError('Isolated app did not become ready')

    def inject(state, expired=False):
        """Model unavailable provider / interrupted worker without a live provider."""
        global page
        # Close the old circuit before intentional process replacement; reconnecting an
        # invalid circuit is not part of this controlled persisted-state setup.
        page.close()
        stop()
        with sqlite3.connect(database) as db:
            invoice, job, revision = db.execute('SELECT i.Id, j.Id, j.RevisionId FROM Invoices i JOIN Jobs j ON j.InvoiceId=i.Id WHERE i.OriginalName=?', ('northstar.pdf',)).fetchone()
            version, lease = uuid.uuid4().hex, uuid.uuid4().hex
            db.execute('UPDATE Invoices SET ExtractionState=?, ExtractionKind=?, Version=? WHERE Id=?', (state, 'Demo extraction ' + state.lower(), version, invoice))
            db.execute('DELETE FROM Lines WHERE RevisionId=?', (revision,))
            db.execute("UPDATE Revisions SET SupplierName='', SupplierEmail='', InvoiceNumber='', Currency='', InvoiceDate=NULL, DueDate=NULL, Subtotal=0, Tax=0, Discount=0, Total=0 WHERE Id=?", (revision,))
            db.execute('DELETE FROM Attempts WHERE JobId=?', (job,))
            db.execute('UPDATE Jobs SET State=?, Attempts=?, NextAttemptUtc=?, LeaseToken=?, LeaseExpiresUtc=?, ExpectedVersion=?, ErrorCode=? WHERE Id=?',
                       (state, 1 if state != 'Queued' else 0, stamp(300), lease, stamp(-10 if expired else 300) if state == 'Processing' else None, version, 'Unavailable' if state == 'Failed' else '', job))
            if state in ('Processing', 'Failed'):
                db.execute('INSERT INTO Attempts (JobId, LeaseToken, ProviderKind, StartedUtc, EndedUtc, ResultCode) VALUES (?, ?, ?, ?, ?, ?)',
                           (job, lease, 'Demo fixture', stamp(-130), stamp(-120) if state == 'Failed' else None, 'Unavailable' if state == 'Failed' else 'Processing'))
        start()
        page = browser.new_page(viewport={'width': 1440, 'height': 900})
        page.on('pageerror', lambda error: errors.append(str(error)))
        browser_login(page, base, TEST_EMAIL, TEST_PASSWORD)
        return invoice.lower()

    try:
        start()
        with sync_playwright() as pw:
            browser = pw.chromium.launch(executable_path=os.environ.get('INVOICEDESK_CHROMIUM', '/usr/bin/chromium'), headless=True, args=['--no-sandbox'])
            page = browser.new_page(viewport={'width': 1440, 'height': 900})
            page.on('pageerror', lambda error: errors.append(str(error)))
            browser_login(page, base, TEST_EMAIL, TEST_PASSWORD)
            invoice = inject('Queued')
            page.goto(base + '/invoices?state=Queued', wait_until='networkidle')
            expect(page.locator('tbody tr')).to_have_count(1)
            expect(page.locator('tbody .badge')).to_have_text('Queued')
            page.goto(base + '/invoices/' + invoice, wait_until='networkidle')
            expect(page.locator('#SupplierName')).to_be_disabled()
            expect(page.get_by_role('button', name='Approve invoice')).to_have_count(0)
            page.screenshot(path=str(OUT / 'extraction-queued-desktop.png'), full_page=True)
            page.get_by_role('button', name='Cancel extraction').click()
            expect(page.locator('#SupplierName')).to_be_enabled()
            expect(page.locator('.extraction-history')).to_contain_text('Cancelled')
            page.locator('#SupplierName').fill('Manual operator correction')
            page.locator('#SupplierName').press('Tab')
            page.get_by_role('button', name='Save draft', exact=True).click()
            expect(page.get_by_role('status').filter(has_text='Draft saved')).to_be_visible()
            page.reload(wait_until='networkidle')
            expect(page.locator('#SupplierName')).to_have_value('Manual operator correction')
            check('Queued state filters, locks review, and allows cancellation with persistent manual edits')

            invoice = inject('Failed')
            page.goto(base + '/invoices/' + invoice, wait_until='networkidle')
            expect(page.locator('.extraction-note')).to_contain_text('Unavailable')
            expect(page.locator('#SupplierName')).to_be_disabled()
            page.screenshot(path=str(OUT / 'extraction-failed-desktop.png'), full_page=True)
            page.get_by_role('button', name='Retry extraction', exact=True).click()
            expect(page.locator('#SupplierName')).to_be_enabled(timeout=15000)
            expect(page.locator('#SupplierName')).to_have_value('Northstar Studio')
            expect(page.locator('.extraction-history')).to_contain_text('FixtureMatched')
            check('Failed state shows safe attempt history; explicit retry completes through the hosted worker and refreshes fields')

            invoice = inject('Processing')
            page.set_viewport_size({'width': 390, 'height': 844})
            page.goto(base + '/invoices/' + invoice, wait_until='networkidle')
            expect(page.locator('h1 .badge')).to_have_text('Processing')
            expect(page.locator('#SupplierName')).to_be_disabled()
            assert page.evaluate('document.documentElement.scrollWidth <= innerWidth')
            page.screenshot(path=str(OUT / 'extraction-processing-mobile.png'), full_page=True)
            page.get_by_role('button', name='Cancel extraction').click()
            expect(page.locator('#SupplierName')).to_be_enabled()
            expect(page.locator('.extraction-history')).to_contain_text('Cancelled')
            check('Processing state fits mobile and cancellation invalidates the persisted lease')

            invoice = inject('Processing', expired=True)
            page.set_viewport_size({'width': 1440, 'height': 900})
            page.goto(base + '/invoices/' + invoice, wait_until='networkidle')
            expect(page.locator('#SupplierName')).to_be_enabled(timeout=15000)
            expect(page.locator('#SupplierName')).to_have_value('Northstar Studio')
            expect(page.locator('.extraction-history')).to_contain_text('LeaseExpired')
            expect(page.locator('.extraction-history')).to_contain_text('FixtureMatched')
            page.locator('.extraction-history').screenshot(path=str(OUT / 'extraction-recovered-desktop.png'))
            check('Real process restart reclaims expired work and retains abandoned and successful attempt records')
            assert not errors, errors
            browser.close()
        (ROOT / 'docs/queue-ui-results.json').write_text(json.dumps({'checks': checks, 'pageErrors': errors, 'stateSetup': 'Synthetic persisted failures/leases injected while isolated test app stopped', 'desktop': [1440, 900], 'mobile': [390, 844]}, indent=2) + '\n')
    finally:
        stop()
        log.close()
