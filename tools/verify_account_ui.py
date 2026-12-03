"""Exercise real Identity sign-in, roles, revocation and two-workspace UI isolation.
Starts its own disposable app and provisions a second workspace through the CLI.
Run after a Release build with dotnet on PATH. Never prints credentials/cookies.
"""
import json
import os
from pathlib import Path
import re
import secrets
import socket
import subprocess
import tempfile
import time
import urllib.request
from playwright.sync_api import sync_playwright, expect
from auth_helpers import browser_login

ROOT = Path(__file__).resolve().parents[1]
DLL = ROOT / 'src/InvoiceDesk/bin/Release/net10.0/InvoiceDesk.dll'
OUT = ROOT / 'docs/screenshots'
checks, errors = [], []

def check(name):
    checks.append(name)
    print('PASS', name, flush=True)

with tempfile.TemporaryDirectory(prefix='invoicedesk-account-browser-') as temp:
    with socket.socket() as sock:
        sock.bind(('127.0.0.1', 0)); port = sock.getsockname()[1]
    base = f'http://127.0.0.1:{port}'
    owner, other, operator = 'owner@invoicedesk.example', 'other-owner@invoicedesk.example', 'operator@invoicedesk.example'
    password = 'Test-Aa1!' + secrets.token_urlsafe(24)
    environment = {**os.environ, 'InvoiceDesk__DataDirectory': temp, 'InvoiceDesk__AllowLocalHttp': 'true',
                   'InvoiceDesk__Bootstrap__OwnerEmail': owner, 'InvoiceDesk__Bootstrap__OwnerPassword': password,
                   'InvoiceDesk__Bootstrap__WorkspaceName': 'Finance operations A', 'InvoiceDesk__Extraction__LiveEnabled': 'false'}
    with open(Path(temp) / 'app.log', 'w+') as log:
        process = subprocess.Popen(['dotnet', str(DLL), '--urls', base], cwd=ROOT / 'src/InvoiceDesk', env=environment, stdout=log, stderr=log)
        try:
            for _ in range(150):
                try:
                    with urllib.request.urlopen(base + '/health/ready', timeout=1) as response:
                        if response.status == 200: break
                except OSError:
                    if process.poll() is not None:
                        log.seek(0); raise AssertionError(log.read())
                    time.sleep(.1)
            else: raise AssertionError('App did not become ready')
            provision = subprocess.run(['dotnet', str(DLL), '--create-workspace'], cwd=ROOT / 'src/InvoiceDesk',
                env={**environment, 'InvoiceDesk__Bootstrap__OwnerEmail': other, 'InvoiceDesk__Bootstrap__WorkspaceName': 'Finance operations B'}, stdout=log, stderr=log, timeout=30)
            assert provision.returncode == 0, 'Explicit second-workspace provisioning failed; see the isolated app log'
            with sync_playwright() as pw:
                browser = pw.chromium.launch(executable_path=os.environ.get('INVOICEDESK_CHROMIUM', '/usr/bin/chromium'), headless=True, args=['--no-sandbox'])
                a = browser.new_context(viewport={'width': 1440, 'height': 900}); page = a.new_page()
                page.on('pageerror', lambda e: errors.append(str(e)))
                page.goto(base + '/invoices', wait_until='networkidle')
                expect(page.locator('h1')).to_have_text('Welcome back')
                page.screenshot(path=str(OUT / 'sign-in-desktop.png'), full_page=True)
                browser_login(page, base, owner, password)
                expect(page.locator('tbody tr')).to_have_count(4)
                expect(page.locator('.topbar')).to_contain_text('Finance operations A')
                page.screenshot(path=str(OUT / 'workspace-owner-desktop.png'), full_page=True)
                check('Anonymous inbox redirects to a styled sign-in page; owner signs into the correct seeded workspace')

                page.get_by_role('link', name='Members', exact=True).click()
                page.locator('#member-email').fill(operator); page.locator('#member-password').fill(password)
                page.get_by_role('button', name='Add operator', exact=True).click()
                expect(page.get_by_role('status')).to_contain_text('membership updated')
                expect(page.locator('.revision-row').filter(has_text=operator)).to_contain_text('Operator')
                page.screenshot(path=str(OUT / 'members-desktop.png'), full_page=True)
                check('Owner provisions an operator through an antiforgery-protected form')

                page.goto(base + '/invoices?q=Northstar', wait_until='networkidle')
                page.get_by_role('link', name='Review NS-2026-104').click()
                expect(page.locator('#SupplierName')).to_have_value('Northstar Studio')
                private_url = page.url
                page.locator('#SupplierName').fill('Workspace A confidential')
                page.locator('#SupplierName').press('Tab'); page.get_by_role('button', name='Save draft', exact=True).click()
                expect(page.get_by_role('status').filter(has_text='Draft saved')).to_be_visible()
                b = browser.new_context(viewport={'width': 1440, 'height': 900}); other_page = b.new_page()
                other_page.on('pageerror', lambda e: errors.append(str(e)))
                browser_login(other_page, base, other, password)
                expect(other_page.locator('tbody tr')).to_have_count(4)
                expect(other_page.locator('.topbar')).to_contain_text('Finance operations B')
                expect(other_page.locator('tbody')).not_to_contain_text('Workspace A confidential')
                invoice_id = re.search(r'/invoices/([0-9a-f-]{36})', private_url).group(1)
                assert other_page.request.get(base + '/documents/' + invoice_id).status == 404
                other_page.goto(private_url, wait_until='networkidle')
                expect(other_page.get_by_role('heading', name='Invoice not found')).to_be_visible()
                check('A second owner sees a separate workspace; foreign review and source access reveal no invoice fields')

                c = browser.new_context(viewport={'width': 1440, 'height': 900}); op = c.new_page()
                op.on('pageerror', lambda e: errors.append(str(e)))
                browser_login(op, base, operator, password)
                expect(op.get_by_role('navigation').get_by_role('link', name='Settings')).to_have_count(0)
                expect(op.get_by_role('navigation').get_by_role('link', name='Members')).to_have_count(0)
                assert op.request.get(base + '/settings').status == 403
                op.goto(private_url, wait_until='networkidle')
                op.locator('#SupplierName').fill('Reviewed by operator'); op.locator('#SupplierName').press('Tab')
                op.get_by_role('button', name='Save draft', exact=True).click()
                expect(op.get_by_role('status').filter(has_text='Draft saved')).to_be_visible()
                op.get_by_role('link', name='Back to invoices').click()
                op.get_by_role('button', name='Upload invoice').click()
                assert op.locator('#extraction-mode option[value="true"]').is_disabled()
                expect(op.get_by_role('dialog')).to_contain_text('owner only'); op.keyboard.press('Escape')
                op.goto(private_url, wait_until='networkidle')
                check('Operator reviews its workspace but cannot view owner settings or select live extraction')

                operator_password = 'Changed-Aa1!' + secrets.token_urlsafe(24)
                op.goto(base + '/account/password', wait_until='networkidle')
                op.locator('#current-password').fill(password)
                op.locator('#new-password').fill(operator_password); op.locator('#confirm-password').fill(operator_password)
                op.get_by_role('button', name='Change password', exact=True).click()
                expect(op.get_by_role('status')).to_contain_text('Password changed')
                op.goto(private_url, wait_until='networkidle')
                check('Operator can replace its initial password through a protected static form')

                page.goto(base + '/members', wait_until='networkidle')
                page.locator('.revision-row').filter(has_text=operator).get_by_role('button', name='Disable', exact=True).click()
                expect(page.locator('.revision-row').filter(has_text=operator)).to_contain_text('Disabled')
                op.locator('#SupplierName').fill('Revoked writer'); op.locator('#SupplierName').press('Tab')
                op.get_by_role('button', name='Save draft', exact=True).click()
                expect(op.get_by_role('alert')).to_contain_text('session changed')
                denied = op.request.get(base + '/invoices')
                assert '/account/login' in denied.url
                page.goto(private_url, wait_until='networkidle')
                expect(page.locator('#SupplierName')).to_have_value('Reviewed by operator')
                page.goto(base + '/members', wait_until='networkidle')
                page.locator('.revision-row').filter(has_text=operator).get_by_role('button', name='Enable', exact=True).click()
                expect(page.locator('.revision-row').filter(has_text=operator)).to_contain_text('Active')
                renewed = browser.new_context(); renewed_page = renewed.new_page()
                browser_login(renewed_page, base, operator, operator_password)
                expect(renewed_page.locator('h1')).to_contain_text('Invoices')
                renewed.close()
                check('Disable rejects open circuits/cookies without saving revoked edits; enable permits a fresh sign-in')

                page.set_viewport_size({'width': 390, 'height': 844})
                page.goto(base + '/members', wait_until='networkidle')
                assert page.evaluate('document.documentElement.scrollWidth <= innerWidth')
                page.screenshot(path=str(OUT / 'members-mobile.png'), full_page=True)
                page.get_by_role('button', name='Menu').click()
                page.get_by_role('button', name='Sign out', exact=True).click()
                expect(page.locator('h1')).to_have_text('Welcome back')
                page.screenshot(path=str(OUT / 'sign-in-mobile.png'), full_page=True)
                check('Member controls fit mobile and the mobile menu exposes working sign-out')
                assert not errors, errors
                browser.close()
            (ROOT / 'docs/account-ui-results.json').write_text(json.dumps({'checks': checks, 'pageErrors': errors, 'desktop': [1440, 900], 'mobile': [390, 844], 'accounts': 'Generated synthetic credentials in a disposable database'}, indent=2) + '\n')
        finally:
            process.terminate()
            try: process.wait(timeout=10)
            except subprocess.TimeoutExpired:
                process.kill(); process.wait()
