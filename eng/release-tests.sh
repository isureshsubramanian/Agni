#!/usr/bin/env bash
set -euo pipefail

if [ $# -ne 2 ]; then
  echo "Usage: eng/release-tests.sh <linux host> <windows host>, on a Mac, from a clean checkout of the commit to release."
  exit 2
fi

linux="$1"
windows="$2"
cd "$(git rev-parse --show-toplevel)"
if [ -n "$(git status --porcelain)" ]; then
  echo "Commit or remove these changes first, so the tests run on exactly the released code:"
  git status --short
  exit 1
fi

commit="$(git rev-parse HEAD)"
name="agni-release-${commit:0:12}"
work="$(cd "$(mktemp -d)" && pwd -P)/$name"
mkdir -p "$work"
git archive --format=tar.gz -o "$work/code.tgz" "$commit"
run="dotnet run --no-build --project tests/Agni.Tests.csproj -c Release -- --json"
build="dotnet build Agni.slnx -c Release -v q -nologo"

on_mac() {
  mkdir "$work/code"
  tar xzf "$work/code.tgz" -C "$work/code"
  cd "$work/code"
  $build > "$work/macos.build" 2>&1
  $run > "$work/macos.json" 2> "$work/macos.errors"
}

on_linux() {
  ssh -o BatchMode=yes "$linux" "rm -rf ~/$name && mkdir ~/$name"
  scp -q "$work/code.tgz" "$linux:$name/code.tgz"
  ssh -o BatchMode=yes "$linux" "bash -lc 'cd ~/$name && tar xzf code.tgz && $build'" > "$work/linux.build" 2>&1
  ssh -o BatchMode=yes "$linux" "bash -lc 'cd ~/$name && $run'" > "$work/linux.json" 2> "$work/linux.errors"
}

on_windows() {
  folder="agni-test\\$name"
  start="\$env:TEMP = \$env:TMP = \\\"\$HOME\\agni-test\\temp\\\"; Set-Location \$HOME\\$folder"
  ssh -o BatchMode=yes "$windows" "powershell -NoProfile -Command \"if (Test-Path \$HOME\\$folder) { Remove-Item -Recurse -Force \$HOME\\$folder }; New-Item -ItemType Directory -Force \$HOME\\$folder, \$HOME\\agni-test\\temp | Out-Null\"" 2> "$work/windows.errors"
  scp -q "$work/code.tgz" "$windows:agni-test/$name/code.tgz" 2>> "$work/windows.errors"
  ssh -o BatchMode=yes "$windows" "powershell -NoProfile -Command \"$start; tar xzf code.tgz; $build; exit \$LASTEXITCODE\"" > "$work/windows.build" 2>&1
  ssh -o BatchMode=yes "$windows" "powershell -NoProfile -Command \"$start; $run; exit \$LASTEXITCODE\"" > "$work/windows.json" 2>> "$work/windows.errors"
}

echo "Full test run of $commit on macOS, Linux and Windows. Output: $work"
(on_linux) & linux_job=$!
(on_windows) & windows_job=$!
(on_mac) || true
wait "$linux_job" || true
wait "$windows_job" || true

python3 - "$work" "$commit" << 'PY'
import json, pathlib, sys

work, commit = pathlib.Path(sys.argv[1]), sys.argv[2]
lines, good = [], True
for system in ("macos", "linux", "windows"):
    path = work / f"{system}.json"
    try:
        report = json.loads(path.read_text(encoding="utf-8-sig"))
    except (OSError, ValueError):
        print(f"{system}: no test report; see {system}.build and {system}.errors in {work}")
        good = False
        continue
    counts = " ".join(f"{key} {report[key]}" for key in ("total", "passed", "failed", "cancelled", "skipped"))
    lines.append(f"tests {system} {counts} commit {commit}")
    print(lines[-1])
    for test in report["tests"]:
        if test["outcome"] != "passed":
            print(f"  {test['outcome']}: {test['group']} {test['name']}")
            good = False
if not good or len({line.split()[3] for line in lines}) != 1:
    print("No record written: every test must pass on all three systems.")
    sys.exit(1)
record = work / "record.txt"
record.write_text("Full test run before the release\n\n" + "\n".join(lines) + "\n")
print(f"Record: {record}")
print(f"To release: git tag -a v<version> -F {record} {commit}")
PY
