#!/usr/bin/env python3
"""Checks the packages in a folder before they are published: every .nupkg has the metadata nuget.org expects, the Apache-2.0 licence, its readme, the repository and commit it was built from,
no dependency (the Contracts depend on nothing, PRD K4 of sources), and a symbol package.

Usage: check-packages.py <folder> [expected-version]
Exit code 1 when a package is missing something; the problems are printed one per line.
"""
import glob
import os
import re
import sys
import xml.etree.ElementTree as ET
import zipfile

folder = sys.argv[1] if len(sys.argv) > 1 else "artifacts"
expected_version = sys.argv[2] if len(sys.argv) > 2 else None
problems = []
packages = sorted(p for p in glob.glob(os.path.join(folder, "*.nupkg")))
if not packages:
    problems.append(f"no .nupkg in {folder}")

for path in packages:
    name = os.path.basename(path)
    with zipfile.ZipFile(path) as z:
        nuspec_name = next((n for n in z.namelist() if n.endswith(".nuspec")), None)
        if nuspec_name is None:
            problems.append(f"{name}: no nuspec")
            continue
        root = ET.fromstring(z.read(nuspec_name))
        ns = {"n": root.tag.split("}")[0].strip("{") if root.tag.startswith("{") else ""}
        meta = root.find("n:metadata", ns)
        if meta is None:
            problems.append(f"{name}: no metadata in the nuspec")
            continue

        def text(tag):
            e = meta.find(f"n:{tag}", ns)
            return e.text.strip() if e is not None and e.text else ""

        for tag in ("id", "version", "authors", "description", "tags", "projectUrl", "readme"):
            if not text(tag):
                problems.append(f"{name}: {tag} is empty")
        if not text("id").startswith("Branchyard."):
            problems.append(f"{name}: the id does not start with Branchyard.")
        license_element = meta.find("n:license", ns)
        if license_element is None or license_element.get("type") != "expression" or license_element.text != "Apache-2.0":
            problems.append(f"{name}: the licence is not the expression Apache-2.0")
        repository = meta.find("n:repository", ns)
        if repository is None or not repository.get("url") or not re.fullmatch(r"[0-9a-f]{40}", repository.get("commit") or ""):
            problems.append(f"{name}: the repository url and commit are missing or malformed (PublishRepositoryUrl sets them from git, so pack from a clone)")
        if meta.find(".//n:dependency", ns) is not None:
            problems.append(f"{name}: it has a dependency; the Contracts depend on nothing")
        if expected_version and text("version") != expected_version:
            problems.append(f"{name}: version {text('version')} is not {expected_version}")
        readme = text("readme")
        if readme and readme not in z.namelist():
            problems.append(f"{name}: the readme {readme} is not in the package")
    symbols = path[: -len(".nupkg")] + ".snupkg"
    if not os.path.exists(symbols):
        problems.append(f"{name}: no symbol package {os.path.basename(symbols)}")

for p in problems:
    print(p)
print(f"{len(packages)} packages checked, {len(problems)} problems")
sys.exit(1 if problems else 0)
