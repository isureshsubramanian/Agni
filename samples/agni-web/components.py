"""Run only the selected in-house groups and show test names without private output."""
import json
import subprocess

from build import BIN, ROOT, run

GROUPS = {
    "F64-access": "Access, requests and identity",
    "F65-data": "Data, files and service calls",
    "F66-browser": "Browser boundaries",
    "F80-encryption": "HTTPS and certificates",
    "F81-secrets": "Secret handling",
    "F85-cookies": "Cookies, forms and sessions",
}


def components(work):
    run(ROOT, "build", "web/tests", "-c", "Release", "-m:1", "-v:q", "--source", work / "feed",
        "--disable-build-servers", "-p:UseSharedCompilation=false")
    runner = BIN / "AgniWeb.Tests/release/AgniWeb.Tests.dll"
    selected = {}
    for group, title in GROUPS.items():
        result = subprocess.run(["dotnet", runner, "--feature", group, "--json"], cwd=work,
                                capture_output=True, timeout=300)
        report = json.loads(result.stdout)
        cases = [case for case in report["tests"] if case["group"] == group]
        failed = [case["name"] for case in cases if case["outcome"] != "passed"]
        if result.returncode or not cases or failed or report["passed"] != report["total"]:
            raise RuntimeError(f"Check the {group} group. " + ", ".join(failed))
        selected[title] = [case["name"] for case in cases]
        print(f"  {group} · {len(cases)} passed", flush=True)
    return selected
