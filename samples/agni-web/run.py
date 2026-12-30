"""Run a local evaluation of Agni.Web and Agni.Watch using invented data."""
import argparse
from http.client import HTTPException
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

sys.dont_write_bytecode = True

from build import REVIEW, prepare
from components import components
from report import save
from tour import tour


def proposal(work, name):
    result = subprocess.run(["dotnet", "bin/Example.dll"], cwd=work / name, capture_output=True,
                            timeout=35, text=True, encoding="utf-8")
    if result.returncode != 1 or "needs a human-reviewed permission file" not in result.stderr:
        raise RuntimeError(f"{name} did not reach the expected human review step.")
    pending = json.loads(result.stdout)
    rules = pending["rules"]
    if pending["actionReview"] is not None or pending["publicReview"] is not None:
        raise RuntimeError("A review decision was present in a fresh proposal.")
    if name == "permissions":
        actual = {a["name"] for r in rules["routes"] for a in r["actions"]}
        if actual != {"catalog", "order", "receipt", "leave", "stock", "start", "revise", "discard", "days", "count"}:
            raise RuntimeError("The expected record permissions changed.")
        print(f"  {len(actual)} record actions · {len(rules['publicAddresses'])} public addresses")
    else:
        ops = rules["operations"]
        if [len(ops[key]) for key in ("files", "changes", "calls", "callRoutes")] != [1, 1, 3, 3]:
            raise RuntimeError("The service declarations changed.")
        print("  Private files · saved changes · three outside calls")
    return result.stderr.strip()


def evaluate(args):
    with tempfile.TemporaryDirectory(prefix="agni-web-") as directory:
        work = Path(directory).resolve()
        prepare(work)
        print("\nOperator review · Both sites must stay closed")
        permissions = proposal(work, "permissions")
        services = proposal(work, "services")
        commands = json.loads(subprocess.check_output(["dotnet", REVIEW], cwd=work, timeout=30))
        if set(commands) != {"Sqlite", "Postgres", "SqlServer"}:
            raise RuntimeError("Incomplete provider coverage.")
        print("  Three provider previews · empty account permission lists rejected")
        print("  Two reviewers required · listing one person twice refused")
        checks = components(work) if args.components else {}
        requests, reports = tour(work / "quickstart", args.interactive, args.monitor)
    report = save(requests, reports, permissions, services, commands, args.monitor, checks)
    print(f"\n{len(requests)} HTTP outcomes matched. The temporary site and data were removed.")
    print(f"Open the local report in your browser\n{report.as_uri()}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--interactive", action="store_true", help="Keep the shop open for guided visits.")
    parser.add_argument("--monitor", action="store_true", help="Start the alarm watcher. It can check Microsoft's public .NET release list.")
    parser.add_argument("--components", action="store_true", help="Also run the six focused, in-house component groups.")
    options = parser.parse_args()
    if os.name != "nt":
        os.umask(0o077)
    try:
        evaluate(options)
    except (OSError, HTTPException, ValueError, KeyError, RuntimeError, subprocess.SubprocessError) as error:
        print(f"Evaluation stopped. {error}", file=sys.stderr)
        sys.exit(1)
    except (EOFError, KeyboardInterrupt):
        print("\nEvaluation cancelled.", file=sys.stderr)
        sys.exit(130)
