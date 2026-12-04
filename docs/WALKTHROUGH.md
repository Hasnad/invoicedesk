# Recorded walkthrough

[Watch the captioned MP4](demo/invoicedesk-walkthrough.mp4) · [Text captions](demo/walkthrough.vtt) · [Capture assertions and source commit](demo/walkthrough-results.json)

The 69-second silent, captioned recording shows actual browser actions against the running restricted profile. Its browser frames are unmodified; captions occupy an added strip below the application. The mobile screenshot is captured separately. All invoices are fictional, extraction is deterministic fixture matching, and no provider or webhook call occurs in this recording.

## What it demonstrates

1. Start a private four-invoice workspace without credentials.
2. Add the Cedar Office JPEG; inspect its decoded source beside fixture candidates.
3. Attempt approval with EUR 65.00 and observe rejection: EUR 50.00 + EUR 10.00 must total EUR 60.00.
4. Save the corrected total and reload to prove persistence.
5. Run business checks. The existing Cedar PDF has the same normalized invoice identity; record an explicit reason for reviewing the alternate synthetic source.
6. Approve the valid revision and download its actual CSV.
7. Reopen revision 2, save a fictional supplier edit, and confirm revision 1's CSV remains byte-identical.
8. Inspect activity, then end the visit and verify that source access is revoked.

The recording script also checks the same review at 390×844 with no horizontal page overflow and keyboard focus on the approval action. [Mobile capture](screenshots/portfolio-review-mobile.png). It records nine assertions, page/console errors and the final MP4 hash in the JSON report.

## Reproduce the capture

Requirements: the pinned .NET SDK, restored application packages, Python Playwright, Chromium, FFmpeg with libx264/libass, and ffprobe. Browser tooling is optional for running InvoiceDesk itself.

```sh
# Install capture tooling in a suitable Python environment if needed:
python3 -m pip install playwright
python3 -m playwright install ffmpeg

# In one terminal, start a separate restricted test instance:
python3 tools/run_demo.py --url http://127.0.0.1:3003 --data-dir /tmp/invoicedesk-capture

# In another terminal, with Chromium and system ffmpeg/ffprobe available:
python3 tools/record_walkthrough.py --base http://127.0.0.1:3003
```

`INVOICEDESK_CHROMIUM` overrides `/usr/bin/chromium`. The capture accepts only loopback HTTP URLs and requires the restricted sample profile. It creates its own visitor session and ends that visit after recording; it never resets an account workspace. Repeat starts remain subject to the demo's three-starts/minute/IP limit.

The output is a 60–90 second H.264 MP4 with captions, WebVTT, three desktop screenshots, one mobile screenshot and a verification report. `--pause-scale` adjusts reading pauses within 0.5–1.5 times their defaults; action waits and assertions still use the real app. Failed assertions or a duration outside 60–90 seconds fail the capture. The script does not modify application DOM, inject a successful response or synthesize document fields.

## Recovery evidence beyond the video

The restricted profile intentionally disables integrations. Actual failed-delivery recovery is demonstrated separately by the [normal local receiver checks](WEBHOOK_DELIVERY.md): stop the receiver, queue a signed approved revision, inspect its failure, re-enable/retry, then verify the same JSON and deduplicated PostgreSQL receipt. [Failed delivery](screenshots/webhook-failed-desktop.png) · [Delivered receipt history](screenshots/webhook-delivered-desktop.png).

The [queue/restart verifier](EXTRACTION_JOBS.md) injects explicitly synthetic persisted queued/failed/expired-lease states into a disposable stopped app, then exercises UI cancellation/retry and an actual process restart. These checks represent controlled fault injection, not a measured live-provider outage.
