"""Verify two-way matching and business duplicates on a fresh synthetic native demo.
Run after a Release build: python3 tools/verify_purchasing_ui.py http://127.0.0.1:3000
Requires Python Playwright and Chromium. Does not invoke external providers.
"""
import json
import os
from pathlib import Path
import secrets
import sys
from playwright.sync_api import sync_playwright, expect
from auth_helpers import browser_login

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / 'docs/screenshots'
BASE = sys.argv[1] if len(sys.argv) > 1 else 'http://127.0.0.1:3000'
checks, errors = [], []

def check(name):
    checks.append(name); print('PASS', name, flush=True)

def review(page, search):
    page.goto(BASE + '/invoices?q=' + search, wait_until='networkidle')
    page.locator('tbody a').filter(has_text='Review').first.click()
    expect(page.locator('#SupplierName')).to_be_visible()

def choose_order(page, prefix):
    option = page.locator('#invoice-order option').filter(has_text=prefix)
    page.locator('#invoice-order').select_option(option.get_attribute('value'))
    expect(page.locator('#match-line-0')).to_be_visible()

def map_item(page, position, code):
    control = page.locator(f'#match-line-{position}')
    value = control.locator('option').filter(has_text=code).get_attribute('value')
    control.select_option(value)

def run_checks(page):
    page.get_by_role('button', name='Run business checks').click()
    expect(page.locator('[data-testid=business-report]')).to_be_visible()

def report_json(context, url):
    response = context.request.get(url); assert response.ok
    return response.body(), response.json()

with sync_playwright() as pw:
    browser = pw.chromium.launch(executable_path=os.environ.get('INVOICEDESK_CHROMIUM', '/usr/bin/chromium'), headless=True, args=['--no-sandbox'])
    context = browser.new_context(viewport={'width': 1440, 'height': 1000}, accept_downloads=True)
    page = context.new_page(); page.on('pageerror', lambda error: errors.append(str(error))); browser_login(page, BASE)
    page.goto(BASE + '/purchase-orders', wait_until='networkidle')
    expect(page.locator('.purchase-order')).to_have_count(1)
    expect(page.locator('.purchase-order')).to_contain_text('PO-NS-2026-104')
    page.locator('#po-number').fill('PO-CO-2026-072'); page.locator('#po-supplier').fill('Cedar Office'); page.locator('#po-currency').select_option('EUR')
    page.locator('#po-price-tolerance').fill('0.01'); page.locator('#po-quantity-tolerance').fill('0.00001')
    page.locator('#po-code-0').fill('PAPER'); page.locator('#po-description-0').fill('Office supplies'); page.locator('#po-quantity-0').fill('3'); page.locator('#po-price-0').fill('12.5')
    page.get_by_role('button', name='Create order', exact=True).click(); assert not page.locator('#po-quantity-tolerance').evaluate('(e)=>e.checkValidity()'); expect(page.locator('.purchase-order')).to_have_count(1)
    page.locator('#po-quantity-tolerance').fill('0'); page.get_by_role('button', name='Add order item').click()
    page.locator('#po-code-1').fill('LATER'); page.locator('#po-description-1').fill('Future delivery'); page.locator('#po-quantity-1').fill('1'); page.locator('#po-price-1').fill('2')
    page.get_by_role('button', name='Add order item').click(); page.get_by_role('button', name='Remove order item 3').click()
    page.get_by_role('button', name='Create order', exact=True).click(); expect(page.get_by_role('status')).to_contain_text('Purchase order created'); expect(page.locator('.purchase-order')).to_have_count(2)
    page.screenshot(path=str(OUT / 'purchase-orders-desktop.png'), full_page=True)
    check('Owner sees the seeded order and creates immutable terms; invalid precision is rejected and item controls work')

    review(page, 'Northstar'); north_url = page.url.split('?')[0]; north_id = north_url.rsplit('/', 1)[1]
    choose_order(page, 'PO-NS-2026-104'); map_item(page, 0, 'CONSULT'); map_item(page, 1, 'ASSETS'); run_checks(page)
    expect(page.locator('.business-report')).to_contain_text('Business checks passed'); expect(page.locator('#Total')).to_have_value('330')
    page.get_by_role('button', name='Save draft', exact=True).click(); expect(page.get_by_role('status').filter(has_text='Draft saved')).to_be_visible()
    expect(page.locator('#match-line-0')).not_to_have_value(''); page.get_by_role('button', name='Approve invoice').click(); expect(page.locator('.approved-actions')).to_be_visible()
    first_bytes, first = report_json(context, BASE + f'/business-reviews/{north_id}/1'); assert first['exceptionReason'] == '' and first['report']['orderNumber'] == 'PO-NS-2026-104' and not first['report']['warnings']
    page.locator('.business-checks').screenshot(path=str(OUT / 'purchase-match-desktop.png'))
    check('Explicit line mappings survive draft save and a matching invoice approves with an authenticated frozen report')

    review(page, 'Cedar'); cedar_url = page.url.split('?')[0]; cedar_id = cedar_url.rsplit('/', 1)[1]
    page.locator('#Total').fill('60'); page.locator('#Total').press('Tab'); choose_order(page, 'PO-CO-2026-072'); map_item(page, 0, 'PAPER'); run_checks(page)
    expect(page.locator('.business-report')).to_contain_text('OverQuantity'); expect(page.locator('.business-report')).to_contain_text('Missing from this invoice: 1')
    page.get_by_role('button', name='Approve invoice').click(); expect(page.get_by_role('alert')).to_contain_text('exception reason')
    reason = 'Synthetic additional supplies were checked against a separate authorization.'
    page.locator('#exception-reason').fill(reason)
    page.get_by_role('button', name='Approve invoice').click(); expect(page.locator('.approved-actions')).to_be_visible(); expect(page.locator('#Total')).to_have_value('60')
    _, cedar = report_json(context, BASE + f'/business-reviews/{cedar_id}/1'); assert cedar['exceptionReason'] == reason
    assert any(w['code'] == 'OverQuantity' for w in cedar['report']['warnings'])
    expect(page.locator('.business-history')).to_contain_text(reason)
    page.locator('.business-checks').screenshot(path=str(OUT / 'purchase-exception-desktop.png'))
    check('Overbilling and unbilled items are visible; approval requires a reason and preserves the explicitly corrected arithmetic')

    page.goto(BASE + '/invoices', wait_until='networkidle'); page.get_by_role('button', name='Upload invoice').click()
    page.locator('input[type=file]').set_input_files({'name': 'northstar-scan.png', 'mimeType': 'image/png', 'buffer': (ROOT / 'samples/northstar-scan.png').read_bytes()})
    expect(page.get_by_role('dialog')).not_to_be_visible(timeout=15000); expect(page.locator('#SupplierName')).to_be_enabled(timeout=15000)
    page.locator('#SupplierName').fill(' NORTHSTAR   STUDIO '); page.locator('#SupplierName').press('Tab'); page.locator('#InvoiceNumber').fill('ns / 2026.104'); page.locator('#InvoiceNumber').press('Tab'); run_checks(page)
    expect(page.locator('.business-report')).to_contain_text('BusinessDuplicate')
    assert page.locator('.business-report').get_by_role('link', name='Inspect potential duplicate').get_attribute('href') == '/invoices/' + north_id
    page.get_by_role('button', name='Approve invoice').click(); expect(page.get_by_role('alert')).to_contain_text('exception reason')
    page.locator('.business-checks').screenshot(path=str(OUT / 'business-duplicate-desktop.png'))
    page.locator('#exception-reason').fill('Alternate-format synthetic sample reviewed; this is not a second payment.')
    page.get_by_role('button', name='Approve invoice').click(); expect(page.locator('.approved-actions')).to_be_visible()
    check('Different PDF/image bytes with normalized supplier and invoice identity raise a duplicate warning and require explicit review')

    page.goto(north_url, wait_until='networkidle'); page.get_by_role('button', name='Reopen as new revision').click(); expect(page.locator('#Total')).to_be_enabled()
    page.locator('#Lines-0-Description').fill('Revised synthetic consulting detail'); page.locator('#Lines-0-Description').press('Tab'); page.get_by_role('button', name='Save draft', exact=True).click(); expect(page.get_by_role('status').filter(has_text='Draft saved')).to_be_visible()
    after_bytes, _ = report_json(context, BASE + f'/business-reviews/{north_id}/1'); assert after_bytes == first_bytes
    check('Reopening and saving a new draft preserve the prior approved business-review bytes')

    page.goto(BASE + '/purchase-orders', wait_until='networkidle'); north_order = page.locator('.purchase-order').filter(has_text='PO-NS-2026-104')
    north_order.get_by_role('button', name='Close order').click(); expect(north_order.get_by_role('button', name='Reopen order')).to_be_visible(); north_order.locator('summary').click(); expect(north_order).to_contain_text('Closed to routine matching')
    page.goto(north_url, wait_until='networkidle'); run_checks(page); expect(page.locator('.business-report')).to_contain_text('OrderClosed')
    assert report_json(context, BASE + f'/business-reviews/{north_id}/1')[0] == first_bytes
    check('Owner status changes are audited and affect current checks without rewriting approved evidence')

    page.set_viewport_size({'width': 390, 'height': 844}); page.locator('.business-checks').scroll_into_view_if_needed()
    assert page.evaluate('document.documentElement.scrollWidth <= innerWidth')
    page.locator('.business-checks').screenshot(path=str(OUT / 'purchase-review-mobile.png'))
    page.get_by_role('button', name='Run business checks').focus(); assert page.get_by_role('button', name='Run business checks').evaluate('(e)=>e===document.activeElement')
    comparison = page.locator('.business-report .table-scroll'); comparison.focus(); assert comparison.evaluate('(e)=>e===document.activeElement')
    comparison.press('ArrowRight'); page.wait_for_function('document.querySelector(".business-report .table-scroll").scrollLeft > 0')
    page.goto(BASE + '/purchase-orders', wait_until='networkidle'); assert page.evaluate('document.documentElement.scrollWidth <= innerWidth')
    check('Purchase-order and review layouts fit 390px; match controls support keyboard focus')

    page.set_viewport_size({'width': 1440, 'height': 1000}); page.goto(BASE + '/members', wait_until='networkidle')
    email, password = 'purchasing-operator@invoicedesk.example', 'Operator-Aa1!' + secrets.token_urlsafe(24)
    page.locator('#member-email').fill(email); page.locator('#member-password').fill(password); page.get_by_role('button', name='Add operator').click(); expect(page.locator('main')).to_contain_text(email)
    operator_context = browser.new_context(); operator = operator_context.new_page(); operator.on('pageerror', lambda error: errors.append(str(error))); browser_login(operator, BASE, email, password)
    operator.goto(BASE + '/purchase-orders', wait_until='networkidle'); expect(operator.locator('.purchase-order')).to_have_count(2); expect(operator.get_by_role('button', name='Create order', exact=True)).to_have_count(0); expect(operator.get_by_role('button', name='Close order')).to_have_count(0); expect(operator.get_by_role('button', name='Reopen order')).to_have_count(0)
    assert operator_context.request.get(BASE + f'/business-reviews/{cedar_id}/1').ok
    check('Operators can inspect workspace order terms and approved evidence without owner creation/status controls')
    operator_context.close(); assert not errors, errors
    (ROOT / 'docs/purchasing-ui-results.json').write_text(json.dumps({'checks': checks, 'pageErrors': errors}, indent=2) + '\n'); browser.close()
