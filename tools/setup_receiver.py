"""Provision only the named synthetic receiver workflow on local Compose n8n."""
import copy
import http.cookiejar
import json
from pathlib import Path
import subprocess
import urllib.error
import urllib.request

ROOT = Path(__file__).resolve().parents[1]
NAME = "InvoiceDesk Synthetic Receiver v1"


def setup_receiver(values):
    # No passwords in argv, terminal output, tracked workflow or shell interpolation.
    password = values["INVOICEDESK_RECEIPTS_PASSWORD"].replace("'", "''")
    sql = "DO $$ BEGIN IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname='invoicedesk_receiver') THEN CREATE ROLE invoicedesk_receiver LOGIN; END IF; END $$;\n"
    sql += f"ALTER ROLE invoicedesk_receiver PASSWORD '{password}';\n"
    sql += (ROOT / "integrations/n8n/receipts.sql").read_text()
    subprocess.run(["docker", "compose", "--env-file", str(ROOT / ".env.local"), "exec", "-T", "postgres", "psql", "-U", "n8n", "-d", "n8n", "-v", "ON_ERROR_STOP=1", "-q"], cwd=ROOT, input=sql, text=True, check=True, stdout=subprocess.DEVNULL, stderr=subprocess.PIPE)
    base = f"http://127.0.0.1:{int(values.get('N8N_PORT', '5678'))}"
    opener = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))

    def api(path, data=None, method=None):
        request = urllib.request.Request(base + "/rest" + path, data=json.dumps(data).encode() if data is not None else None,
                                         headers={"Content-Type": "application/json"}, method=method)
        try:
            with opener.open(request, timeout=30) as response:
                return json.load(response)
        except urllib.error.HTTPError as error:
            raise RuntimeError(f"Local receiver setup {path.split('?')[0]} returned HTTP {error.code}. No credentials were printed.") from None

    api("/login", {"emailOrLdapLoginId": values["N8N_OWNER_EMAIL"], "password": values["N8N_OWNER_PASSWORD"]})
    workflows = api("/workflows")["data"]
    existing = [w for w in workflows if w["name"] == NAME]
    if len(existing) > 1:
        raise RuntimeError("More than one managed receiver workflow exists; resolve duplicate names in local n8n.")
    if existing:
        if not existing[0].get("active"):
            raise RuntimeError("Existing receiver workflow is unpublished. Review and publish it in local n8n; setup preserves your changes.")
        print("Preserved the published local InvoiceDesk receiver workflow.")
        return
    credentials = api("/credentials")["data"]

    def credential(name, kind, data):
        matching = [c for c in credentials if c["name"] == name and c["type"] == kind]
        if len(matching) > 1:
            raise RuntimeError("Duplicate managed credential names; review local n8n credentials.")
        if matching:
            return matching[0]["id"]
        return api("/credentials", {"name": name, "type": kind, "data": data})["data"]["id"]

    header = credential("InvoiceDesk Receiver Header v1", "httpHeaderAuth", {"name": "X-InvoiceDesk-Receiver-Token", "value": values["INVOICEDESK_RECEIVER_TOKEN"]})
    postgres = credential("InvoiceDesk Receipts v1", "postgres", {"host": "postgres", "port": 5432, "database": "n8n", "user": "invoicedesk_receiver", "password": values["INVOICEDESK_RECEIPTS_PASSWORD"], "ssl": "disable"})
    workflow = copy.deepcopy(json.loads((ROOT / "integrations/n8n/approved-invoice-receiver.json").read_text()))
    workflow["nodes"][0]["credentials"]["httpHeaderAuth"]["id"] = header
    workflow["nodes"][1]["credentials"]["postgres"]["id"] = postgres
    created = api("/workflows", workflow)["data"]
    api(f"/workflows/{created['id']}/activate", {"versionId": created["versionId"]})
    print("Created and published the local signed-invoice receipt workflow with restricted Postgres credentials.")
