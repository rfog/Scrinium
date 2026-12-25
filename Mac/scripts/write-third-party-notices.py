#!/usr/bin/env python3
"""Write a license inventory from the published deps and selected NuGet target."""

from __future__ import annotations

import json
import os
import sys
import urllib.parse
import xml.etree.ElementTree as ET
from pathlib import Path


def children(root: ET.Element, local_name: str) -> list[ET.Element]:
    return [node for node in root.iter() if node.tag.rsplit("}", 1)[-1] == local_name]


def text(root: ET.Element, local_name: str) -> str:
    nodes = children(root, local_name)
    return (nodes[0].text or "").strip() if nodes else ""


def main() -> int:
    if len(sys.argv) != 4:
        print("usage: write-third-party-notices.py <app.deps.json> <project.assets.json> <output.md>", file=sys.stderr)
        return 2

    deps_path = Path(sys.argv[1]).resolve()
    assets_path = Path(sys.argv[2]).resolve()
    output_path = Path(sys.argv[3]).resolve()
    nuget_root = Path(os.environ.get("NUGET_PACKAGES", Path.home() / ".nuget/packages")).resolve()
    manifest = json.loads(deps_path.read_text(encoding="utf-8"))
    assets = json.loads(assets_path.read_text(encoding="utf-8"))
    runtime_name = manifest.get("runtimeTarget", {}).get("name", "")
    runtime_id = runtime_name.rsplit("/", 1)[-1] if "/" in runtime_name else ""
    if not runtime_id:
        raise ValueError(f"Expected a RID-specific deps target, got {runtime_name!r}")
    target_names = [name for name in assets.get("targets", {}) if name.endswith("/" + runtime_id)]
    if len(target_names) != 1:
        raise ValueError(f"Expected one project.assets.json target for RID {runtime_id}, found {target_names}")
    target_name = target_names[0]
    asset_packages = assets.get("targets", {}).get(target_name, {})
    asset_libraries = assets.get("libraries", {})
    package_identities = {
        identity
        for identity, metadata in manifest.get("libraries", {}).items()
        if metadata.get("type") == "package"
    }
    package_identities.update(
        identity
        for identity in asset_packages
        if asset_libraries.get(identity, {}).get("type") == "package"
    )
    missing_from_target = package_identities - set(asset_packages)
    if missing_from_target:
        raise ValueError(f"Published deps packages missing from target {target_name}: {sorted(missing_from_target)}")
    packages = []

    for identity in package_identities:
        name, separator, version = identity.rpartition("/")
        if not separator:
            raise ValueError(f"Invalid package identity: {identity}")
        package_dir = (nuget_root / name.lower() / version.lower()).resolve()
        nuspecs = list(package_dir.glob("*.nuspec"))
        if len(nuspecs) != 1:
            raise FileNotFoundError(f"Expected one nuspec for {identity} in {package_dir}")

        nuspec = ET.parse(nuspecs[0]).getroot()
        license_nodes = children(nuspec, "license")
        license_node = license_nodes[0] if license_nodes else None
        if license_node is None:
            license_url = text(nuspec, "licenseUrl")
            if not license_url:
                raise ValueError(f"Package {identity} has no declared license metadata")
            license_type, license_value = "url", license_url
        else:
            license_type = license_node.attrib.get("type", "").strip().lower()
            license_value = (license_node.text or "").strip()
            if not license_type or not license_value:
                raise ValueError(f"Package {identity} has incomplete license metadata")

        license_file = None
        if license_type == "file":
            declared_file = (package_dir / license_value).resolve()
            if declared_file != package_dir and package_dir not in declared_file.parents:
                raise ValueError(f"License file escapes package directory for {identity}")
            if not declared_file.is_file():
                raise FileNotFoundError(f"Declared license file missing for {identity}: {declared_file}")
            license_file = declared_file.read_text(encoding="utf-8-sig").strip()
        elif license_type != "expression" and license_type != "url":
            raise ValueError(f"Unsupported license metadata type for {identity}: {license_type}")

        packages.append({
            "identity": identity,
            "name": name,
            "version": version,
            "license_type": license_type,
            "license_value": license_value,
            "license_file": license_file,
            "project_url": text(nuspec, "projectUrl"),
        })

    packages.sort(key=lambda package: package["name"].casefold())
    lines = [
        "# Third-party dependency notices",
        "",
        f"This inventory is generated from the bundled `ScriniumMac.deps.json`, NuGet target `{target_name}` in `project.assets.json`, and each package's `.nuspec` metadata. Including the NuGet target records content-only packages that contribute native assets but do not appear as runtime libraries in `.deps.json`. The table lists package versions and declared license metadata; it is not a legal opinion or a complete audit of every bundled asset.",
        "",
        "## NuGet packages",
        "",
        "| Package | Version | Declared license | Project |",
        "| --- | --- | --- | --- |",
    ]
    for package in packages:
        declared = package["license_value"]
        if package["license_type"] == "expression":
            href = "https://licenses.nuget.org/" + urllib.parse.quote(declared, safe="-.")
            declared = f"[{declared}]({href})"
        elif package["license_type"] == "file":
            declared = f"Included below (`{declared}`)"
        else:
            declared = f"[Package license URL]({declared})"
        project = package["project_url"]
        project = f"[Project]({project})" if project else "—"
        lines.append(f"| `{package['name']}` | `{package['version']}` | {declared} | {project} |")

    file_licenses = {}
    for package in packages:
        if package["license_type"] == "file":
            file_licenses.setdefault(package["license_value"], {}).setdefault(package["license_file"], []).append(package["identity"])
    if file_licenses:
        lines += ["", "## License files supplied by NuGet packages", ""]
        for filename, contents_map in sorted(file_licenses.items()):
            for contents, identities in contents_map.items():
                lines += [f"### `{filename}`", "", "Packages: " + ", ".join(f"`{identity}`" for identity in sorted(identities)), "", "```text", contents, "```", ""]

    lines += [
        "## Scope notes",
        "",
        "The package list describes the NuGet dependency closure recorded by the app's .NET publish manifest. It does not assess separately installed or downloaded tools, models, browser engines, Apple system frameworks, user documents, or other files outside that manifest. Review those assets separately before redistributing a release.",
        "",
    ]
    output_path.parent.mkdir(parents=True, exist_ok=True)
    output_path.write_text("\n".join(lines), encoding="utf-8")
    print(f"Wrote {len(packages)} package entries to {output_path}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
