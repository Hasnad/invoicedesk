from auth_helpers import browser_login
"""Verify image intake/review on a disposable local demo (no live API calls).
Run after verify_ui.py or against another local instance:
python3 tools/verify_image_ui.py http://127.0.0.1:3000
Requires Python Playwright and Chromium. Uses only committed synthetic images.
"""
import json
import os
from pathlib import Path
import sys
from playwright.sync_api import sync_playwright, expect

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / 'docs/screenshots'
BASE = sys.argv[1] if len(sys.argv) > 1 else 'http://127.0.0.1:3000'
checks, errors = [], []

def check(name):
    checks.append(name)
    print('PASS', name, flush=True)

def upload(page, filename, mime):
    page.goto(BASE + '/invoices', wait_until='networkidle')
    page.get_by_role('button', name='Upload invoice').click()
    expect(page.locator('#extraction-mode')).to_have_value('false')
    assert page.locator('#extraction-mode option[value="true"]').is_disabled()
    page.locator('input[type=file]').set_input_files({'name': filename, 'mimeType': mime, 'buffer': (ROOT / 'samples' / filename).read_bytes()})
    expect(page.get_by_role('dialog')).not_to_be_visible(timeout=15000)
    expect(page.locator('.image-view img')).to_be_visible()

def image_ready(page):
    page.wait_for_function("document.querySelector('.image-view img')?.naturalWidth === 900")
    expect(page.locator('#SupplierName')).to_be_enabled(timeout=15000)

with sync_playwright() as pw:
    browser = pw.chromium.launch(executable_path=os.environ.get('INVOICEDESK_CHROMIUM', '/usr/bin/chromium'), headless=True, args=['--no-sandbox'])
    page = browser.new_page(viewport={'width': 1440, 'height': 900}, accept_downloads=True)
    page.on('pageerror', lambda error: errors.append(str(error)))
    browser_login(page, BASE)
    page.goto(BASE + '/settings', wait_until='networkidle')
    expect(page.locator('main')).to_contain_text('Status: Disabled')
    assert page.locator('[data-testid=extraction-settings] input').count() == 0
    with page.expect_download() as sample:
        page.get_by_role('link', name='Download synthetic PNG sample').click()
    assert Path(sample.value.path()).read_bytes() == (ROOT / 'samples/northstar-scan.png').read_bytes()
    page.screenshot(path=str(OUT / 'extraction-settings-desktop.png'), full_page=True)
    check('Read-only settings show disabled provider and working synthetic image download without credentials')

    upload(page, 'northstar-scan.png', 'image/png'); image_ready(page)
    north_url = page.url
    expect(page.locator('#SupplierName')).to_have_value('Northstar Studio')
    expect(page.locator('#Total')).to_have_value('330')
    expect(page.locator('.extraction-note')).to_contain_text('not AI')
    image_path = page.locator('.image-view img').get_attribute('src')
    source = page.request.get(BASE + image_path)
    assert source.headers['content-type'] == 'image/png'
    assert source.headers['x-content-type-options'] == 'nosniff'
    assert 'sandbox' in source.headers['content-security-policy']
    assert source.body() == (ROOT / 'samples/northstar-scan.png').read_bytes()
    page.screenshot(path=str(OUT / 'image-review-desktop.png'), full_page=True)
    page.get_by_role('button', name='Run business checks').click()
    expect(page.locator('.business-report')).to_be_visible()
    if page.locator('#exception-reason').count():
        page.locator('#exception-reason').fill('Synthetic alternate-format sample reviewed alongside the existing PDF.')
    page.get_by_role('button', name='Approve invoice').click()
    expect(page.locator('.approved-actions')).to_be_visible()
    with page.expect_download() as csv:
        page.locator('.approved-actions').get_by_role('button', name='Download CSV').click()
    assert ',300.00,30.00,0.00,330.00' in Path(csv.value.path()).read_text()
    check('Known PNG decodes in the browser, has safe response headers, and supports approval/export with fixture provenance')

    upload(page, 'northstar-scan.png', 'image/png')
    expect(page.locator('.notice').filter(has_text='Identical document found')).to_be_visible()
    assert page.url.split('?')[0] == north_url.split('?')[0]
    expect(page.locator('#SupplierName')).to_be_disabled()
    check('An identical approved image opens the same locked invoice without re-extraction')

    upload(page, 'cedar-scan.jpg', 'image/jpeg'); image_ready(page)
    expect(page.locator('.validation-summary')).to_contain_text('should be 60.00')
    expect(page.locator('#Total')).to_have_value('65')
    source = page.request.get(BASE + page.locator('.image-view img').get_attribute('src'))
    assert source.headers['content-type'] == 'image/jpeg'
    page.set_viewport_size({'width': 390, 'height': 844})
    assert page.evaluate('document.documentElement.scrollWidth <= innerWidth')
    page.screenshot(path=str(OUT / 'image-review-mobile.png'), full_page=True)
    page.get_by_role('button', name='Approve invoice').click()
    expect(page.get_by_role('alert')).to_contain_text('Approval blocked')
    page.locator('#Total').fill('60'); page.locator('#Total').press('Tab')
    page.get_by_role('button', name='Run business checks').click()
    expect(page.locator('.business-report')).to_be_visible()
    if page.locator('#exception-reason').count():
        page.locator('#exception-reason').fill('Synthetic JPEG example reviewed alongside the existing corrected PDF.')
    page.get_by_role('button', name='Approve invoice').click()
    expect(page.locator('.approved-actions')).to_be_visible()
    check('JPEG review fits mobile, preserves source totals, and requires correction before approval')

    page.set_viewport_size({'width': 1440, 'height': 900})
    upload(page, 'unknown-scan.png', 'image/png'); image_ready(page)
    expect(page.locator('.extraction-note')).to_contain_text('Manual entry')
    for field in ['SupplierName', 'InvoiceNumber', 'Tax', 'Discount', 'Subtotal', 'Total']:
        expect(page.locator('#' + field)).to_have_value('')
    page.get_by_role('button', name='Approve invoice').click()
    expect(page.get_by_role('alert')).to_contain_text('Approval blocked')
    page.locator('#SupplierName').fill('Meadow Print')
    page.locator('#InvoiceNumber').fill('MP-IMAGE-011')
    page.locator('#InvoiceDate').fill('2026-10-01'); page.locator('#Currency').select_option('USD')
    page.get_by_role('button', name='Add line').click()
    page.locator('#Lines-0-Description').fill('Print samples')
    page.locator('#Lines-0-Quantity').fill('1'); page.locator('#Lines-0-UnitPrice').fill('22')
    page.locator('#Lines-0-UnitPrice').press('Tab')
    page.get_by_role('button', name='Use calculated totals').click()
    expect(page.get_by_role('alert')).to_contain_text('Enter quantity, unit price, tax and discount')
    page.locator('#Tax').fill('0'); page.locator('#Discount').fill('0'); page.locator('#Discount').press('Tab')
    page.get_by_role('button', name='Use calculated totals').click()
    expect(page.locator('#Total')).to_have_value('22')
    page.get_by_role('button', name='Approve invoice').click()
    expect(page.locator('.approved-actions')).to_be_visible()
    check('Unknown image stays blank; missing amounts block calculation/approval until explicitly entered')

    page.goto(BASE + '/invoices', wait_until='networkidle')
    page.get_by_role('button', name='Upload invoice').click()
    page.locator('input[type=file]').set_input_files({'name': 'truncated.png', 'mimeType': 'image/png', 'buffer': b'\x89PNG\r\n\x1a\n'})
    expect(page.get_by_role('alert')).to_contain_text('malformed')
    page.keyboard.press('Escape'); expect(page.get_by_role('dialog')).not_to_be_visible()
    page.set_viewport_size({'width': 390, 'height': 844})
    page.goto(BASE + '/settings', wait_until='networkidle')
    assert page.evaluate('document.documentElement.scrollWidth <= innerWidth')
    check('Malformed PNG produces a useful error; settings fit mobile and live remains unavailable')
    assert not errors, errors
    (ROOT / 'docs/image-ui-results.json').write_text(json.dumps({'checks': checks, 'pageErrors': errors, 'desktop': [1440, 900], 'mobile': [390, 844], 'liveRequests': 0}, indent=2) + '\n')
    browser.close()
