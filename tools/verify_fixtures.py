"""Verify committed synthetic assets without third-party Python dependencies."""
import hashlib
import json
from pathlib import Path

samples = Path(__file__).resolve().parents[1] / "samples"
manifest = json.loads((samples / "manifest.json").read_text())
seen = set()
for fixture in manifest:
    source = samples / fixture["file"]
    assert source.is_file(), source
    assert hashlib.sha256(source.read_bytes()).hexdigest() == fixture["sha256"], source
    assert fixture["sha256"] not in seen, "Duplicate manifest hash"
    seen.add(fixture["sha256"])
    if fixture["expected"]:
        data = json.loads((samples / fixture["expected"]).read_text())
        assert data["currency"] in {"BDT", "USD", "EUR", "GBP"}
        assert data["lines"], source
print(f"Verified {len(manifest)} synthetic document hashes and candidate files.")
