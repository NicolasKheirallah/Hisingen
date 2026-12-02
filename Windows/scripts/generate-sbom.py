#!/usr/bin/env python3
"""Generate a deterministic SPDX checkpoint from locked NuGet assets."""
from __future__ import annotations

import argparse
import base64
from datetime import datetime, timezone
import hashlib
import json
from pathlib import Path
import re
import subprocess
import sys


def spdx_id(*parts: str) -> str:
    normalized = "-".join(re.sub(r"[^A-Za-z0-9.-]+", "-", part) for part in parts)
    return "SPDXRef-" + normalized.strip("-")


def commit_time(repository: Path, source_sha: str) -> str:
    result = subprocess.run(
        ["git", "-C", str(repository), "show", "-s", "--format=%cI", source_sha],
        check=False,
        capture_output=True,
        text=True,
    )
    if result.returncode:
        return datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
    value = datetime.fromisoformat(result.stdout.strip().replace("Z", "+00:00"))
    return value.astimezone(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def package_from_nuget(name: str, version: str, metadata: dict) -> dict:
    package = {
        "name": name,
        "SPDXID": spdx_id("NuGet", name, version),
        "versionInfo": version,
        "supplier": "NOASSERTION",
        "downloadLocation": "NOASSERTION",
        "filesAnalyzed": False,
        "licenseConcluded": "NOASSERTION",
        "licenseDeclared": "NOASSERTION",
        "copyrightText": "NOASSERTION",
        "primaryPackagePurpose": "LIBRARY",
    }
    encoded = metadata.get("sha512")
    if isinstance(encoded, str):
        try:
            package["checksums"] = [{
                "algorithm": "SHA512",
                "checksumValue": base64.b64decode(encoded, validate=True).hex(),
            }]
        except (ValueError, TypeError):
            pass
    return package


def dependency_name(specification: str) -> str:
    return specification.split(" ", 1)[0].strip()


def package_name_and_version(key: str) -> tuple[str, str]:
    return tuple(key.rsplit("/", 1))  # type: ignore[return-value]


def project_package(name: str, version: str, asset_path: str) -> dict:
    return {
        "name": name,
        "SPDXID": spdx_id("Project", name, version),
        "versionInfo": version,
        "supplier": "NOASSERTION",
        "downloadLocation": "NOASSERTION",
        "filesAnalyzed": False,
        "licenseConcluded": "NOASSERTION",
        "licenseDeclared": "NOASSERTION",
        "copyrightText": "NOASSERTION",
        "primaryPackagePurpose": "LIBRARY",
        "packageFileName": asset_path,
    }


def generate(windows_root: Path, source_sha: str, version: str) -> dict:
    repository = windows_root.parent.resolve()
    asset = windows_root / "src" / "Hisingen.App" / "obj" / "project.assets.json"
    if not asset.is_file():
        raise ValueError("The Hisingen.App project.assets.json input is missing; restore first")
    payload = json.loads(asset.read_text(encoding="utf-8"))
    asset_relative = str(asset.relative_to(repository))

    app = {
        "name": "Hisingen.App",
        "SPDXID": spdx_id("Project", "Hisingen.App", version),
        "versionInfo": version,
        "supplier": "NOASSERTION",
        "downloadLocation": "NOASSERTION",
        "filesAnalyzed": False,
        "licenseConcluded": "NOASSERTION",
        "licenseDeclared": "NOASSERTION",
        "copyrightText": "NOASSERTION",
        "primaryPackagePurpose": "APPLICATION",
        "packageFileName": asset_relative,
    }

    libraries = payload.get("libraries", {})
    packages_by_name = {}
    package_rows = {app["SPDXID"]: app}
    for key, metadata in libraries.items():
        if "/" not in key:
            continue
        name, package_version = package_name_and_version(key)
        packages_by_name.setdefault(name, key)
        if metadata.get("type") == "package":
            package = package_from_nuget(name, package_version, metadata)
        elif metadata.get("type") == "project":
            package = project_package(name, package_version, asset_relative)
        else:
            continue
        package_rows[package["SPDXID"]] = package

    targets = payload.get("targets", {})
    target_name = next(
        (name for name in targets if "/" not in name),
        next(iter(targets), None),
    )
    target = targets.get(target_name, {}) if target_name else {}
    direct_specs = []
    dependency_groups = payload.get("projectFileDependencyGroups", {})
    if target_name and target_name in dependency_groups:
        direct_specs = dependency_groups[target_name]
    elif dependency_groups:
        direct_specs = next(iter(dependency_groups.values()))
    direct_names = [dependency_name(spec) for spec in direct_specs]

    # Older or synthetic lock fixtures may not carry the target graph. In that case all
    # libraries are direct app inputs, preserving deterministic fallback coverage.
    pending = list(direct_names)
    if not pending:
        pending = list(packages_by_name)
    reachable = set()
    while pending:
        name = pending.pop()
        key = packages_by_name.get(name)
        if key is None or key in reachable:
            continue
        reachable.add(key)
        pending.extend(target.get(key, {}).get("dependencies", {}))

    def row_for(name: str):
        key = packages_by_name.get(name)
        if key is None:
            return None
        package_name, package_version = package_name_and_version(key)
        metadata = libraries[key]
        return package_rows.get(spdx_id(
            "NuGet" if metadata.get("type") == "package" else "Project",
            package_name,
            package_version,
        ))

    included = [app]
    for key in reachable:
        name, package_version = package_name_and_version(key)
        metadata = libraries[key]
        package = package_rows[spdx_id(
            "NuGet" if metadata.get("type") == "package" else "Project",
            name,
            package_version,
        )]
        included.append(package)
    packages = sorted(included, key=lambda row: (row["primaryPackagePurpose"] != "APPLICATION",
                                                  row["name"], row["versionInfo"]))

    relationships = [{
        "spdxElementId": "SPDXRef-DOCUMENT",
        "relationshipType": "DESCRIBES",
        "relatedSpdxElement": app["SPDXID"],
    }]
    for name in direct_names or packages_by_name:
        dependency = row_for(name)
        if dependency is not None:
            relationships.append({
                "spdxElementId": app["SPDXID"],
                "relationshipType": "DEPENDS_ON",
                "relatedSpdxElement": dependency["SPDXID"],
            })
    for key in reachable:
        source_name, source_version = package_name_and_version(key)
        source = row_for(source_name)
        if source is None:
            continue
        for dependency_name_value in target.get(key, {}).get("dependencies", {}):
            dependency = row_for(dependency_name_value)
            if dependency is not None:
                relationships.append({
                    "spdxElementId": source["SPDXID"],
                    "relationshipType": "DEPENDS_ON",
                    "relatedSpdxElement": dependency["SPDXID"],
                })
    relationships = sorted(
        {tuple(row.items()): row for row in relationships}.values(),
        key=lambda row: (row["spdxElementId"], row["relationshipType"],
                         row["relatedSpdxElement"]),
    )
    namespace_input = f"{source_sha}:{version}:{asset}"
    namespace_hash = hashlib.sha256(namespace_input.encode("utf-8")).hexdigest()
    return {
        "spdxVersion": "SPDX-2.3",
        "dataLicense": "CC0-1.0",
        "SPDXID": "SPDXRef-DOCUMENT",
        "name": f"Hisingen Windows {version}",
        "documentNamespace": (
            "https://hisingen.invalid/spdx/windows/"
            f"{source_sha}-{version}-{namespace_hash}"
        ),
        "creationInfo": {
            "created": commit_time(repository, source_sha),
            "creators": ["Tool: Hisingen Windows SBOM generator"],
        },
        "packages": packages,
        "relationships": relationships,
    }


def verify(payload: dict, source_sha: str) -> None:
    if payload.get("spdxVersion") != "SPDX-2.3" or payload.get("dataLicense") != "CC0-1.0":
        raise ValueError("SBOM is not an SPDX 2.3 document")
    if source_sha not in payload.get("documentNamespace", ""):
        raise ValueError("SBOM namespace is not bound to the source SHA")
    packages = payload.get("packages")
    if not isinstance(packages, list) or not packages:
        raise ValueError("SBOM has no packages")
    ids = {row.get("SPDXID") for row in packages}
    if len(ids) != len(packages) or "SPDXRef-Project-Hisingen.App-" not in " ".join(ids):
        raise ValueError("SBOM package identifiers are invalid")
    if not any(row.get("relationshipType") == "DESCRIBES" for row in
               payload.get("relationships", [])):
        raise ValueError("SBOM does not describe the application")


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--windows-root", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    parser.add_argument("--source-sha", required=True)
    parser.add_argument("--version", required=True)
    args = parser.parse_args()
    if not re.fullmatch(r"[0-9a-f]{40}", args.source_sha):
        raise ValueError("--source-sha must be a full commit SHA")
    payload = generate(args.windows_root.resolve(), args.source_sha, args.version)
    verify(payload, args.source_sha)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(payload, indent=2, sort_keys=True) + "\n",
                           encoding="utf-8")
    verify(json.loads(args.output.read_text(encoding="utf-8")), args.source_sha)


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, json.JSONDecodeError, subprocess.SubprocessError) as error:
        print(f"SBOM generation refused: {error}", file=sys.stderr)
        raise SystemExit(1)
