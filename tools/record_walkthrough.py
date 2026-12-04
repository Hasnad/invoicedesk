"""Record actual synthetic browser actions and captions; requires Playwright, Chromium and FFmpeg.
Run against an isolated restricted profile: python3 tools/record_walkthrough.py --base http://127.0.0.1:3003
"""
import argparse
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import subprocess
import tempfile
import time
from urllib.parse import urlparse
from playwright.sync_api import sync_playwright, expect

ROOT = Path(__file__).resolve().parents[1]
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--base', default='http://127.0.0.1:3003')
parser.add_argument('--pause-scale', type=float, default=1)
args = parser.parse_args()
url = urlparse(args.base)
if url.scheme != 'http' or url.hostname not in ('localhost', '127.0.0.1', '::1'):
    parser.error('Record only a loopback synthetic test instance.')
if not 0.5 <= args.pause_scale <= 1.5:
    parser.error('Pause scale must be 0.5–1.5.')
BASE = args.base.rstrip('/')
OUT, SHOTS = ROOT / 'docs/demo', ROOT / 'docs/screenshots'
OUT.mkdir(exist_ok=True); SHOTS.mkdir(exist_ok=True)
chapters, checks, errors, console_errors = [], [], [], []

def chapter(text, seconds):
    chapters.append({'startSeconds': round(time.monotonic() - started, 2), 'caption': text})
    print('RECORD', text, flush=True)
    page.wait_for_timeout(seconds * 1000 * args.pause_scale)

def passed(text):
    checks.append(text); print('PASS', text, flush=True)

def stamp(seconds, separator='.'):
    milliseconds = round(seconds * 1000)
    return f'{milliseconds // 3600000:02}:{milliseconds // 60000 % 60:02}:{milliseconds // 1000 % 60:02}{separator}{milliseconds % 1000:03}'

with tempfile.TemporaryDirectory(prefix='invoicedesk-recording-') as temporary, sync_playwright() as pw:
    browser = pw.chromium.launch(executable_path=os.environ.get('INVOICEDESK_CHROMIUM', '/usr/bin/chromium'), headless=True, args=['--no-sandbox'])
    context = browser.new_context(viewport={'width': 1440, 'height': 900}, record_video_dir=temporary, record_video_size={'width': 1440, 'height': 900}, accept_downloads=True)
    started = time.monotonic(); page = context.new_page(); video = page.video
    page.on('pageerror', lambda error: errors.append(str(error)))
    page.on('console', lambda message: console_errors.append(message.text) if message.type == 'error' else None)
    page.goto(BASE + '/demo', wait_until='networkidle')
    expect(page.get_by_role('heading', name='Your own invoice workspace')).to_be_visible()
    chapter('A private, temporary workspace. Packaged synthetic invoices; no API keys.', 4)
    page.get_by_role('button', name='Start private demo').click(); page.wait_for_url('**/invoices'); expect(page.locator('tbody tr')).to_have_count(4)
    page.screenshot(path=str(SHOTS / 'portfolio-inbox-desktop.png'), full_page=True)
    passed('Started a private four-invoice workspace without credentials')
    chapter('The inbox shows persisted review states and validation issues.', 5)
    page.get_by_role('button', name='Add sample').click(); page.locator('#demo-fixture').select_option('cedar-scan.jpg'); page.get_by_role('button', name='Add selected sample').click()
    expect(page.locator('#SupplierName')).to_be_enabled(timeout=15000)
    expect(page.locator('.image-view img')).to_be_visible(); assert page.locator('.image-view img').evaluate('(image)=>image.complete && image.naturalWidth > 0')
    expect(page.locator('.extraction-note')).to_contain_text('packaged fixture'); expect(page.locator('#Total')).to_have_value('65')
    invoice_id = page.url.split('?')[0].rsplit('/', 1)[1]
    assert context.request.get(BASE + '/documents/' + invoice_id).headers['content-type'].startswith('image/jpeg')
    page.screenshot(path=str(SHOTS / 'portfolio-review-desktop.png'), full_page=True)
    passed('Decoded the actual JPEG beside truthful fixture candidates')
    chapter('Compare the source with simulated candidates. The document total is EUR 65.00.', 8)
    page.get_by_role('button', name='Approve invoice').click(); expect(page.get_by_role('alert')).to_contain_text('Approval blocked')
    page.locator('#Total').scroll_into_view_if_needed()
    chapter('Approval is blocked: 50.00 subtotal + 10.00 tax should equal EUR 60.00.', 5)
    page.locator('#Total').fill('60'); page.locator('#Total').press('Tab'); page.get_by_role('button', name='Save draft', exact=True).click()
    expect(page.get_by_role('status').filter(has_text='Draft saved')).to_be_visible(); page.reload(wait_until='networkidle'); expect(page.locator('#Total')).to_have_value('60')
    page.locator('#Total').scroll_into_view_if_needed(); passed('Blocked invalid arithmetic; saved correction survived a browser reload')
    chapter('A human corrects the total and saves. Reload preserves the EUR 60.00 draft.', 5)
    page.get_by_role('button', name='Run business checks').click(); expect(page.locator('.business-report')).to_contain_text('BusinessDuplicate')
    page.locator('#exception-reason').fill('Alternate-format synthetic sample reviewed for this demonstration; not a second payment.')
    passed('Explicitly reviewed the business duplicate across PDF and JPEG sources')
    chapter('Same invoice, different source bytes: review the duplicate and explain the exception.', 4)
    page.get_by_role('button', name='Approve invoice').click(); expect(page.locator('.approved-actions')).to_be_visible()
    expect(page.get_by_role('heading', name='Approved details')).to_be_visible(); page.locator('.approved-actions').scroll_into_view_if_needed()
    page.screenshot(path=str(SHOTS / 'portfolio-approved-desktop.png'), full_page=True)
    passed('Approval locked revision 1 and created its immutable evidence')
    chapter('Approve the validated revision. Its fields and export snapshot are locked.', 5)
    with page.expect_download() as downloaded:
        page.locator('.approved-actions').get_by_role('button', name='Download CSV').click()
    csv = Path(downloaded.value.path()).read_bytes(); assert b',50.00,10.00,0.00,60.00' in csv
    assert context.request.get(BASE + f'/exports/{invoice_id}/1').body() == csv
    passed('Downloaded the actual corrected CSV and confirmed stable revision bytes')
    chapter('Download the actual CSV: EUR 60.00, matching the approved revision.', 3)
    page.get_by_role('button', name='Reopen as new revision').click(); expect(page.locator('#Total')).to_be_enabled(); expect(page.locator('.revision-tag')).to_have_text('r2')
    page.locator('#SupplierName').fill('Cedar Office — fictional revised draft'); page.locator('#SupplierName').press('Tab'); page.get_by_role('button', name='Save draft', exact=True).click()
    expect(page.get_by_role('status').filter(has_text='Draft saved')).to_be_visible()
    chapter('Reopening creates revision 2. The earlier approved record stays intact.', 5)
    assert context.request.get(BASE + f'/exports/{invoice_id}/1').body() == csv
    page.get_by_role('heading', name='Revision & export history').scroll_into_view_if_needed()
    expect(page.get_by_role('button', name='Download CSV r1')).to_be_visible()
    passed('Saving revision 2 preserved the exact revision-1 CSV bytes')
    chapter('Revision history keeps the earlier CSV available; byte equality was verified.', 5)
    page.get_by_role('navigation').get_by_role('link', name='Activity', exact=True).click()
    expect(page.locator('main')).to_contain_text('CSV downloaded'); expect(page.locator('main')).to_contain_text('Reopened for review')
    chapter('Activity records review, approval, export and reopen actions.', 9)
    # Capture mobile separately; retain the desktop video's original frame dimensions.
    mobile_context = browser.new_context(storage_state=context.storage_state(), viewport={'width': 390, 'height': 844})
    mobile = mobile_context.new_page()
    mobile.on('pageerror', lambda error: errors.append(str(error)))
    mobile.on('console', lambda message: console_errors.append(message.text) if message.type == 'error' else None)
    mobile.goto(BASE + f'/invoices/{invoice_id}', wait_until='networkidle')
    assert mobile.evaluate('document.documentElement.scrollWidth <= innerWidth')
    mobile.locator('#Total').scroll_into_view_if_needed(); mobile.get_by_role('button', name='Approve invoice').focus()
    assert mobile.get_by_role('button', name='Approve invoice').evaluate('(element)=>element===document.activeElement')
    mobile.screenshot(path=str(SHOTS / 'portfolio-review-mobile.png'), full_page=True)
    mobile_context.close()
    passed('Review fit 390px and supported keyboard focus')
    page.get_by_role('button', name='End demo visit').click(); page.wait_for_url('**/demo')
    assert context.request.get(BASE + '/documents/' + invoice_id).status == 401
    passed('End visit revoked source access to the temporary workspace')
    chapter('End visit clears the workspace. Live AI and webhooks stayed disabled.', 3)
    assert not errors, errors
    assert not console_errors, console_errors
    context.close(); raw = Path(video.path()); browser.close()
    duration = float(subprocess.check_output(['ffprobe', '-v', 'error', '-show_entries', 'format=duration', '-of', 'default=nw=1:nk=1', str(raw)], text=True))
    if not 60 <= duration <= 90: raise RuntimeError(f'Recording was {duration:.1f}s; adjust --pause-scale to keep the walkthrough within 60–90s.')
    vtt, srt = ['WEBVTT\n'], []
    for i, item in enumerate(chapters):
        end = chapters[i+1]['startSeconds'] if i+1 < len(chapters) else duration
        vtt.append(f"{stamp(item['startSeconds'])} --> {stamp(end)}\n{item['caption']}\n")
        srt.append(f"{i+1}\n{stamp(item['startSeconds'], ',')} --> {stamp(end, ',')}\n{item['caption']}\n")
    (OUT / 'walkthrough.vtt').write_text('\n'.join(vtt).rstrip() + '\n')
    captions = Path(temporary) / 'captions.srt'; captions.write_text('\n'.join(srt) + '\n')
    target = OUT / 'invoicedesk-walkthrough.mp4'
    # Captions occupy an added strip below the unchanged browser frames.
    filters = f"pad=iw:ih+80:0:0:color=0x172033,subtitles=filename='{captions}':force_style='FontName=DejaVu Sans,FontSize=7,PrimaryColour=&HFFFFFF,Outline=0,Alignment=2,MarginV=5'"
    subprocess.run(['ffmpeg', '-y', '-hide_banner', '-loglevel', 'error', '-i', str(raw), '-vf', filters, '-r', '15', '-c:v', 'libx264', '-preset', 'fast', '-crf', '26', '-pix_fmt', 'yuv420p', '-an', '-movflags', '+faststart', str(target)], check=True)
    encoded_duration = float(subprocess.check_output(['ffprobe', '-v', 'error', '-show_entries', 'format=duration', '-of', 'default=nw=1:nk=1', str(target)], text=True))
    report = {'recordedUtc': datetime.now(timezone.utc).isoformat(), 'applicationSourceCommit': subprocess.check_output(['git', 'rev-parse', 'HEAD'], cwd=ROOT, text=True).strip(), 'profile': 'Restricted synthetic demo; no provider/network integration', 'durationSeconds': round(encoded_duration, 2), 'desktopViewport': [1440, 900], 'mobileViewport': [390, 844], 'videoSize': [1440, 980], 'audio': 'None; captions included in MP4 and WebVTT', 'captureNotes': 'Desktop browser video with an added caption strip; mobile screenshot captured separately. No application DOM or business responses modified.', 'sha256': hashlib.sha256(target.read_bytes()).hexdigest(), 'checks': checks, 'pageErrors': errors, 'consoleErrors': console_errors, 'chapters': chapters}
    (OUT / 'walkthrough-results.json').write_text(json.dumps(report, indent=2) + '\n')
    print(f'PASS saved {duration:.1f}s walkthrough ({target.stat().st_size:,} bytes)', flush=True)
