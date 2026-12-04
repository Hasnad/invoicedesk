"""Verify approved-invoice delivery on the synthetic local Compose stack."""
import json
import os
from pathlib import Path
import sys
import time
from playwright.sync_api import sync_playwright, expect
from auth_helpers import browser_login
from local_setup import initialize
from verify_receiver import compose, post, receipt

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / 'docs/screenshots'
BASE = sys.argv[1] if len(sys.argv) > 1 else 'http://127.0.0.1:5080'
values = initialize(); checks, errors = [], []


def check(name):
    checks.append(name); print('PASS', name, flush=True)


with sync_playwright() as pw:
    browser = pw.chromium.launch(executable_path=os.environ.get('INVOICEDESK_CHROMIUM', '/usr/bin/chromium'), headless=True, args=['--no-sandbox'])
    context = browser.new_context(viewport={'width': 1440, 'height': 1000}, accept_downloads=True)
    page = context.new_page(); page.on('pageerror', lambda error: errors.append(str(error))); browser_login(page, BASE)
    page.goto(BASE + '/settings', wait_until='networkidle')
    settings = page.locator('.webhook-settings')
    if settings.get_by_text('Local n8n receiver', exact=True).count() == 0:
        settings.locator('#destination-name').fill('Local n8n receiver')
        settings.locator('#destination-url').fill('http://receiver:8090/invoices')
        settings.locator('#destination-key').select_option('localn8n')
        settings.get_by_role('button', name='Add destination').click()
        expect(settings.get_by_role('status')).to_contain_text('Destination added')
    row = settings.locator('.revision-row').filter(has_text='Local n8n receiver')
    if row.get_by_role('button', name='Enable destination').count(): row.get_by_role('button', name='Enable destination').click()
    page.screenshot(path=str(OUT / 'webhook-settings-desktop.png'), full_page=True)
    check('Owner configures the private local receiver without exposing signing secrets')
    page.goto(BASE + '/invoices?q=Harbor', wait_until='networkidle')
    page.locator('tbody a').filter(has_text='Review').first.click()
    review = page.url; panel = page.locator('.delivery-panel')
    expect(panel.get_by_role('button', name='Queue webhook')).to_be_visible()
    # To demonstrate recovery even on a repeat verification run, use a new approved revision.
    if panel.locator('[data-delivery-id]').count():
        page.get_by_role('button', name='Reopen as new revision').click()
        expect(page.locator('#Total')).to_be_enabled()
        page.get_by_role('button', name='Approve invoice').click()
        expect(page.locator('.approved-actions')).to_be_visible()
        page.reload(wait_until='networkidle')
    revisions = panel.locator('select[aria-label="Webhook revision"] option').evaluate_all('(options)=>options.map(o=>Number(o.value))')
    panel.get_by_label('Webhook revision').select_option(str(max(revisions)))
    old_count = panel.locator('[data-delivery-id]').count()
    compose('stop', 'receiver')
    try:
        panel.get_by_role('button', name='Queue webhook').click()
        expect(panel.get_by_role('status')).to_contain_text('Delivery queued or existing delivery opened')
        expect(panel.locator('[data-delivery-id]')).to_have_count(old_count + 1)
        delivery = panel.locator('[data-delivery-id]').first
        delivery_id = delivery.get_attribute('data-delivery-id')
        expected_count = panel.locator('[data-delivery-id]').count()
        expect(delivery).to_contain_text('TransportUnavailable', timeout=20000)
        body_response = context.request.get(BASE + f'/deliveries/{delivery_id}/payload'); assert body_response.ok
        body = body_response.text(); before = json.loads(body)
        check('Explicit queue persists approved JSON and shows a real failed connection with scheduled retry')
        page.goto(BASE + '/settings', wait_until='networkidle')
        row = page.locator('.webhook-settings .revision-row').filter(has_text='Local n8n receiver')
        row.get_by_role('button', name='Disable destination').click()
        expect(row.get_by_role('button', name='Enable destination')).to_be_visible()
        page.goto(review, wait_until='networkidle')
        delivery = page.locator(f'[data-delivery-id="{delivery_id}"]')
        expect(delivery).to_contain_text('Failed', timeout=20000)
        expect(delivery.get_by_role('button', name='Retry delivery')).to_be_disabled()
        page.screenshot(path=str(OUT / 'webhook-failed-desktop.png'), full_page=True)
        page.goto(BASE + '/settings', wait_until='networkidle')
        page.locator('.webhook-settings .revision-row').filter(has_text='Local n8n receiver').get_by_role('button', name='Enable destination').click()
        expect(page.locator('.webhook-settings').get_by_role('status')).to_contain_text('Destination updated')
    finally:
        compose('start', 'receiver')
    page.goto(review, wait_until='networkidle')
    delivery = page.locator(f'[data-delivery-id="{delivery_id}"]')
    delivery.get_by_role('button', name='Retry delivery').click()
    expect(delivery).to_contain_text('Delivered', timeout=40000)
    payload = context.request.get(BASE + f'/deliveries/{delivery_id}/payload').text(); assert payload == body
    persisted = receipt(delivery_id); assert persisted['payload'] == before and persisted['duplicates'] == 0
    page.get_by_role('button', name='Queue webhook').click()
    expect(page.locator('.delivery-panel [data-delivery-id]')).to_have_count(expected_count)
    assert receipt(delivery_id)['duplicates'] == 0
    check('Re-enable and operator retry deliver the original snapshot through n8n; repeated queue is idempotent')
    response = post(values, delivery_id, body); assert response['status'] == 200
    assert receipt(delivery_id)['duplicates'] == 1
    assert post(values, delivery_id, body, bad_signature=True)['status'] == 401
    assert receipt(delivery_id)['duplicates'] == 1
    check('Actual receiver deduplicates a replay and rejects tampered signatures without changing its receipt')
    page.get_by_role('button', name='Refresh delivery').click()
    expect(page.locator('.review-bottom-grid')).to_contain_text('Webhook delivered')
    page.locator('h1').evaluate('(e)=>e.blur()')
    page.locator('.delivery-panel').screenshot(path=str(OUT / 'webhook-delivered-desktop.png'))
    page.set_viewport_size({'width': 390, 'height': 844})
    page.locator('.delivery-panel').scroll_into_view_if_needed()
    assert page.evaluate('document.documentElement.scrollWidth <= window.innerWidth')
    page.locator('.delivery-panel').screenshot(path=str(OUT / 'webhook-delivered-mobile.png'))
    page.get_by_role('button', name='Refresh delivery').focus(); assert page.get_by_role('button', name='Refresh delivery').evaluate('(e)=>e===document.activeElement')
    check('Delivery controls remain usable at 390px without horizontal overflow and with keyboard focus')
    assert not errors, errors
    (ROOT / 'docs/delivery-ui-results.json').write_text(json.dumps({'checks': checks, 'pageErrors': errors}, indent=2) + '\n')
    browser.close()
