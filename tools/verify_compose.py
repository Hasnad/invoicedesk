"""Check the local Compose stack; --recreate also verifies named-volume persistence."""
import argparse
import json
import re
import subprocess
import urllib.request
import urllib.parse
from auth_helpers import http_login
from local_setup import ROOT, ENV, initialize, bootstrap


def request(url, opener=None):
    with (opener.open(url, timeout=15) if opener else urllib.request.urlopen(url, timeout=15)) as response:
        assert response.status == 200
        return response.read()


def snapshot(values):
    app = f"http://127.0.0.1:{int(values['INVOICEDESK_PORT'])}"
    n8n = f"http://127.0.0.1:{int(values['N8N_PORT'])}"
    assert json.loads(request(app + "/health/live"))["status"] == "live"
    assert json.loads(request(app + "/health/ready"))["status"] == "ready"
    authenticated = http_login(app, values["INVOICEDESK_OWNER_EMAIL"], values["INVOICEDESK_OWNER_PASSWORD"])
    body = request(app + "/invoices", authenticated).decode()
    for supplier in ["Northstar Studio", "Cedar Office", "Harbor Services"]:
        assert supplier in request(app + "/invoices?q=" + urllib.parse.quote(supplier), authenticated).decode()
    ids = sorted(set(re.findall(r'/invoices/([0-9a-f-]{36})', body)))
    assert len(ids) >= 4
    orders = request(app + "/purchase-orders", authenticated).decode()
    assert "PO-NS-2026-104" in orders and "CONSULT" in orders
    sample = request(app + "/samples/northstar.pdf", authenticated)
    assert sample.startswith(b"%PDF-")
    request(n8n + "/healthz/readiness")
    settings = json.loads(request(n8n + "/rest/settings"))["data"]
    assert settings["userManagement"]["showSetupOnFirstLoad"] is False
    print("PASS app live/ready, persisted invoice pages, PDF endpoint, n8n readiness, and configured owner.")
    return ids


if __name__ == "__main__":
    args = argparse.ArgumentParser(description=__doc__)
    args.add_argument("--recreate", action="store_true")
    options = args.parse_args()
    values = initialize()
    bootstrap(values)
    from setup_receiver import setup_receiver
    from verify_receiver import verify, receipt
    setup_receiver(values)
    delivered_id, delivered_hash = verify(values)
    before = snapshot(values)
    compose = ["docker", "compose", "--env-file", str(ENV)]
    subprocess.run(compose + ["exec", "-T", "app", "dotnet", "InvoiceDesk.dll", "--check-image-codecs"], cwd=ROOT, check=True)
    uid = subprocess.check_output(compose + ["exec", "-T", "app", "id", "-u"], cwd=ROOT, text=True).strip()
    assert uid != "0", "The application must not run as root"
    print("PASS application container runs as a non-root user.")
    if options.recreate:
        subprocess.run(compose + ["down"], cwd=ROOT, check=True)
        subprocess.run(compose + ["up", "-d", "--wait", "--wait-timeout", "180"], cwd=ROOT, check=True)
        assert snapshot(values) == before, "Invoice identities changed after container recreation"
        bootstrap(values)
        setup_receiver(values)
        persisted = receipt(delivered_id)
        assert persisted["hash"] == delivered_hash and persisted["duplicates"] == 1
        print("PASS n8n receipt deduplication survives container recreation.")
        print("PASS app invoice identities and n8n owner survive container recreation with named volumes.")
