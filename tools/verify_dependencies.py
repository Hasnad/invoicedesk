"""Fail release verification on package advisories or an incomplete NuGet audit."""
import json
from pathlib import Path
import subprocess

root = Path(__file__).resolve().parents[1]
result = subprocess.run(['dotnet', 'list', 'InvoiceDesk.sln', 'package', '--vulnerable', '--include-transitive', '--format', 'json'], cwd=root, capture_output=True, text=True, check=True)
report = json.loads(result.stdout)
if report.get('problems') or not report.get('projects'):
    raise SystemExit('Dependency audit incomplete; inspect NuGet connectivity and advisory metadata.')
findings = []
for project in report['projects']:
    for framework in project.get('frameworks', []):
        for package in framework.get('topLevelPackages', []) + framework.get('transitivePackages', []):
            for advisory in package.get('vulnerabilities', []):
                findings.append((package['id'], advisory.get('severity'), advisory.get('advisoryurl')))
if findings:
    print(json.dumps(findings, indent=2)); raise SystemExit('Dependency advisories require review before release.')
print('PASS NuGet advisory audit: no reported vulnerable direct or transitive packages.')
