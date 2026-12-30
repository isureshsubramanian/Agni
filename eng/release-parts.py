#!/usr/bin/env python3
"""Writes the parts list (SPDX 2.3, JSON) of finished .nupkg, .snupkg and .vsix files."""

import datetime
import hashlib
import json
import os
import pathlib
import re
import sys
import xml.etree.ElementTree as ET
import zipfile


def spdx_id(*parts):
    text = "-".join(parts)
    clean = re.sub(r"[^A-Za-z0-9.-]+", "-", text).strip("-")
    return f"SPDXRef-{clean}-{hashlib.sha256(text.encode()).hexdigest()[:12]}"


def declared(archive):
    """The name, version and dependencies that the package itself declares."""
    for name in archive.namelist():
        if "/" not in name and name.endswith(".nuspec"):
            root = ET.fromstring(archive.read(name))
            values = {}
            needs = set()
            for element in root.iter():
                tag = element.tag.rsplit("}", 1)[-1]
                if tag in ("id", "version") and tag not in values:
                    values[tag] = (element.text or "").strip()
                elif tag == "dependency":
                    needs.add((element.get("id"), element.get("version") or ""))
            return values["id"], values["version"], sorted(needs)
    root = ET.fromstring(archive.read("extension.vsixmanifest"))
    identity = next(e for e in root.iter() if e.tag.rsplit("}", 1)[-1] == "Identity")
    return identity.get("Id"), identity.get("Version"), []


def bundled(archive):
    """The outside packages inside an extension, from the notices file that its build writes."""
    for name in archive.namelist():
        if name.endswith("/THIRD-PARTY-NOTICES.txt"):
            text = archive.read(name).decode("utf-8")
            sections = [text.split("\n\n", 1)[-1], *text.split("\n" + "-" * 40 + "\n\n")[1:]]
            found = [re.match(r"(\S+) (\S+) \(([^)]+)\)\n", section) for section in sections]
            if None in found:
                sys.exit(f"{name} is not in the expected form.")
            return sorted({match.groups() for match in found})
    return []


def main():
    if len(sys.argv) < 3:
        sys.exit("Usage: eng/release-parts.py <parts list to write> <package>...")
    output, packages = pathlib.Path(sys.argv[1]), [pathlib.Path(p) for p in sys.argv[2:]]
    repository = os.environ.get("GITHUB_REPOSITORY", "isureshsubramanian/Agni")
    document = {
        "spdxVersion": "SPDX-2.3",
        "dataLicense": "CC0-1.0",
        "SPDXID": "SPDXRef-DOCUMENT",
        "name": output.name.removesuffix(".spdx.json"),
        "creationInfo": {
            "created": datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
            "creators": ["Tool: agni-release-parts"],
        },
        "packages": [],
        "files": [],
        "relationships": [],
    }
    needed = {}
    released = {}
    outside = {}
    digests = []
    for path in sorted(packages):
        content = path.read_bytes()
        digest = hashlib.sha256(content).hexdigest()
        digests.append(digest)
        package = spdx_id("Package", path.name)
        with zipfile.ZipFile(path) as archive:
            name, version, needs = declared(archive)
            for part in bundled(archive):
                outside.setdefault(part, []).append(package)
            sums = []
            for entry in sorted(archive.infolist(), key=lambda e: e.filename):
                if entry.is_dir():
                    continue
                data = archive.read(entry)
                sha1 = hashlib.sha1(data, usedforsecurity=False).hexdigest()
                sums.append(sha1)
                file = spdx_id("File", path.name, entry.filename)
                document["files"].append({
                    "SPDXID": file,
                    "fileName": f"./{path.name}/{entry.filename}",
                    "checksums": [
                        {"algorithm": "SHA1", "checksumValue": sha1},
                        {"algorithm": "SHA256", "checksumValue": hashlib.sha256(data).hexdigest()},
                    ],
                    "licenseConcluded": "NOASSERTION",
                    "licenseInfoInFiles": ["NOASSERTION"],
                    "copyrightText": "NOASSERTION",
                })
                document["relationships"].append(
                    {"spdxElementId": package, "relationshipType": "CONTAINS", "relatedSpdxElement": file})
        entry = {
            "SPDXID": package,
            "name": name,
            "versionInfo": version,
            "packageFileName": path.name,
            "supplier": "NOASSERTION",
            "downloadLocation": "NOASSERTION",
            "filesAnalyzed": True,
            "packageVerificationCode": {
                "packageVerificationCodeValue":
                    hashlib.sha1("".join(sorted(sums)).encode(), usedforsecurity=False).hexdigest()},
            "checksums": [{"algorithm": "SHA256", "checksumValue": digest}],
            "licenseConcluded": "NOASSERTION",
            "licenseInfoFromFiles": ["NOASSERTION"],
            "licenseDeclared": "Apache-2.0" if path.suffix in (".nupkg", ".snupkg") else "NOASSERTION",
            "copyrightText": "NOASSERTION",
        }
        if path.suffix == ".nupkg":
            released[name.lower(), version] = package
            entry["externalRefs"] = [{
                "referenceCategory": "PACKAGE-MANAGER",
                "referenceType": "purl",
                "referenceLocator": f"pkg:nuget/{name}@{version}",
            }]
        document["packages"].append(entry)
        document["relationships"].append(
            {"spdxElementId": "SPDXRef-DOCUMENT", "relationshipType": "DESCRIBES", "relatedSpdxElement": package})
        for need in needs:
            needed.setdefault(need, []).append(package)
    for (name, version), users in sorted(needed.items()):
        exact = re.fullmatch(r"\[([^,\[\]]+)\]", version)
        own = released.get((name.lower(), exact.group(1).strip())) if exact else None
        if own is not None:
            for user in users:
                document["relationships"].append(
                    {"spdxElementId": user, "relationshipType": "DEPENDS_ON", "relatedSpdxElement": own})
            continue
        dependency = spdx_id("Dependency", name, version)
        document["packages"].append({
            "SPDXID": dependency,
            "name": name,
            "versionInfo": version,
            "downloadLocation": "NOASSERTION",
            "filesAnalyzed": False,
            "licenseConcluded": "NOASSERTION",
            "licenseDeclared": "NOASSERTION",
            "copyrightText": "NOASSERTION",
        })
        for user in users:
            document["relationships"].append(
                {"spdxElementId": user, "relationshipType": "DEPENDS_ON", "relatedSpdxElement": dependency})
    for (name, version, license_name), users in sorted(outside.items()):
        part = spdx_id("Bundled", name, version)
        document["packages"].append({
            "SPDXID": part,
            "name": name,
            "versionInfo": version,
            "downloadLocation": "NOASSERTION",
            "filesAnalyzed": False,
            "licenseConcluded": "NOASSERTION",
            "licenseDeclared": license_name,
            "copyrightText": "NOASSERTION",
            "externalRefs": [{
                "referenceCategory": "PACKAGE-MANAGER",
                "referenceType": "purl",
                "referenceLocator": f"pkg:npm/{name.replace('@', '%40')}@{version}",
            }],
        })
        for user in users:
            document["relationships"].append(
                {"spdxElementId": user, "relationshipType": "CONTAINS", "relatedSpdxElement": part})
    unique = hashlib.sha256("".join(digests).encode()).hexdigest()
    document["documentNamespace"] = f"https://github.com/{repository}/spdx/{document['name']}-{unique}"
    output.write_text(json.dumps(document, indent=2) + "\n", encoding="utf-8")
    print(f"{output}: {len(packages)} packages, {len(document['files'])} files")


if __name__ == "__main__":
    main()
