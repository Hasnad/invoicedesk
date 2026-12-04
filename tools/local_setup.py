"""Initialize or start the local Compose workspace. Secrets stay in ignored .env.local."""
import argparse
import json
import os
from pathlib import Path
import secrets
import subprocess
import urllib.error
import urllib.request

ROOT = Path(__file__).resolve().parents[1]
ENV = ROOT / ".env.local"


def initialize():
    values = {
        "INVOICEDESK_PORT": "5080",
        "INVOICEDESK_OWNER_EMAIL": "owner@invoicedesk.example",
        "INVOICEDESK_OWNER_PASSWORD": "Owner-Aa1!" + secrets.token_urlsafe(24),
        "INVOICEDESK_WEBHOOK_KEY": secrets.token_urlsafe(48),
        "INVOICEDESK_RECEIVER_TOKEN": secrets.token_urlsafe(48),
        "INVOICEDESK_RECEIPTS_PASSWORD": secrets.token_urlsafe(32),
        "N8N_PORT": "5678",
        "TZ": "Asia/Dhaka",
        "POSTGRES_PASSWORD": secrets.token_urlsafe(32),
        "N8N_ENCRYPTION_KEY": secrets.token_hex(32),
        "N8N_OWNER_EMAIL": "owner@invoicedesk.example",
        "N8N_OWNER_PASSWORD": "Local-Aa1!" + secrets.token_urlsafe(24),
    }
    try:
        descriptor = os.open(ENV, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600)
    except FileExistsError:
        print("Using existing .env.local; credentials preserved.")
    else:
        with os.fdopen(descriptor, "w") as stream:
            stream.write("# Generated local development settings. Keep with your persistent volumes.\n")
            stream.write("\n".join(f"{key}={value}" for key, value in values.items()) + "\n")
        print("Created .env.local with generated local development credentials.")
    existing = dict(line.split("=", 1) for line in ENV.read_text().splitlines() if line and not line.startswith("#"))
    missing = {key: values[key] for key in ("INVOICEDESK_OWNER_EMAIL", "INVOICEDESK_OWNER_PASSWORD", "INVOICEDESK_WEBHOOK_KEY", "INVOICEDESK_RECEIVER_TOKEN", "INVOICEDESK_RECEIPTS_PASSWORD") if key not in existing}
    if missing:
        with ENV.open("a") as stream:
            stream.write("\n# InvoiceDesk local settings (existing credentials preserved).\n")
            stream.write("\n".join(f"{key}={value}" for key, value in missing.items()) + "\n")
        existing.update(missing)
        print("Added generated InvoiceDesk local settings; existing values preserved.")
    return existing


def bootstrap(values):
    port = int(values.get("N8N_PORT", "5678"))
    if not 1 <= port <= 65535:
        raise ValueError("N8N_PORT must be a valid local port.")
    base = f"http://127.0.0.1:{port}"
    with urllib.request.urlopen(base + "/rest/settings", timeout=15) as response:
        settings = json.load(response)["data"]
    setup = settings.get("userManagement", {}).get("showSetupOnFirstLoad")
    if setup is False:
        print("n8n owner is already configured; existing account preserved.")
        return
    if setup is not True:
        raise RuntimeError("n8n did not return a recognized owner-setup state. Use the local n8n setup screen.")
    payload = {"email": values["N8N_OWNER_EMAIL"], "password": values["N8N_OWNER_PASSWORD"],
               "firstName": "InvoiceDesk", "lastName": "Owner"}
    request = urllib.request.Request(base + "/rest/owner/setup", data=json.dumps(payload).encode(),
                                     headers={"Content-Type": "application/json"}, method="POST")
    try:
        with urllib.request.urlopen(request, timeout=20) as response:
            assert 200 <= response.status < 300
    except urllib.error.HTTPError as error:
        raise RuntimeError(f"n8n owner setup returned HTTP {error.code}; credentials were not printed.") from None
    print("Configured the local n8n owner. Login values are stored in .env.local.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--start", action="store_true", help="Build/start Compose, wait for health, and configure the local n8n owner")
    parser.add_argument("--bootstrap", action="store_true", help="Configure the owner on an already-running local n8n")
    args = parser.parse_args()
    values = initialize()
    if args.start:
        subprocess.run(["docker", "compose", "--env-file", str(ENV), "up", "--build", "-d", "--wait", "--wait-timeout", "180"], cwd=ROOT, check=True)
    if args.start or args.bootstrap:
        bootstrap(values)
        from setup_receiver import setup_receiver
        setup_receiver(values)
    print(f"InvoiceDesk: http://localhost:{values['INVOICEDESK_PORT']}/invoices")
    print(f"n8n: http://localhost:{values['N8N_PORT']}/")
