from auth_helpers import browser_login
"""Browser verification against a fresh local demo (never a production system).
Run: python tools/verify_ui.py http://127.0.0.1:3000
Requires Playwright Python and Chromium; captures the actual application.
"""
import json, os, sys, tempfile
from pathlib import Path
from playwright.sync_api import sync_playwright, expect
ROOT=Path(__file__).resolve().parents[1]
OUT=ROOT/'docs/screenshots'; OUT.mkdir(parents=True,exist_ok=True)
BASE=sys.argv[1] if len(sys.argv)>1 else 'http://127.0.0.1:3000'
checks=[]; errors=[]
def check(name):checks.append(name);print('PASS',name,flush=True)
def goto(page,path):page.goto(BASE+path,wait_until='networkidle')
def saved(page):expect(page.get_by_role('status').filter(has_text='Draft saved')).to_be_visible()
def upload(page,path,mime='application/pdf'):
 page.get_by_role('button',name='Upload invoice').click()
 expect(page.get_by_role('dialog')).to_be_visible()
 page.locator('input[type=file]').set_input_files({'name':Path(path).name,'mimeType':mime,'buffer':Path(path).read_bytes()})
 expect(page.get_by_role('dialog')).not_to_be_visible(timeout=15000)
 expect(page.locator('#SupplierName')).to_be_visible()
 expect(page.locator('#SupplierName')).to_be_enabled(timeout=15000)
with sync_playwright() as p:
 browser=p.chromium.launch(executable_path=os.environ.get('INVOICEDESK_CHROMIUM','/usr/bin/chromium'),headless=True,args=['--no-sandbox'])
 ctx=browser.new_context(viewport={'width':1440,'height':900},accept_downloads=True)
 page=ctx.new_page();page.on('pageerror',lambda e:errors.append(str(e)));browser_login(page,BASE)
 goto(page,'/invoices');expect(page.locator('tbody tr')).to_have_count(4)
 assert page.evaluate('getComputedStyle(document.body).backgroundColor')=='rgb(246, 248, 252)'
 page.locator('h1').evaluate('(el)=>el.blur()');page.screenshot(path=str(OUT/'inbox-desktop.png'),full_page=True)
 check('Fresh seed: four invoices, real styles, populated inbox screenshot')
 page.get_by_role('textbox',name='Search supplier or invoice number').fill('Cedar')
 page.get_by_role('button',name='Apply filters').click();expect(page.locator('tbody tr')).to_have_count(1)
 page.get_by_role('link',name='Review CO-2026-072').click();expect(page.locator('h1')).to_contain_text('CO-2026-072')
 cedar_url=page.url
 page.get_by_role('link',name='Back to invoices').click();expect(page.get_by_role('textbox',name='Search supplier or invoice number')).to_have_value('Cedar')
 check('Search and return-to-inbox preserve filters')
 page.get_by_role('link',name='Review CO-2026-072').click();expect(page.locator('h1')).to_contain_text('CO-2026-072')
 expect(page.locator('.validation-summary')).to_contain_text('should be 60.00')
 page.wait_for_timeout(500) # PDF plugin painting, not an application assertion.
 page.screenshot(path=str(OUT/'review-issue-desktop.png'),full_page=True)
 page.get_by_role('button',name='Approve invoice').click();expect(page.get_by_role('alert')).to_contain_text('Approval blocked')
 page.locator('#Total').fill('60');page.locator('#Total').press('Tab')
 page.get_by_role('button',name='Save draft',exact=True).click();saved(page)
 page.reload(wait_until='networkidle');expect(page.locator('#Total')).to_have_value('60')
 check('Totals discrepancy blocks approval; correction saves and survives reload')
 page.get_by_role('button',name='Approve invoice').click();expect(page.locator('.approved-actions')).to_be_visible();expect(page.locator('#Total')).to_be_disabled()
 with page.expect_download() as download:page.locator('.approved-actions').get_by_role('button',name='Download CSV').click()
 csv_path=download.value.path(); csv=Path(csv_path).read_text();assert ',50.00,10.00,0.00,60.00' in csv
 expect(page.locator('.review-bottom-grid')).to_contain_text('CSV downloaded')
 page.locator('.review-bottom-grid').screenshot(path=str(OUT/'approved-export-desktop.png'))
 check('Approval locks fields; CSV contains corrected revision; download activity visible')
 page.get_by_role('button',name='Reopen as new revision').click();expect(page.locator('.eyebrow')).to_contain_text('REVISION 2')
 page.locator('#SupplierName').fill('Cedar Office revised');page.locator('#SupplierName').press('Tab');page.get_by_role('button',name='Save draft',exact=True).click();saved(page)
 with page.expect_download() as download:page.get_by_role('button',name='Download CSV r1').click()
 assert Path(download.value.path()).read_text()==csv
 check('Reopen creates revision 2; revision 1 export remains byte-identical')
 goto(page,'/invoices?q=Northstar');page.get_by_role('link',name='Review NS-2026-104').click();expect(page.locator('h1')).to_contain_text('NS-2026-104')
 north_url=page.url
 other=ctx.new_page();other.goto(north_url,wait_until='networkidle');expect(other.locator('#SupplierName')).to_have_value('Northstar Studio')
 page.locator('#SupplierName').fill('Northstar Studio reviewed');page.locator('#SupplierName').press('Tab');page.get_by_role('button',name='Save draft',exact=True).click();saved(page)
 other.locator('#SupplierName').fill('Stale tab edit');other.locator('#SupplierName').press('Tab');other.get_by_role('button',name='Save draft',exact=True).click()
 expect(other.get_by_role('alert')).to_contain_text('another tab');expect(other.locator('#SupplierName')).to_have_value('Stale tab edit');other.close()
 check('Stale browser tab is rejected without losing its unsaved text')
 page.locator('#SupplierName').fill('Unsaved navigation check');page.locator('#SupplierName').press('Tab');page.once('dialog',lambda dialog:dialog.dismiss());page.get_by_role('link',name='Back to invoices').click();expect(page.locator('#SupplierName')).to_have_value('Unsaved navigation check')
 page.locator('#SupplierName').fill('Northstar Studio');page.locator('#SupplierName').press('Tab');page.get_by_role('button',name='Save draft',exact=True).click();saved(page)
 check('Unsaved navigation confirmation can keep the user on the edited invoice')
 goto(page,'/invoices');upload(page,ROOT/'samples/northstar.pdf');expect(page.locator('.notice').filter(has_text='Identical document found')).to_be_visible();assert page.url.split('?')[0]==north_url.split('?')[0]
 check('Exact Northstar PDF re-upload opens the existing record')
 goto(page,'/invoices');upload(page,ROOT/'samples/unknown.pdf');expect(page.locator('.extraction-note')).to_contain_text('Manual entry');expect(page.locator('#SupplierName')).to_have_value('');expect(page.locator('#InvoiceNumber')).to_have_value('');expect(page.locator('#Currency')).to_have_value('');expect(page.locator('.line-item')).to_have_count(0)
 check('Unknown PDF shows empty manual entry; no invented extraction')
 page.locator('#SupplierName').fill('Meadow Print');page.locator('#InvoiceNumber').fill('MP-2026-011');page.locator('#Currency').select_option('USD');page.locator('#InvoiceDate').fill('2026-10-01');page.get_by_role('button',name='Add line').click();page.locator('#Lines-0-Description').fill('Print samples');page.locator('#Lines-0-Quantity').fill('1');page.locator('#Lines-0-UnitPrice').fill('22');page.locator('#Lines-0-UnitPrice').press('Tab');page.locator('#Tax').fill('0');page.locator('#Discount').fill('0');page.get_by_role('button',name='Use calculated totals').click();page.get_by_role('button',name='Approve invoice').click();expect(page.locator('.approved-actions')).to_be_visible()
 check('Manual-entry invoice can be completed, calculated, and approved')
 goto(page,'/invoices');page.get_by_role('button',name='Upload invoice').click();expect(page.get_by_role('dialog')).to_be_visible();page.locator('input[type=file]').set_input_files({'name':'not-an-invoice.png','mimeType':'image/png','buffer':b'not a PDF'});expect(page.get_by_role('alert')).to_contain_text('signature');page.keyboard.press('Escape');expect(page.get_by_role('dialog')).not_to_be_visible()
 page.get_by_role('button',name='Upload invoice').click();expect(page.get_by_role('dialog')).to_be_visible();page.keyboard.press('Escape');expect(page.get_by_role('dialog')).not_to_be_visible()
 check('Malformed image upload reports useful error; Escape closes modal and it reopens on the same page')
 # Four distinct but still synthetic PDFs exercise unknown intake and real pagination.
 with tempfile.TemporaryDirectory() as temp:
  for i in range(4):
   file=Path(temp)/f'unknown-pagination-{i}.pdf';file.write_bytes((ROOT/'samples/unknown.pdf').read_bytes()+f'\n% synthetic verification variant {i}\n'.encode());goto(page,'/invoices');upload(page,file)
 goto(page,'/invoices');expect(page.locator('.pagination')).to_contain_text('of 9 invoices');page.get_by_role('link',name='Next →').click();expect(page.locator('.pagination')).to_contain_text('Page 2 of 2');expect(page.locator('tbody tr')).to_have_count(1)
 check('Nine persisted invoices paginate across two pages')
 goto(page,'/invoices?q=no-supplier-matches-this');expect(page.get_by_role('heading',name='No matching invoices')).to_be_visible();page.screenshot(path=str(OUT/'empty-search-desktop.png'),full_page=True)
 check('Empty search has a working clear-filters action')
 page.get_by_role('link',name='Clear filters').click();expect(page.locator('tbody tr')).to_have_count(8)
 # Narrow-screen overflow, menu disclosure, and review form are checked on actual pages.
 mobile=ctx.new_page();mobile.set_viewport_size({'width':390,'height':844})
 for path,name in [('/invoices','inbox-mobile'),('/','overview-mobile'),('/activity','activity-mobile')]:
  goto(mobile,path);assert mobile.evaluate('document.documentElement.scrollWidth <= innerWidth'),path
  mobile.locator('h1').evaluate('(el)=>el.blur()');mobile.screenshot(path=str(OUT/(name+'.png')),full_page=True)
 mobile.get_by_role('button',name='Menu').click();expect(mobile.get_by_role('navigation',name='Main navigation')).to_be_visible();mobile.get_by_role('link',name='Invoices',exact=True).click();expect(mobile.locator('h1')).to_contain_text('Invoices')
 mobile.goto(cedar_url,wait_until='networkidle');expect(mobile.locator('#SupplierName')).to_be_visible();assert mobile.evaluate('document.documentElement.scrollWidth <= innerWidth');mobile.screenshot(path=str(OUT/'review-mobile.png'),full_page=True)
 mobile.locator('#SupplierName').focus();mobile.keyboard.press('Tab');assert mobile.evaluate('document.activeElement.id')=='SupplierEmail'
 check('390×844 inbox, overview, activity, and review fit; menu and form keyboard navigation work')
 goto(page,'/');page.locator('h1').evaluate('(el)=>el.blur()');page.screenshot(path=str(OUT/'overview-desktop.png'),full_page=True)
 goto(page,'/activity');expect(page.locator('tbody')).to_contain_text('CSV downloaded');check('Activity page displays persisted review and export events')
 assert not errors,errors
 (ROOT/'docs/ui-results.json').write_text(json.dumps({'checks':checks,'pageErrors':errors,'desktop':[1440,900],'mobile':[390,844]},indent=2)+'\n')
 print(f'{len(checks)} browser checks passed; no page errors.',flush=True)
 browser.close()
