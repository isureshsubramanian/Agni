"""Keep both Marketplace extension versions in step with the bundled compiler."""
import argparse
import json
from pathlib import Path
import re
import xml.etree.ElementTree as ET

root = Path(__file__).resolve().parents[1]
code = root / "integrations/vscode"
studio = root / "integrations/visualstudio/extension"
manifest = studio / "source.extension.vsixmanifest"

parser = argparse.ArgumentParser(description=__doc__)
mode = parser.add_mutually_exclusive_group()
mode.add_argument("--write", action="store_true", help="sync manifests from Directory.Build.props")
mode.add_argument("--tag", help="also verify the Marketplace release tag")
args = parser.parse_args()

version = ET.parse(root / "Directory.Build.props").findtext("./PropertyGroup/Version", "")
parts = version.split(".")
if len(parts) != 3 or not all(re.fullmatch(r"0|[1-9][0-9]*", part) for part in parts):
    raise SystemExit("Expected a three-part Agni release version in Directory.Build.props.")
if args.tag is not None and args.tag != f"extensions-{version}":
    raise SystemExit(f"Expected tag extensions-{version} for the bundled compiler.")


def studio_version(text):
    return ET.fromstring(text).find("./{*}Metadata/{*}Identity").attrib["Version"]


for filename in ("package.json", "package-lock.json"):
    path = code / filename
    data = json.loads(path.read_text(encoding="utf-8"))
    entries = [data]
    if filename == "package-lock.json":
        entries.append(data["packages"][""])
    if args.write:
        for entry in entries:
            entry["version"] = version
        path.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    if any(entry["version"] != version for entry in entries):
        raise SystemExit(f"Expected version {version} in {path.name}. Run with --write.")

xml = manifest.read_text(encoding="utf-8")
if args.write:
    # Preserve the VSIX schema, target versions, namespace prefixes and layout.
    xml = re.sub(r'(<Identity\b[^>]*\sVersion=")[^"]*"', rf'\g<1>{version}"', xml, count=1)
if studio_version(xml) != version:
    raise SystemExit(f"Expected version {version} in {manifest.name}. Run with --write.")
if args.write:
    manifest.write_text(xml, encoding="utf-8")

for path, heading in ((code / "CHANGELOG.md", "##"), (studio / "overview.md", "###")):
    if f"{heading} {version}" not in path.read_text(encoding="utf-8").splitlines():
        raise SystemExit(f"Add notes for {version} to {path.name}.")
print(f"Agni, VS Code and Visual Studio share version {version}.")
