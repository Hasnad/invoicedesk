"""Exercise the private local HMAC gateway and durable n8n deduplication with synthetic data."""
import hashlib
import hmac
import json
import subprocess
import time
import uuid
from datetime import datetime, timezone
from local_setup import ENV, ROOT, initialize
from setup_receiver import setup_receiver


def compose(*args, input=None):
    return subprocess.check_output(["docker", "compose", "--env-file", str(ENV), *args], cwd=ROOT, input=input, text=True, stderr=subprocess.PIPE)


def receipt(delivery_id):
    delivery_id = str(uuid.UUID(str(delivery_id)))
    output = compose("exec", "-T", "postgres", "psql", "-U", "n8n", "-d", "n8n", "-tA", "-c",
                     f"SELECT json_build_object('hash',payload_hash,'duplicates',duplicate_count,'payload',payload)::text FROM invoicedesk.receipts WHERE delivery_id='{delivery_id}'::uuid")
    return json.loads(output) if output.strip() else None


def post(values, delivery_id, body, bad_signature=False):
    stamp = str(int(time.time()))
    digest = hashlib.sha256(body.encode()).hexdigest()
    signing = f"v1\nlocaln8n\n{stamp}\n{delivery_id}\n{digest}"
    signature = "v1=" + hmac.new(values["INVOICEDESK_WEBHOOK_KEY"].encode(), signing.encode(), hashlib.sha256).hexdigest()
    headers = {"Content-Type": "application/json", "Idempotency-Key": str(delivery_id), "X-InvoiceDesk-Delivery": str(delivery_id),
               "X-InvoiceDesk-Key-Id": "localn8n", "X-InvoiceDesk-Timestamp": stamp,
               "X-InvoiceDesk-Signature": "v1=" + "0" * 64 if bad_signature else signature}
    # Receiver has no published port. Run the HTTP client in the local n8n network.
    javascript = "let s=''; process.stdin.on('data',c=>s+=c); process.stdin.on('end',async()=>{try{const q=JSON.parse(s); const r=await fetch('http://receiver:8090/invoices',{method:'POST',headers:q.headers,body:q.body,signal:AbortSignal.timeout(18000)});console.log(JSON.stringify({status:r.status,body:await r.text()}));}catch(e){process.exitCode=1;console.error('Local receiver request failed');}});"
    return json.loads(compose("exec", "-T", "n8n", "node", "-e", javascript, input=json.dumps({"headers": headers, "body": body})))


def synthetic_payload(delivery_id):
    return {"schemaVersion": 1, "deliveryId": str(delivery_id), "workspaceId": str(uuid.uuid4()), "invoiceId": str(uuid.uuid4()), "revisionId": str(uuid.uuid4()),
            "revision": 1, "approvedUtc": datetime.now(timezone.utc).isoformat().replace('+00:00', 'Z'),
            "invoice": {"supplierName": "Synthetic Receiver Check", "supplierEmail": "billing@fictional.example", "invoiceNumber": "SYNTHETIC-RECEIVER-01",
                        "invoiceDate": "2026-12-01", "dueDate": "2026-12-31", "currency": "USD", "subtotal": 25, "tax": 0, "discount": 0, "total": 25,
                        "lines": [{"description": "Fictional local verification", "quantity": 1, "unitPrice": 25, "lineTotal": 25}]}}


def verify(values):
    delivery_id = uuid.uuid4(); payload = synthetic_payload(delivery_id); body = json.dumps(payload, separators=(',', ':'))
    assert post(values, delivery_id, body, bad_signature=True)["status"] == 401
    assert receipt(delivery_id) is None
    first = post(values, delivery_id, body); assert first["status"] == 200, f"Receiver returned HTTP {first['status']}"
    assert json.loads(first["body"])["accepted"] is True
    initial = receipt(delivery_id); assert initial["duplicates"] == 0 and initial["payload"] == payload
    repeat = post(values, delivery_id, body); assert repeat["status"] == 200
    assert json.loads(repeat["body"])["duplicateCount"] == 1
    altered = dict(payload); altered['invoice'] = dict(payload['invoice'], supplierName='Changed synthetic payload')
    assert post(values, delivery_id, json.dumps(altered, separators=(',', ':')))["status"] == 409
    unchanged = receipt(delivery_id); assert unchanged["payload"] == payload and unchanged["duplicates"] == 1 and unchanged["hash"] == initial["hash"]
    print("PASS private receiver: signature rejection, committed n8n acknowledgement, stable-key deduplication, payload conflict rejection.")
    return str(delivery_id), initial["hash"]


if __name__ == "__main__":
    values = initialize(); setup_receiver(values); verify(values)
