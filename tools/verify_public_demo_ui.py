"""Verify restricted visitor workflows against the local public-demo profile."""
import json
import os
from pathlib import Path
import re
import sys
from playwright.sync_api import sync_playwright, expect

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / 'docs/screenshots'
BASE = sys.argv[1] if len(sys.argv) > 1 else 'http://127.0.0.1:3000'
checks, errors, console_errors = [], [], []

def check(name):
    checks.append(name); print('PASS', name, flush=True)

def start(page):
    page.goto(BASE + '/demo', wait_until='networkidle'); page.get_by_role('button', name='Start private demo').click(); page.wait_for_url('**/invoices'); expect(page.locator('tbody tr')).to_have_count(4)

def invoice_ids(page):
    return set(re.findall(r'/invoices/([0-9a-f-]{36})', page.locator('main').inner_html()))

def open_review(page, name):
    page.goto(BASE + '/invoices?q=' + name, wait_until='networkidle'); page.locator('tbody a').filter(has_text='Review').first.click(); expect(page.locator('#SupplierName')).to_be_visible()

def console_message(message):
    if message.type == 'error':
        console_errors.append(message.text)
        print('BROWSER ERROR', message.text, flush=True)

with sync_playwright() as pw:
    browser = pw.chromium.launch(executable_path=os.environ.get('INVOICEDESK_CHROMIUM', '/usr/bin/chromium'), headless=True, args=['--no-sandbox'])
    a, b = browser.new_context(viewport={'width': 1440, 'height': 1000}, accept_downloads=True), browser.new_context(viewport={'width': 1440, 'height': 1000})
    pa, pb = a.new_page(), b.new_page()
    for page in (pa, pb):
        page.on('pageerror', lambda error: errors.append(str(error)))
        page.on('console', console_message)
    pa.goto(BASE + '/demo', wait_until='networkidle'); expect(pa.locator('h1')).to_have_text('Your own invoice workspace'); assert pa.locator('input[type=password]').count() == 0
    pa.screenshot(path=str(OUT / 'public-demo-landing.png'), full_page=True)
    start(pa); start(pb); ids_a, ids_b = invoice_ids(pa), invoice_ids(pb); assert ids_a.isdisjoint(ids_b)
    expect(pa.locator('.public-demo-banner')).to_contain_text('Synthetic samples only'); expect(pa.get_by_role('navigation').get_by_role('link', name='Settings')).to_have_count(0)
    pa.screenshot(path=str(OUT / 'public-demo-inbox-desktop.png'), full_page=True)
    check('Anonymous visitors start independent four-invoice workspaces without passwords or owner controls')
    foreign = next(iter(ids_a)); assert b.request.get(BASE + '/documents/' + foreign).status == 404
    open_review(pa, 'Northstar'); pa.locator('#SupplierName').fill('Visitor A synthetic edit'); pa.locator('#SupplierName').press('Tab'); pa.get_by_role('button', name='Save draft', exact=True).click(); expect(pa.get_by_role('status').filter(has_text='Draft saved')).to_be_visible()
    open_review(pb, 'Northstar'); expect(pb.locator('#SupplierName')).to_have_value('Northstar Studio')
    check('Edits and source endpoints remain isolated between two real browser sessions')
    pa.goto(BASE + '/invoices', wait_until='networkidle'); pa.get_by_role('button', name='Add sample').click(); expect(pa.get_by_role('dialog')).to_be_visible(); assert pa.locator('input[type=file]').count() == 0; assert pa.locator('#extraction-mode').count() == 0
    pa.screenshot(path=str(OUT / 'public-demo-sample-picker.png'), full_page=True)
    pa.locator('#demo-fixture').select_option('northstar-scan.png'); pa.get_by_role('button', name='Add selected sample').click(); expect(pa.locator('.image-view img')).to_be_visible(); expect(pa.locator('#SupplierName')).to_be_enabled(timeout=15000)
    expect(pa.locator('#Total')).to_have_value('330'); expect(pa.locator('.extraction-note')).to_contain_text('packaged fixture')
    check('Sample-only intake has no file/live controls and produces truthful fixture extraction')
    pa.locator('#invoice-order').select_option(pa.locator('#invoice-order option').filter(has_text='PO-NS-2026-104').get_attribute('value')); expect(pa.locator('#match-line-0')).to_be_visible()
    for index, code in [(0, 'CONSULT'), (1, 'ASSETS')]:
        select = pa.locator(f'#match-line-{index}'); select.select_option(select.locator('option').filter(has_text=code).get_attribute('value'))
    pa.get_by_role('button', name='Run business checks').click(); expect(pa.locator('.business-report')).to_contain_text('Business checks passed'); pa.get_by_role('button', name='Approve invoice').click(); expect(pa.locator('.approved-actions')).to_be_visible()
    with pa.expect_download() as download: pa.locator('.approved-actions').get_by_role('button', name='Download CSV').click()
    assert ',300.00,30.00,0.00,330.00' in Path(download.value.path()).read_text()
    check('Visitors can match the seeded order, approve a valid revision and download their own CSV')
    open_review(pa, 'Cedar'); pa.get_by_role('button', name='Approve invoice').click(); expect(pa.get_by_role('alert')).to_contain_text('Approval blocked'); pa.locator('#Total').fill('60'); pa.locator('#Total').press('Tab'); pa.get_by_role('button', name='Approve invoice').click(); expect(pa.locator('.approved-actions')).to_be_visible()
    open_review(pb, 'Cedar'); expect(pb.locator('#Total')).to_have_value('65'); assert pb.locator('.approved-actions').count() == 0
    check('Arithmetic validation and approval stay functional without changing another visitor’s fixture')
    assert a.request.get(BASE + '/settings').status == 403 and a.request.get(BASE + '/members').status == 403 and a.request.get(BASE + '/account/login').status == 404
    html = a.request.get(BASE + '/demo').text(); token = re.search(r'name="__RequestVerificationToken"[^>]*value="([^"]+)"', html).group(1)
    assert a.request.post(BASE + '/demo/fixtures', form={'fixture': '../../appsettings.json', '__RequestVerificationToken': token}).status == 400
    assert a.request.post(BASE + '/demo/fixtures', form={'fixture': 'unknown.pdf', 'live': 'true', '__RequestVerificationToken': token}).status == 400
    assert a.request.post(BASE + '/demo/fixtures', form={'fixture': 'unknown.pdf'}).status == 400
    check('Direct requests cannot reach account settings, traverse fixture paths, select live mode or bypass antiforgery')
    old_state = a.storage_state(); old_ids = ids_a.copy(); expiry = pa.locator('.public-demo-banner').inner_text()
    pa.get_by_role('button', name='Reset demo workspace').click(); pa.wait_for_url('**/invoices'); expect(pa.locator('tbody tr')).to_have_count(4); assert invoice_ids(pa).isdisjoint(old_ids)
    assert pa.locator('.public-demo-banner').inner_text() == expiry
    stale = browser.new_context(storage_state=old_state); response = stale.request.get(BASE + '/documents/' + foreign); assert response.status == 401; stale.close()
    pb.goto(BASE + '/invoices', wait_until='networkidle'); assert invoice_ids(pb) == ids_b
    check('Reset replaces only the requesting workspace, revokes old cookies and retains absolute expiry')
    open_review(pa, 'Cedar'); pa.set_viewport_size({'width': 390, 'height': 844}); assert pa.evaluate('document.documentElement.scrollWidth <= innerWidth')
    pa.screenshot(path=str(OUT / 'public-demo-review-mobile.png'), full_page=True)
    pa.get_by_role('button', name='Approve invoice').focus(); assert pa.get_by_role('button', name='Approve invoice').evaluate('(e)=>e===document.activeElement')
    pb.get_by_role('button', name='End demo visit').click(); pb.wait_for_url('**/demo'); assert b.request.get(BASE + '/documents/' + next(iter(ids_b))).status == 401
    check('The restricted review fits 390px, supports keyboard actions and provides a working end-visit control')
    assert not errors, errors
    assert not console_errors, console_errors
    (ROOT / 'docs/public-demo-ui-results.json').write_text(json.dumps({'checks': checks, 'pageErrors': errors, 'consoleErrors': console_errors}, indent=2) + '\n')
    a.close(); b.close(); browser.close()
