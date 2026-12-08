"""P01 / V01: run the automated tests against a real PostgreSQL database and print a plain summary.

Run from the repository root, in a PowerShell window where .env has been loaded:
    python scripts/p01_v01.py

It runs `dotnet test` (Release), reads the .trx result file, prints every test with its outcome,
and exits with code 0 only when at least one test ran and none failed.
"""

import os
import subprocess
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

NS = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}


def main():
    if not os.environ.get("ConnectionStrings__Default"):
        print("ConnectionStrings__Default is not set. Load your .env file in this PowerShell window first.")
        return 2

    root = Path(__file__).resolve().parent.parent
    results = root / "artifacts" / "test-results"
    results.mkdir(parents=True, exist_ok=True)
    trx = results / "p01.trx"
    if trx.exists():
        trx.unlink()

    command = [
        "dotnet", "test", "tests/Logistics.Tests", "-c", "Release",
        "--logger", "trx;LogFileName=p01.trx",
        "--results-directory", str(results),
    ]
    completed = subprocess.run(command, cwd=root)

    if not trx.exists():
        print("No result file was produced. The tests did not run (build error?).")
        return 2

    tree = ET.parse(trx)
    rows = []
    for result in tree.getroot().iterfind(".//t:UnitTestResult", NS):
        rows.append((result.get("testName"), result.get("outcome")))
    rows.sort()

    print()
    print("=" * 72)
    print("P01 / V01  automated tests against real PostgreSQL")
    print("=" * 72)
    for name, outcome in rows:
        print(f"{outcome:<10} {name}")

    total = len(rows)
    passed = sum(1 for _, o in rows if o == "Passed")
    failed = sum(1 for _, o in rows if o == "Failed")
    other = total - passed - failed
    print("-" * 72)
    print(f"total={total} passed={passed} failed={failed} other={other}")

    ok = total > 0 and failed == 0 and other == 0 and completed.returncode == 0
    print("P01/V01 RESULT:", "PASS" if ok else "FAIL")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
